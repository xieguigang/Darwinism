#Region "Microsoft.VisualBasic::1bd8c330feb00a7f1849e236b6d4108f, src\computing\batch\Program.vb"

    ' Author:
    ' 
    '       asuka (amethyst.asuka@gcmodeller.org)
    '       xie (genetics@smrucc.org)
    '       xieguigang (xie.guigang@live.com)
    ' 
    ' Copyright (c) 2018 GPL3 Licensed
    ' 
    ' 
    ' GNU GENERAL PUBLIC LICENSE (GPL3)
    ' 
    ' 
    ' This program is free software: you can redistribute it and/or modify
    ' it under the terms of the GNU General Public License as published by
    ' the Free Software Foundation, either version 3 of the License, or
    ' (at your option) any later version.
    ' 
    ' This program is distributed in the hope that it will be useful,
    ' but WITHOUT ANY WARRANTY; without even the implied warranty of
    ' MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    ' GNU General Public License for more details.
    ' 
    ' You should have received a copy of the GNU General Public License
    ' along with this program. If not, see <http://www.gnu.org/licenses/>.



    ' /********************************************************************************/

    ' Summaries:


    ' Code Statistics:

    '   Total Lines: 108
    '    Code Lines: 83 (76.85%)
    ' Comment Lines: 10 (9.26%)
    '    - Xml Docs: 100.00%
    ' 
    '   Blank Lines: 15 (13.89%)
    '     File Size: 3.79 KB


    ' Module Program
    ' 
    '     Function: Main, PopulateTask, runJobs, runParallel, showHelp
    '     Class ShellJobWrapper
    ' 
    '         Constructor: (+1 Overloads) Sub New
    '         Function: Shell
    ' 
    ' 
    ' 
    ' /********************************************************************************/

#End Region

Imports System.ComponentModel
Imports System.Runtime.CompilerServices
Imports Darwinism.HPC.Parallel
Imports Darwinism.HPC.Parallel.ThreadTask
Imports Microsoft.VisualBasic.ApplicationServices
Imports Microsoft.VisualBasic.CommandLine
Imports Microsoft.VisualBasic.CommandLine.Reflection

Module Program

    Public Function Main() As Integer
        Return GetType(Program).RunCLI(
            args:=App.CommandLine,
            executeFile:=AddressOf Program.runJobs,
            executeEmpty:=AddressOf showHelp
        )
    End Function

    ''' <summary>
    ''' implements an internal parallel host for clr function
    ''' </summary>
    ''' <param name="args"></param>
    ''' <returns></returns>
    <ExportAPI("/parallel")>
    <Usage("--port <port_number> [--ipc <pipe|socket, default=auto> --master <master_node_ipaddress, default=""localhost""> --timeout <default=15> --libpath <assembly_dir> --inline --verbose]")>
    <Description("run a parallel computing task which is dispatched by the master node. the stdio pipe transport is used by default for the local machine.")>
    Public Function runParallel(args As CommandLine) As Integer
        ' the ``--port`` parameter is optional now: the stdio pipe transport
        ' mode is used when this parameter is not provided
        Dim port As Integer = 0
        Dim timeout As Double = 0

        Call Integer.TryParse(args("--port"), port)
        Call Double.TryParse(args("--timeout"), timeout)

        Dim master As String = args("--master") Or "localhost"
        Dim verbose As Boolean = args("--verbose")
        Dim libpath As String = args("--libpath")

        If libpath.StringEmpty Then
            libpath = Nothing
        End If

        If timeout <= 0 Then
            timeout = 15.0
        End If

        Dim transport As TransportKind = IpcOptions.ParseTransport(args("--ipc"))
        Dim inlinePayload As Boolean = args("--inline")

        If transport = TransportKind.Auto Then
            ' backward compatible: the old commandline version contains the 
            ' ``--port`` parameter which means the tcp socket transport
            transport = If(port > 0, TransportKind.Tcp, TransportKind.Pipe)
        End If

        Dim options As New IpcOptions With {
            .Transport = transport,
            .MasterHost = master,
            .Port = port,
            .TimeoutMs = timeout * 1000,
            .LibPath = libpath,
            .InlinePayload = inlinePayload,
            .Verbose = verbose
        }

        Return Host.Solve(options)
    End Function

    Private Function showHelp() As Integer
        Call Console.WriteLine("jobs.sh [-j <n_threads, default=4> --debug --verbose -delay <sleep in seconds, default=0.5>]")
        Return 0
    End Function

    Private Function runJobs(bash As String, args As CommandLine) As Integer
        Dim input As String = args.Name
        Dim njobs As Integer = args("-j") Or 4
        Dim jobs As IEnumerable(Of String) = input.IterateAllLines
        Dim debug As Boolean = args("--debug")
        Dim verbose As Boolean = args("--verbose")
        Dim delay As Double = args("-delay") Or 0.5
        Dim threads As New ThreadTask(Of Integer)(
            task:=jobs.PopulateTask,
            debugMode:=debug,
            verbose:=verbose,
            taskInterval:=delay * 1000
        )
        Dim jobResults = threads _
            .WithDegreeOfParallelism(njobs) _
            .RunParallel _
            .ToArray

        If jobResults.All(Function(d) d = 0) Then
            Return 0
        Else
            Call Console.WriteLine("[warning] part of the job has error!")
            Return 1
        End If
    End Function

    ''' <summary>
    ''' Create task handler for shell start a commandline job
    ''' </summary>
    ''' <param name="jobs"></param>
    ''' <returns></returns>
    <Extension>
    Private Iterator Function PopulateTask(jobs As IEnumerable(Of String)) As IEnumerable(Of Func(Of Integer))
        For Each job_cli As String In jobs
            job_cli = Strings.Trim(job_cli).TrimNewLine().Trim()

            If job_cli.StringEmpty Then
                Continue For
            End If

            Yield AddressOf New ShellJobWrapper(job_cli).Shell
        Next
    End Function

    Private Class ShellJobWrapper

        Dim proc As Process

        Sub New(job_cli As String)
            Dim parse As String() = CommandLine.ParseTokens(job_cli)
            Dim proc As New Process With {
                .StartInfo = New ProcessStartInfo With {
                    .UseShellExecute = True,
                    .FileName = parse(Scan0),
                    .Arguments = parse _
                        .Skip(1) _
                        .Select(Function(t) t.CLIToken) _
                        .JoinBy(" ")
                }
            }

            Me.proc = proc
        End Sub

        Public Function Shell() As Integer
            Call proc.Start()
            Call proc.WaitForExit()
            Return proc.ExitCode
        End Function
    End Class
End Module
