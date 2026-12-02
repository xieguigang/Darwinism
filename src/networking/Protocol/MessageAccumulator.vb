Imports System.Collections.Generic
Imports System.IO
Imports System.Runtime.CompilerServices
Imports System.Text

Namespace Protocols

    ''' <summary>
    ''' The incremental frame accumulator of the socket/pipe data stream.
    '''
    ''' the tcp socket may split a large data frame into multiple small segments,
    ''' and it may also merge multiple small frames into a single segment (the
    ''' ``sticky package`` problem). this class implements a incremental buffer 
    ''' which accepts the incoming data segment by segment, and it only emits 
    ''' the frame data when the frame is received completely.
    ''' </summary>
    Public Class MessageAccumulator

        Const INIT_BUFFER_SIZE As Integer = 64 * 1024

        Private buffer As Byte() = New Byte(INIT_BUFFER_SIZE - 1) {}
        ''' <summary>
        ''' the index of the first un-processed byte in <see cref="buffer"/>.
        ''' </summary>
        Private head As Integer = 0
        ''' <summary>
        ''' the total number of the valid bytes inside <see cref="buffer"/>.
        ''' </summary>
        Private tail As Integer = 0
        ''' <summary>
        ''' the total size of the pending frame, value ``-1`` means the frame header
        ''' of the next frame is not received yet.
        ''' </summary>
        Private pendingFrameSize As Long = -1

        Private ReadOnly frames As New Queue(Of Byte())

        Private ReadOnly _maxFrameSize As Long

        Public ReadOnly Property MaxFrameSize As Long
            <MethodImpl(MethodImplOptions.AggressiveInlining)>
            Get
                Return _maxFrameSize
            End Get
        End Property

        ''' <summary>
        ''' the total number of the bytes that is not be processed as a complete frame yet.
        ''' </summary>
        Public ReadOnly Property PendingBytes As Integer
            <MethodImpl(MethodImplOptions.AggressiveInlining)>
            Get
                Return tail - head
            End Get
        End Property

        ''' <summary>
        ''' the total number of the complete frames which is waiting for dequeue.
        ''' </summary>
        Public ReadOnly Property FrameCount As Integer
            <MethodImpl(MethodImplOptions.AggressiveInlining)>
            Get
                Return frames.Count
            End Get
        End Property

        ''' <summary>
        ''' an optional handler for the discarded data which is not a protocol frame.
        ''' 
        ''' the slave process may print some text log data to the standard output
        ''' before the protocol frame data is written (example as the commandline 
        ''' help banner), this handler is used for record such diagnostic messages.
        ''' </summary>
        ''' <returns></returns>
        Public Property Log As Action(Of String) = Nothing

        Sub New(Optional maxFrameSize As Long = FrameCodec.DefaultMaxFrameSize)
            _maxFrameSize = If(maxFrameSize <= 0, FrameCodec.DefaultMaxFrameSize, maxFrameSize)
        End Sub

        ''' <summary>
        ''' append a new data segment, and then returns the first complete frame 
        ''' which is parsed from the internal buffer. 
        ''' 
        ''' (请注意，一次追加有可能会解析出多个完整的帧，这种情况下第一个帧将会
        ''' 由本函数返回，其余的帧则可以通过<see cref="TryDequeue"/>方法依次取出)
        ''' </summary>
        ''' <param name="data"></param>
        ''' <returns>returns nothing if the frame is not received completely.</returns>
        Public Function Append(data As ArraySegment(Of Byte)) As Byte()
            If data.Array Is Nothing OrElse data.Count <= 0 Then
                Return Nothing
            End If

            Call ensureCapacity(data.Count)
            Call Array.ConstrainedCopy(data.Array, data.Offset, buffer, tail, data.Count)

            tail += data.Count

            Call parseFrames()

            Return dequeue()
        End Function

        ''' <summary>
        ''' try to dequeue a complete frame which is parsed before.
        ''' </summary>
        ''' <param name="frame"></param>
        ''' <returns></returns>
        Public Function TryDequeue(ByRef frame As Byte()) As Boolean
            If frames.Count = 0 Then
                frame = Nothing
                Return False
            Else
                frame = frames.Dequeue()
                Return True
            End If
        End Function

        ''' <summary>
        ''' flush all of the buffered data when the connection is closed by the remote peer.
        ''' 
        ''' if there is a complete frame inside the internal buffer then this function 
        ''' returns the first frame and the other frames will be kept in the internal queue;
        ''' otherwise all of the residual bytes will be returns as a raw data buffer.
        ''' </summary>
        ''' <returns></returns>
        Public Function Flush() As Byte()
            If frames.Count > 0 Then
                Return frames.Dequeue()
            End If

            Dim residual As Integer = PendingBytes

            If residual <= 0 Then
                Call resetBuffer()
                Return New Byte() {}
            End If

            Dim data As Byte() = New Byte(residual - 1) {}

            Call Array.ConstrainedCopy(buffer, head, data, Scan0, residual)
            Call resetBuffer()

            Return data
        End Function

        ''' <summary>
        ''' clear all of the internal buffered data.
        ''' </summary>
        Public Sub Clear()
            Call resetBuffer()
            frames.Clear()
        End Sub

        Private Sub resetBuffer()
            head = 0
            tail = 0
            pendingFrameSize = -1
        End Sub

        Private Function dequeue() As Byte()
            Dim frame As Byte() = Nothing

            If TryDequeue(frame) Then
                Return frame
            Else
                Return Nothing
            End If
        End Function

        Private Sub parseFrames()
            Do While PendingBytes >= FrameCodec.HeaderBytes
                If pendingFrameSize < 0 Then
                    If Not FrameCodec.IsValidHeader(buffer, head) Then
                        Dim discarded As String = Nothing
                        Dim skipped As Integer = resync(discarded)

                        If skipped > 0 AndAlso Log IsNot Nothing Then
                            Call Me.Log.Invoke($"discarded {skipped} bytes of the non frame data: {discarded}")
                        End If

                        If skipped <= 0 Then
                            Throw New InvalidDataException($"invalid frame header: the protocol flag byte at " &
                                $"offset {head + 8} and {head + 17} should be 0xFF, but the current value is " &
                                $"{buffer(head + 8)} and {buffer(head + 17)}!")
                        End If

                        If PendingBytes < FrameCodec.HeaderBytes Then
                            Exit Do
                        End If

                        Continue Do
                    End If

                    pendingFrameSize = FrameCodec.FrameLength(buffer, head, MaxFrameSize)

                    If pendingFrameSize < 0 Then
                        Throw New InvalidDataException($"invalid frame size: category={BitConverter.ToInt64(buffer, head)}, " &
                            $"protocol={BitConverter.ToInt64(buffer, head + FrameCodec.ProtocolOffset)}, " &
                            $"length={BitConverter.ToInt64(buffer, head + FrameCodec.BufferLengthOffset)}!")
                    End If
                End If

                If PendingBytes < pendingFrameSize Then
                    ' the frame is not received completely
                    Exit Do
                End If

                Dim frame As Byte() = New Byte(pendingFrameSize - 1) {}

                Call Array.ConstrainedCopy(buffer, head, frame, Scan0, CInt(pendingFrameSize))
                Call frames.Enqueue(frame)

                head += CInt(pendingFrameSize)
                pendingFrameSize = -1
            Loop

            If head = tail Then
                Call resetBuffer()
            ElseIf head > 0 AndAlso (tail - head) < INIT_BUFFER_SIZE Then
                ' compact the internal buffer for avoid the buffer grows endlessly
                Dim residual As Integer = tail - head

                Call Array.ConstrainedCopy(buffer, head, buffer, Scan0, residual)

                head = 0
                tail = residual
            End If
        End Sub

        ''' <summary>
        ''' try to find the next valid frame header inside the internal buffer.
        ''' 
        ''' this function is required by the stdio pipe transport: the slave process
        ''' may print some text log data to the standard output before the protocol
        ''' frame data is written.
        ''' </summary>
        ''' <param name="discarded">the text preview of the discarded data</param>
        ''' <returns>the number of the bytes which is discarded from the internal buffer.</returns>
        Private Function resync(ByRef discarded As String) As Integer
            Dim last As Integer = tail - FrameCodec.HeaderBytes

            For i As Integer = (head + 1) To last
                If FrameCodec.IsValidHeader(buffer, i) Then
                    If FrameCodec.FrameLength(buffer, i, MaxFrameSize) >= 0 Then
                        Dim skipped As Integer = i - head

                        discarded = preview(head, skipped)
                        head = i
                        pendingFrameSize = -1

                        Return skipped
                    End If
                End If
            Next

            ' no valid frame header is found, then discard all of the buffered 
            ' data but keep the last few bytes for the possible splitted header
            Dim keep As Integer = System.Math.Min(PendingBytes, FrameCodec.HeaderBytes - 1)
            Dim skipAll As Integer = PendingBytes - keep

            discarded = preview(head, skipAll)

            If keep > 0 Then
                Call Array.ConstrainedCopy(buffer, tail - keep, buffer, Scan0, keep)
            End If

            head = 0
            tail = keep
            pendingFrameSize = -1

            Return skipAll
        End Function

        Private Function preview(offset As Integer, count As Integer) As String
            If count <= 0 Then
                Return ""
            End If

            count = System.Math.Min(count, 512)

            Dim text As String = Encoding.UTF8.GetString(buffer, offset, count)

            Return text _
                .Replace(vbCr, " ") _
                .Replace(vbLf, " ") _
                .Replace(vbTab, " ") _
                .Trim
        End Function

        Private Sub ensureCapacity(appends As Integer)
            Dim requires As Integer = tail + appends

            If requires <= buffer.Length Then
                Return
            End If

            Dim residual As Integer = PendingBytes

            If residual > 0 AndAlso head > 0 Then
                Call Array.ConstrainedCopy(buffer, head, buffer, Scan0, residual)

                head = 0
                tail = residual
                requires = tail + appends

                If requires <= buffer.Length Then
                    Return
                End If
            End If

            Dim size As Integer = buffer.Length

            Do While size < requires
                size = If(size > (Integer.MaxValue \ 2), Integer.MaxValue, size * 2)
            Loop

            Dim newBuffer As Byte() = New Byte(size - 1) {}

            Call Array.ConstrainedCopy(buffer, Scan0, newBuffer, Scan0, tail)
            buffer = newBuffer
        End Sub
    End Class
End Namespace
