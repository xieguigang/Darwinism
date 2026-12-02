Imports System.IO
Imports System.Net
Imports System.Runtime.CompilerServices
Imports System.Text
Imports System.Threading
Imports Darwinism.HPC.Parallel.IpcStream
Imports Darwinism.IPC.Networking.Protocols.Reflection
Imports Microsoft.VisualBasic.ComponentModel
Imports Microsoft.VisualBasic.Parallel
Imports Microsoft.VisualBasic.Serialization.JSON
Imports options = Darwinism.HPC.Parallel.Extensions

''' <summary>
''' The transport independent protocol dispatcher of the master node.
''' 
''' this class contains all of the protocol handling logic of the IPC parallel
''' task, and it is shared by the tcp socket transport (<see cref="IPCSocket"/>)
''' and the stdio pipe transport (<see cref="IpcPipeHost"/>), so that both of
''' the transport type will has the exactly identical behavior.
''' </summary>
<Protocol(GetType(Protocols))>
Public Class ParallelTaskHost

    Public Shared ReadOnly Property Protocol As Long = New ProtocolAttribute(GetType(Protocols)).EntryPoint

    Public Property handlePOSTResult As Func(Of Stream, ParallelTaskHost, Object)
    Public Property nargs As Integer
    Public Property handleGetArgument As Func(Of Integer, ParallelTaskHost, ObjectStream)
    Public Property host As SlaveTask
    ''' <summary>
    ''' the remote method target which is running on the slave node.
    ''' </summary>
    Public Property target As IDelegate

    Private _result As Object = Nothing
    Private _handleSetResult As Boolean = False

    ''' <summary>
    ''' the computation result of the slave node, or the <see cref="IPCError"/>
    ''' object which is posted by the slave node.
    ''' </summary>
    Public ReadOnly Property result As Object
        Get
            SyncLock Me
                Return _result
            End SyncLock
        End Get
    End Property

    Public ReadOnly Property handleSetResult As Boolean
        Get
            SyncLock Me
                Return _handleSetResult
            End SyncLock
        End Get
    End Property

    ''' <summary>
    ''' this signal object will be set when the slave node has posted the
    ''' computation result or the error message back to the master node.
    ''' </summary>
    Public ReadOnly Property Completed As New ManualResetEventSlim(False)

    ''' <summary>
    ''' the number of the parameter value which is already requested by the slave node.
    ''' </summary>
    Public Property ArgumentRequests As Integer = 0

    ''' <summary>
    ''' dispatch the protocol request data to the target protocol handler function.
    ''' 
    ''' this function is used by the stdio pipe transport, for the tcp socket 
    ''' transport, the protocol request will be dispatched by the <see cref="ProtocolHandler"/> 
    ''' via the reflection api.
    ''' </summary>
    ''' <param name="request"></param>
    ''' <returns></returns>
    Public Function HandleRequest(request As RequestStream) As BufferPipe
        Select Case CType(request.Protocol, Protocols)
            Case Protocols.GetTask
                Return GetTask(request, Nothing)
            Case Protocols.GetArgumentNumber
                Return GetArgumentNumber(request, Nothing)
            Case Protocols.GetArgumentByIndex
                Return GetArgumentByIndex(request, Nothing)
            Case Protocols.PostStart
                Return PostStart(request, Nothing)
            Case Protocols.PostResult
                Return PostResult(request, Nothing)
            Case Protocols.PostError
                Return PostError(request, Nothing)
            Case Else
                Return New DataPipe(Encoding.ASCII.GetBytes($"NOT_IMPLEMENTED: protocol {request.Protocol}"))
        End Select
    End Function

    ''' <summary>
    ''' get task function
    ''' </summary>
    ''' <param name="request"></param>
    ''' <param name="remoteAddress"></param>
    ''' <returns></returns>
    <Protocol(Protocols.GetTask)>
    Public Function GetTask(request As RequestStream, remoteAddress As System.Net.IPEndPoint) As BufferPipe
        If options.Verbose Then
            Call VBDebugger.EchoLine($"[{GetHashCode.ToHexString}] get parallel task entry.")
        End If

        Return New DataPipe(Encoding.UTF8.GetBytes(target.GetJson))
    End Function

    ''' <summary>
    ''' get argument value by index
    ''' </summary>
    ''' <param name="request"></param>
    ''' <param name="remoteAddress"></param>
    ''' <returns></returns>
    <Protocol(Protocols.GetArgumentByIndex)>
    Public Function GetArgumentByIndex(request As RequestStream, remoteAddress As System.Net.IPEndPoint) As BufferPipe
        Dim i As Integer = BitConverter.ToInt32(request.ChunkBuffer, Scan0)

        Call Interlocked.Increment(ArgumentRequests)

        If options.Verbose Then
            Call VBDebugger.EchoLine($"[{GetHashCode.ToHexString}] get argument[{i + 1}]...")
        End If

        Using buf As ObjectStream = handleGetArgument(i, Me)
            Return New DataPipe(buf)
        End Using
    End Function

    ''' <summary>
    ''' show a signal of task run
    ''' </summary>
    ''' <param name="request"></param>
    ''' <param name="remoteAddress"></param>
    ''' <returns></returns>
    <Protocol(Protocols.PostStart)>
    Public Function PostStart(request As RequestStream, remoteAddress As System.Net.IPEndPoint) As BufferPipe
        If options.Verbose Then
            Call VBDebugger.EchoLine($"[{GetHashCode.ToHexString}] started!")
        End If

        Return New DataPipe(Encoding.UTF8.GetBytes("OK!"))
    End Function

    ''' <summary>
    ''' get count of argument value input
    ''' </summary>
    ''' <param name="request"></param>
    ''' <param name="remoteAddress"></param>
    ''' <returns></returns>
    <Protocol(Protocols.GetArgumentNumber)>
    Public Function GetArgumentNumber(request As RequestStream, remoteAddress As System.Net.IPEndPoint) As BufferPipe
        Return New DataPipe(BitConverter.GetBytes(nargs))
    End Function

    ''' <summary>
    ''' recive the error message from the slave node
    ''' </summary>
    ''' <param name="request"></param>
    ''' <param name="remoteAddress"></param>
    ''' <returns></returns>
    <Protocol(Protocols.PostError)>
    Public Function PostError(request As RequestStream, remoteAddress As System.Net.IPEndPoint) As BufferPipe
        Using ms As New MemoryStream(request.ChunkBuffer)
            Call SetResult(DirectCast(SlaveTask.GetValueFromStream(ms, GetType(IPCError), host.streamBuf), IPCError))
        End Using

        Return New DataPipe(Encoding.ASCII.GetBytes("OK!"))
    End Function

    ''' <summary>
    ''' recive the result data from the slave node
    ''' </summary>
    ''' <param name="request"></param>
    ''' <param name="remoteAddress"></param>
    ''' <returns></returns>
    <Protocol(Protocols.PostResult)>
    Public Function PostResult(request As RequestStream, remoteAddress As System.Net.IPEndPoint) As BufferPipe
        Using ms As New MemoryStream(request.ChunkBuffer)
            Call SetResult(handlePOSTResult(ms, Me))
        End Using

        Return New DataPipe(Encoding.ASCII.GetBytes("OK!"))
    End Function

    <MethodImpl(MethodImplOptions.AggressiveInlining)>
    Private Sub SetResult(value As Object)
        SyncLock Me
            _result = value
            _handleSetResult = True
        End SyncLock

        Call Completed.Set()
    End Sub
End Class
