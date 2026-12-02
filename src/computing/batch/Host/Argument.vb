Imports System.Runtime.CompilerServices
Imports Darwinism.HPC.Parallel
Imports Darwinism.HPC.Parallel.IpcStream
Imports Microsoft.VisualBasic.MIME.application.json
Imports Microsoft.VisualBasic.Serialization.JSON
Imports options = Darwinism.HPC.Parallel.Extensions

''' <summary>
''' the configuration of the Darwinism IPC parallel environment
''' </summary>
Public Class Argument

    Public Property debugPort As Integer? = Nothing
    ''' <summary>
    ''' apply the verbose option to <see cref="options.SetVerbose(Boolean)"/>
    ''' </summary>
    ''' <returns></returns>
    Public Property verbose As Boolean = False
    Public Property ignoreError As Boolean = False
    Public Property n_threads As Integer = 32
    Public Property thread_interval As Integer = 300
    Public Property libpath As String = Nothing
    Public Property emit As StreamEmit = Nothing

    ''' <summary>
    ''' the data transport type between the master node and the slave node.
    ''' the stdio pipe transport is used by default for the local machine.
    ''' </summary>
    Public Property Transport As TransportKind = TransportKind.Auto

    ''' <summary>
    ''' the host address of the master node. the ``localhost`` means the current
    ''' machine, and the another value will switch the transport into the 
    ''' distributed tcp mode.
    ''' </summary>
    Public Property MasterHost As String = "localhost"

    ''' <summary>
    ''' transfer the parameter value and the computation result as the payload
    ''' data inside the protocol frame directly.
    ''' </summary>
    Public Property InlinePayload As Boolean = False

    Public Property MaxInlineBytes As Long = 512L * 1024 * 1024
    Public Property MaxAttempts As Integer = 3

    Sub New()
    End Sub

    <MethodImpl(MethodImplOptions.AggressiveInlining)>
    Sub New(n_threads As Integer)
        Me.n_threads = n_threads
    End Sub

    ''' <summary>
    ''' the inline payload mode is required for the distributed compute node which
    ''' is running on another physical machine.
    ''' </summary>
    ''' <returns></returns>
    Public ReadOnly Property IsInline As Boolean
        Get
            If InlinePayload Then
                Return True
            End If

            Return Not New IpcOptions With {.MasterHost = MasterHost}.IsLocalMaster
        End Get
    End Property

    <MethodImpl(MethodImplOptions.AggressiveInlining)>
    Public Overrides Function ToString() As String
        Return Me.GetJson(simpleDict:=True)
    End Function

    <MethodImpl(MethodImplOptions.AggressiveInlining)>
    Public Function Copy() As Argument
        Return ToString.LoadJSON(Of Argument)
    End Function

    <MethodImpl(MethodImplOptions.AggressiveInlining)>
    Public Function CreateHost() As SlaveTask
        Call options.SetVerbose(verbose)

        Dim slave As SlaveTask = Host.CreateSlave(
            debugPort:=debugPort,
            ignoreError:=ignoreError,
            libpath:=libpath,
            transport:=Transport,
            master:=MasterHost,
            inline:=InlinePayload
        )

        slave.TransportOptions.MaxAttempts = MaxAttempts
        slave.TransportOptions.MaxInlineBytes = MaxInlineBytes

        Return slave
    End Function

End Class
