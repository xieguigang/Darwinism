Imports System.Runtime.CompilerServices
Imports Darwinism.HPC.Parallel
Imports Darwinism.HPC.Parallel.IpcStream
Imports Microsoft.VisualBasic.CommandLine.InteropService

Public Module Host

    ''' <summary>
    ''' Create a slave task factory
    ''' </summary>
    ''' <param name="debugPort"></param>
    ''' <param name="ignoreError"></param>
    ''' <param name="libpath">
    ''' the directory path which contains the missing assembly modules.
    ''' </param>
    ''' <param name="transport">
    ''' the data transport type between the master node and the slave node.
    ''' </param>
    ''' <param name="master">
    ''' the host address of the master node, the ``localhost`` means the current
    ''' machine. a another address will switch the transport into the distributed
    ''' tcp mode automatically.
    ''' </param>
    ''' <param name="inline">
    ''' transfer the parameter value and the result data inside the protocol frame
    ''' directly, this option is required by the distributed compute node.
    ''' </param>
    ''' <returns></returns>
    Public Function CreateSlave(Optional debugPort As Integer? = Nothing,
                                Optional ignoreError As Boolean = False,
                                Optional libpath As String = Nothing,
                                Optional transport As TransportKind = TransportKind.Auto,
                                Optional master As String = "localhost",
                                Optional inline As Boolean = False) As SlaveTask

        Dim slave As New SlaveTask(Host.GetCurrentThread(libpath), cli:=AddressOf Host.SlaveTask,
                                   debugPort:=debugPort,
                                   ignoreError:=ignoreError)

        With slave.TransportOptions
            ' the debug mode requires a tcp port for the external data request
            .Transport = If(debugPort Is Nothing, transport, TransportKind.Tcp)
            .MasterHost = If(master.StringEmpty, "localhost", master)
            .LibPath = libpath
            .InlinePayload = inline
        End With

        slave.MasterCommand = AddressOf Host.SlaveTaskDistributed
        slave.PipeCommand = AddressOf Host.SlaveTaskPipe

        Return slave
    End Function

    ''' <summary>
    ''' get ``batch.exe``
    ''' </summary>
    ''' <param name="libpath">
    ''' parameter for R# package: due to the reason of Rscript build R# package
    ''' will skip do file copy of some common modules, example like:
    ''' Microsoft.VisualBasic.Runtime.dll, so used the default location will
    ''' case the assembly file not found error, this parameter for config the
    ''' program location that contains the missing assembly file.
    ''' </param>
    ''' <returns></returns>
    Private Function GetCurrentThread(libpath As String) As InteropService
        Dim path As String = GetType(Host).Assembly.Location
        Dim assembly As String = path.BaseName & ".dll"
        Dim program As New InteropService(If(libpath.StringEmpty, path, $"{libpath}/{assembly}"))

#If NETCOREAPP Then
        Call program.SetDotNetCoreDll()
#End If

        Return program
    End Function

    ''' <summary>
    ''' create commandline argument for launch a slave task.
    ''' 
    ''' for the backward compatibility, the ``port`` value less than or equals to 
    ''' zero means the stdio pipe transport should be used.
    ''' </summary>
    ''' <param name="host"></param>
    ''' <param name="port"></param>
    ''' <returns></returns>
    Public Function SlaveTask(host As InteropService, port As Integer) As String
        If port <= 0 Then
            Return SlaveTaskPipe(host)
        Else
            Return SlaveTaskDistributed(host, port, "localhost")
        End If
    End Function

    ''' <summary>
    ''' create the commandline argument for launch a slave task which is 
    ''' running via the stdio pipe transport.
    ''' </summary>
    ''' <param name="host"></param>
    ''' <returns></returns>
    Public Function SlaveTaskPipe(host As InteropService) As String
        Return "/parallel --ipc pipe /@set internal_pipeline=true"
    End Function

    ''' <summary>
    ''' create the commandline argument for launch a slave task which is 
    ''' running via the tcp socket transport.
    ''' </summary>
    ''' <param name="host"></param>
    ''' <param name="port"></param>
    ''' <param name="master">the host address of the master node</param>
    ''' <returns></returns>
    Public Function SlaveTaskDistributed(host As InteropService, port As Integer, master As String) As String
        Return $"/parallel --ipc socket --port {port} --master ""{If(master.StringEmpty, "localhost", master)}"" /@set internal_pipeline=true"
    End Function

    ''' <summary>
    ''' solve a parallel task via the given transport options.
    ''' </summary>
    ''' <param name="options"></param>
    ''' <returns></returns>
    Friend Function Solve(options As IpcOptions) As Integer
        If options.GetTransport() = TransportKind.Pipe Then
            Return StdioTaskServer.Run(options)
        Else
            Dim channel As New TcpChannel(
                host:=options.MasterHost,
                port:=options.Port,
                timeout:=options.TimeoutMs / 1000,
                verbose:=options.Verbose
            )

            Return New TaskBuilder(channel, options).Run
        End If
    End Function

    ''' <summary>
    ''' solve a parallel task
    ''' </summary>
    ''' <param name="master"></param>
    ''' <param name="port"></param>
    ''' <param name="timeout"></param>
    ''' <param name="verbose"></param>
    ''' <returns></returns>
    <MethodImpl(MethodImplOptions.AggressiveInlining)>
    Friend Function Solve(master As String, port As Integer,
                          Optional timeout As Double = 15,
                          Optional verbose As Boolean = False) As Integer

        Return Solve(New IpcOptions With {
            .Transport = TransportKind.Tcp,
            .MasterHost = master,
            .Port = port,
            .TimeoutMs = timeout * 1000,
            .Verbose = verbose
        })
    End Function

    ''' <summary>
    ''' 
    ''' </summary>
    ''' <typeparam name="I"></typeparam>
    ''' <typeparam name="T"></typeparam>
    ''' <param name="par"></param>
    ''' <param name="task"></param>
    ''' <param name="[loop]"></param>
    ''' <param name="args"></param>
    ''' <returns></returns>
    ''' <remarks>
    ''' this function required of ``netstat`` command has been installed when running on linux platform, 
    ''' or network error may be happends!
    ''' </remarks>
    <Extension>
    Public Function ParallelFor(Of I, T)(par As Argument, task As [Delegate], [loop] As I(), ParamArray args As SocketRef()) As IEnumerable(Of T)
        Dim foreach As New ParallelFor(Of T)(par)
        Dim inline As Boolean = par.IsInline
        Dim loopVal As SocketRef() = [loop] _
            .Select(Function(obj) SocketRef.WriteBuffer(obj, par.emit, inline:=inline, maxInlineBytes:=par.MaxInlineBytes)) _
            .ToArray
        Dim run = batch.ParallelFor(Of T).CreateFunction(par, task, loopVal, args)

        Return foreach.GetResult(run)
    End Function

    <Extension>
    Friend Sub SetRange(ByRef args As SocketRef(), appendAfter As SocketRef(), offset As Integer)
        For i As Integer = 0 To appendAfter.Length - 1
            args(i + offset) = appendAfter(i)
        Next
    End Sub

End Module
