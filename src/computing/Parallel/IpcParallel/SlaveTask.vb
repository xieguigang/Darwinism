Imports System.IO
Imports System.Threading
Imports Darwinism.HPC.Parallel.IpcStream
Imports Microsoft.VisualBasic.ApplicationServices.Debugging.Diagnostics
Imports Microsoft.VisualBasic.CommandLine.InteropService
Imports options = Darwinism.HPC.Parallel.Extensions

''' <summary>
''' generates the commandline string not contains the executable file path
''' </summary>
''' <param name="processor"></param>
''' <param name="port"></param>
''' <returns></returns>
Public Delegate Function ISlaveTask(processor As InteropService, port As Integer) As String

''' <summary>
''' generates the commandline string of the distributed slave node which is 
''' running on another physical machine.
''' </summary>
''' <param name="processor"></param>
''' <param name="port"></param>
''' <param name="master">the host address of the master node</param>
''' <returns></returns>
Public Delegate Function ISlaveTaskEx(processor As InteropService, port As Integer, master As String) As String

''' <summary>
''' the master node of the slave node
''' </summary>
Public Class SlaveTask

    ReadOnly processor As InteropService
    ReadOnly builder As ISlaveTask
    ReadOnly debugPort As Integer?
    ReadOnly ignoreError As Boolean

    Friend ReadOnly streamBuf As New StreamEmit

    ''' <summary>
    ''' the data transport options of the slave task.
    ''' 
    ''' the stdio pipe transport is used by default for the local machine, and 
    ''' it will not occupy any tcp port.
    ''' </summary>
    Public Property TransportOptions As IpcOptions = Nothing

    ''' <summary>
    ''' an optional commandline builder for the distributed slave node.
    ''' </summary>
    Public Property MasterCommand As ISlaveTaskEx = Nothing

    ''' <summary>
    ''' an optional commandline builder for the stdio pipe transport.
    ''' </summary>
    Public Property PipeCommand As Func(Of InteropService, String) = Nothing

    ''' <summary>
    ''' 
    ''' </summary>
    ''' <param name="processor"></param>
    ''' <param name="cli">function delegate to generates a commandline for run 
    ''' a parallel task. this commandline string should not contains the 
    ''' executable file path.</param>
    ''' <param name="debugPort"></param>
    ''' <param name="ignoreError"></param>
    <DebuggerStepThrough>
    Sub New(processor As InteropService, cli As ISlaveTask,
            Optional debugPort As Integer? = Nothing,
            Optional ignoreError As Boolean = False)

        Me.builder = cli
        Me.processor = processor
        Me.debugPort = debugPort
        Me.ignoreError = ignoreError
        Me.TransportOptions = New IpcOptions With {
            .Transport = If(debugPort Is Nothing, TransportKind.Auto, TransportKind.Tcp),
            .Verbose = options.Verbose
        }
    End Sub

    Public Function Emit(Of T)(streamAs As Func(Of T, Stream)) As SlaveTask
        Call streamBuf.Emit(streamAs)
        Return Me
    End Function

    Public Function Emit(Of T)(fromStream As Func(Of Stream, T)) As SlaveTask
        Call streamBuf.Emit(fromStream)
        Return Me
    End Function

    ''' <summary>
    ''' 
    ''' </summary>
    ''' <param name="buf">buffer is an <see cref="ObjectStream"/></param>
    ''' <param name="type"></param>
    ''' <param name="debugCode"></param>
    ''' <returns></returns>
    Private Function handlePOST(buf As Stream, type As Type, debugCode As Integer) As Object
        If options.Verbose Then
            Call VBDebugger.EchoLine($"[{debugCode.ToHexString}] task finished!")
        End If

        Return GetValueFromStream(buf, type, streamBuf)
    End Function

    Friend Shared Function GetValueFromStream(buf As Stream, type As Type, streamBuf As StreamEmit) As Object
        Dim obj As New ObjectStream(buf)

        If IsSocketRef(obj) Then
            ' the legacy mode: the object data is saved in a temp file which is
            ' referenced by the SocketRef object
            Dim socket As SocketRef = SocketRef.GetSocket(obj)

            obj = socket.Open
        End If

        If obj.IsNothing Then
            Return Nothing
        End If

        Using file As MemoryStream = obj.openMemoryBuffer
            Return streamBuf.handleCreate(file, type, obj.method)
        End Using
    End Function

    ''' <summary>
    ''' is the object stream data is a <see cref="SocketRef"/> object?
    ''' </summary>
    ''' <param name="obj"></param>
    ''' <returns></returns>
    Friend Shared Function IsSocketRef(obj As ObjectStream) As Boolean
        If obj Is Nothing OrElse obj.IsNothing Then
            Return False
        Else
            Return String.Equals(obj.type.fullName, GetType(SocketRef).FullName, StringComparison.Ordinal)
        End If
    End Function

    Private Function handleGET(param As Object, i As Integer, debugCode As Integer) As ObjectStream
        If TransportOptions.IsInlinePayload Then
            ' the inline payload mode: the object data is embedded inside the
            ' protocol frame directly, no temp file is required, so that it is
            ' works for the distributed compute node on another physical machine
            If options.Verbose Then
                Call VBDebugger.EchoLine($"[{debugCode.ToHexString}] get argument[{i + 1}] => inline")
            End If

            Return streamBuf.handleSerialize(param)
        End If

        Dim socket As SocketRef = SocketRef.WriteBuffer(param, streamBuf)

        If options.Verbose Then
            Call VBDebugger.EchoLine($"[{debugCode.ToHexString}] get argument[{i + 1}] => {socket}")
        End If

        Return streamBuf.handleSerialize(socket)
    End Function

    ''' <summary>
    ''' append the <c>--inline</c> option to the commandline of the slave process
    ''' when the inline payload mode is enabled. the slave process requires this
    ''' option for posts the computation result data inside the protocol frame 
    ''' directly.
    ''' </summary>
    ''' <param name="cli"></param>
    ''' <returns></returns>
    Private Function applyInlineOption(cli As String) As String
        If Not TransportOptions.IsInlinePayload Then
            Return cli
        End If

        If cli.StringEmpty OrElse cli.IndexOf("--inline", StringComparison.OrdinalIgnoreCase) > -1 Then
            Return cli
        End If

        Return $"{cli.Trim} --inline"
    End Function

    Private Function createDispatcher(target As IDelegate, resultType As Type, parameters As Object()) As ParallelTaskHost
        Dim host As New ParallelTaskHost With {
            .target = target,
            .nargs = parameters.Length,
            .host = Me,
            .handlePOSTResult =
                Function(buf, debugHost)
                    Return handlePOST(buf, resultType, debugHost.GetHashCode)
                End Function,
            .handleGetArgument =
                Function(i, debugHost)
                    Return handleGET(parameters(i), i, debugHost.GetHashCode)
                End Function
        }

        Return host
    End Function

    Private Function startSocket(entry As [Delegate], parameters As Object()) As IPCSocket
        Dim target As New IDelegate(entry)
        Dim socket As New IPCSocket(target, debugPort)
        Dim dispatcher As ParallelTaskHost = createDispatcher(target, entry.Method.ReturnType, parameters)

        ' copy the protocol handler settings to the socket dispatcher
        socket.Dispatcher.handlePOSTResult = dispatcher.handlePOSTResult
        socket.Dispatcher.handleGetArgument = dispatcher.handleGetArgument
        socket.Dispatcher.nargs = dispatcher.nargs
        socket.Dispatcher.host = dispatcher.host

        Return socket
    End Function

    ''' <summary>
    ''' run the slave task via the tcp socket transport.
    ''' </summary>
    ''' <returns>is the computation result is posted by the slave node?</returns>
    Private Function runSocketTask(entry As [Delegate], parameters As Object(),
                                   ByRef host As ParallelTaskHost,
                                   ByRef lastError As String) As Boolean

        Dim socket As IPCSocket = startSocket(entry, parameters)
        Dim hostIndex As Integer = socket.GetHashCode

        host = socket.Dispatcher

        Call Microsoft.VisualBasic.Parallel.RunTask(AddressOf socket.Run)
        Call Thread.Sleep(100)

        If options.Verbose Then
            Call VBDebugger.EchoLine($"[{hostIndex.ToHexString}] port:{socket.HostPort}")
        End If

        Dim commandlineArgvs As String

        If MasterCommand Is Nothing Then
            commandlineArgvs = builder(processor, socket.HostPort)
        Else
            commandlineArgvs = MasterCommand(processor, socket.HostPort, TransportOptions.MasterHost)
        End If

        commandlineArgvs = applyInlineOption(commandlineArgvs)

        If Not debugPort Is Nothing Then
            Console.WriteLine(commandlineArgvs)
            Pause()
        End If

        If options.Verbose Then
            Call VBDebugger.EchoLine($"[{hostIndex.ToHexString}] [EXEC] {processor} {commandlineArgvs}")
        End If

        Dim stdout As String

#If NET48 Then
        stdout = CommandLine.Call(processor, commandlineArgvs)
#Else
        stdout = CommandLine.Call(processor, commandlineArgvs, dotnet:=True, debug:=Not debugPort Is Nothing)
#End If

        Call socket.Stop()

        If Not host.handleSetResult Then
            lastError = $"socket exit code: {socket.socketExitCode}, socket error: {socket.GetLastError}, slave echo: {stdout}"

            If options.Verbose Then
                Call VBDebugger.EchoLine($"[{Me.GetHashCode}/{hostIndex.ToHexString}] socket have non-ZERO exit status({socket.socketExitCode}), retry...")
                Call VBDebugger.EchoLine($"[{Me.GetHashCode}/{hostIndex.ToHexString}] {socket.GetLastError}")
                Call VBDebugger.EchoLine($"[{Me.GetHashCode}] slave process echo:")
                Call VBDebugger.EchoLine(stdout)
                Call VBDebugger.EchoLine("--------- end echo ----------")
            End If

            Return False
        Else
            Return True
        End If
    End Function

    ''' <summary>
    ''' run the slave task via the stdio pipe transport. this transport type
    ''' will not occupy any tcp port.
    ''' </summary>
    ''' <returns>is the computation result is posted by the slave node?</returns>
    Private Function runPipeTask(entry As [Delegate], parameters As Object(),
                                 ByRef host As ParallelTaskHost,
                                 ByRef lastError As String) As Boolean

        Dim target As New IDelegate(entry)
        Dim hostIndex As Integer

        host = createDispatcher(target, entry.Method.ReturnType, parameters)
        hostIndex = host.GetHashCode

        Dim commandlineArgvs As String = If(
            PipeCommand Is Nothing,
            builder(processor, 0),
            PipeCommand(processor)
        )

        commandlineArgvs = applyInlineOption(commandlineArgvs)

        If options.Verbose Then
            Call VBDebugger.EchoLine($"[{hostIndex.ToHexString}] [EXEC] {processor} {commandlineArgvs}")
        End If

        Dim pipeHost As IpcPipeHost = Nothing
        Dim worker As Thread = Nothing

        Try
            pipeHost = IpcPipeHost.Start(
                processor:=processor,
                args:=commandlineArgvs,
                verbose:=options.Verbose
            )

            Dim runHost As ParallelTaskHost = host

            worker = New Thread(Sub() Call pipeHost.Run(runHost)) With {
                .IsBackground = True,
                .Name = $"ipc-pipe-dispatch-{pipeHost.ChildId}"
            }

            Call worker.Start()

            Dim completed As Boolean = waitForResult(host, pipeHost)

            If Not completed Then
                lastError = $"the slave process({pipeHost.ChildId}) was exited without post any result data! stderr tail: {pipeHost.LastError}"

                If options.Verbose Then
                    Call VBDebugger.EchoLine($"[{hostIndex.ToHexString}] {lastError}")
                End If

                Return False
            End If

            Return True
        Finally
            If pipeHost IsNot Nothing Then
                Call pipeHost.WaitForExit(5000)
                Call pipeHost.Dispose()
            End If
        End Try
    End Function

    Private Function waitForResult(host As ParallelTaskHost, pipeHost As IpcPipeHost) As Boolean
        Dim timeout As Integer = If(TransportOptions.TaskTimeoutMs > 0, CInt(TransportOptions.TaskTimeoutMs), System.Threading.Timeout.Infinite)

        Do
            If host.Completed.Wait(200) Then
                Return True
            End If

            If pipeHost.HasExited Then
                ' the slave process may post the result at the last moment
                Return host.Completed.Wait(1000)
            End If

            If timeout <> System.Threading.Timeout.Infinite Then
                If (Date.Now - pipeHost.Process.StartTime).TotalMilliseconds > timeout Then
                    Call pipeHost.Kill()

                    If options.Verbose Then
                        Call VBDebugger.EchoLine($"the slave task is timeout! ({timeout}ms)")
                    End If

                    Return False
                End If
            End If
        Loop
    End Function

    ''' <summary>
    ''' 
    ''' </summary>
    ''' <typeparam name="T"></typeparam>
    ''' <param name="entry"></param>
    ''' <param name="parameters">
    ''' the common parameter value between the parallel batches 
    ''' can be handle by the pre-cached <see cref="SocketRef"/>.
    ''' </param>
    ''' <returns></returns>
    Public Function RunTask(Of T)(entry As [Delegate], ParamArray parameters As Object()) As T
        Dim attempts As Integer = 0
        Dim maxAttempts As Integer = If(TransportOptions.MaxAttempts > 0, TransportOptions.MaxAttempts, 3)
        Dim lastError As String = Nothing
        Dim transport As TransportKind = TransportOptions.GetTransport()

        Do
            attempts += 1

            Dim host As ParallelTaskHost = Nothing
            Dim completed As Boolean

            If transport = TransportKind.Pipe Then
                completed = runPipeTask(entry, parameters, host, lastError)
            Else
                completed = runSocketTask(entry, parameters, host, lastError)
            End If

            If completed AndAlso host IsNot Nothing Then
                Dim result As Object = host.result

                If TypeOf result Is IPCError Then
                    If ignoreError Then
                        With DirectCast(result, IPCError)
                            For Each msg As String In .GetAllErrorMessages
                                Call Console.WriteLine($"[error] {msg}")
                            Next
                            For Each frame As StackFrame In .GetSourceTrace
                                Call Console.WriteLine($"[{attempts.ToHexString}] {frame.ToString}")
                            Next
                        End With

                        Return App.LogException(IPCError.CreateError(DirectCast(result, IPCError)))
                    Else
                        Throw IPCError.CreateError(DirectCast(result, IPCError))
                    End If
                Else
                    If options.Verbose Then
                        Call VBDebugger.EchoLine($"[{transport}] [attempts:{attempts}] thread exit...")
                    End If

                    Return result
                End If
            End If

            If options.Verbose Then
                Call VBDebugger.EchoLine($"[{transport}] the slave task is failed on attempt {attempts}/{maxAttempts}: {lastError}")
            End If

        Loop While attempts < maxAttempts

        Throw New Exception($"the slave task was failed after {attempts} attempts via the {transport} transport! {lastError}")
    End Function
End Class
