Imports System.Diagnostics
Imports System.Threading
Imports System.Threading.Tasks
Imports batch
Imports Darwinism.HPC.Parallel
Imports Microsoft.VisualBasic.ApplicationServices.Debugging

''' <summary>
''' test that the parallel task creation should not be failed when there are 
''' too many slave processes is running on the server at the same time.
''' 
''' the stdio pipe transport will not occupy any tcp port, so this test should
''' be always passed on the pipe transport mode.
''' </summary>
Public Module ConcurrencyTest

    ''' <summary>
    ''' the total number of the parallel tasks in the concurrency test.
    ''' </summary>
    Public Property TaskCount As Integer = 16

    Public Function Run() As Integer
        Dim failures As Integer = DebugAudit.FailureCount

        Call DebugAudit.Mark($"concurrency test begin: {TaskCount} tasks")

        Dim payload As PayloadData = PayloadData.Random(64 * 1024, seed:=20)
        Dim expected As Long = ComputeFunctions.payloadChecksum(payload)
        Dim results As Long() = New Long(TaskCount - 1) {}
        Dim errors As String() = New String(TaskCount - 1) {}
        Dim watch As Stopwatch = Stopwatch.StartNew()

        Call Parallel.For(0, TaskCount,
            Sub(i)
                Try
                    Dim args As New Argument(1) With {.Transport = TransportKind.Pipe}
                    Dim slave As SlaveTask = args.CreateHost()

                    results(i) = slave.RunTask(Of Long)(
                        New Func(Of PayloadData, Long)(AddressOf ComputeFunctions.payloadChecksum),
                        payload
                    )
                Catch ex As Exception
                    errors(i) = ex.Message
                End Try
            End Sub)

        Call watch.Stop()
        Call DebugAudit.Mark("concurrency", watch.ElapsedMilliseconds)

        Dim failed As Integer = 0

        For i As Integer = 0 To TaskCount - 1
            If Not errors(i).StringEmpty Then
                failed += 1
                Call DebugAudit.Check(False, $"task[{i}] failed: {errors(i)}")
            Else
                Call DebugAudit.AreEqual(expected, results(i), $"task[{i}] result is not match!")
            End If
        Next

        Call DebugAudit.AreEqual(TaskCount, TaskCount - failed, $"part of the parallel task is failed: {failed}/{TaskCount}")

        Return DebugAudit.FailureCount - failures
    End Function
End Module
