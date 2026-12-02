Imports System.IO
Imports Darwinism.HPC.Parallel
Imports Darwinism.HPC.Parallel.IpcStream

''' <summary>
''' the large data payload which is transferred between the master node and
''' the slave node. this type implements a custom binary stream reader/writer
''' for avoid the slow json/bson serialization of the large data block.
''' </summary>
<EmitStream(GetType(PayloadEmitter))>
Public Class PayloadData

    Public Property data As Byte()

    Public ReadOnly Property Length As Integer
        Get
            If data Is Nothing Then
                Return 0
            Else
                Return data.Length
            End If
        End Get
    End Property

    Public Shared Function Random(size As Integer, Optional seed As Integer = 2026) As PayloadData
        Dim data As Byte() = New Byte(size - 1) {}
        Dim rnd As New Random(seed)

        Call rnd.NextBytes(data)

        Return New PayloadData With {.data = data}
    End Function
End Class

''' <summary>
''' the binary emit stream handler of the <see cref="PayloadData"/> object
''' </summary>
Public Class PayloadEmitter : Implements IEmitStream

    Public Function BufferInMemory(obj As Object) As Boolean Implements IEmitStream.BufferInMemory
        Return True
    End Function

    Public Function WriteBuffer(obj As Object) As Stream Implements IEmitStream.WriteBuffer
        Dim payload As PayloadData = DirectCast(obj, PayloadData)
        Dim buf As Byte() = If(payload.data, New Byte() {})

        Return New MemoryStream(buf)
    End Function

    Public Function WriteBuffer(obj As Object, file As Stream) As Boolean Implements IEmitStream.WriteBuffer
        Dim payload As PayloadData = DirectCast(obj, PayloadData)

        If payload.data.IsNullOrEmpty Then
            Return True
        End If

        Call file.Write(payload.data, Scan0, payload.data.Length)
        Call file.Flush()

        Return True
    End Function

    Public Function ReadBuffer(file As Stream) As Object Implements IEmitStream.ReadBuffer
        Using memory As New MemoryStream
            Call file.CopyTo(memory)

            Return New PayloadData With {.data = memory.ToArray}
        End Using
    End Function
End Class

''' <summary>
''' the compute task functions which is running inside the slave process.
''' 
''' these functions should be a public static method, and the function name
''' should be unique inside the application domain.
''' </summary>
Public Module ComputeFunctions

    ''' <summary>
    ''' compute the checksum of the payload data.
    ''' </summary>
    ''' <param name="payload"></param>
    ''' <returns></returns>
    Public Function payloadChecksum(payload As PayloadData) As Long
        Dim sum As Long = 0

        For Each b As Byte In payload.data
            sum = (sum * 31 + b) Mod 1000000007L
        Next

        Return sum
    End Function

    ''' <summary>
    ''' compute the checksum and returns the data size at the same time.
    ''' </summary>
    ''' <param name="payload"></param>
    ''' <param name="salt"></param>
    ''' <returns></returns>
    Public Function payloadChecksumWithSalt(payload As PayloadData, salt As Long) As Long
        Return payloadChecksum(payload) + salt
    End Function

    ''' <summary>
    ''' compute the checksum of the payload data and then returns a echo data.
    ''' </summary>
    ''' <param name="payload"></param>
    ''' <returns></returns>
    Public Function payloadEcho(payload As PayloadData) As PayloadData
        Return New PayloadData With {.data = payload.data.ToArray}
    End Function

    ''' <summary>
    ''' simply returns the size of the payload data.
    ''' </summary>
    ''' <param name="payload"></param>
    ''' <returns></returns>
    Public Function payloadSize(payload As PayloadData) As Integer
        Return payload.Length
    End Function
End Module
