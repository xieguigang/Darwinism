Imports System.IO
Imports System.Runtime.CompilerServices
Imports Darwinism.IPC.Networking.Tcp
Imports Microsoft.VisualBasic.Parallel

''' <summary>
''' the request-response data channel between the slave node and the master node.
''' </summary>
Public Interface IpcChannel

    ''' <summary>
    ''' send a protocol request to the master node, and then waits for the 
    ''' response data from the master node.
    ''' </summary>
    ''' <param name="request"></param>
    ''' <returns></returns>
    Function Send(request As RequestStream) As RequestStream
End Interface

''' <summary>
''' the tcp socket implementation of the <see cref="IpcChannel"/>.
''' </summary>
Public Class TcpChannel : Implements IpcChannel

    Public ReadOnly Property RemoteHost As String
    Public ReadOnly Property RemotePort As Integer
    Public ReadOnly Property Timeout As Double
    Public ReadOnly Property Verbose As Boolean

    Sub New(host As String, port As Integer, Optional timeout As Double = 15, Optional verbose As Boolean = False)
        Me.RemoteHost = host
        Me.RemotePort = port
        Me.Timeout = timeout
        Me.Verbose = verbose
    End Sub

    <MethodImpl(MethodImplOptions.AggressiveInlining)>
    Public Function Send(request As RequestStream) As RequestStream Implements IpcChannel.Send
        Return New TcpRequest(RemoteHost, RemotePort) _
            .SetTimeOut(timespan:=TimeSpan.FromSeconds(Timeout)) _
            .SetVerbose(Verbose) _
            .SendMessage(request)
    End Function

    Public Overrides Function ToString() As String
        Return $"tcp://{RemoteHost}:{RemotePort}"
    End Function
End Class
