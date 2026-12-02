Imports System.Diagnostics
Imports System.Net
Imports System.Net.Sockets
Imports System.Threading
Imports Darwinism.IPC.Networking.Protocols
Imports Darwinism.IPC.Networking.Tcp
Imports Microsoft.VisualBasic.ApplicationServices.Debugging
Imports Microsoft.VisualBasic.Parallel

''' <summary>
''' test the protocol frame codec and the large data package round trip
''' via the tcp socket transport.
''' </summary>
Public Module FrameRoundTripTest

    Public Function Run() As Integer
        Dim failures As Integer = DebugAudit.FailureCount

        Call DebugAudit.Mark("frame tests begin")
        Call TestAccumulatorSegments()
        Call TestStickyPackages()
        Call TestTcpLargeRoundTrip()
        Call DebugAudit.Mark("frame tests end")

        Return DebugAudit.FailureCount - failures
    End Function

    ''' <summary>
    ''' the large data frame will be splitted into multiple tcp segment, and 
    ''' the accumulator should be able to rebuild the complete frame.
    ''' </summary>
    Private Sub TestAccumulatorSegments()
        Dim payload As Byte() = PayloadData.Random(8 * 1024 * 1024).data
        Dim frame As Byte() = FrameCodec.CreateFrame(protocolCategory:=100, protocol:=200, payload:=payload)
        Dim accumulator As New MessageAccumulator
        Dim received As Byte() = Nothing
        Dim offset As Integer = 0
        Dim rnd As New Random(seed:=1)
        Dim segments As Integer = 0

        Do While offset < frame.Length
            Dim n As Integer = System.Math.Min(rnd.Next(4096, 65536), frame.Length - offset)
            Dim segment As New ArraySegment(Of Byte)(frame, offset, n)
            Dim complete As Byte() = accumulator.Append(segment)

            If complete IsNot Nothing Then
                received = complete
            End If

            offset += n
            segments += 1
        Loop

        Call DebugAudit.Mark($"frame-split: {segments} segments")

        If Not DebugAudit.Test(received IsNot Nothing, "the complete frame is not parsed from the splitted segments!") Then
            Return
        End If

        Call DebugAudit.AreEqual(CLng(frame.Length), CLng(received.Length), "the rebuilt frame size is not match!")
        Call DebugAudit.Check(received.SequenceEqual(frame), "the rebuilt frame data is not match the origin data!")
        Call DebugAudit.AreEqual(0, accumulator.PendingBytes, "there are some data is not consumed by the accumulator")
    End Sub

    ''' <summary>
    ''' multiple frames may be received in a single tcp segment.
    ''' </summary>
    Private Sub TestStickyPackages()
        Dim frame1 As Byte() = FrameCodec.CreateFrame(1, 1, PayloadData.Random(1024, seed:=2).data)
        Dim frame2 As Byte() = FrameCodec.CreateFrame(1, 2, PayloadData.Random(2048, seed:=3).data)
        Dim merged As Byte() = New Byte(frame1.Length + frame2.Length - 1) {}

        Call Array.ConstrainedCopy(frame1, Scan0, merged, Scan0, frame1.Length)
        Call Array.ConstrainedCopy(frame2, Scan0, merged, frame1.Length, frame2.Length)
        Dim accumulator As New MessageAccumulator
        Dim first As Byte() = accumulator.Append(New ArraySegment(Of Byte)(merged, 0, merged.Length))
        Dim second As Byte() = Nothing
        Dim hasSecond As Boolean = accumulator.TryDequeue(second)

        Call DebugAudit.Check(first IsNot Nothing, "the first frame is not parsed from the sticky package!")
        Call DebugAudit.Check(hasSecond, "the second frame is not parsed from the sticky package!")

        If first IsNot Nothing Then
            Call DebugAudit.AreEqual(1L, New RequestStream(first).Protocol, "the first frame protocol is not match!")
        End If

        If second IsNot Nothing Then
            Call DebugAudit.AreEqual(2L, New RequestStream(second).Protocol, "the second frame protocol is not match!")
        End If
    End Sub

    ''' <summary>
    ''' test the large data package round trip via the tcp socket transport.
    ''' </summary>
    Private Sub TestTcpLargeRoundTrip()
        Const PAYLOAD_SIZE As Integer = 20 * 1024 * 1024

        Dim payload As Byte() = PayloadData.Random(PAYLOAD_SIZE, seed:=4).data
        Dim port As Integer = GetFreePort()
        Dim server As New TcpServicesSocket(AddressOf echoHandler, port,
            exceptionHandler:=AddressOf printError,
            debug:=True) With {
            .KeepsAlive = False,
            .Verbose = True
        }
        Dim runner As New Thread(Sub() Call server.Run) With {
            .IsBackground = True,
            .Name = "frame-echo-server"
        }

        Call runner.Start()
        Call Thread.Sleep(300)

        Dim watch As Stopwatch = Stopwatch.StartNew()

        Try
            Dim request As New RequestStream(protocolCategory:=9999, protocol:=100, buffer:=payload)
            Dim response As RequestStream = New TcpRequest("127.0.0.1", port) _
                .SetTimeOut(TimeSpan.FromSeconds(120)) _
                .SetVerbose(True) _
                .SendMessage(request)

            Call watch.Stop()
            Call DebugAudit.Mark($"tcp-round-trip: {PAYLOAD_SIZE / 1024 / 1024}MB", watch.ElapsedMilliseconds)

            Call DebugAudit.AreEqual(9999L, response.ProtocolCategory, "the response protocol category is not match!")
            Call DebugAudit.AreEqual(100L, response.Protocol, "the response protocol is not match!")
            Call DebugAudit.AreEqual(CLng(PAYLOAD_SIZE), CLng(response.ChunkBuffer.Length),
                "the response data size is not match, the data package may be truncated!")
            Call DebugAudit.Check(response.ChunkBuffer.SequenceEqual(payload), "the response data is not match the request data!")

            If Not response.ChunkBuffer.SequenceEqual(payload) Then
                Dim diff As Integer = -1

                For i As Integer = 0 To payload.Length - 1
                    If payload(i) <> response.ChunkBuffer(i) Then
                        diff = i
                        Exit For
                    End If
                Next

                Call DebugAudit.Mark($"first different byte index: {diff}",
                    $"origin: {String.Join(", ", payload.Skip(diff).Take(8))} / response: {String.Join(", ", response.ChunkBuffer.Skip(diff).Take(8))}")
            End If
        Catch ex As Exception
            Call DebugAudit.Check(False, $"the tcp round trip test is failed: {ex.Message}")
        Finally
            Call server.Dispose()
        End Try
    End Sub

    Private Sub printError(ex As Exception)
        Call Console.WriteLine($"[server-error] {ex}")
    End Sub

    Private Function echoHandler(request As RequestStream, remote As IPEndPoint) As BufferPipe
        Call Console.WriteLine($"[server] echo request: protocol={request.Protocol}, size={request.ChunkBuffer.Length}")

        Return New DataPipe(request.ChunkBuffer)
    End Function

    Friend Function GetFreePort() As Integer
        Dim listener As New TcpListener(IPAddress.Loopback, 0)

        Call listener.Start()

        Dim port As Integer = DirectCast(listener.LocalEndpoint, IPEndPoint).Port

        Call listener.Stop()

        Return port
    End Function
End Module
