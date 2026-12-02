Imports System.IO
Imports System.Runtime.CompilerServices
Imports System.Threading
Imports System.Threading.Tasks
Imports Darwinism.HPC.Parallel.IpcStream
Imports Darwinism.IPC.Networking.Protocols
Imports Microsoft.VisualBasic.Parallel

''' <summary>
''' The slave node side stdio pipe channel.
''' 
''' the protocol request data is written to the standard output of the slave 
''' process, and the response data from the master node will be read from the
''' standard input of the slave process.
''' </summary>
Public Class IpcPipeClient : Implements IpcChannel, IDisposable

    Private ReadOnly _input As Stream
    Private ReadOnly _output As Stream
    Private ReadOnly _timeoutMs As Double
    Private ReadOnly _sync As New Object

    Private _broken As Boolean = False

    ''' <summary>
    ''' the timeout value in milliseconds of a single protocol request, value
    ''' ``0`` means wait forever.
    ''' </summary>
    Public ReadOnly Property TimeoutMs As Double
        Get
            Return _timeoutMs
        End Get
    End Property

    ''' <summary>
    ''' the total number of the protocol request which is sent by this channel.
    ''' </summary>
    Public Property RequestCount As Integer = 0

    Sub New(input As Stream, output As Stream, Optional timeoutMs As Double = 0)
        _input = input
        _output = output
        _timeoutMs = timeoutMs
    End Sub

    ''' <summary>
    ''' creates a stdio pipe channel from the standard input/output of the
    ''' current process. this constructor is used for the slave node.
    ''' </summary>
    ''' <param name="timeoutMs"></param>
    <MethodImpl(MethodImplOptions.AggressiveInlining)>
    Sub New(Optional timeoutMs As Double = 0)
        Call Me.New(Console.OpenStandardInput(), Console.OpenStandardOutput(), timeoutMs)
    End Sub

    Public Function Send(request As RequestStream) As RequestStream Implements IpcChannel.Send
        SyncLock _sync
            If _broken Then
                Throw New IPCException("the stdio ipc pipe channel is broken and can not be used for data transmission!")
            End If

            Try
                ' the request frame is written to the standard output of the slave process
                Call request.WriteBuffer(_output)

                Dim frame As Byte()

                If _timeoutMs > 0 Then
                    frame = readFrameWithTimeout()
                Else
                    frame = FrameCodec.ReadFrame(_input)
                End If

                If frame.IsNullOrEmpty Then
                    _broken = True
                    Throw New IPCException("the stdio ipc pipe channel was closed by the master node!")
                End If

                RequestCount += 1

                Return New RequestStream(frame)

            Catch ex As TimeoutException
                _broken = True
                Throw
            Catch ex As IOException
                _broken = True
                Throw New IPCException("error while read/write the stdio ipc pipe channel: " & ex.Message, ex)
            End Try
        End SyncLock
    End Function

    Private Function readFrameWithTimeout() As Byte()
        Dim read As Task(Of Byte()) = Task.Run(Function() FrameCodec.ReadFrame(_input))

        If Not read.Wait(CInt(_timeoutMs)) Then
            Throw New TimeoutException($"timeout while waiting for the response data from the master node, {_timeoutMs}ms elapsed!")
        End If

        Return read.Result
    End Function

    Public Sub Dispose() Implements IDisposable.Dispose
        ' the standard input/output stream of the console process should 
        ' not be closed inside this channel object
    End Sub

    Public Overrides Function ToString() As String
        Return "pipe://stdio"
    End Function
End Class
