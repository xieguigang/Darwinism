Imports System.IO
Imports System.Runtime.CompilerServices
Imports Microsoft.VisualBasic.ApplicationServices
Imports Microsoft.VisualBasic.MIME.application.json.BSON
Imports Microsoft.VisualBasic.Parallel
Imports options = Darwinism.HPC.Parallel.Extensions

Namespace IpcStream

    ''' <summary>
    ''' The reference of a object data buffer.
    ''' 
    ''' by default the object data is saved to a temp file inside the memory disk
    ''' (``/dev/shm`` on linux), and only the file path is transferred to the slave
    ''' node. but the temp file is not visible outside the local machine, so the 
    ''' ``inline`` mode is required for the distributed compute node which is running
    ''' on another physical machine: the object data is embedded inside the protocol
    ''' frame directly.
    ''' </summary>
    Public Class SocketRef

        Public Property address As String

        ''' <summary>
        ''' is the object data is embedded inside this reference object directly?
        ''' </summary>
        Public Property inline As Boolean = False

        ''' <summary>
        ''' is the <see cref="payload"/> data is compressed via the gzip?
        ''' </summary>
        Public Property compressed As Boolean = False

        ''' <summary>
        ''' the inline object data. (a serialized <see cref="ObjectStream"/> data)
        ''' </summary>
        Public Property payload As Byte()

        ''' <summary>
        ''' the size of the object data buffer.
        ''' </summary>
        Public ReadOnly Property Size As Long
            Get
                If inline Then
                    If payload Is Nothing Then
                        Return 0
                    Else
                        Return payload.Length
                    End If
                ElseIf address.StringEmpty Then
                    Return 0
                Else
                    Return address.FileLength
                End If
            End Get
        End Property

        ''' <summary>
        ''' buffered object is <see cref="ObjectStream"/>
        ''' </summary>
        ''' <param name="target">target .net clr object to save to file, and then which 
        ''' could be load into memory in another process for run the parallel computing.
        ''' </param>
        ''' <param name="emit">the object file read/write helper, default bson serializer will be used if this parameter is missing.</param>
        ''' <param name="inline">
        ''' embed the object data inside the reference object directly? this option is 
        ''' required for the distributed compute node on another physical machine.
        ''' </param>
        ''' <param name="compress">compress the inline object data via gzip?</param>
        ''' <param name="maxInlineBytes">the max allowed size of the inline object data.</param>
        ''' <returns></returns>
        Public Shared Function WriteBuffer(target As Object,
                                           Optional emit As StreamEmit = Nothing,
                                           Optional inline As Boolean = False,
                                           Optional compress As Boolean = True,
                                           Optional maxInlineBytes As Long = 512L * 1024 * 1024) As SocketRef
            Dim stream As ObjectStream
            Dim ref As New SocketRef

            If emit Is Nothing Then
                stream = New StreamEmit().handleSerialize(target)
            Else
                stream = emit.handleSerialize(target)
            End If

            If inline Then
                Using memory As New MemoryStream
                    Call stream.Serialize(memory)
                    Call stream.Dispose()

                    Dim raw As Byte() = memory.ToArray

                    If raw.LongLength > maxInlineBytes Then
                        Throw New Exception($"the inline payload data is too large: {StringFormats.Lanudry(bytes:=raw.LongLength)}, " &
                            $"the max allowed size is {StringFormats.Lanudry(bytes:=maxInlineBytes)}. " &
                            $"you can increase the ``MaxInlineBytes`` option value or use the shared memory disk reference mode instead.")
                    End If

                    ref.inline = True

                    If compress Then
                        Dim zip As Byte() = New ZipDataPipe(raw).Read

                        ' only use the compressed data when it is smaller than the raw data
                        If zip.Length < raw.Length Then
                            ref.compressed = True
                            ref.payload = zip
                        Else
                            ref.payload = raw
                        End If
                    Else
                        ref.payload = raw
                    End If
                End Using

                If options.Verbose Then
                    Call VBDebugger.EchoLine($"inline object: {StringFormats.Lanudry(bytes:=ref.payload.LongLength)}, compressed={ref.compressed}")
                End If
            Else
                ref = CreateReference()

                Using file As Stream = ref.address.Open(FileMode.OpenOrCreate, doClear:=True, [readOnly]:=False)
                    Call stream.Serialize(file)
                    Call stream.Dispose()
                End Using

                If options.Verbose Then
                    Call VBDebugger.EchoLine($"object {ref.address}: {StringFormats.Lanudry(bytes:=ref.address.FileLength)}")
                End If
            End If

            Return ref
        End Function

        ''' <summary>
        ''' open the object data stream.
        ''' </summary>
        ''' <returns></returns>
        Public Function Open() As ObjectStream
            If inline Then
                Dim buf As Byte() = payload

                If buf.IsNullOrEmpty Then
                    Return New ObjectStream(New Byte() {})
                End If

                If compressed Then
                    buf = ZipDataPipe.UncompressBuffer(buf)
                End If

                Using file As New MemoryStream(buf)
                    Return New ObjectStream(file)
                End Using
            Else
                If Not address.FileExists Then
                    Throw New FileNotFoundException($"the object data buffer reference file is missing: {address}!")
                End If

                Using file As Stream = address.Open(FileMode.Open, doClear:=False, [readOnly]:=True)
                    Return New ObjectStream(file)
                End Using
            End If
        End Function

        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Public Overrides Function ToString() As String
            If inline Then
                Return $"inline://{StringFormats.Lanudry(bytes:=If(payload Is Nothing, 0, payload.LongLength))}"
            Else
                Return address
            End If
        End Function

        Public Shared Function GetSocket(stream As ObjectStream) As SocketRef
            Using file As Stream = stream.openMemoryBuffer
                Return BSONFormat.Load(file).CreateObject(GetType(SocketRef), decodeMetachar:=False)
            End Using
        End Function

        ''' <summary>
        ''' Usually be used for create memory temp file reference
        ''' </summary>
        ''' <returns>
        ''' this function returns a temp file inside memory cache location: ``/dev/shm`` by default.
        ''' the default location could be modify via the sciBASIC framework variable: ``sockets``.
        ''' </returns>
        ''' <remarks>
        ''' the size of ``/dev/shm`` depends on the memory size of the host system, example as the 
        ''' memory size of linux host system is 1.5TB, then ``/dev/shm`` is allocated as 756GB.
        ''' but the docker contains ``/dev/shm`` has a very small size allocated by default: 64MB, 
        ''' you needs configs of the docker container startup parameter for adjust of the size via 
        ''' ``--shm-size``, example as: ``docker run -it --shm-size="512M" docker-image-id``.
        ''' </remarks>
        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Public Shared Function CreateReference() As SocketRef
            Dim tempDevice As String = If(App.IsMicrosoftPlatform, App.AppSystemTemp, "/dev/shm")
            tempDevice = App.GetVariable("sockets", tempDevice)

            ' 20260110 fix for the temp file name collision when there are too many
            ' slave task is running at the same time: the ``App.GetNextUniqueName`` 
            ' api may returns the same name in the concurrent threads
            Dim name As String = $"Parallel-{App.PID}-{Guid.NewGuid().ToString("N")}.sock"

            If Not tempDevice.DirectoryExists Then
                Call tempDevice.MakeDir
            End If

            Return New SocketRef With {
                .address = $"{tempDevice.TrimEnd("/"c, "\"c)}/{name}"
            }
        End Function

        ''' <summary>
        ''' set the directory for place the socket data that used for data exchange 
        ''' between the slave process and master node.
        ''' </summary>
        ''' <param name="handle">
        ''' usually be a directory path that in memory disk
        ''' </param>
        Public Shared Sub SetSocketPool(handle As String)
            Call App.JoinVariable("sockets", handle)
            Call handle.MakeDir
        End Sub

        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Public Shared Widening Operator CType(ref As String) As SocketRef
            Return New SocketRef With {.address = ref}
        End Operator

        <MethodImpl(MethodImplOptions.AggressiveInlining)>
        Public Shared Narrowing Operator CType(socket As SocketRef) As String
            Return socket.address
        End Operator
    End Class
End Namespace
