''' <summary>
''' the data transport type of the IPC parallel task channel
''' </summary>
Public Enum TransportKind
    ''' <summary>
    ''' auto detect the transport type: use <see cref="Pipe"/> for the local
    ''' slave process by default, and use <see cref="Tcp"/> for the remote
    ''' slave node which is running on another physical machine.
    ''' </summary>
    Auto = 0
    ''' <summary>
    ''' the standard input/output pipe of the slave process, this transport
    ''' type is only works for the local machine, and it will not occupy any
    ''' tcp port.
    ''' </summary>
    Pipe = 1
    ''' <summary>
    ''' the tcp socket transport, which is works for both local machine and
    ''' the distributed compute node on another physical machine.
    ''' </summary>
    Tcp = 2
End Enum
