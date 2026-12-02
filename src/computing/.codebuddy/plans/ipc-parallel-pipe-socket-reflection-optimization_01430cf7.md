---
name: ipc-parallel-pipe-socket-reflection-optimization
overview: 为 Darwinism IPC 并行框架新增基于子进程 stdin/stdout 的本地管道传输（本地默认、无端口冲突），修复 networking 的 TCP 分帧截断 bug 并增加跨物理服务器的内联载荷帧与分布式投递能力，同时修复 batch 子进程在 Ubuntu 上通过反射加载程序集失败的问题；保持现有公共 API 兼容并以 DebugAudit 输出测试报告。
todos:
  - id: networking-framing
    content: 用 [skill:lsp-code-analysis] 定位分片消费点，新增 FrameCodec 与 MessageAccumulator，修复 TcpRequest 与 TcpServicesSocket 的截断与粘包
    status: completed
  - id: transport-abstraction
    content: 新增 TransportKind/IpcOptions 与 ParallelTaskHost，把 IPCSocket 的六个协议方法迁移为与传输无关的纯分发逻辑并保持公共签名
    status: completed
    dependencies:
      - networking-framing
  - id: pipe-transport
    content: 用 [subagent:code-explorer] 核实进程与流 API，实现 IpcPipeHost（含 stderr 排空）与 IpcPipeClient、StdioTaskServer 管道端到端收发
    status: completed
    dependencies:
      - transport-abstraction
  - id: transport-switch
    content: 用 [skill:scibasic-cli-framework] 改造 batch 的 --ipc/--libpath 参数与 SlaveTask.RunTask 传输分支，本地默认管道、旧命令行仍走 TCP
    status: completed
    dependencies:
      - pipe-transport
  - id: reflection-fix
    content: 新增 AssemblyProbe 本地目录探测与 AssemblyResolve 兜底，改造 IDelegate、TaskBuilder.FromStream、ObjectStream.GetUnderlyingType
    status: completed
  - id: inline-payload
    content: 扩展 SocketRef 内联载荷（可选 gzip 与 MaxInlineBytes 保护），跨机 TCP 模式自动启用并打通参数与结果两个方向
    status: completed
    dependencies:
      - transport-switch
  - id: tests-report
    content: 用 [skill:scibasic-cli-framework] 建测试工程，用 DebugAudit 覆盖大包往返、管道端到端、64 并发、反射回退并 SaveReport
    status: completed
    dependencies:
      - inline-payload
      - reflection-fix
---

## 用户需求

为 Darwinism 多进程 IPC 并行计算框架（`Parallel/parallel-netcore5.vbproj`）做三项优化，目标是在大型服务器上稳定地并行长时间计算任务（单任务约 1 小时），最大化利用闲置算力。

## 核心功能

### 1. 新增本地 stdin/stdout 管道 IPC 传输

- 主进程启动 `batch` 子进程后，通过子进程的 `stdin`/`stdout` 完成请求-应答式 IPC 数据交换，不再监听本地端口。
- 同一台机器上的子进程默认使用管道传输，彻底消除高并发下的端口占用冲突与任务创建失败。
- 保留 `--ipc socket`（TCP）显式切换，原有调用方式仍可用。
- 管道模式下子进程 `stdout` 只承载二进制协议帧，日志/诊断输出统一改道 `stderr`，主进程另行排空并转发，既保证协议纯净又避免日志把子进程阻塞。

### 2. 修复并增强 socket 数据传输

- 修复大包截断：一次请求/响应会被 TCP 拆成多个分片，现有实现只取第一个分片就认为收完，导致大对象传输不完整；改为按帧长度累积到完整帧再交付。
- 修复粘包：一次读取中包含多个完整帧时逐个处理，不再丢弃后续帧。
- 支持超大载荷（> 64MB）可靠往返，并优化服务端发送的分块与刷新策略。
- 支持跨物理服务器：新增“内联载荷帧”，把序列化后的参数/结果直接放在协议帧内传输（可选 gzip 压缩），不再依赖 `/dev/shm` 临时文件路径在主从机器上同时可见；同时支持指定远端 master 地址生成投递命令。

### 3. 修复 batch 子进程反射加载失败

- 投递到子进程的任务通过反射还原类型时，不再依赖主进程机器上的绝对程序集路径；改为在子进程本地按候选目录（程序集所在目录、`libpath`、应用目录）探测，路径分隔符归一化，并提供 `AssemblyResolve` 兜底。
- 失败时给出可诊断的错误信息（包含探测过的目录与缺失程序集名），避免仅抛空引用或 `DllNotFoundException` 无从排查。

## 兼容与验证

- 保持 `IPCSocket`、`TaskBuilder`、`SlaveTask`、`Host.ParallelFor` 现有公共签名可用，新能力通过新增可选参数/重载启用。
- 新增控制台测试工程，输出测试报告，覆盖：大包往返不截断、管道端到端、大量并发任务无端口冲突、反射加载路径回退。

## 技术栈

- 语言/框架：VB.NET，`net10.0`（沿用现有 `parallel-netcore5.vbproj`、`networking.vbproj`、`batch.vbproj`）。
- 传输层：`System.Net.Sockets`（现有 `SimpleTcpClient` / `SimpleTcpServer` 封装）、`System.Diagnostics.Process` 标准流重定向、`System.IO.Compression.GZipStream`。
- 序列化：沿用现有 `ObjectStream` / `StreamEmit` / BSON 回退链，不改协议语义。
- 测试：控制台测试工程 + `DebugAudit`（`Test` / `AreEqual` / `Mark` / `SaveReport`）生成报告。
- 不新增第三方依赖，不改动 `sciBASIC#` Core 中的共享类型（`RequestStream`、`TypeInfo`、`deps`）。

## 实现方案

### 关键决策与理由

1. **复现用 `RequestStream` 既有帧布局做分帧，不新增协议版本**
帧格式固定为 `Int64 ProtocolCategory + 0xFF + Int64 Protocol + 0xFF + Int64 BufferLength + payload`，`总长 = 26 + BufferLength`，`bytes[8]` 与 `bytes[17]` 均为 `0xFF`。两端都已在用 `RequestStream`，因此管道与 TCP 可共用同一套分帧器；`RequestStream` 自带长度字段，天然支持"收到完整帧再交付"，无需为管道设计第二套协议。
2. **分帧与累积器下沉到 `networking`（DRY）**
`Parallel` 已引用 `networking`，把 `FrameCodec`（读/写/长度解析）+ `MessageAccumulator`（增量累积、粘包拆分、断线兜底）放在 `networking`，同时服务 `TcpRequest`（客户端）、`TcpServicesSocket`（服务端）、管道两端（`Parallel`）三处，避免三份分片逻辑各自出错。
3. **服务端协议分发抽成 `ParallelTaskHost`**
现有 `IPCSocket` 把"协议分发"和"TCP 监听"耦合在一起。抽出纯内存的 `ParallelTaskHost`（输入 `RequestStream`，输出 `BufferPipe`），TCP 侧（`IPCSocket`）与管道侧（`IpcPipeHost`）共用，保证两种传输的行为完全一致，且 `IPCSocket` 公共成员与语义不变。
4. **管道方向：子进程为客户端**
子进程把请求写到自己的 `stdout`、从 `stdin` 读响应；主进程读子进程 `stdout`、写子进程 `stdin`。每个子进程内**单飞（单请求单响应）串行循环**，天然避免"主进程阻塞写 stdin 而没在读 stdout"造成的经典管道死锁。
5. **必须排空 `stderr`**
子进程数小时的日志可能写满 stderr 管道缓冲区（Linux 默认 64KB）而被阻塞，因此主进程为每个子进程起一个后台线程持续读取 stderr 并按 `options.Verbose` 转发（或落盘日志），这是长任务稳定性的必要条件。
6. **本地默认管道、`--ipc` 显式切换 + 向后兼容判定**
子进程命令行动态生成：管道模式无 `--port`；TCP 模式保留 `--port/--master`。子进程解析规则为 `--ipc` 优先；未指定时若 `--port > 0` 走 TCP（旧命令行无需修改即可工作），否则走管道（满足"本地默认管道"）。
7. **内联载荷按传输模式选择，而非全局默认**
同机（管道/本地 TCP）继续走 `/dev/shm` 临时文件引用（零拷贝式、内存占用低）；跨机（`--master` 为非本机地址）自动启用内联载荷并默认 gzip，避免把 GB 级对象同时驻留两份内存。为防失控，设 `MaxInlineBytes`（默认 512MB）上限并给出明确错误。
8. **反射修复用"本地候选目录 + 兜底加载"，不信任远端绝对路径**
把 `IDelegate.filepath`（主进程绝对路径）降级为"提示"，实际按 `libpath → 远端路径的 ParentPath（若本地存在）→ App.HOME → App.HOME 下同名 dll 递归命中` 顺序探测；`TypeInfo.GetType(throwEx:=False)` 失败后回退 `Assembly.Load(reference)` 与已加载程序集同名匹配；并在 `batch /parallel` 启动时注册一次 `AppDomain.CurrentDomain.AssemblyResolve`（幂等）覆盖依赖链。
9. **重试不再无限循环**
现有 `SlaveTask.RunTask` 在子进程异常退出时 `GoTo RE0` 无限重试，长任务场景会让故障静默空转。改为带 `MaxAttempts`（默认 3）的有限重试，超限后抛出包含子进程退出码与 stderr 尾部的异常。

### 性能与可靠性

- 分帧累积器用可增长缓冲 + `ArraySegment` 精确 `Count/Offset` 拷贝，避免 `e.Data.Array` 全量误读；单帧复杂度 O(帧长)，无重复扫描。
- 服务端发送取消 4096 字节切块逐次 `Flush` 的低效写法，改为 64KB 块 + 单次 `Flush`，减少 syscall。
- 管道模式无端口探测（省掉 `netstat`/`/proc/net/tcp` 解析），任务创建开销与并发度解耦。
- 内联 gzip 仅对可压缩大对象生效；不可压缩数据自动放弃压缩（压缩后更大则回退原始字节），并记录压缩率日志。
- 长任务完成靠 `PostResult`/`PostError` 信号 + 子进程退出双重感知，`TaskTimeout` 默认无限（避免误杀 1 小时任务），可配置。

## 架构设计

```mermaid
graph TB
    subgraph Master[主进程 Master]
        RT[SlaveTask.RunTask]
        TH[ParallelTaskHost 协议分发]
        PH[IpcPipeHost 子进程管道宿主]
        TS[IPCSocket TCP 监听]
        AC[AssemblyProbe]
    end
    subgraph Child[batch 子进程]
        TB[TaskBuilder]
        PC[IpcPipeClient]
        TC[TcpRequest 客户端]
        SRV[StdioTaskServer]
    end
    NET[networking: FrameCodec / MessageAccumulator / TcpRequest / TcpServicesSocket]

    RT -->|pipe 默认| PH
    RT -->|tcp| TS
    PH --> TH
    TS --> TH
    PH <-->|stdout 请求 / stdin 响应 + stderr 日志| SRV
    SRV --> TB
    TB --> PC
    TB --> TC
    PC -.->|帧编解码| NET
    TC --> NET
    TH -.->|序列化| NET
    TB --> AC
    RT --> AC
```

## 目录结构

### networking（命名空间 `Darwinism.IPC.Networking`，供 Parallel 复用）

```text
networking/
├── Protocol/
│   └── FrameCodec.vb                # [NEW] 分帧编解码。常量 HeaderBytes=26；Function FrameLength(header) As Long；Function IsValidHeader(header) As Boolean；Sub WriteFrame(stream, frame)；Function ReadFrame(stream, timeoutMs) As Byte()；Function ReadExactly(reader, count) As Byte()。严格按 RequestStream 布局解析，禁止调用 RequestStream 的 byte() 构造函数。
│   └── MessageAccumulator.vb        # [NEW] 增量累积器。Append(segment As ArraySegment(Of Byte)) As Byte()（未满帧返回 Nothing）；Flush() As Byte()（断线时返回残留，无有效帧头则原样返回）；内部维护可增长缓冲区与已解析帧长，支持一次 Append 产出多帧（粘包）。
├── TcpRequest/
│   └── TcpRequest.vb                # [MODIFY] SendMessage(byte()) 改为：连接→发送→在 MessageAccumulator 上按 segment.Offset/Count 累积直到完整帧；整体等待超时取 timeout 字段；Disconnected 时 Flush 残留并结束等待（替代首个 DataReceived 即 triggered）；删除 cache_buffer 相关字段。
└── TcpServicesSocket.vb             # [MODIFY] DataReceived 改为按 e.IpPort 维护 ConcurrentDictionary(Of String, MessageAccumulator)，累积到完整帧才 HandleRequest，支持一次读取含多帧；Disconnect 时清理状态；Send 改为 64KB 块写 + 末尾单次 Flush。
```

### Parallel（`computing/Parallel/IpcParallel`）

```text
IpcParallel/
├── Transport/
│   ├── TransportKind.vb             # [NEW] Enum { Auto, Pipe, Tcp }，附 FromString 解析与 ToString。
│   ├── IpcOptions.vb                # [NEW] 传输配置：Transport、MasterHost、Port、TimeoutMs、LibPath、InlinePayload、InlineCompress、MaxInlineBytes、MaxAttempts、Verbose；提供 Clone 与默认值（Pipe/512MB/3 次/无限任务超时）。
│   ├── ParallelTaskHost.vb          # [NEW] 服务端协议分发。持有 IDelegate、nargs、handleGetArgument、handlePOSTResult、host(SlaveTask)；实现 GetTask/GetArgumentNumber/GetArgumentByIndex/PostStart/PostResult/PostError 六个 Function(request As RequestStream) As BufferPipe；提供 Result、HandleSetResult、WaitHandle(ManualResetEventSlim)、SetResult 信号；逻辑从 IPCSocket 原样迁移，保持行为一致。
│   ├── IpcPipeHost.vb               # [NEW] 主进程侧管道宿主。Shared Function Start(processor As InteropService, args As String, workdir?, logHandler?) As IpcPipeHost；内部 UseShellExecute=False、重定向 stdin/stdout/stderr、CreateNoWindow=True、dotnet 启动 DLL；子进程 stderr 后台线程排空转发；Run(host As ParallelTaskHost) 循环 ReadFrame→分发→WriteFrame 至 EOF；属性 ChildId、ExitCode、HasExited；实现 IDisposable（关闭流、必要时 Kill、等待退出）。
│   ├── IpcPipeClient.vb             # [NEW] 子进程侧客户端。Sub New(input As Stream, output As Stream, Optional timeoutMs)；Function Send(request As RequestStream) As RequestStream（写帧到 output、从 input 读帧）；SyncLock 保证单飞；超时抛 IPCException。
│   └── StdioTaskServer.vb           # [NEW] 子进程侧服务启动器。Shared Function Run(options As IpcOptions) As Integer：先 Console.SetOut(Console.Error)（仅 pipe 模式），再注册 AssemblyProbe，用 Console.OpenStandardInput/Output 构造 IpcPipeClient 并驱动 TaskBuilder。
├── AssemblyProbe.vb                 # [NEW] 反射修复。Shared Function GetProbePaths(masterFilepath, libPath) As String()（去重、路径分隔符归一化、仅保留存在目录）；Shared Function ResolveType(info As TypeInfo, Optional masterFilepath, Optional libPath) As Type（GetType(throwEx:=False)→Assembly.Load(reference)→已加载程序集同名匹配→抛含探测目录的 DllNotFoundException）；Shared Sub RegisterAssemblyResolver(libPath)（幂等，AddHandler AssemblyResolve）。
├── IPCSocket.vb                     # [MODIFY] 保留 Protocol、HostPort、result、handlePOSTResult、nargs、handleGetArgument、host、handleSetResult、socketExitCode、Run/Stop/GetLastError/GetFirstAvailablePort 全部公共成员；内部改为委托 ParallelTaskHost，六个 <Protocol> 方法转发并返回同一 BufferPipe；新增 PublicHost 属性（App.IPAddress）用于跨机命令生成与日志。
├── TaskBuilder.vb                   # [MODIFY] 增加 Sub New(options As IpcOptions) 与 Sub New(channel-client)（保留旧 Sub New(port, master, timeout, verbose)）；所有 TcpRequest 调用替换为 IpcPipeClient/TcpRequest 统一通道；FromStream 改用 AssemblyProbe.ResolveType(stream.type, Nothing, libPath)；PostFinished 按 options.InlinePayload 传 inline；Run 内 pipe 模式通过 StdioTaskServer 上下文通信，保持反射异常走 PostError。
├── SlaveTask.vb                     # [MODIFY] 新增 Public Property Options As IpcOptions、Property MasterHost As String、ISlaveTaskEx 委托（(processor, port, master) → String）用于跨机命令行；RunTask 按 Options.Transport 分支：Pipe 走 IpcPipeHost+ParallelTaskHost+WaitHandle 等待 PostResult/PostError 或进程退出；Tcp 保留原 CommandLine.Call 路径；完成等待改为带 MaxAttempts 的有限重试，超限抛出含退出码与 stderr 尾部信息的异常；handleGET 传 inline 标志。
├── SocketBuffer/SocketRef.vb        # [MODIFY] 新增 Property inline As Boolean、compressed As Boolean、payload As Byte()（均有默认值，保持 BSON 兼容）；WriteBuffer(target, emit, Optional inline, Optional compress, Optional maxInlineBytes) 分支：inline 时序列化 ObjectStream 到 payload（压缩后更大则不压缩），否则写 /dev/shm 文件；Open() 按 inline/compressed 还原 ObjectStream；CreateReference 保持不变。
├── IDelegate.vb                     # [MODIFY] provideType 改为 AssemblyProbe.ResolveType(type, filepath)；GetMethod 中 deps.TryHandleNetCore5AssemblyBugs 的 external_libloc 传入探测路径；GetMethodTarget 逻辑不变。
└── Stream/ObjectStream.vb           # [MODIFY] GetUnderlyingType 改为 AssemblyProbe.ResolveType(type)，避免无 searchPath 解析失败。
```

### batch

```text
batch/
├── Program.vb                       # [MODIFY] /parallel 增加 --ipc <pipe|tcp>、--libpath、--master、--port、--timeout、--verbose；组装 IpcOptions 后分发到 Host.Solve(options)；pipe 模式下不输出到 stdout；保留 /jobs 与 showHelp 行为。
└── Host/
    ├── Host.vb                      # [MODIFY] CreateSlave 增加 Optional transport As TransportKind、Optional master As String、Optional inline As Boolean；SlaveTask 命令行生成按模式区分（pipe：/parallel --ipc pipe；tcp：/parallel --ipc tcp --port N --master "host"），保留原 SlaveTask(host, port) 重载；新增 Solve(options As IpcOptions) 重载，保留 Solve(master, port, timeout, verbose)。
    ├── Argument.vb                  # [MODIFY] 新增 Transport、MasterHost、InlinePayload、MaxAttempts 等属性（默认值保持现有行为），Copy() 走 JSON 自动兼容；CreateHost 透传新参数。
    └── ParallelFor.vb               # [MODIFY] CreateFunction 按 par.Transport 决定参数预写方式（跨机时 SocketRef.WriteBuffer 用 inline），其余签名不变。
```

### 测试

```text
Parallel/test/ipc-transport-test/
├── ipc-test.vbproj                  # [NEW] OutputType Exe、net10.0、RootNamespace ipc_test；引用 Core、JSON、networking、parallel-netcore5、batch。
├── Program.vb                       # [NEW] CLI 入口（GetType(Program).RunCLI），子命令 /frame、/pipe、/concurrency、/reflection、/all；结束时 DebugAudit.SaveReport 输出报告路径。
├── FrameRoundTripTest.vb            # [NEW] 200MB 随机负载经 TCP loopback 与管道往返，断言字节一致（DebugAudit.AreEqual）、耗时与吞吐标记。
├── PipeTransportTest.vb             # [NEW] Host.ParallelFor 管道端到端：大参数（>100MB）+ 计算结果校验；覆盖子进程 stderr 大量输出（验证不死锁）。
├── ConcurrencyTest.vb               # [NEW] 64 个 SlaveTask.RunTask 并发，全部成功且耗时在阈值内（验证无端口冲突）。
└── ReflectionTest.vb                # [NEW] 构造 POSIX 风格 master 路径的 TypeInfo，断言 AssemblyProbe.ResolveType 能在本地探测命中并给出失败诊断。
```

## 关键代码结构

```
' networking/Protocol/FrameCodec.vb
Public Module FrameCodec
    Public Const HeaderBytes As Integer = 26

    Public Function FrameLength(header As Byte()) As Long
    Public Function IsValidHeader(header As Byte()) As Boolean
    Public Sub WriteFrame(stream As Stream, frame As Byte())
    Public Function ReadFrame(stream As Stream, Optional timeoutMs As Integer = -1) As Byte()
    Public Function ReadExactly(reader As Stream, count As Integer) As Byte()
End Module

' networking/Protocol/MessageAccumulator.vb
Public Class MessageAccumulator
    ''' <summary>返回完整帧；未凑满返回 Nothing（一次调用可能产出多帧时由队列逐个 TryDequeue）</summary>
    Public Function Append(data As ArraySegment(Of Byte)) As Byte()
    Public Function TryDequeue(<Out> ByRef frame As Byte()) As Boolean
    Public Function Flush() As Byte()
End Class

' Parallel/IpcParallel/Transport/IpcOptions.vb
Public Class IpcOptions
    Public Property Transport As TransportKind = TransportKind.Pipe
    Public Property MasterHost As String
    Public Property Port As Integer
    Public Property TimeoutMs As Double = 15000
    Public Property TaskTimeoutMs As Double = 0      ' 0 = 无限（长任务）
    Public Property LibPath As String
    Public Property InlinePayload As Boolean
    Public Property InlineCompress As Boolean = True
    Public Property MaxInlineBytes As Long = 512L * 1024 * 1024
    Public Property MaxAttempts As Integer = 3
    Public Property Verbose As Boolean
End Class
```

## Agent Extensions

### Skill

- **scibasic-cli-framework**
- Purpose: 改造 `batch/Program.vb` 的 `/parallel` 子命令（新增 `--ipc`/`--libpath` 等参数），以及编写测试工程的 `RunCLI` 入口与子命令时，遵循项目既有的 `ExportAPI`/`Usage`/`CommandLine` 绑定与动态帮助约定。
- Expected outcome: `batch --help` 正确列出新增参数，测试工程可用 `/frame`、`/pipe`、`/concurrency`、`/reflection`、`/all` 等子命令运行，参数解析与默认值符合框架规范。

### Skill

- **lsp-code-analysis**
- Purpose: 修改 `RequestStream` 分帧、`IPCSocket` 协议方法、`SocketRef` 属性等共享类型前，用语义导航确认全部引用点与实现方（如 `GetBlocks`/`Read` 的重写、`SocketRef` 的 BSON 使用点），避免遗漏调用方。
- Expected outcome: 得到准确的引用清单与影响面报告，确保改动不破坏 `Host.ParallelFor`、`Clr_parallelTask_demo` 等现有调用方。

### SubAgent

- **code-explorer**
- Purpose: 在实现阶段核实 `SimpleTcpServer` 的 `Send(ipPort, length, stream)` 与 `DisconnectClient` 细节、`InteropService` 的可用公共成员、`DebugAudit.SaveReport` 的报告格式，以及 `Parallel/test` 现有工程的构建配置。
- Expected outcome: 输出具体类型成员签名与调用约束清单，避免在计划条目中引入不存在的 API。