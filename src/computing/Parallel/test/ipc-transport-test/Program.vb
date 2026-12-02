Imports System.ComponentModel
Imports Microsoft.VisualBasic
Imports Microsoft.VisualBasic.ApplicationServices.Debugging
Imports Microsoft.VisualBasic.CommandLine
Imports Microsoft.VisualBasic.CommandLine.Reflection

''' <summary>
''' The test program of the Darwinism IPC parallel transport.
''' 
''' the test result is recorded via the <see cref="DebugAudit"/> module, and 
''' it will be output as a json report at the end of the test.
''' </summary>
Module Program

    Public Function Main() As Integer
        Return GetType(Program).RunCLI(args:=App.CommandLine, executeEmpty:=AddressOf showHelp)
    End Function

    Private Function showHelp() As Integer
        Call Console.WriteLine("ipc-test.exe /frame | /pipe | /tcp | /concurrency [--n <tasks>] | /reflection | /all")
        Return 0
    End Function

    ''' <summary>
    ''' test the protocol frame codec and the large data package round trip via
    ''' the tcp socket transport.
    ''' </summary>
    <ExportAPI("/frame")>
    <Usage("/frame")>
    <Description("test the protocol frame codec and the 20MB data package round trip via tcp socket.")>
    Public Function frame(args As CommandLine) As Integer
        Call FrameRoundTripTest.Run()
        Return report()
    End Function

    ''' <summary>
    ''' test the end to end data transmission of the stdio pipe transport.
    ''' </summary>
    <ExportAPI("/pipe")>
    <Usage("/pipe")>
    <Description("test the end to end data transmission via the stdio pipe transport.")>
    Public Function pipe(args As CommandLine) As Integer
        Call PipeTransportTest.Run()
        Return report()
    End Function

    ''' <summary>
    ''' test the parallel task creation with a large number of slave processes.
    ''' </summary>
    <ExportAPI("/concurrency")>
    <Usage("/concurrency [--n <task_count, default=16>]")>
    <Description("test the parallel task creation with a large number of slave processes via the stdio pipe transport.")>
    Public Function concurrency(args As CommandLine) As Integer
        Dim n As Integer = 0

        Call Integer.TryParse(args("--n"), n)

        If n > 0 Then
            ConcurrencyTest.TaskCount = n
        End If

        Call ConcurrencyTest.Run()
        Return report()
    End Function

    ''' <summary>
    ''' test the assembly module probing of the slave process.
    ''' </summary>
    <ExportAPI("/reflection")>
    <Usage("/reflection")>
    <Description("test the assembly module probing of the slave process on the ubuntu linux platform.")>
    Public Function reflection(args As CommandLine) As Integer
        Call ReflectionTest.Run()
        Return report()
    End Function

    ''' <summary>
    ''' run all of the test items.
    ''' </summary>
    <ExportAPI("/all")>
    <Usage("/all [--n <task_count, default=16>]")>
    <Description("run all of the ipc transport test items.")>
    Public Function all(args As CommandLine) As Integer
        Dim n As Integer = 0

        Call Integer.TryParse(args("--n"), n)

        If n > 0 Then
            ConcurrencyTest.TaskCount = n
        End If

        Call DebugAudit.Reset()

        Call FrameRoundTripTest.Run()
        Call PipeTransportTest.Run()
        Call ConcurrencyTest.Run()
        Call ReflectionTest.Run()

        Return report()
    End Function

    Private Function report() As Integer
        Dim path As String = $"{AppContext.BaseDirectory}/ipc_transport_test_report.json"

        Call DebugAudit.SaveReport(path)
        Call Console.WriteLine(DebugAudit.Dump(includeRecords:=False))
        Call Console.WriteLine($"test report: {path}")

        Return If(DebugAudit.FailureCount = 0, 0, 1)
    End Function
End Module
