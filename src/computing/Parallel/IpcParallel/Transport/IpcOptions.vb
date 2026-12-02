Imports Microsoft.VisualBasic.MIME.application.json
Imports Microsoft.VisualBasic.Serialization.JSON

''' <summary>
''' the transport options of the IPC parallel task channel
''' </summary>
Public Class IpcOptions

    ''' <summary>
    ''' the data transport type between the master node and the slave node.
    ''' 
    ''' the <see cref="TransportKind.Pipe"/> is used by default for the local
    ''' slave process, because the stdio pipe will not occupy any tcp port, and
    ''' it is free of the port conflicts problem when there are too many task
    ''' processes is running on the server.
    ''' </summary>
    Public Property Transport As TransportKind = TransportKind.Auto

    ''' <summary>
    ''' the host address of the master node, only works for the 
    ''' <see cref="TransportKind.Tcp"/> transport.
    ''' </summary>
    Public Property MasterHost As String = "localhost"

    ''' <summary>
    ''' the tcp port of the master node socket, only works for the
    ''' <see cref="TransportKind.Tcp"/> transport. value ``-1`` means 
    ''' the tcp port should be auto select by the master node.
    ''' </summary>
    Public Property Port As Integer = -1

    ''' <summary>
    ''' the timeout value in milliseconds of a single protocol request.
    ''' </summary>
    Public Property TimeoutMs As Double = 15000

    ''' <summary>
    ''' the timeout value in milliseconds for waiting the slave task 
    ''' computation finished. the default value ``0`` means infinity,
    ''' this is required by the long time computation task. (example 
    ''' as 1 hour for a single task)
    ''' </summary>
    Public Property TaskTimeoutMs As Double = 0

    ''' <summary>
    ''' an optional directory path which contains the missing assembly 
    ''' module files for the R# package.
    ''' </summary>
    Public Property LibPath As String

    ''' <summary>
    ''' transfer the parameter value and the computation result as the 
    ''' payload data inside the protocol frame directly? 
    ''' 
    ''' this option is required for the distributed compute node which
    ''' is running on another physical machine, because the temp file 
    ''' reference of the <see cref="IpcStream.SocketRef"/> is not visible
    ''' outside the local machine.
    ''' </summary>
    Public Property InlinePayload As Boolean = False

    ''' <summary>
    ''' compress the inline payload data via gzip when it is required.
    ''' </summary>
    Public Property InlineCompress As Boolean = True

    ''' <summary>
    ''' the max size of the inline payload data, default is 512MB.
    ''' </summary>
    Public Property MaxInlineBytes As Long = 512L * 1024 * 1024

    ''' <summary>
    ''' the max retry attempts when the slave process was failed without
    ''' post any result data back to the master node.
    ''' </summary>
    Public Property MaxAttempts As Integer = 3

    Public Property Verbose As Boolean = False

    Sub New()
    End Sub

    Sub New(transport As TransportKind, Optional master As String = "localhost", Optional port As Integer = -1)
        Me.Transport = transport
        Me.MasterHost = master
        Me.Port = port
    End Sub

    ''' <summary>
    ''' is the target slave node is running on the current local machine?
    ''' </summary>
    ''' <returns></returns>
    Public ReadOnly Property IsLocalMaster As Boolean
        Get
            If MasterHost.StringEmpty Then
                Return True
            End If

            Select Case LCase(Trim(MasterHost))
                Case "localhost", "127.0.0.1", "::1", "0.0.0.0"
                    Return True
                Case Else
                    Return False
            End Select
        End Get
    End Property

    ''' <summary>
    ''' get the actual transport type that should be used for the current options.
    ''' </summary>
    ''' <returns></returns>
    Public Function GetTransport() As TransportKind
        Select Case Transport
            Case TransportKind.Auto
                If IsLocalMaster Then
                    Return TransportKind.Pipe
                Else
                    Return TransportKind.Tcp
                End If
            Case Else
                Return Transport
        End Select
    End Function

    ''' <summary>
    ''' the inline payload option should be enabled automatically when the 
    ''' slave node is running on another physical machine.
    ''' </summary>
    ''' <returns></returns>
    Public Function IsInlinePayload() As Boolean
        Return InlinePayload OrElse Not IsLocalMaster
    End Function

    Public Function Copy() As IpcOptions
        Return ToString.LoadJSON(Of IpcOptions)
    End Function

    Public Overrides Function ToString() As String
        Return Me.GetJson(simpleDict:=True)
    End Function

    ''' <summary>
    ''' parse the <see cref="TransportKind"/> value from the commandline token.
    ''' </summary>
    ''' <param name="s"></param>
    ''' <returns></returns>
    Public Shared Function ParseTransport(s As String) As TransportKind
        If s.StringEmpty Then
            Return TransportKind.Auto
        End If

        Select Case LCase(Trim(s))
            Case "pipe", "stdio", "stdin", "stdout"
                Return TransportKind.Pipe
            Case "tcp", "socket", "net", "network", "distributed"
                Return TransportKind.Tcp
            Case Else
                Return TransportKind.Auto
        End Select
    End Function

    ''' <summary>
    ''' create a stdio pipe transport options.
    ''' </summary>
    ''' <returns></returns>
    Public Shared Function Pipe(Optional verbose As Boolean = False) As IpcOptions
        Return New IpcOptions With {
            .Transport = TransportKind.Pipe,
            .Verbose = verbose
        }
    End Function

    ''' <summary>
    ''' create a tcp socket transport options for the distributed compute node.
    ''' </summary>
    ''' <param name="master">the ip address or host name of the master node</param>
    ''' <param name="port"></param>
    ''' <param name="verbose"></param>
    ''' <returns></returns>
    Public Shared Function Network(master As String, port As Integer, Optional verbose As Boolean = False) As IpcOptions
        Return New IpcOptions With {
            .Transport = TransportKind.Tcp,
            .MasterHost = master,
            .Port = port,
            .InlinePayload = True,
            .Verbose = verbose
        }
    End Function
End Class
