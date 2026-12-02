Imports System.IO
Imports System.Reflection
Imports System.Runtime.InteropServices
Imports Darwinism.HPC.Parallel.IpcStream
Imports Microsoft.VisualBasic.ComponentModel
Imports Microsoft.VisualBasic.Language
Imports Microsoft.VisualBasic.MIME.application.json
Imports Microsoft.VisualBasic.Parallel
Imports Microsoft.VisualBasic.Serialization.JSON

''' <summary>
''' Run on slave node
''' </summary>
Public Class TaskBuilder : Implements ITaskDriver

    ReadOnly channel As IpcChannel
    ReadOnly emit As New StreamEmit
    ReadOnly timeout_sec As Double = 15
    ReadOnly verbose_echo As Boolean = False
    ReadOnly options As IpcOptions

    ''' <summary>
    ''' the data transport options of the current slave node.
    ''' </summary>
    Public ReadOnly Property TransportOptions As IpcOptions
        Get
            Return options
        End Get
    End Property

    ''' <summary>
    ''' 
    ''' </summary>
    ''' <param name="port"></param>
    ''' <param name="master"></param>
    ''' <param name="timeout">
    ''' the tcp request timeout value in time data unit ``seconds``.
    ''' </param>
    ''' <param name="verbose"></param>
    <DebuggerStepThrough>
    Sub New(port As Integer,
            Optional master As String = "localhost",
            Optional timeout As Double = 15,
            Optional verbose As Boolean = False)

        Call Me.New(
            channel:=New TcpChannel(master, port, timeout, verbose),
            options:=New IpcOptions With {
                .Transport = TransportKind.Tcp,
                .MasterHost = master,
                .Port = port,
                .TimeoutMs = timeout * 1000,
                .Verbose = verbose
            }
        )
    End Sub

    ''' <summary>
    ''' creates a task builder via the given transport channel, this constructor
    ''' is used by the stdio pipe transport and the distributed tcp transport.
    ''' </summary>
    ''' <param name="channel"></param>
    ''' <param name="options"></param>
    <DebuggerStepThrough>
    Sub New(channel As IpcChannel, Optional options As IpcOptions = Nothing)
        Me.channel = channel
        Me.options = If(options, New IpcOptions())

        If Me.options.TimeoutMs > 0 Then
            timeout_sec = Me.options.TimeoutMs / 1000
        End If

        verbose_echo = Me.options.Verbose
    End Sub

    ''' <summary>
    ''' get parameter values
    ''' </summary>
    ''' <param name="params"></param>
    ''' <param name="n"></param>
    ''' <returns></returns>
    Private Iterator Function GetParameters(params As ParameterInfo(), n As Integer) As IEnumerable(Of Object)
        For i As Integer = 0 To n - 1
            Dim par As Object = GetArgumentValue(i)
            Dim targetType As Type = params(i).ParameterType

            If par Is Nothing Then
                Yield par
            ElseIf par.GetType.IsInheritsFrom(targetType) Then
                Yield Conversion.CTypeDynamic(par, targetType)
            ElseIf par.GetType Is GetType(SocketRef) Then
                ' is a common parameter value between
                ' the parallel batchs
                Dim socket As SocketRef = DirectCast(par, SocketRef)

                Using buffer As ObjectStream = socket.Open
                    Yield FromStream(buffer)
                End Using
            Else
                Yield par
            End If
        Next
    End Function

    ''' <summary>
    ''' load task method delegate function and request parameters from remote master for run the task 
    ''' </summary>
    ''' <param name="api"></param>
    ''' <param name="target"></param>
    ''' <param name="args"></param>
    ''' <returns></returns>
    Private Function Initialize(<Out> ByRef api As MethodInfo,
                                <Out> ByRef target As Object,
                                <Out> ByRef args As Object()) As Integer

        Dim task As IDelegate = GetMethod()
        Dim params As ParameterInfo()
        Dim emits As EmitStreamAttribute()

        ' .net clr reflection code for get task context
        api = task.GetMethod
        emits = api.GetCustomAttributes(Of EmitStreamAttribute).ToArray
        params = api.GetParameters
        target = task.GetMethodTarget

        If Not emits.IsNullOrEmpty Then
            For Each type As EmitStreamAttribute In emits
                If Not type.Target Is Nothing Then
                    Call emit.Emit(type.Target, StreamEmit.CreateHandler(type))
                End If
            Next
        End If

        Dim n As Integer = GetArgumentValueNumber()
        Dim argList As New List(Of Object)(GetParameters(params, n))

        If verbose_echo Then
            Call VBDebugger.EchoLine("run task:")
            Call VBDebugger.EchoLine(task.GetJson(indent:=False, simpleDict:=True))
        End If

        ' fix for optional parameter values
        For i As Integer = n To params.Length - 1
            If Not params(i).IsOptional Then
                Return PostError(New Exception($"missing parameter value for [{i}]{params(i).Name}!"))
            Else
                Call argList.Add(params(i).DefaultValue)
            End If
        Next

        args = argList.ToArray

        Return 0
    End Function

    Public Function Run() As Integer Implements ITaskDriver.Run
        Dim api As MethodInfo = Nothing
        Dim target As Object = Nothing
        Dim args As Object() = Nothing

        ' register the assembly resolve fallback before load the target task
        ' assembly module for avoid the assembly missing error on ubuntu linux
        Call AssemblyProbe.RegisterAssemblyResolver(options.LibPath)

        Try
            Dim i As New Value(Of Integer)

            If 0 <> (i = Initialize(api, target, args)) Then
                Return i
            End If
        Catch ex As Exception
            Call tryPostError(ex)
            Return 500
        End Try

        ' send debug message
        Try
            Call SendMessage(New RequestStream(IPCSocket.Protocol, Protocols.PostStart))
        Catch ex As Exception
            Call Console.Error.WriteLine($"[ipc] unable to notify the task start: {ex.Message}")
            Return 500
        End Try

        Try
            Call PostFinished(api.Invoke(target, args), Protocols.PostResult)

            If verbose_echo Then
                Call VBDebugger.EchoLine("job done!")
            End If
        Catch ex As Exception
            Call tryPostError(ex)
        End Try

        Return 0
    End Function

    ''' <summary>
    ''' post the error message to the master node, this function will never 
    ''' throws the data channel exception: when the ipc channel is broken, the
    ''' error message will be printed to the standard error stream instead.
    ''' </summary>
    ''' <param name="err"></param>
    ''' <returns>is the error message is posted successfully?</returns>
    Private Function tryPostError(err As Exception) As Boolean
        Try
            Call PostFinished(New IPCError(err), Protocols.PostError)

            Return True
        Catch ex As Exception
            Call Console.Error.WriteLine($"[ipc] {err.GetType.Name} while running the target task: {err.Message}")
            Call Console.Error.WriteLine($"[ipc] unable to post the error message to the master node: {ex.Message}")

            Return False
        End Try
    End Function

    Private Function SendMessage(request As RequestStream) As RequestStream
        Return channel.Send(request)
    End Function

    ''' <summary>
    ''' just get the number of the arguments that passed.
    ''' (due to the reason of optional parameters) 
    ''' </summary>
    ''' <returns></returns>
    Private Function GetArgumentValueNumber() As Integer
        Dim resp As RequestStream = SendMessage(New RequestStream(IPCSocket.Protocol, Protocols.GetArgumentNumber))
        Dim n As Integer = BitConverter.ToInt32(resp.ChunkBuffer, Scan0)

        Return n
    End Function

    ''' <summary>
    ''' get target task function from the master node via TCP request
    ''' </summary>
    ''' <returns></returns>
    Private Function GetMethod() As IDelegate
        Dim resp As RequestStream = SendMessage(New RequestStream(IPCSocket.Protocol, Protocols.GetTask))
        Dim json As String = resp.GetUTF8String
        Dim target As IDelegate = json.LoadJSON(Of IDelegate)

        Return target
    End Function

    ''' <summary>
    ''' object is created via the module symbol: <see cref="emit"/>
    ''' </summary>
    ''' <param name="stream"></param>
    ''' <returns></returns>
    Private Function FromStream(stream As ObjectStream) As Object
        Dim type As Type = AssemblyProbe.ResolveType(stream.type, libPath:=options.LibPath)

        Using buf As MemoryStream = stream.openMemoryBuffer
            Return emit.handleCreate(buf, type, stream.method)
        End Using
    End Function

    ''' <summary>
    ''' <see cref="SocketRef"/> -> target
    ''' </summary>
    ''' <param name="i"></param>
    ''' <returns></returns>
    Private Function GetArgumentValue(i As Integer) As Object
        Dim request As New RequestStream(IPCSocket.Protocol, Protocols.GetArgumentByIndex, BitConverter.GetBytes(i))
        Dim resp As RequestStream = SendMessage(request)
        Dim stream As New ObjectStream(resp.ChunkBuffer)

        If stream.IsNothing Then
            ' 20210516 object value is nothing?
            Return Nothing
        ElseIf SlaveTask.IsSocketRef(stream) Then
            ' the legacy mode: the parameter value is saved in a temp file
            ' which is referenced by the SocketRef object
            Dim socket As SocketRef = SocketRef.GetSocket(stream)

            Using buffer As ObjectStream = socket.Open
                Return FromStream(buffer)
            End Using
        Else
            ' the inline payload mode
            Return FromStream(stream)
        End If
    End Function

    Private Function PostError(err As Exception) As Integer
        Call PostFinished(New IPCError(err), Protocols.PostError)

        Return 500
    End Function

    Private Sub PostFinished(result As Object, protocol As Protocols)
        Dim buf As ObjectStream

        If options.IsInlinePayload Then
            ' transfer the computation result data inside the protocol frame
            ' directly for the distributed compute node
            buf = emit.handleSerialize(result)
        Else
            Dim socket As SocketRef = SocketRef.WriteBuffer(result, emit)

            buf = emit.handleSerialize(socket)
        End If

        Using buf
            Dim request As New RequestStream(
                protocolCategory:=IPCSocket.Protocol,
                protocol:=protocol,
                buffer:=buf.Serialize
            )

            If verbose_echo Then
                If TypeOf result Is IPCError Then
                    Call VBDebugger.EchoLine($"post error...")
                Else
                    Call VBDebugger.EchoLine($"post result...")
                End If
            End If

            Call SendMessage(request)
        End Using
    End Sub
End Class
