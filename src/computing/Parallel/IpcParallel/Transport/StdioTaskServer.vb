Imports System.IO

''' <summary>
''' The entry point of the stdio pipe transport on the slave node process.
''' 
''' the standard output of the slave process is used for the binary protocol 
''' frame data only, so all of the text log output should be redirect to the
''' standard error stream, and the standard error stream will be drained by 
''' the master node continuously.
''' </summary>
Public Class StdioTaskServer

    ''' <summary>
    ''' run the stdio pipe task server on the current slave process.
    ''' </summary>
    ''' <param name="options"></param>
    ''' <returns></returns>
    Public Shared Function Run(options As IpcOptions) As Integer
        If options Is Nothing Then
            options = New IpcOptions With {.Transport = TransportKind.Pipe}
        End If

        ' the standard output is reserved for the protocol frame data, all 
        ' of the text log data should be redirect to the standard error stream.
        Call Console.SetOut(Console.Error)
        Call Console.SetError(Console.Error)

        ' register the assembly resolve fallback for the missing assembly
        ' dependency modules on the netcore runtime
        Call AssemblyProbe.RegisterAssemblyResolver(options.LibPath)

        Dim channel As New IpcPipeClient(
            input:=Console.OpenStandardInput(),
            output:=Console.OpenStandardOutput(),
            timeoutMs:=options.TimeoutMs
        )

        Return New TaskBuilder(channel, options).Run
    End Function
End Class
