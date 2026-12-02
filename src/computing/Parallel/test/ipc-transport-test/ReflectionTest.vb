Imports System.Reflection
Imports Darwinism.HPC.Parallel
Imports Microsoft.VisualBasic.ApplicationServices.Debugging
Imports Microsoft.VisualBasic.Scripting.MetaData
Imports TypeInfo = Microsoft.VisualBasic.Scripting.MetaData.TypeInfo

''' <summary>
''' test the assembly module probing of the slave process.
''' 
''' the <see cref="TypeInfo"/> object which is created by the master node contains
''' the assembly file path of the master machine, this file path is not required
''' by the slave process: the slave process should be able to resolve the target
''' type from its local machine directories.
''' </summary>
Public Module ReflectionTest

    Public Function Run() As Integer
        Dim failures As Integer = DebugAudit.FailureCount

        Call DebugAudit.Mark("reflection tests begin")
        Call TestResolveLoadedAssembly()
        Call TestResolveFromPosixMasterPath()
        Call TestResolveFromWindowsMasterPath()
        Call TestResolveMissingType()
        Call DebugAudit.Mark("reflection tests end")

        Return DebugAudit.FailureCount - failures
    End Function

    ''' <summary>
    ''' resolve the type from the assembly module file name only, this is the 
    ''' data format which is created by the <see cref="IDelegate"/> object.
    ''' </summary>
    Private Sub TestResolveLoadedAssembly()
        Dim target As Type = GetType(PayloadData)
        Dim info As New TypeInfo(target, fullpath:=False)
        Dim resolved As Type = AssemblyProbe.ResolveType(info)

        Call DebugAudit.AreEqual(target.FullName, resolved?.FullName, "resolve the type from the assembly file name is failed!")
    End Sub

    ''' <summary>
    ''' the master node may be running on the ubuntu linux, and the slave node
    ''' is running on another machine, so the absolute file path of the master 
    ''' node is not visible on the slave machine.
    ''' </summary>
    Private Sub TestResolveFromPosixMasterPath()
        Dim target As Type = GetType(PayloadData)
        Dim info As New TypeInfo With {
            .assembly = "/opt/gcmodeller/lib/ipc_test.dll",
            .fullName = target.FullName,
            .reference = target.Assembly.FullName
        }
        Dim resolved As Type = AssemblyProbe.ResolveType(info)

        Call DebugAudit.AreEqual(target.FullName, resolved?.FullName,
            "resolve the type from the posix style master file path is failed!")
    End Sub

    ''' <summary>
    ''' the master node is running on the windows machine, and the slave node is
    ''' running on the ubuntu linux machine.
    ''' </summary>
    Private Sub TestResolveFromWindowsMasterPath()
        Dim target As Type = GetType(PayloadData)
        Dim info As New TypeInfo With {
            .assembly = "D:\GCModeller\bin\ipc_test.dll",
            .fullName = target.FullName,
            .reference = target.Assembly.FullName
        }
        Dim resolved As Type = AssemblyProbe.ResolveType(info)

        Call DebugAudit.AreEqual(target.FullName, resolved?.FullName,
            "resolve the type from the windows style master file path is failed!")
    End Sub

    ''' <summary>
    ''' the missing type should throws a <see cref="DllNotFoundException"/> which
    ''' contains the probed directories for the error diagnostics.
    ''' </summary>
    Private Sub TestResolveMissingType()
        Dim info As New TypeInfo With {
            .assembly = "/opt/gcmodeller/lib/NoSuchModule.dll",
            .fullName = "NoSuchNamespace.NoSuchType",
            .reference = "NoSuchModule, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"
        }

        Call DebugAudit.CheckThrows(Of DllNotFoundException)(
            Sub()
                Call AssemblyProbe.ResolveType(info)
            End Sub,
            "the missing type should throws DllNotFoundException!"
        )
    End Sub
End Module
