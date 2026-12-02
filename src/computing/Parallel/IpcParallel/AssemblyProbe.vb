Imports System.Reflection
Imports System.Runtime.CompilerServices
Imports Microsoft.VisualBasic.ApplicationServices
Imports Microsoft.VisualBasic.ApplicationServices.Development.NetCoreApp
Imports Microsoft.VisualBasic.Linq
Imports Microsoft.VisualBasic.Scripting.MetaData
Imports TypeInfo = Microsoft.VisualBasic.Scripting.MetaData.TypeInfo

''' <summary>
''' The assembly module probing helper for the slave process.
''' 
''' the <see cref="TypeInfo"/> object which is created on the master node may contains 
''' a absolute file path of the assembly module which is running on the master machine, 
''' and this path may be not visible inside the slave process, example as the master
''' node is running on the windows but the slave node is running on the ubuntu linux.
''' so that we can not use the file path data from the master node directly for the 
''' <see cref="TypeInfo.GetType(Boolean, Boolean, ByRef Exception, String())"/> api.
''' 
''' this module probes the assembly module file from the local machine directories instead,
''' and it also provides a <see cref="AppDomain.AssemblyResolve"/> fallback for the missing 
''' assembly dependency modules.
''' </summary>
Public Module AssemblyProbe

    ''' <summary>
    ''' the directory path of the application home: ``App.HOME``
    ''' </summary>
    <MethodImpl(MethodImplOptions.AggressiveInlining)>
    Public Function GetAppHome() As String
        Return App.HOME
    End Function

    ''' <summary>
    ''' get all of the candidate directories for probing the assembly module file.
    ''' </summary>
    ''' <param name="masterFilepath">
    ''' the assembly module file path which is provided by the master node. this 
    ''' file path may be not exists on the current slave machine.
    ''' </param>
    ''' <param name="libPath">an optional external directory path</param>
    ''' <returns></returns>
    Public Function GetProbePaths(Optional masterFilepath As String = Nothing, Optional libPath As String = Nothing) As String()
        Dim paths As New List(Of String)
        Dim candidates As New List(Of String)

        If Not libPath.StringEmpty Then
            Call candidates.Add(libPath)
        End If

        If Not masterFilepath.StringEmpty Then
            Dim normalize As String = adjustPath(masterFilepath)

            Call candidates.Add(normalize)
            Call candidates.Add(normalize.ParentPath)
        End If

        Call candidates.Add(GetAppHome())
        Call candidates.Add(GetType(AssemblyProbe).Assembly.Location.ParentPath)

        For Each path As String In candidates
            If path.StringEmpty Then
                Continue For
            End If

            Dim normalize As String = adjustPath(path)

            If normalize.DirectoryExists Then
                If Not paths.Any(Function(d) String.Equals(d, normalize, StringComparison.OrdinalIgnoreCase)) Then
                    Call paths.Add(normalize)
                End If
            ElseIf normalize.FileExists Then
                ' the master file path is visible on the current machine
                Dim dir As String = normalize.ParentPath

                If Not paths.Any(Function(d) String.Equals(d, dir, StringComparison.OrdinalIgnoreCase)) Then
                    Call paths.Add(dir)
                End If
            End If
        Next

        Return paths.ToArray
    End Function

    ''' <summary>
    ''' adjust the file path separator for the current os platform.
    ''' </summary>
    ''' <param name="path"></param>
    ''' <returns></returns>
    <MethodImpl(MethodImplOptions.AggressiveInlining)>
    Public Function adjustPath(path As String) As String
        If path.StringEmpty Then
            Return path
        End If

        If App.IsMicrosoftPlatform Then
            Return path.Replace("/"c, "\"c)
        Else
            Return path.Replace("\"c, "/"c)
        End If
    End Function

    ''' <summary>
    ''' creates a local machine version of the type reference information.
    ''' </summary>
    ''' <param name="info"></param>
    ''' <returns></returns>
    Private Function localize(info As TypeInfo) As TypeInfo
        Dim assembly As String = adjustPath(info.assembly)

        If Not assembly.StringEmpty Then
            If Not assembly.FileExists Then
                ' the assembly property value is a absolute file path which is 
                ' created by the master node, but it is not exists on the 
                ' current slave machine, so we should use the file name only.
                assembly = assembly.FileName
            End If
        End If

        Return New TypeInfo With {
            .assembly = assembly,
            .reference = info.reference,
            .fullName = info.fullName
        }
    End Function

    ''' <summary>
    ''' resolve the clr type from the given type reference information.
    ''' </summary>
    ''' <param name="info"></param>
    ''' <param name="masterFilepath">the optional assembly file path which is provided by the master node.</param>
    ''' <param name="libPath"></param>
    ''' <returns></returns>
    Public Function ResolveType(info As TypeInfo,
                                Optional masterFilepath As String = Nothing,
                                Optional libPath As String = Nothing) As Type

        If info Is Nothing Then
            Return Nothing
        End If

        Dim probe As String() = GetProbePaths(If(masterFilepath.StringEmpty, info.assembly, masterFilepath), libPath)
        Dim local As TypeInfo = localize(info)
        Dim dllName As String = local.assembly.FileName
        Dim type As Type = Nothing
        Dim getException As Exception = Nothing
        Dim errors As New List(Of Exception)

        ' 1. search the type from the already loaded assembly modules first.
        ' this is important for avoid the duplicated assembly loading context
        ' problem: a assembly module which is loaded via Assembly.LoadFile from
        ' a another file path will has a different type identity.
        type = findLoadedType(local.fullName, dllName)

        If type IsNot Nothing Then
            Return type
        End If

        ' 2. probe the assembly module file from the local machine directories
        Dim candidates As New List(Of String)

        If local.assembly.FileExists Then
            Call candidates.Add(local.assembly.GetFullPath)
        End If

        For Each dir As String In probe
            Call candidates.Add($"{dir}/{dllName}")
        Next

        For Each file As String In candidates
            If Not file.FileExists Then
                Continue For
            End If

            Try
                Dim assm As Assembly = Assembly.LoadFrom(file.GetFullPath)

                type = assm.GetType(local.fullName)

                If type IsNot Nothing Then
                    If Not local.reference.StringEmpty AndAlso assm.FullName <> local.reference Then
                        Call $"load assembly ``{file}`` with a different identity: {assm.FullName} <> {local.reference}".Warning
                    End If

                    Return type
                End If
            Catch ex As Exception
                Call errors.Add(ex)
            End Try
        Next

        ' 3. load the assembly module via its full assembly name reference
        If Not local.reference.StringEmpty Then
            Try
                Dim assm As Assembly = Assembly.Load(local.reference)

                type = assm.GetType(local.fullName)

                If type IsNot Nothing Then
                    Return type
                End If
            Catch ex As Exception
                Call errors.Add(ex)
            End Try
        End If

        ' 4. fallback to the .net clr reflection api of the type information
        Try
            type = local.GetType(knownFirst:=True, throwEx:=False, getException:=getException, searchPath:=probe)
        Catch ex As Exception
            getException = ex
        End Try

        If type IsNot Nothing Then
            Return type
        End If

        Dim message As String = $"unable to resolve the type ``{info}`` from the assembly module ``{local.assembly}``! " &
            $"probed directories: {probe.JoinBy("; ")}."

        If getException IsNot Nothing Then
            Call errors.Add(getException)
        End If

        If errors.Count > 0 Then
            Throw New DllNotFoundException(message, New AggregateException(errors))
        Else
            Throw New DllNotFoundException(message)
        End If
    End Function

    ''' <summary>
    ''' find the target type from the already loaded assembly modules.
    ''' </summary>
    ''' <param name="fullName"></param>
    ''' <param name="dllName"></param>
    ''' <returns></returns>
    Private Function findLoadedType(fullName As String, dllName As String) As Type
        Dim moduleName As String = dllName.BaseName

        For Each assm As Assembly In AppDomain.CurrentDomain.GetAssemblies()
            If assm.IsDynamic Then
                Continue For
            End If

            Dim hit As Boolean = dllName.StringEmpty

            If Not hit Then
                Dim name As AssemblyName = assm.GetName

                hit = String.Equals(assm.Location.FileName, dllName, StringComparison.OrdinalIgnoreCase) OrElse
                    String.Equals(name.Name, moduleName, StringComparison.OrdinalIgnoreCase)
            End If

            If Not hit Then
                Continue For
            End If

            Try
                Dim type As Type = assm.GetType(fullName)

                If type IsNot Nothing Then
                    Return type
                End If
            Catch ex As Exception
                ' try the next assembly module
            End Try
        Next

        Return Nothing
    End Function

    Private ReadOnly _resolverSync As New Object
    Private _resolverRegistered As Boolean = False

    ''' <summary>
    ''' register the <see cref="AppDomain.AssemblyResolve"/> event handler for 
    ''' loading the missing assembly dependency modules from the local machine.
    ''' </summary>
    ''' <param name="libPath"></param>
    Public Sub RegisterAssemblyResolver(Optional libPath As String = Nothing)
        SyncLock _resolverSync
            If _resolverRegistered Then
                Return
            End If

            _resolverRegistered = True
        End SyncLock

        AddHandler AppDomain.CurrentDomain.AssemblyResolve,
            Function(sender As Object, e As ResolveEventArgs) As Assembly
                Dim dllName As String

                Try
                    dllName = New AssemblyName(e.Name).Name & ".dll"
                Catch ex As Exception
                    Return Nothing
                End Try

                For Each dir As String In GetProbePaths(Nothing, libPath)
                    Dim file As String = $"{dir}/{dllName}"

                    If file.FileExists Then
                        Try
                            Return Assembly.LoadFrom(file.GetFullPath)
                        Catch ex As Exception
                            ' try the next candidate directory
                        End Try
                    End If
                Next

                Return Nothing
            End Function
    End Sub

    ''' <summary>
    ''' run the netcore5 assembly dependency bug fix for the given assembly module.
    ''' </summary>
    ''' <param name="assm"></param>
    ''' <param name="masterFilepath"></param>
    ''' <param name="libPath"></param>
    Public Sub HandleDependency(assm As Assembly,
                                Optional masterFilepath As String = Nothing,
                                Optional libPath As String = Nothing)
#If NETCOREAPP Then
        Call deps.TryHandleNetCore5AssemblyBugs(
            package:=assm,
            external_libloc:=GetProbePaths(masterFilepath, libPath)
        )
#End If
    End Sub
End Module
