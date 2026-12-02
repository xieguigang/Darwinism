Imports System.Diagnostics
Imports System.Threading.Tasks
Imports batch
Imports Darwinism.HPC.Parallel
Imports Microsoft.VisualBasic.ApplicationServices.Debugging

''' <summary>
''' test the end to end data transmission via the stdio pipe transport and
''' the tcp socket transport.
''' </summary>
Public Module PipeTransportTest

    Public Function Run() As Integer
        Dim failures As Integer = DebugAudit.FailureCount

        Call DebugAudit.Mark("transport tests begin")
        Call TestPipeTransport()
        Call TestPipeInlinePayload()
        Call TestTcpTransport()
        Call DebugAudit.Mark("transport tests end")

        Return DebugAudit.FailureCount - failures
    End Function

    ''' <summary>
    ''' test the stdio pipe transport with the shared memory reference mode.
    ''' </summary>
    Private Sub TestPipeTransport()
        Dim payload As PayloadData = PayloadData.Random(4 * 1024 * 1024, seed:=10)
        Dim expected As Long = ComputeFunctions.payloadChecksum(payload)
        Dim args As New Argument(1) With {
            .Transport = TransportKind.Pipe,
            .verbose = True
        }
        Dim watch As Stopwatch = Stopwatch.StartNew()

        Try
            Dim slave As SlaveTask = args.CreateHost()
            Dim result As Long = slave.RunTask(Of Long)(
                New Func(Of PayloadData, Long)(AddressOf ComputeFunctions.payloadChecksum),
                payload
            )

            Call watch.Stop()
            Call DebugAudit.Mark("pipe-transport", watch.ElapsedMilliseconds)
            Call DebugAudit.AreEqual(expected, result, $"the pipe transport result is not match! ({watch.ElapsedMilliseconds}ms)")
        Catch ex As Exception
            Call DebugAudit.Check(False, $"the pipe transport test is failed: {ex.ToString}")
        End Try
    End Sub

    ''' <summary>
    ''' test the stdio pipe transport with the inline payload mode.
    ''' </summary>
    Private Sub TestPipeInlinePayload()
        Dim payload As PayloadData = PayloadData.Random(2 * 1024 * 1024, seed:=11)
        Dim expected As Long = ComputeFunctions.payloadChecksum(payload)
        Dim args As New Argument(1) With {
            .Transport = TransportKind.Pipe,
            .InlinePayload = True,
            .verbose = True
        }

        Try
            Dim slave As SlaveTask = args.CreateHost()
            Dim result As Long = slave.RunTask(Of Long)(
                New Func(Of PayloadData, Long)(AddressOf ComputeFunctions.payloadChecksum),
                payload
            )

            Call DebugAudit.AreEqual(expected, result, "the inline payload result is not match!")
        Catch ex As Exception
            Call DebugAudit.Check(False, $"the inline payload transport test is failed: {ex.ToString}")
        End Try
    End Sub

    ''' <summary>
    ''' test the tcp socket transport with the inline payload mode, this is the
    ''' data transmission mode for the distributed compute node on another 
    ''' physical machine.
    ''' </summary>
    Private Sub TestTcpTransport()
        Dim payload As PayloadData = PayloadData.Random(1024 * 1024, seed:=12)
        Dim expected As Long = ComputeFunctions.payloadChecksum(payload)
        Dim args As New Argument(1) With {
            .Transport = TransportKind.Tcp,
            .InlinePayload = True,
            .verbose = True
        }
        Dim watch As Stopwatch = Stopwatch.StartNew()

        Try
            Dim slave As SlaveTask = args.CreateHost()
            Dim result As Long = slave.RunTask(Of Long)(
                New Func(Of PayloadData, Long)(AddressOf ComputeFunctions.payloadChecksum),
                payload
            )

            Call watch.Stop()
            Call DebugAudit.Mark("tcp-transport", watch.ElapsedMilliseconds)
            Call DebugAudit.AreEqual(expected, result, $"the tcp transport result is not match! ({watch.ElapsedMilliseconds}ms)")
        Catch ex As Exception
            Call DebugAudit.Check(False, $"the tcp transport test is failed: {ex.ToString}")
        End Try
    End Sub
End Module
