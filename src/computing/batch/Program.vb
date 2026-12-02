Imports System.Runtime.CompilerServices
Imports Darwinism.HPC.Parallel
Imports Darwinism.HPC.Parallel.ThreadTask
Imports Microsoft.VisualBasic.ApplicationServices
Imports Microsoft.VisualBasic.CommandLine
Imports Microsoft.VisualBasic.CommandLine.InteropService.SharedORM
Imports Microsoft.VisualBasic.CommandLine.Reflection

''' <summary>
''' The commandline interface of the Darwinism IPC parallel batch runtime host.
''' 
''' this module implements the slave node runtime of the <c>SlaveTask</c> 
''' parallel computing framework, and it also provides a simple commandline job
''' batch runner for running a list of shell jobs in parallel.
''' </summary>
<CLI>
Module Program

    ''' <summary>
    ''' The entry point of the batch runtime host.
    ''' 
    ''' when the first commandline argument is a text file which contains one
    ''' commandline job per line, then the job list file mode will be invoked; 
    ''' when the commandline argument is empty, then the usage help message of 
    ''' this commandline interface will be printed.
    ''' </summary>
    ''' <returns>Zero on success; a non-zero exit code when part of the jobs fails.</returns>
    Public Function Main() As Integer
        Return GetType(Program).RunCLI(
            args:=App.CommandLine,
            executeFile:=AddressOf Program.runJobsFile,
            executeEmpty:=AddressOf Program.showHelp
        )
    End Function

    ''' <summary>
    ''' Run a parallel computing task which is dispatched by the master node.
    ''' 
    ''' this command is used by the master node of the <c>SlaveTask</c> framework: 
    ''' the target task function and all of its parameter values are transferred 
    ''' from the master node, and the computation result will be posted back to 
    ''' the master node via the <paramref name="ipc"/> channel.
    ''' 
    ''' the stdio pipe transport is used by default for the local machine: the 
    ''' protocol frame data is transferred via the standard input/output pipes 
    ''' of this process, so that no tcp port is required and the port conflicts 
    ''' problem is avoided when there are too many task processes is running on 
    ''' the server. the tcp socket transport is required when this slave node is 
    ''' running on another physical machine.
    ''' </summary>
    ''' <param name="ipc">
    ''' The data transport type of the ipc channel, value could be one of:
    ''' <c>pipe</c> (standard input/output pipe, default for the local machine),
    ''' <c>socket</c> (tcp socket, for the distributed compute node) or
    ''' <c>auto</c>. when this option is not supplied, the tcp socket transport 
    ''' will be used if the <paramref name="port"/> option is a positive number,
    ''' otherwise the stdio pipe transport will be used.
    ''' </param>
    ''' <param name="port">
    ''' The tcp port number of the master node socket, this option is only 
    ''' required by the <c>socket</c> transport type. the default value <c>0</c> 
    ''' means the stdio pipe transport should be used.
    ''' </param>
    ''' <param name="master">
    ''' The host address of the master node, default is <c>localhost</c>. when 
    ''' this value is a remote machine address, the tcp socket transport should 
    ''' be used.
    ''' </param>
    ''' <param name="timeout">
    ''' The timeout value in seconds of a single protocol request between the 
    ''' master node and this slave node, default is <c>15</c> seconds.
    ''' </param>
    ''' <param name="libpath">
    ''' An optional directory path which contains the missing assembly module 
    ''' files of the target task. this option is required by the R# package 
    ''' which is running on the ubuntu linux when the assembly module file of 
    ''' the target task function is not placed in the application home directory.
    ''' </param>
    ''' <param name="inline">
    ''' Transfer the parameter value and the computation result data inside the 
    ''' protocol frame directly. this option is required by the distributed 
    ''' compute node which is running on another physical machine, because the 
    ''' shared memory file reference of the object data is not visible outside 
    ''' the master machine.
    ''' </param>
    ''' <param name="verbose">Print the detailed protocol handling log messages.</param>
    ''' <returns>Zero when the task is finished; a non-zero exit code when the task is failed.</returns>
    <ExportAPI("/parallel")>
    <Usage("/parallel [--ipc=<pipe|socket|auto>] [--port=<port_number>] [--master=<host_address>] [--timeout=<seconds>] [--libpath=<directory>] [--inline] [--verbose]")>
    Public Function runParallel(Optional ipc As String = Nothing,
                                Optional port As Integer = 0,
                                Optional master As String = "localhost",
                                Optional timeout As Double = 15,
                                Optional libpath As String = Nothing,
                                Optional inline As Boolean = False,
                                Optional verbose As Boolean = False) As Integer

        Dim transport As TransportKind = IpcOptions.ParseTransport(ipc)

        If transport = TransportKind.Auto Then
            ' backward compatible: the old commandline version contains the 
            ' ``--port`` parameter which means the tcp socket transport
            transport = If(port > 0, TransportKind.Tcp, TransportKind.Pipe)
        End If

        If timeout <= 0 Then
            timeout = 15.0
        End If

        If libpath.StringEmpty Then
            libpath = Nothing
        End If

        Dim options As New IpcOptions With {
            .Transport = transport,
            .MasterHost = If(master.StringEmpty, "localhost", master),
            .Port = port,
            .TimeoutMs = timeout * 1000,
            .LibPath = libpath,
            .InlinePayload = inline,
            .Verbose = verbose
        }

        Return Host.Solve(options)
    End Function

    ''' <summary>
    ''' Run a batch of commandline jobs in parallel.
    ''' 
    ''' the <paramref name="file"/> is a plain text file which contains one 
    ''' commandline job per line, the blank line and the line which is starts 
    ''' with the <c>#</c> character will be skipped.
    ''' </summary>
    ''' <param name="file">The text file path which contains one commandline job per line.</param>
    ''' <param name="n_threads">
    ''' The number of the parallel job threads, default is <c>4</c>.
    ''' </param>
    ''' <param name="delay">
    ''' The time interval in seconds between the job threads, default is 
    ''' <c>0.5</c> seconds.
    ''' </param>
    ''' <param name="debug">Print each of the job commandline and its output to the console.</param>
    ''' <param name="verbose">Print the detailed job scheduling log messages.</param>
    ''' <returns>Zero when all of the jobs is finished successfully; <c>1</c> when part of the jobs is failed.</returns>
    <ExportAPI("/jobs")>
    <Usage("/jobs --file=<jobs.txt> [--n_threads=<default=4>] [--delay=<seconds, default=0.5>] [--debug] [--verbose]")>
    Public Function runJobs(Optional file As String = Nothing,
                            Optional n_threads As Integer = 4,
                            Optional delay As Double = 0.5,
                            Optional debug As Boolean = False,
                            Optional verbose As Boolean = False) As Integer

        If file.StringEmpty Then
            Call Console.WriteLine("/jobs requires a text file which contains the commandline jobs!")
            Call showHelp()
            Return 1
        End If

        Dim input As String = file.GetFullPath

        If Not input.FileExists Then
            Call Console.WriteLine($"the jobs list file is not found: {input}")
            Return 1
        End If

        If n_threads <= 0 Then
            n_threads = 4
        End If

        If delay < 0 Then
            delay = 0
        End If

        Dim jobs As IEnumerable(Of String) = input.IterateAllLines _
            .Where(Function(line) Not Strings.Trim(line).StringEmpty) _
            .Where(Function(line) Not Strings.Trim(line).StartsWith("#"))
        Dim threads As New ThreadTask(Of Integer)(
            task:=jobs.PopulateTask,
            debugMode:=debug,
            verbose:=verbose,
            taskInterval:=delay * 1000
        )
        Dim jobResults = threads _
            .WithDegreeOfParallelism(n_threads) _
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
    ''' The <c>executeFile</c> mode of this commandline interface: run the 
    ''' commandline jobs which is listed inside the given text file.
    ''' 
    ''' this is the legacy style of the <c>/jobs</c> command, the legacy option 
    ''' <c>-j</c> (the number of the job threads) is still supported at here.
    ''' </summary>
    ''' <param name="path">The text file path which contains one commandline job per line.</param>
    ''' <param name="args">The whole commandline arguments object.</param>
    ''' <returns></returns>
    Private Function runJobsFile(path As String, args As CommandLine) As Integer
        Dim n_threads As Integer = 4
        Dim delay As Double = 0.5

        For Each name As String In {"-j", "--n_threads", "--n-threads"}
            Dim value As String = args(name)

            If Not value.StringEmpty Then
                Call Integer.TryParse(value, n_threads)
                Exit For
            End If
        Next

        For Each name As String In {"-delay", "--delay"}
            Dim value As String = args(name)

            If Not value.StringEmpty Then
                Call Double.TryParse(value, delay)
                Exit For
            End If
        Next

        Return runJobs(
            file:=path,
            n_threads:=n_threads,
            delay:=delay,
            debug:=args("--debug"),
            verbose:=args("--verbose")
        )
    End Function

    ''' <summary>
    ''' Print the usage help information of this commandline interface.
    ''' </summary>
    ''' <returns>Always returns zero.</returns>
    Private Function showHelp() As Integer
        Dim help As String =
$"Darwinism IPC parallel batch runtime host

USAGE:
  batch <command> [options]
  batch <jobs.txt> [-j <n_threads, default=4> --delay <seconds> --debug --verbose]

COMMANDS:
  /parallel    Run a parallel computing task which is dispatched by the master node.
               the stdio pipe transport is used by default for the local machine,
               and the tcp socket transport is used for the distributed compute node.
  /jobs        Run a batch of commandline jobs in parallel, one job per line.

OPTIONS:
  --ipc        The ipc transport type: pipe, socket or auto.  [default: auto]
  --port       The tcp port of the master node socket, only for the socket transport.
  --master     The host address of the master node.       [default: localhost]
  --timeout    The protocol request timeout in seconds.   [default: 15]
  --libpath    The directory which contains the missing assembly module files.
  --inline     Transfer the object data inside the protocol frame directly,
               this option is required by the distributed compute node.
  --file       The text file path which contains one commandline job per line.
  --n_threads  The number of the parallel job threads.    [default: 4]
  --delay      The time interval between the job threads. [default: 0.5]
  --debug      Print each of the job commandline and its output to the console.
  --verbose    Print the detailed scheduling log messages.

EXAMPLES:
  batch /jobs --file=./jobs.txt --n_threads=8 --verbose
  batch /parallel --ipc=pipe
  batch /parallel --ipc=socket --port=12345 --master=192.168.1.10 --inline

HELP:
  batch --help              list the available commands
  batch ? <command>         show the detailed options of a command
  batch ??<command>         same as above, for example: batch ??/parallel"

        Call Console.WriteLine(help)

        Return 0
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
