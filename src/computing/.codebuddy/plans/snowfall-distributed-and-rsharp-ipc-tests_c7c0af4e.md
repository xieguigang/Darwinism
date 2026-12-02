---
name: snowfall-distributed-and-rsharp-ipc-tests
overview: 在 R-sharp/test 新增 R# 脚本的 IPC 并行计算回归测试（含大载荷、错误传播、顺序/调试模式、分布式 dry-run），并把 snowFall 包升级为支持多物理机 SSH 分布式并行（hosts 字符向量、远程拉起 Parallel::slave、共享存储路径预检），保证 parallel-netcore5 的改动不破坏现有 R# 多进程并行。
todos:
  - id: rsharp-parallel-tests
    content: 新增 test/parallel 下基础、多符号、错误、顺序、CLR 并行用例及 [PASS]/[FAIL] 哨兵输出
    status: completed
  - id: large-payload-tests
    content: 新增大载荷符号与大结果回归用例，覆盖分帧重组与结果压缩回传
    status: completed
    dependencies:
      - rsharp-parallel-tests
  - id: test-runners-doc
    content: 编写 run_parallel_tests.cmd/.sh 运行器与 README，支持 RSCRIPT_HOME 并汇总退出码
    status: completed
    dependencies:
      - rsharp-parallel-tests
  - id: cluster-infra
    content: 用 [subagent:code-explorer] 核实 R# 选项绑定，新增 HostSpec、ISlaveLauncher(Local/Ssh)、ClusterPreflight 与远端命令构造
    status: completed
  - id: bootstrap-launcher
    content: 用 [skill:lsp-code-analysis] 分析引用后改造 BootstrapSocket 使用 launcher，保留旧重载并增加启动超时与 stderr 泵
    status: completed
    dependencies:
      - cluster-infra
  - id: runparallel-distributed
    content: 改造 RunParallel：workers 轮询分配、--host 下发、dry_run 打印、preflight 校验与主机拓扑日志
    status: completed
    dependencies:
      - bootstrap-launcher
  - id: parallel-api-doc
    content: 扩展 parallel() 新选项解析、实现 makeCluster，更新 snowFall README 分布式章节与 Daisy 示例
    status: completed
    dependencies:
      - runparallel-distributed
  - id: build-and-verify
    content: 编译 snowFall 零警告并运行全部 R# 并行用例与分布式 dry-run，回归原有 unitTest 脚本
    status: completed
    dependencies:
      - parallel-api-doc
      - large-payload-tests
      - test-runners-doc
---

# snowFall 分布式并行 + R# 侧 IPC 并行回归测试

## 产品概述

为 R# 脚本的 IPC 多进程并行计算补齐**回归测试**，并把 `snowFall` 包升级为支持**多物理机分布式并行**。目标是：既有 `Parallel::parallel()` / `parLapply()` / `Parallel::snowFall` / `Parallel::slave` 的本地并行行为完全不变（已完成的 `parallel-netcore5` 传输层改造不引入回归），同时新增"一套代码、可选跨机"的能力，使 `G:\Daisy\R\parallel\daisy_parallel.R` 这类长任务（单样本约 1 小时）可以横向扩展到多台服务器。

## 核心功能

### 1. R# 侧 IPC 并行回归测试（`G:\GCModeller\src\R-sharp\test\parallel`）

按 `G:\GCModeller\src\R-sharp\SKILL.md`（`rsharp-package-testing`）规定的流程与约定执行：

- **测试脚本命名与位置**：`test\parallel\*_test.R`，文件头写明测试目的、涉及 API、运行命令、前置构建条件。
- **入口**：`cd G:\GCModeller\src\R-sharp\App\net10.0` 后执行 `.\R#.exe "<script>" --debug=none`（`snowFall` / `devkit` 已在运行时目录，通常无需 `--attach`；若 `imports` 报找不到命名空间再补 `--attach`）。
- **断言方式**：使用 `devkit` 的 `DebugAudit` 工具包（`imports "DebugAudit" from "devkit"`）：
- `check()` / `test()` / `are_equal()` / `check_throws()` 累积断言，
- 结尾 `if (DebugAudit::failure_count() != 0) { stop("[FAIL] ..."); }`，
- `DebugAudit::save_report("<test>/parallel/reports/<name>_report.json")` 生成结构化报告，
- 成功时打印 `[PASS] ...`。
- 用例覆盖：
- 基础循环符号并行（`parallel(x = 1:8, n_threads = 4)`），结果与顺序计算逐项比对；
- 多符号并行（多个 `x=` / `y=` 序列），校验索引对齐与结果顺序；
- **大载荷符号传输**（数十 MB 字符/数值向量），回归 `FrameCodec` 分片重组不截断；
- **大结果回传**（子任务返回大对象），验证响应分片重组；
- 错误传播：默认抛出由 `check_throws()` 断言、`ignoreError = TRUE` 时降级为消息；
- 顺序/调试模式（`n_threads = 1`、`slaveParallel = FALSE`）；
- `parLapply()` 与 CLR 函数并行（`Parallel::snowFall`）两条通道；
- 分布式 **dry-run**：只校验生成的远程命令与主机分配，不真正执行。
- **运行器**：`run_parallel_tests.cmd`（Windows）与 `run_parallel_tests.sh`（Linux），逐个执行 `.R` 并**自带超时**（`R#.exe` 无内置超时），汇总 `[PASS]/[FAIL]` 与报告路径，任一失败返回非零；支持 `RSCRIPT_HOME` 覆盖运行时目录。
- `README.md`：前置构建步骤、运行方式、单机与多机差异、`SNOWFALL_TEST_HOSTS`/`SNOWFALL_TEST_SSH` 说明、失败排查表。

### 2. snowFall 跨物理机分布式并行

- 新增 R# 侧集群配置：`parallel(..., hosts = c("user@host:port", ...), ssh_key=, ssh_port=, rscript=, libpath=, master_host=, dry_run=, preflight=)`；`hosts` 为空时行为与现在完全一致（本机多进程）。
- 多个任务按主机**轮询分配**；每台远端主机通过 `ssh` 拉起一个 `Rscript --parallel --delegate "Parallel::slave"` 工作进程，主节点仍负责符号分发与结果收集。
- 关键修正：远端工作进程必须显式收到 `--host <master_host>`（否则其 `localMaster` 会解析成自身网卡 IP，永远连不上主节点）；本地模式也显式传，规避多网卡/VPN 取错网卡。
- 共享存储预检：启动前对每台远端主机校验 R# 运行时与闭包引用到的输入文件路径是否可见，缺失时**直接报错**并打印 `host`、`path` 与排查建议；`preflight = FALSE` 可关闭。
- `makeCluster(spec)` 不再是未实现：返回规范化的主机字符向量，可直接传给 `hosts=`。
- `dry_run = TRUE` 时只打印 `[ssh] user@host <远程命令>` 与主机分配表。

## 技术栈

- 语言/框架：VB.NET，`net10.0`，沿用 `snowFall-netcore5.vbproj`（`TreatWarningsAsErrors=True`，新代码必须零警告）、`parallel-netcore5.vbproj`、`networking.vbproj`、`R#`。
- 进程与网络：`System.Diagnostics.Process`（本地 `dotnet` / 远程 `ssh`）、既有 `TcpServicesSocket` + `ProtocolHandler` RPC、`TcpRequest`。
- 序列化：沿用 `Context/Serialization.vb`（符号载荷已是内联 TCP 序列化 + 可选 gzip，跨机天然可用，无需改动）。
- 测试：R# 脚本（`test\parallel\*_test.R`）+ `devkit` 的 `DebugAudit` 断言与 JSON 报告 + Shell 运行器。

## 实现方案

### 关键决策与理由

1. **SSH 拉起而不是常驻 agent**：现有模型就是"master 拉起 slave 子进程并用 bootstrap socket 交接闭包"。把 `Process.Start("dotnet", …)` 换成 `Process.Start("ssh", "user@host <cmd>")` 即可复用全部既有协议（`Initialize` / `GetSymbol` / `PushResult` / `Stop`），改动面最小；同时抽 `ISlaveLauncher` 为后续 agent 模型预留扩展点。
2. **只改"拉起"与"寻址"，不改 RPC 协议**：`MasterContext`/`BootstrapSocket` 都已绑定 `IPAddress.Any`，远端可直连；符号载荷内联序列化不依赖 `/dev/shm`，因此分布式核心缺口只有两处：进程拉起方式、`--host` 未下发。
3. **`--host` 显式下发（本地也下）**：`Rscript --parallel --host` 会写入 R# 全局选项 `localMaster`，`Parallel::slave` 用它连接 bootstrap 与 master。
4. **`hosts` 用字符向量而非对象**：`___argvSet_____` 是 R# 的 `list`，字符向量天然可传；`makeCluster()` 因此返回 `character` 向量，保持"可组合、可打印、可 dry-run"。
5. **预检放在主节点、用 `ssh ... "test -e"` 探测**：跨机失败最常见原因是"路径在远端不存在"，预检成本一次 ssh 往返，相对长任务可忽略。
6. **测试统一走 `SKILL.md` 的运行时流程 + DebugAudit**：不再自造 `[PASS]/[FAIL]` grep 判据；断言累积到 `DebugAudit`，结论以 `failure_count()` 与脚本 `stop()` 为准（同时保留 `[PASS]` 标记便于人工核对），报告 JSON 落在 `test/parallel/reports/`。

### 性能与可靠性

- 每任务新增一次 ssh 握手（约 100–300ms），相对长任务可忽略；ssh 进程句柄仍可用于 `HasExited` 轮询。
- 远端 `--redirect_stdout` 把业务日志写到远端文件；`ssh` 的 stderr 由主节点后台线程泵出，避免远端日志写满管道阻塞。
- 新增 `SlaveStartupTimeout`（默认 120s）：避免 ssh 认证失败/网络黑洞导致 `BootstrapSocket.Run` 永久阻塞。
- 预检与主机分配只做 O(hosts) 次探测；符号分发仍走既有单次 TCP 请求。
- 保持向后兼容：`hosts` 未设置时 `workers` 为空，`taskFactory` 走原本地路径；`BootstrapSocket.Run(RunSlavePipeline)` 旧重载保留。

## 架构设计

```mermaid
graph TB
    subgraph Master[主节点 R# 进程]
        P["Parallel::parallel(hosts=...)"]
        RP[RunParallel 任务调度]
        MC["MasterContext: GetSymbol / PushResult"]
        BS0["BootstrapSocket #0"]
        BS1["BootstrapSocket #1"]
        L["ISlaveLauncher: Local / Ssh"]
    end
    subgraph LocalNode[本机工作进程]
        RS0["dotnet Rscript.dll --parallel --delegate Parallel::slave"]
    end
    subgraph RemoteNode[远端物理机]
        SSH[sshd]
        RS1["dotnet Rscript.dll --parallel --host masterIP"]
    end
    P --> RP
    RP --> BS0
    RP --> BS1
    RP --> L
    L -->|"Process.Start dotnet"| RS0
    L -->|"ssh user@host"| SSH
    SSH --> RS1
    BS0 -->|"Initialize: uuid + closure"| RS0
    BS1 -->|"Initialize: uuid + closure"| RS1
    RS0 -->|"GetSymbol / PushResult"| MC
    RS1 -->|"GetSymbol / PushResult"| MC
```

## 目录结构

```
R-sharp/snowFall/
├── Parallel.vb                                # [MODIFY] parallel() 解析 hosts/ssh_key/ssh_port/rscript/libpath/master_host/dry_run/preflight；makeCluster(spec) 返回规范化主机字符向量；日志打印集群拓扑
├── README.md                                  # [MODIFY] 新增"分布式并行"章节：前提（ssh 免密、同版本 R# 运行时、共享存储）、示例、dry-run、故障排查
├── Context/
│   ├── Cluster/
│   │   ├── HostSpec.vb                        # [NEW] 解析 "user@host:port"（user 缺省当前用户、port 缺省 22）；host/user/port/label；RemoteTarget="user@host"；Parse 容错纯 IP/hostname/"host:port"
│   │   ├── SlaveLauncher.vb                   # [NEW] ISlaveLauncher.Start(spec, cli) As Process；LocalLauncher（dotnet，兼容原行为，spec 为空）；SshLauncher（-p/-i/-o BatchMode=yes/-o StrictHostKeyChecking=no，远程命令 POSIX 转义，异步泵 stderr，ssh.exe 缺失时明确报错）
│   │   └── ClusterPreflight.vb                # [NEW] 生成远端 CLI（dotnet <rscript.dll> --parallel --master <bootstrapPort> --host <masterHost> --delegate "Parallel::slave" --task "..." --SetDllDirectory <remoteLib> /@set internal_pipeline=TRUE）；Probe(host, paths) 用 ssh 执行 test -x/test -e；CollectLocalPaths(seqSet) 从字符符号值筛本地存在的文件路径
│   ├── RPC/
│   │   └── BootstrapSocket.vb                  # [MODIFY] 新增 Run(launcher, spec, cli, startupTimeoutMs)；folk 改为经 launcher 启动并保留 HasExited 轮询/stop 语义；保留 Run(RunSlavePipeline) 旧重载
│   └── RunParallel.vb                         # [MODIFY] 新增 workers/masterHost/sshKey/remoteRscript/remoteLibPath/dryRun/preflight/startupTimeoutMs；taskFactory 轮询取主机；本地模式显式拼 --host；dryRun 只打印；Initialize 增加可选参数（默认行为不变）
└── test/Program.vb                            # [MODIFY]（可选）LocalLauncher/SshLauncher 命令构造的最小断言

R-sharp/test/parallel/
├── README.md                                  # [NEW] 用例清单、按 SKILL.md 的三步流程（编译包 → 刷新运行时 → 在 App/net10.0 执行）、RSCRIPT_HOME/SNOWFALL_TEST_HOSTS 说明、失败排查
├── parallel_ipc_basic_test.R                  # [NEW] 1:8 循环 + n_threads=4，DebugAudit 比对顺序计算结果
├── parallel_ipc_multi_symbol_test.R           # [NEW] 两个序列符号同时分发，校验长度/顺序/索引对齐
├── parallel_ipc_large_payload_test.R          # [NEW] 数十 MB 符号载荷跨进程传输，回归分帧重组
├── parallel_ipc_large_result_test.R           # [NEW] 子任务返回大对象，校验回传完整
├── parallel_ipc_error_test.R                  # [NEW] 默认抛错（check_throws）+ ignoreError=TRUE 降级
├── parallel_ipc_sequential_test.R             # [NEW] n_threads=1 与 slaveParallel=FALSE
├── parallel_clr_snowfall_test.R               # [NEW] CLR 函数并行通道冒烟
├── parallel_distributed_dryrun_test.R         # [NEW] hosts=c("user@localhost:22") + dry_run=TRUE，断言命令含 --host/--master/--delegate 且轮询分配正确；SNOWFALL_TEST_SSH=1 时真实执行
├── reports/                                   # [NEW] DebugAudit JSON 报告与结果文件（.gitkeep）
├── run_parallel_tests.cmd                     # [NEW] Windows 运行器：定位 RSCRIPT_HOME（默认 ..\..\App\net10.0），带超时逐个执行，汇总 [PASS]/[FAIL] 与退出码
└── run_parallel_tests.sh                      # [NEW] Linux 运行器：同上，`timeout` 控制，支持 SNOWFALL_TEST_HOSTS 透传
```

## 关键代码结构

```
' Context/Cluster/HostSpec.vb
Public Class HostSpec
    Public Property host As String
    Public Property user As String
    Public Property port As Integer = 22
    Public Property label As String
    Public Shared Function Parse(spec As String) As HostSpec
    Public Function RemoteTarget As String          ' "user@host"
    Public Function IsLocal As Boolean
End Class

' Context/Cluster/SlaveLauncher.vb
Public Interface ISlaveLauncher
    Function Start(spec As HostSpec, cli As String) As Process
End Interface

Public Class LocalLauncher : Implements ISlaveLauncher
    ' FileName="dotnet", Arguments=cli
End Class

Public Class SshLauncher : Implements ISlaveLauncher
    Public Property SshKey As String
    Public Property Verbose As Boolean
    ' ssh [-i key] [-p port] -o BatchMode=yes -o StrictHostKeyChecking=no user@host "<quoted remote cmd>"
End Class
```

R# 侧新增选项（`parallel()` 的 `___argvSet_____`）：

| 选项 | 类型 | 默认 | 说明 |
| --- | --- | --- | --- |
| `hosts` | character vector | `NULL` | `c("user@host:port", ...)`；为空则本机多进程 |
| `ssh_key` | string | `NULL` | 私钥路径（`ssh -i`） |
| `ssh_port` | integer | 22 | 主机串未带端口时的默认端口 |
| `rscript` | string | 由 `libpath` 推导 | 远端 `Rscript.dll` / 可执行文件路径 |
| `libpath` | string | `App.HOME` | 远端 `--SetDllDirectory` |
| `master_host` | string | `LANTools.GetIPAddress` | 下发给远端的 `--host` |
| `dry_run` | logical | `FALSE` | 只打印命令与分配，不启动进程 |
| `preflight` | logical | `TRUE` | 启动前校验远端运行时与共享路径 |


## 验证方式（严格按 SKILL.md）

1. **步骤 1 编译**：`dotnet build "G:\GCModeller\src\R-sharp\R_system.NET5.slnx" -c Rsharp_app_release -p:Platform=x64`（snowFall 属于该解决方案；零警告，`TreatWarningsAsErrors=True`）。
2. **步骤 2 刷新运行时**：同一命令会把产物刷新到 `App\net10.0`；用 `Get-ChildItem ...\App\net10.0\snowFall.dll | Select Name,LastWriteTime,Length` 核对时间戳确实更新。
3. **步骤 3 执行**：`cd G:\GCModeller\src\R-sharp\App\net10.0`，逐个执行 `.\R#.exe "<test>\parallel\*_test.R" --debug=none`（由运行器带超时批量执行）。
4. **结论判据**：每个脚本必须输出 `[PASS] ...` 且 `DebugAudit::failure_count() == 0`，同时 `test\parallel\reports\<name>_report.json` 已生成；退出码不作为唯一依据（脚本内部捕获异常时退出码仍为 0）。
5. **回归**：原有 `test/unitTest/parallel_snowfall.R`、`parallrlTest.R`、`parallelProgress.R` 用例仍可运行。
6. **多机**：在 Linux 服务器上设 `SNOWFALL_TEST_HOSTS`/`SNOWFALL_TEST_SSH=1` 后执行 `run_parallel_tests.sh` 跑真实分布式用例。

## Agent Extensions

### Skill

- **lsp-code-analysis**
- Purpose: 改造 `BootstrapSocket.Run` / `RunParallel.taskFactory` 前做影响面分析，确认全部调用方（`HostProtocol`、`snowFall/test/Program.vb`、`Parallel.vb`）与重载解析。
- Expected outcome: 准确的引用清单与受影响签名，保证旧重载保留后编译与运行行为不变。

### SubAgent

- **code-explorer**
- Purpose: 核实 R# 侧 `list` 参数绑定（`getValue(Of String())`、`CLRVector.asCharacter`、`hasName`）、`Rscript --parallel` 选项语义、`devkit`/`DebugAudit` 的 R# API 与 `App\net10.0` 运行时实际内容。
- Expected outcome: 可直接使用的 API 签名与调用约束，确保 `hosts`/`ssh_key`/`dry_run` 等新选项与 DebugAudit 断言写法正确。