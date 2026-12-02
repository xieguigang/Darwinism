Imports System.Diagnostics
Imports System.IO
Imports System.Runtime.CompilerServices
Imports System.Text
Imports System.Threading
Imports Darwinism.IPC.Networking.Protocols
Imports Microsoft.VisualBasic.ApplicationServices
Imports Microsoft.VisualBasic.CommandLine.InteropService
Imports Microsoft.VisualBasic.Parallel

''' <summary>
''' The master node side stdio pipe host of a slave process.
''' 
''' the master node writes the protocol response data to the standard input of 
''' the slave process, and it reads the protocol request data from the standard
''' output of the slave process. because the standard input/output is a pair of
''' anonymous pipe of the child process, so this transport type will not occupy
''' any tcp port, and it is free of the port conflicts problem.
''' 
''' (主进程通过slave子进程的stdin/stdout管道进行IPC数据交换，不会占用任何TCP端口)
''' </summary>
Public Class IpcPipeHost : Implements IDisposable

    Const STDERR_TAIL_SIZE As Integer = 8 * 1024

    Private ReadOnly _process As Process
    Private ReadOnly _input As Stream
    Private ReadOnly _output As Stream
    Private ReadOnly _logHandler As Action(Of String)
    Private ReadOnly _stderrBuilder As New StringBuilder
    Private ReadOnly _stderrSync As New Object
    Private ReadOnly _stderrPump As Thread
    Private ReadOnly _verbose As Boolean

    Private disposedValue As Boolean

    ''' <summary>
    ''' the target slave process.
    ''' </summary>
    Public ReadOnly Property Process As Process
        Get
            Return _process
        End Get
    End Property

    ''' <summary>
    ''' the standard input stream of the slave process. 
    ''' (master node writes the response data to this stream)
    ''' </summary>
    Public ReadOnly Property Input As Stream
        Get
            Return _input
        End Get
    End Property

    ''' <summary>
    ''' the standard output stream of the slave process.
    ''' (master node reads the request data from this stream)
    ''' </summary>
    Public ReadOnly Property Output As Stream
        Get
            Return _output
        End Get
    End Property

    Public ReadOnly Property ChildId As Integer
        Get
            Return _process.Id
        End Get
    End Property

    Public ReadOnly Property HasExited As Boolean
        Get
            Try
                Return _process.HasExited
            Catch ex As Exception
                Return True
            End Try
        End Get
    End Property

    Public ReadOnly Property ExitCode As Integer
        Get
            Try
                If _process.HasExited Then
                    Return _process.ExitCode
                Else
                    Return -1
                End If
            Catch ex As Exception
                Return -1
            End Try
        End Get
    End Property

    ''' <summary>
    ''' the tail of the standard error output of the slave process. this data
    ''' is used for the error diagnostics when the slave process was failed.
    ''' </summary>
    Public ReadOnly Property LastError As String
        Get
            SyncLock _stderrSync
                Return _stderrBuilder.ToString
            End SyncLock
        End Get
    End Property

    Private Sub New(process As Process, verbose As Boolean, Optional logHandler As Action(Of String) = Nothing)
        _process = process
        _verbose = verbose
        _logHandler = logHandler
        _input = process.StandardInput.BaseStream
        _output = process.StandardOutput.BaseStream

        ' the standard error output of the slave process should be drained 
        ' continuously, or the slave process will be blocked when the stderr
        ' buffer is full. (this is very important for the long time task)
        _stderrPump = New Thread(AddressOf pumpStdErr) With {
            .IsBackground = True,
            .Name = $"stderr-pump-{process.Id}"
        }
        Call _stderrPump.Start()
    End Sub

    ''' <summary>
    ''' start a slave process and then attach the stdio pipe channel to it.
    ''' </summary>
    ''' <param name="processor">the target application</param>
    ''' <param name="args">the commandline argument of the target application</param>
    ''' <param name="workdir">the working directory of the slave process</param>
    ''' <param name="useDotnet">run the target application via the ``dotnet`` command?</param>
    ''' <param name="verbose"></param>
    ''' <param name="logHandler">
    ''' an optional handler for the standard error output line of the slave process.
    ''' </param>
    ''' <returns></returns>
    Public Shared Function Start(processor As InteropService,
                                 args As String,
                                 Optional workdir As String = Nothing,
                                 Optional useDotnet As Boolean = True,
                                 Optional verbose As Boolean = False,
                                 Optional logHandler As Action(Of String) = Nothing) As IpcPipeHost

        Dim psi As New ProcessStartInfo With {
            .UseShellExecute = False,
            .RedirectStandardInput = True,
            .RedirectStandardOutput = True,
            .RedirectStandardError = True,
            .CreateNoWindow = True
        }

        If useDotnet Then
            Dim dll As String = processor.Path.TrimSuffix & ".dll"

            psi.FileName = "dotnet"
            psi.Arguments = $"{dll.CLIPath} {args}"
        Else
            psi.FileName = processor.Path
            psi.Arguments = args
        End If

        If Not workdir.StringEmpty Then
            If Not workdir.DirectoryExists Then
                Call workdir.MakeDir
            End If

            psi.WorkingDirectory = workdir.GetDirectoryFullPath
        End If

        If verbose Then
            Call VBDebugger.EchoLine($"[ipc-pipe] [EXEC] {psi.FileName} {psi.Arguments}")
        End If

        Dim process As Process = Process.Start(psi)

        If process Is Nothing Then
            Throw New InvalidOperationException($"unable to start the slave process: {psi.FileName} {psi.Arguments}")
        End If

        Return New IpcPipeHost(process, verbose, logHandler)
    End Function

    ''' <summary>
    ''' run the protocol request dispatching loop until the slave process 
    ''' is exited or the pipe channel is closed.
    ''' </summary>
    ''' <param name="host"></param>
    ''' <returns></returns>
    Public Function Run(host As ParallelTaskHost) As Integer
        If _verbose Then
            Call logError($"start listen the stdio pipe channel for the slave process...")
        End If

        If _output Is Nothing Then
            Return -1
        End If

        Do While Not disposedValue
            Dim frame As Byte()

            Try
                Dim logHandler As Action(Of String) = Nothing

                If _verbose Then
                    logHandler = AddressOf logDiscarded
                End If

                frame = FrameCodec.ReadFrame(
                    stream:=_output,
                    cancel:=Nothing,
                    maxFrameSize:=FrameCodec.DefaultMaxFrameSize,
                    log:=logHandler
                )
            Catch ex As Exception
                If _verbose Then
                    Call VBDebugger.EchoLine($"[ipc-pipe] read request frame error: {ex.Message}")
                End If

                Exit Do
            End Try

            If frame.IsNullOrEmpty Then
                ' the slave process was exited or closed its standard output
                Exit Do
            End If

            Dim request As RequestStream

            Try
                request = New RequestStream(frame)
            Catch ex As Exception
                Call logError($"unable to parse the protocol request frame: {ex.Message}")
                Call writeEmptyResponse()
                Continue Do
            End Try

            Try
                Dim response As BufferPipe = host.HandleRequest(request)
                Dim payload As Byte() = If(response Is Nothing, New Byte() {}, response.Read())

                Call FrameCodec.WriteHeader(_input, request.ProtocolCategory, request.Protocol, payload.Length)
                Call FrameCodec.WritePayload(_input, payload)

            Catch ex As Exception
                Call logError($"error while handling the protocol request {request.Protocol}: {ex.Message}")

                ' sends a empty response frame for avoid the slave process 
                ' waits for the response data forever
                Call writeEmptyResponse()
            End Try
        Loop

        Return ExitCode
    End Function

    Private Sub writeEmptyResponse()
        Try
            Call FrameCodec.WriteHeader(_input, 0, 0, 0)
            Call FrameCodec.WritePayload(_input, New Byte() {})
        Catch ex As Exception
            ' the pipe channel may be closed
        End Try
    End Sub

    Private Sub logError(msg As String)
        Call VBDebugger.EchoLine($"[ipc-pipe:{ChildId}] {msg}")
    End Sub

    Private Sub logDiscarded(msg As String)
        Call VBDebugger.EchoLine($"[ipc-pipe:{ChildId}] {msg}")
    End Sub

    Private Sub pumpStdErr()
        Try
            Dim reader As StreamReader = _process.StandardError
            Dim line As String

            Do
                line = reader.ReadLine

                If line Is Nothing Then
                    Exit Do
                End If

                Call appendStdErr(line)

                If _logHandler IsNot Nothing Then
                    Call _logHandler(line)
                ElseIf _verbose Then
                    Call VBDebugger.EchoLine($"[{ChildId}] {line}")
                End If
            Loop

        Catch ex As Exception
            ' the slave process was exited, ignores this error
        End Try
    End Sub

    Private Sub appendStdErr(line As String)
        SyncLock _stderrSync
            Call _stderrBuilder.AppendLine(line)

            If _stderrBuilder.Length > STDERR_TAIL_SIZE Then
                Call _stderrBuilder.Remove(0, _stderrBuilder.Length - STDERR_TAIL_SIZE)
            End If
        End SyncLock
    End Sub

    ''' <summary>
    ''' terminate the slave process.
    ''' </summary>
    Public Sub Kill()
        Try
            If Not _process.HasExited Then
                Call _process.Kill(entireProcessTree:=True)
            End If
        Catch ex As Exception
            Call VBDebugger.PrintException(ex)
        End Try
    End Sub

    ''' <summary>
    ''' wait the slave process exit.
    ''' </summary>
    ''' <param name="milliseconds"></param>
    ''' <returns></returns>
    Public Function WaitForExit(Optional milliseconds As Integer = -1) As Boolean
        Try
            If milliseconds < 0 Then
                Call _process.WaitForExit()
                Return True
            Else
                Return _process.WaitForExit(milliseconds)
            End If
        Catch ex As Exception
            Return True
        End Try
    End Function

    Protected Overridable Sub Dispose(disposing As Boolean)
        If Not disposedValue Then
            If disposing Then
                Try
                    Call _input.Close()
                Catch ex As Exception
                End Try

                Try
                    Call _output.Close()
                Catch ex As Exception
                End Try

                Try
                    If Not _process.HasExited Then
                        If Not _process.WaitForExit(5000) Then
                            Call _process.Kill(entireProcessTree:=True)
                        End If
                    End If
                Catch ex As Exception
                    Call VBDebugger.PrintException(ex)
                End Try

                Try
                    _process.Dispose()
                Catch ex As Exception
                End Try
            End If

            disposedValue = True
        End If
    End Sub

    Public Sub Dispose() Implements IDisposable.Dispose
        Call Dispose(True)
        Call GC.SuppressFinalize(Me)
    End Sub

    Public Overrides Function ToString() As String
        Return $"pipe://{ChildId}"
    End Function
End Class
