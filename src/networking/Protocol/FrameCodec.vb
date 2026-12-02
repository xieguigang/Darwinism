Imports System.IO
Imports System.Runtime.CompilerServices
Imports System.Text

Namespace Protocols

    ''' <summary>
    ''' The binary frame codec of the <see cref="Microsoft.VisualBasic.Parallel.RequestStream"/> protocol.
    '''
    ''' frame layout (all integers are little-endian):
    '''
    ''' ```
    ''' Int64  protocolCategory     (offset 0)
    ''' Byte   0xFF                 (offset 8)
    ''' Int64  protocol             (offset 9)
    ''' Byte   0xFF                 (offset 17)
    ''' Int64  bufferLength         (offset 18)
    ''' Byte[] payload              (offset 26, length = bufferLength)
    ''' ```
    '''
    ''' so that the total size of a frame is <see cref="HeaderBytes"/> + payload length.
    ''' this codec do not depends on the <see cref="Microsoft.VisualBasic.Parallel.RequestStream"/>
    ''' parser, because we needs to know the total frame size before the frame data
    ''' is received completely from the socket or the stdio pipe.
    ''' </summary>
    Public NotInheritable Class FrameCodec

        ''' <summary>
        ''' size of the protocol header: 8 + 1 + 8 + 1 + 8 = 26 bytes
        ''' </summary>
        Public Const HeaderBytes As Integer = 26

        Public Const ProtocolCategoryOffset As Integer = 0
        Public Const ProtocolOffset As Integer = 9
        Public Const BufferLengthOffset As Integer = 18
        Public Const PayloadOffset As Integer = 26

        ''' <summary>
        ''' the bitwise flag byte which is placed between the header fields.
        ''' </summary>
        Public Const BitwiseFlag As Byte = 255

        ''' <summary>
        ''' the default max size of a single frame: 2GB
        ''' </summary>
        Public Const DefaultMaxFrameSize As Long = 2147483000L

        Private Sub New()
        End Sub

        ''' <summary>
        ''' test that the given buffer is starts with a valid frame header?
        ''' </summary>
        ''' <param name="buf"></param>
        ''' <param name="offset"></param>
        ''' <returns></returns>
        Public Shared Function IsValidHeader(buf As Byte(), Optional offset As Integer = 0) As Boolean
            If buf Is Nothing OrElse (buf.Length - offset) < HeaderBytes Then
                Return False
            End If

            Return buf(offset + 8) = BitwiseFlag AndAlso buf(offset + 17) = BitwiseFlag
        End Function

        ''' <summary>
        ''' get the total size of a frame from its header data.
        ''' </summary>
        ''' <param name="header">the buffer which contains a complete frame header</param>
        ''' <param name="offset"></param>
        ''' <param name="maxFrameSize"></param>
        ''' <returns>returns -1 if the header is invalid, otherwise returns the total frame size.</returns>
        Public Shared Function FrameLength(header As Byte(),
                                           Optional offset As Integer = 0,
                                           Optional maxFrameSize As Long = DefaultMaxFrameSize) As Long
            If Not IsValidHeader(header, offset) Then
                Return -1
            End If

            Dim payload As Long = BitConverter.ToInt64(header, offset + BufferLengthOffset)

            If payload < 0 OrElse payload > maxFrameSize Then
                Return -1
            End If

            Return PayloadOffset + payload
        End Function

        ''' <summary>
        ''' write a complete frame to the target stream.
        ''' </summary>
        ''' <param name="stream"></param>
        ''' <param name="frame"></param>
        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Public Shared Sub WriteFrame(stream As Stream, frame As Byte())
            If frame.IsNullOrEmpty Then
                Return
            End If

            Call stream.Write(frame, Scan0, frame.Length)
            Call stream.Flush()
        End Sub

        ''' <summary>
        ''' read a complete frame from the target stream. this function will blocks
        ''' until the frame header and the frame payload are all received.
        ''' </summary>
        ''' <param name="stream"></param>
        ''' <param name="maxFrameSize"></param>
        ''' <returns>returns nothing if the stream is reached its end.</returns>
        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Public Shared Function ReadFrame(stream As Stream,
                                         Optional maxFrameSize As Long = DefaultMaxFrameSize) As Byte()
            Return ReadFrame(stream, Nothing, maxFrameSize)
        End Function

        ''' <summary>
        ''' read a complete frame from the target stream.
        ''' </summary>
        ''' <param name="stream"></param>
        ''' <param name="cancel">an optional flag object for abort the blocking read loop.</param>
        ''' <param name="maxFrameSize"></param>
        ''' <returns></returns>
        Public Shared Function ReadFrame(stream As Stream,
                                         cancel As Func(Of Boolean),
                                         Optional maxFrameSize As Long = DefaultMaxFrameSize) As Byte()
            Return ReadFrame(stream, cancel, maxFrameSize, Nothing)
        End Function

        ''' <summary>
        ''' read a complete frame from the target stream.
        ''' </summary>
        ''' <param name="stream"></param>
        ''' <param name="cancel">an optional flag object for abort the blocking read loop.</param>
        ''' <param name="maxFrameSize"></param>
        ''' <param name="log">
        ''' an optional handler for the discarded non-frame data. the slave process
        ''' may print some text log data to the standard output before the protocol
        ''' frame data is written, so the frame header should be resynced from the
        ''' stream by skipping such text data.
        ''' </param>
        ''' <returns></returns>
        Public Shared Function ReadFrame(stream As Stream,
                                         cancel As Func(Of Boolean),
                                         maxFrameSize As Long,
                                         log As Action(Of String)) As Byte()
            Dim header As Byte() = readHeader(stream, cancel, maxFrameSize, log)

            If header.IsNullOrEmpty Then
                ' the stream is reached its end
                Return Nothing
            End If

            Dim size As Long = FrameLength(header, Scan0, maxFrameSize)

            If size < 0 Then
                Throw New InvalidDataException($"invalid frame header: the protocol flag byte should be 0xFF, " &
                    $"category={BitConverter.ToInt64(header, ProtocolCategoryOffset)}, " &
                    $"protocol={BitConverter.ToInt64(header, ProtocolOffset)}, " &
                    $"length={BitConverter.ToInt64(header, BufferLengthOffset)}")
            End If

            If size = HeaderBytes Then
                Return header
            End If

            Dim frame As Byte() = New Byte(size - 1) {}
            Dim body As Byte() = ReadExactly(stream, CInt(size - HeaderBytes), cancel)

            Call Array.ConstrainedCopy(header, Scan0, frame, Scan0, HeaderBytes)

            If body.IsNullOrEmpty Then
                Throw New EndOfStreamException($"incomplete frame payload: expected {size - HeaderBytes} bytes.")
            End If

            Call Array.ConstrainedCopy(body, Scan0, frame, HeaderBytes, body.Length)

            Return frame
        End Function

        ''' <summary>
        ''' read the frame header from the target stream, and skip the text log data
        ''' which is written before the protocol frame data.
        ''' </summary>
        ''' <param name="stream"></param>
        ''' <param name="cancel"></param>
        ''' <param name="maxFrameSize"></param>
        ''' <param name="log"></param>
        ''' <returns>returns nothing if the stream is reached its end.</returns>
        Private Shared Function readHeader(stream As Stream,
                                           cancel As Func(Of Boolean),
                                           maxFrameSize As Long,
                                           log As Action(Of String)) As Byte()
            Dim header As Byte() = ReadExactly(stream, HeaderBytes, cancel)

            If header.IsNullOrEmpty OrElse header.Length < HeaderBytes Then
                Return Nothing
            End If

            If IsValidHeader(header) AndAlso FrameLength(header, Scan0, maxFrameSize) >= 0 Then
                Return header
            End If

            ' resync the frame header: skip the non-frame data byte by byte until
            ' a valid frame header is found
            Dim discarded As New StringBuilder
            Dim nextByte As Byte()

            Dim trace As Action =
                Sub()
                    If log IsNot Nothing AndAlso discarded.Length > 0 Then
                        Call log($"discarded {discarded.Length} bytes of the non frame data: {discarded.ToString}")
                    End If
                End Sub

            Do
                Call discarded.Append(ChrW(header(Scan0)))
                Call Array.ConstrainedCopy(header, 1, header, Scan0, HeaderBytes - 1)

                If discarded.Length > 512 Then
                    Call discarded.Remove(0, discarded.Length - 512)
                End If

                nextByte = ReadExactly(stream, 1, cancel)

                If nextByte.IsNullOrEmpty Then
                    Call trace()
                    Return Nothing
                End If

                header(HeaderBytes - 1) = nextByte(Scan0)
            Loop Until IsValidHeader(header) AndAlso FrameLength(header, Scan0, maxFrameSize) >= 0

            Call trace()

            Return header
        End Function

        ''' <summary>
        ''' read exactly <paramref name="count"/> bytes from the target stream.
        ''' </summary>
        ''' <param name="stream"></param>
        ''' <param name="count"></param>
        ''' <param name="cancel"></param>
        ''' <returns>
        ''' returns nothing if no data was read at the begin of this function, 
        ''' or returns a short buffer if the stream reached its end in the middle of reading.
        ''' </returns>
        Public Shared Function ReadExactly(stream As Stream, count As Integer, Optional cancel As Func(Of Boolean) = Nothing) As Byte()
            If count <= 0 Then
                Return New Byte() {}
            End If

            Dim buf As Byte() = New Byte(count - 1) {}
            Dim offset As Integer = 0
            Dim reads As Integer

            Do While offset < count
                If cancel IsNot Nothing AndAlso cancel() Then
                    Exit Do
                End If

                reads = stream.Read(buf, offset, count - offset)

                If reads <= 0 Then
                    Exit Do
                End If

                offset += reads
            Loop

            If offset = 0 Then
                Return Nothing
            ElseIf offset < count Then
                Return buf.Take(offset).ToArray
            Else
                Return buf
            End If
        End Function

        ''' <summary>
        ''' write the frame header to the target stream, this function will not 
        ''' write the payload data.
        ''' </summary>
        ''' <param name="stream"></param>
        ''' <param name="protocolCategory"></param>
        ''' <param name="protocol"></param>
        ''' <param name="payloadLength"></param>
        Public Shared Sub WriteHeader(stream As Stream,
                                      protocolCategory As Long,
                                      protocol As Long,
                                      payloadLength As Long)
            Dim header As Byte() = New Byte(HeaderBytes - 1) {}

            Call Array.ConstrainedCopy(BitConverter.GetBytes(protocolCategory), Scan0, header, ProtocolCategoryOffset, 8)
            header(8) = BitwiseFlag
            Call Array.ConstrainedCopy(BitConverter.GetBytes(protocol), Scan0, header, ProtocolOffset, 8)
            header(17) = BitwiseFlag
            Call Array.ConstrainedCopy(BitConverter.GetBytes(payloadLength), Scan0, header, BufferLengthOffset, 8)

            Call stream.Write(header, Scan0, HeaderBytes)
        End Sub

        ''' <summary>
        ''' write the payload data to the target stream and then flush the stream.
        ''' </summary>
        ''' <param name="stream"></param>
        ''' <param name="payload"></param>
        Public Shared Sub WritePayload(stream As Stream, payload As Byte())
            If Not payload.IsNullOrEmpty Then
                Call stream.Write(payload, Scan0, payload.Length)
            End If

            Call stream.Flush()
        End Sub

        ''' <summary>
        ''' creates a frame from the given header meta data and payload data.
        ''' </summary>
        ''' <param name="protocolCategory"></param>
        ''' <param name="protocol"></param>
        ''' <param name="payload"></param>
        ''' <returns></returns>
        Public Shared Function CreateFrame(protocolCategory As Long, protocol As Long, payload As Byte()) As Byte()
            If payload Is Nothing Then
                payload = New Byte() {}
            End If

            Dim frame As Byte() = New Byte(PayloadOffset + payload.Length - 1) {}

            Call Array.ConstrainedCopy(BitConverter.GetBytes(protocolCategory), Scan0, frame, ProtocolCategoryOffset, 8)
            frame(8) = BitwiseFlag
            Call Array.ConstrainedCopy(BitConverter.GetBytes(protocol), Scan0, frame, ProtocolOffset, 8)
            frame(17) = BitwiseFlag
            Call Array.ConstrainedCopy(BitConverter.GetBytes(CLng(payload.Length)), Scan0, frame, BufferLengthOffset, 8)
            Call Array.ConstrainedCopy(payload, Scan0, frame, PayloadOffset, payload.Length)

            Return frame
        End Function
    End Class
End Namespace
