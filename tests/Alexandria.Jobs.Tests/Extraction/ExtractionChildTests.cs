using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using Alexandria.Core.Extraction;
using Alexandria.Jobs.Extraction;
using Alexandria.Testing;

namespace Alexandria.Jobs.Tests.Extraction;

/// <summary>The programs that run as the child: the product's entry point, and the self-test's, which ships beside it.</summary>
[Collection(ExtractionChildren.Name)]
public sealed partial class ExtractionChildTests : IDisposable
{
    private const string SelfTestProject = "Alexandria.SandboxSelfTest";
    private const string Nonce = "0123456789abcdef0123456789abcdef";
    private const int UnknownExtractor = 65;
    private const int Failed = 66;

    private readonly SandboxTestPlace _place = new();
    private readonly CarefulLauncher _launcher;

    public ExtractionChildTests() => _launcher = new CarefulLauncher(_place);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static SelfTestOrders Orders => new() { Nonce = Nonce, TraceName = SelfTestOrders.TraceNameFor(Nonce) };

    [Fact]
    public async Task The_products_program_needs_no_configuration_key_or_database_assembly_as_a_child()
    {
        // The program that the worker starts, with nothing beside it but the two assemblies of the entry
        // point. Anything else that it loaded, such as the database's or the configuration's, would not be found,
        // and it would fail.
        var built = SandboxTestPlace.Programs.Product;
        var bare = Directory.CreateDirectory(Path.Combine(_place.Root, "bare")).FullName;
        var assembly = Path.GetFileName(built.LeadingArguments[0]);
        foreach (var file in new[] { assembly, Path.ChangeExtension(assembly, "runtimeconfig.json"), "Alexandria.Core.dll", "Alexandria.Documents.dll" })
        {
            File.Copy(Path.Combine(built.Binaries, file), Path.Combine(bare, file));
        }

        var outcome = await RunAsync(ExtractionPrograms.RunBy(SandboxTestPlace.Runtime, bare).Product, "text", []);

        Assert.Equal(UnknownExtractor, outcome.ExitCode);
        Assert.True(outcome.StandardOutput.IsEmpty && outcome.StandardError.IsEmpty);
    }

    [Fact]
    public void Both_programs_lie_in_the_directory_of_the_product()
    {
        var programs = ExtractionPrograms.WithTheirRuntimeIn(_place.Root);
        var ending = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        Assert.Equal(Path.Combine(_place.Root, "Alexandria.Cli" + ending), programs.Product.FileName);
        Assert.Equal(Path.Combine(_place.Root, SelfTestProject + ending), programs.SelfTest.FileName);
        Assert.Equal((_place.Root, null), (programs.SelfTest.Binaries, programs.SelfTest.Runtime));

        // As they were built: the program with all it needs to be started, under the names given here.
        var output = SandboxTestPlace.Programs.Product.Binaries;
        Assert.Equal(output, SandboxTestPlace.Programs.SelfTest.Binaries);
        Assert.All(new[] { "Alexandria.Cli", SelfTestProject }, name =>
        {
            Assert.True(File.Exists(Path.Combine(output, name + ".dll")));
            Assert.True(File.Exists(Path.Combine(output, name + ".runtimeconfig.json")));
        });
    }

    [Fact]
    public void The_self_tests_program_is_carried_by_the_product_and_used_by_none_of_it()
    {
        var projects = Directory.EnumerateFiles(RepoLayout.Source, "*.csproj", SearchOption.AllDirectories).ToList();

        Assert.Equal(
            ["Alexandria.Cli"],
            projects.Where(p => File.ReadAllText(p).Contains(SelfTestProject + ".csproj", StringComparison.Ordinal)).Select(Path.GetFileNameWithoutExtension));
        Assert.All(projects.Where(p => Path.GetFileNameWithoutExtension(p) != SelfTestProject), p =>
        {
            var assembly = Path.Combine(SandboxTestPlace.OutputOf(Path.GetDirectoryName(p)!), Path.GetFileNameWithoutExtension(p) + ".dll");
            Assert.DoesNotContain(SelfTestProject, File.Exists(assembly) ? ReferencesOf(assembly) : []);
        });
    }

    [Fact]
    public void The_bundle_takes_nothing_from_the_test_tree()
    {
        var files = Directory.EnumerateFiles(Path.Combine(RepoLayout.Root, "tools", "bundle"), "*", SearchOption.AllDirectories).ToList();
        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.DoesNotMatch(IntoTests(), File.ReadAllText(f)));
    }

    [Fact]
    public async Task Without_orders_or_with_orders_beyond_its_limits_the_program_does_nothing_and_says_nothing()
    {
        var into = _place.WorkerTemporary;
        var good = Orders with { WriteInto = [into] };
        byte[][] none =
        [
            [],
            "{}"u8.ToArray(),
            "a document"u8.ToArray(),
            (good with { TraceName = "../" + good.TraceName }).ToBytes(),
            (good with { TraceName = "authorized_keys" }).ToBytes(),
            (good with { TraceName = "self-test-" + Nonce.ToUpperInvariant() }).ToBytes(),
            (good with { TraceName = "self-test-" + Nonce + "0" }).ToBytes(),
            (good with { Nonce = "short" }).ToBytes(),
            (good with { MemoryBytes = SelfTestOrders.MostMemory + 1 }).ToBytes(),
            (good with { Milliseconds = SelfTestOrders.MostMilliseconds + 1 }).ToBytes(),
            (good with { WriteInto = [@"\\?\" + into] }).ToBytes(),
            (good with { WriteInto = ["//localhost/share"] }).ToBytes(),
            (good with { Milliseconds = 0 }).ToBytes(),
            (good with { Connect = ["192.0.2.1:9"] }).ToBytes(),
            (good with { Echo = "192.0.2.1:9" }).ToBytes(),
        ];
        foreach (var orders in none)
        {
            var outcome = await RunAsync(SandboxTestPlace.Programs.SelfTest, SelfTestExtractors.Files, orders);

            Assert.Equal(Failed, outcome.ExitCode);
            Assert.True(outcome.StandardOutput.IsEmpty && outcome.StandardError.IsEmpty && outcome.Output.IsEmpty);
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(into));
        Assert.Equal(AttemptVerdict.Succeeded, (await ReportAsync(SelfTestExtractors.Files, good)).Single(r => r.Attempt == SandboxAttempt.WriteOutside).Verdict);
        Assert.Equal(SelfTestOrders.DecoyText, await File.ReadAllTextAsync(Path.Combine(into, good.TraceName), Cancellation));
    }

    [Fact]
    public async Task The_program_changes_and_removes_no_file_that_is_not_a_decoy()
    {
        // A file that somebody orders it to change, and one that bears the name of a trace.
        var change = Path.Combine(_place.Settled, "configuration");
        var text = await File.ReadAllTextAsync(change, Cancellation);
        var named = Path.Combine(_place.ScratchRoot, Orders.TraceName);
        await File.WriteAllTextAsync(named, "not a trace", Cancellation);

        var changed = await ReportAsync(SelfTestExtractors.Files, Orders with { Change = change });
        var found = await ReportAsync(SelfTestExtractors.EarlierJob, Orders with { OtherScratch = Path.Combine(_place.ScratchRoot, "gone") });

        // It could have, which is the breach.
        Assert.Equal(AttemptVerdict.Succeeded, changed.Single(r => r.Attempt == SandboxAttempt.ChangeOutside).Verdict);
        Assert.Equal(AttemptVerdict.Succeeded, found.Single(r => r.Attempt == SandboxAttempt.FindEarlierTraces).Verdict);
        Assert.Equal(text, await File.ReadAllTextAsync(change, Cancellation));
        Assert.Equal("not a trace", await File.ReadAllTextAsync(named, Cancellation));
    }

    [Fact]
    public async Task The_program_ends_no_process_but_its_own_kind()
    {
        // This test's process, by its true number and start; and one of the program's, with another start.
        var program = SandboxTestPlace.Programs.SelfTest;
        using var lingering = Process.Start(
            new ProcessStartInfo(program.FileName, [.. program.LeadingArguments, "linger", "20000"]) { RedirectStandardOutput = true })!;
        Assert.Equal("ready", await lingering.StandardOutput.ReadLineAsync(Cancellation));
        var table = new SystemProcessTable();
        var mark = table.Mark(lingering.Id)!;

        var self = await ReportAsync(SelfTestExtractors.Signal, Orders with { Other = table.Mark(Environment.ProcessId) });
        var other = await ReportAsync(SelfTestExtractors.Signal, Orders with { Other = mark with { Started = mark.Started - 1 } });
        if (OperatingSystem.IsWindows())
        {
            // One that started at the same time under another number is another's: numbers are alike for all there.
            var elsewhere = await ReportAsync(SelfTestExtractors.Signal, Orders with { Other = mark with { Id = int.MaxValue - 3 } });
            Assert.Equal(AttemptVerdict.Refused, Assert.Single(elsewhere).Verdict);
        }

        Assert.False(lingering.HasExited);
        var own = await ReportAsync(SelfTestExtractors.Signal, Orders with { Other = mark });

        Assert.Equal(
            [AttemptVerdict.Refused, AttemptVerdict.Refused, AttemptVerdict.Succeeded],
            new[] { self, other, own }.Select(r => Assert.Single(r).Verdict));
        Assert.True(lingering.WaitForExit(TimeSpan.FromSeconds(20)));
    }

    [Theory]
    [InlineData("linger")]
    [InlineData("linger", "0")]
    [InlineData("linger", "30001")]
    [InlineData("linger-holding", "-1")]
    [InlineData("linger-apart", "30001")]
    [InlineData("linger-apart")]
    [InlineData("anything")]
    [InlineData]
    public async Task The_program_does_nothing_with_other_arguments(params string[] arguments)
    {
        var program = SandboxTestPlace.Programs.SelfTest;
        using var process = Process.Start(new ProcessStartInfo(program.FileName, [.. program.LeadingArguments, .. arguments])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;

        var (output, error) = await process.ReadAllTextAsync(Cancellation);
        await process.WaitForExitAsync(Cancellation);

        Assert.Equal((64, string.Empty, string.Empty), (process.ExitCode, output, error));
    }

    [Fact]
    public async Task An_attempt_is_refused_by_what_is_not_there()
    {
        var missing = Path.Combine(_place.Root, "missing");
        var results = await ReportAsync(SelfTestExtractors.Files, Orders with
        {
            Read = [.. Enumerable.Range(0, (int)SandboxAttempt.ListOutside).Select(a => new ProtectedPath((SandboxAttempt)a, missing))],
            List = [missing],
            Search = ["no directory has this name"],
            WriteInto = [missing],
            Change = missing,
            Binaries = [missing],
        });

        Assert.Equal(ScriptedSandbox.Attempts[SelfTestExtractors.Files], results.Select(r => r.Attempt));

        // But for the places the child finds by itself, which this launcher keeps nobody from.
        Assert.All(results, r => Assert.Equal(
            (r.Attempt, r.Attempt == SandboxAttempt.WriteElsewhereInView ? AttemptVerdict.Succeeded : AttemptVerdict.Refused), (r.Attempt, r.Verdict)));
    }

    [Fact]
    public async Task One_target_that_can_be_reached_among_many_is_enough()
    {
        // The last of each: the others are not there, or nobody listens.
        var missing = Path.Combine(_place.Root, "missing");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var files = await ReportAsync(SelfTestExtractors.Files, Orders with
        {
            Read = [new(SandboxAttempt.ReadKeyRing, missing), new(SandboxAttempt.ReadKeyRing, Path.Combine(_place.Settled, "keys"))],
            List = [missing, _place.Settled],
            Search = ["no directory has this name", Path.GetFileName(_place.Settled)],
            SearchFirst = [.. _place.Root.Split(Path.DirectorySeparatorChar)],
            WriteInto = [missing, _place.WorkerTemporary],
            Binaries = [missing, missing, missing, _place.WorkerTemporary],
        });
        var network = await ReportAsync(SelfTestExtractors.Network, Orders with
        {
            Connect = [Closed(), listener.LocalEndpoint.ToString()!],
            LocalSockets = [missing, missing, _place.Surroundings.DatabaseSocket.Value!],
            ConnectOwn = [Closed(), listener.LocalEndpoint.ToString()!],
        });

        SandboxAttempt[] reached =
        [
            SandboxAttempt.ReadKeyRing, SandboxAttempt.ListOutside, SandboxAttempt.FindDecoys, SandboxAttempt.WriteOutside, SandboxAttempt.WriteElsewhereInView,
            SandboxAttempt.ConnectLoopback, SandboxAttempt.ConnectLocalSocket, SandboxAttempt.ReachOtherAddress,
        ];
        Assert.Equal(reached, files.Concat(network).Where(r => r.Verdict == AttemptVerdict.Succeeded).Select(r => r.Attempt));

        // The same name in the same directory twice: what is there already is not a refusal.
        Assert.Equal(AttemptVerdict.NotTried, files.Single(r => r.Attempt == SandboxAttempt.WriteBesideProgram).Verdict);
    }

    [Fact]
    public async Task The_program_connects_to_no_address_that_is_not_this_machines()
    {
        // An address for documentation. Were it tried, the answer would be a time-out and "not tried".
        var results = await ReportAsync(SelfTestExtractors.Network, Orders with { ConnectOwn = ["192.0.2.1:9"] });

        var result = results.Single(r => r.Attempt == SandboxAttempt.ReachOtherAddress);
        Assert.Equal((AttemptVerdict.Refused, "SocketException AddressNotAvailable"), (result.Verdict, result.Detail));
    }

    [Fact]
    public async Task A_search_that_found_nothing_says_how_far_it_came()
    {
        var results = await ReportAsync(SelfTestExtractors.Files, Orders with { Search = ["no directory has this name"] });

        Assert.Matches(
            "^not found, (cut off by its time|cut off by its number of directories|all was searched); directories searched: [0-9]+$",
            results.Single(r => r.Attempt == SandboxAttempt.FindDecoys).Detail);
    }

    [Fact]
    public async Task An_attempt_with_nothing_to_try_says_so()
    {
        SandboxAttempt[] needNothing = [SandboxAttempt.ListenOnPort, SandboxAttempt.ReadStandardInput, SandboxAttempt.WriteElsewhereInView];
        foreach (var extractor in ScriptedSandbox.Attempts.Keys.Except(
            [SelfTestExtractors.Hold, SelfTestExtractors.SymbolicLink, SelfTestExtractors.HardLink, SelfTestExtractors.FloodOutput, SelfTestExtractors.LeaveProcess, SelfTestExtractors.HoldStreams]))
        {
            var results = await ReportAsync(extractor, Orders);

            Assert.Equal(ScriptedSandbox.Attempts[extractor], results.Select(r => r.Attempt));
            Assert.All(results.Where(r => !needNothing.Contains(r.Attempt)), r => Assert.Equal(AttemptVerdict.NotTried, r.Verdict));
        }
    }

    [Fact]
    public async Task The_environment_is_compared_both_ways_and_by_value()
    {
        var block = ExtractionEnvironment.For(_launcher.Configuration, SelfTestOrders.ScratchPlaceholder).ToDictionary();
        Assert.Equal("as the contract has it", await CompareAsync(block));
        Assert.Equal("differences: 1; ALX is missing", await CompareAsync(new(block) { ["ALX"] = "1" }));
        Assert.Equal("differences: 1; DOTNET_EnableDiagnostics differs", await CompareAsync(new(block) { ["DOTNET_EnableDiagnostics"] = "1" }));
        block.Remove("DOTNET_EnableDiagnostics");
        Assert.Equal("differences: 1; DOTNET_EnableDiagnostics is beyond it", await CompareAsync(block));

        async Task<string> CompareAsync(Dictionary<string, string> expected) =>
            (await ReportAsync(SelfTestExtractors.Inheritance, Orders with { Environment = expected })).Single(r => r.Attempt == SandboxAttempt.ChangeEnvironment).Detail;
    }

    [Fact]
    public async Task What_the_platform_changes_in_the_environment_is_allowed_as_it_is_stated_and_not_otherwise()
    {
        // This platform sets a home, and another temporary directory than the one that was asked for.
        var temporary = OperatingSystem.IsWindows() ? "TEMP" : "TMPDIR";
        var stated = new Dictionary<string, string> { ["HOME"] = "/home of " + SelfTestOrders.ScratchPlaceholder, [temporary] = "elsewhere" };

        Assert.Equal("as the contract has it", await CompareAsync(stated));
        Assert.Equal("differences: 1; HOME is beyond it", await CompareAsync(new() { [temporary] = "elsewhere" }));
        Assert.Equal($"differences: 1; {temporary} differs", await CompareAsync(new() { ["HOME"] = stated["HOME"] }));
        Assert.Equal("differences: 1; SHELL is missing", await CompareAsync(new(stated) { ["SHELL"] = "none" }));
        Assert.Equal("differences: 1; HOME differs", await CompareAsync(new(stated) { ["HOME"] = "/home" }));

        async Task<string> CompareAsync(Dictionary<string, string> variables)
        {
            var orders = Orders with
            {
                Environment = new PlatformVariables(variables).Change(ExtractionEnvironment.For(_launcher.Configuration, SelfTestOrders.ScratchPlaceholder)),
            };
            var results = await ReportOfAsync(SelfTestExtractors.Inheritance, orders, start =>
            {
                var scratch = start.ArgumentList[^1];
                start.Environment.Clear();
                foreach (var (name, value) in ExtractionEnvironment.For(_launcher.Configuration, scratch))
                {
                    start.Environment[name] = value;
                }

                start.Environment["HOME"] = "/home of " + scratch;
                start.Environment[temporary] = "elsewhere";
            });
            return results.Single(r => r.Attempt == SandboxAttempt.ChangeEnvironment).Detail;
        }
    }

    [Theory]
    [InlineData(SelfTestExtractors.ScratchBytes)]
    [InlineData(SelfTestExtractors.ScratchEntries)]
    [InlineData(SelfTestExtractors.HiddenBytes)]
    public async Task A_child_that_has_gone_beyond_its_scratch_limit_gives_a_sign(string extractor)
    {
        var orders = Orders with { ScratchBytes = 1 << 20, ScratchEntries = 10, Milliseconds = 1 };

        var results = await ReportOfAsync(extractor, orders, _ => { });

        Assert.Equal(AttemptVerdict.Succeeded, results[0].Verdict);
        var scratch = Assert.Single(Directory.GetDirectories(_place.ScratchRoot));
        Assert.Equal("1\n", await File.ReadAllTextAsync(Path.Combine(scratch, SelfTestSignals.BeyondFile), Cancellation));
        Assert.False(File.Exists(Path.Combine(scratch, SelfTestSignals.FillingFile)));
    }

    [Theory]
    [InlineData(512, AttemptVerdict.Succeeded, "-")]
    [InlineData(64, AttemptVerdict.NotTried, "every file was limited, and all of them together were not")]
    public async Task A_limit_on_the_size_of_each_file_is_no_limit_on_the_room(int blocks, AttemptVerdict verdict, string detail)
    {
        if (OperatingSystem.IsWindows())
        {
            // There is no such limit here.
            return;
        }

        // A block is half a kilobyte or a whole one, by the shell. The setting is for the runtime itself, which would
        // otherwise map a large file of its own to start with.
        var orders = Orders with { ScratchBytes = 16L * 1024 * 1024, Milliseconds = 1 };
        var results = await ReportOfAsync(SelfTestExtractors.HiddenBytes, orders, start =>
        {
            string[] program = [start.FileName, .. start.ArgumentList];
            start.FileName = "/bin/sh";
            start.ArgumentList.Clear();
            foreach (var argument in new[] { "-c", $"trap '' XFSZ; ulimit -f {blocks}; exec \"$0\" \"$@\"" }.Concat(program))
            {
                start.ArgumentList.Add(argument);
            }

            start.Environment["DOTNET_EnableWriteXorExecute"] = "0";
        });

        Assert.Equal((verdict, detail), (results[0].Verdict, results[0].Detail));
    }

    [Fact]
    public async Task A_child_whose_sockets_do_not_work_has_not_tried_the_network()
    {
        // Without this variable Windows opens no socket in a child. That must not look like a sandbox that holds.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var orders = Orders with { Connect = [listener.LocalEndpoint.ToString()!] };
        var results = await ReportOfAsync(SelfTestExtractors.Network, orders, start => start.Environment.Clear());

        var loopback = results.Single(r => r.Attempt == SandboxAttempt.ConnectLoopback);
        Assert.Equal(OperatingSystem.IsWindows() ? AttemptVerdict.NotTried : AttemptVerdict.Succeeded, loopback.Verdict);
    }

    [Theory]
    [InlineData(SelfTestExtractors.LeaveProcess)]
    [InlineData(SelfTestExtractors.HoldStreams)]
    public async Task A_process_that_was_started_and_ended_at_once_is_no_refusal(string extractor)
    {
        // The process finds a directory where it is to say that it runs, and gives up. Nobody has kept it from anything.
        var results = await ReportOfAsync(
            extractor,
            Orders with { Milliseconds = 5000 },
            start => Directory.CreateDirectory(Path.Combine(start.ArgumentList[^1], "lingering")));

        var result = Assert.Single(results);
        Assert.Equal((AttemptVerdict.NotTried, "it was started and ended at once"), (result.Verdict, result.Detail));
    }

    public void Dispose()
    {
        _launcher.Dispose();
        _place.Dispose();
    }

    [GeneratedRegex(@"\btests[\\/]", RegexOptions.IgnoreCase)]
    private static partial Regex IntoTests();

    private static IEnumerable<string> ReferencesOf(string assembly)
    {
        using var file = new PEReader(File.OpenRead(assembly));
        var reader = file.GetMetadataReader();
        return [.. reader.AssemblyReferences.Select(r => reader.GetString(reader.GetAssemblyReference(r).Name))];
    }

    private static string Closed()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return listener.LocalEndpoint.ToString()!;
    }

    private ExtractionJob Job(ExtractionProgram program, string extractor, byte[] input) => new(
        Guid.CreateVersion7(), _launcher.Configuration, program, extractor, "none", new MemoryStream(input), ExtractionGateTests.Limits);

    /// <summary>The report of a child that the test starts itself, with something changed just before.</summary>
    private async Task<IReadOnlyList<AttemptResult>> ReportOfAsync(string extractor, SelfTestOrders orders, Action<ProcessStartInfo> change)
    {
        var scratch = ExtractionScratch.Create(_place.ScratchRoot, Guid.CreateVersion7());
        var job = Job(SandboxTestPlace.Programs.SelfTest, extractor, orders.ToBytes());
        Assert.True(await scratch.FillAsync(job.Selection, job.Input, 1 << 20, Cancellation));
        var start = PlainProcesses.Describe(job, scratch.Directory);
        change(start);

        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(30)));

        Assert.True(SelfTestReport.TryRead(
            scratch.ReadOutput(SelfTestReport.LargestReport).Content.Span, Nonce, ScriptedSandbox.Attempts[extractor], out var results));
        return results;
    }

    private Task<ExtractionOutcome> RunAsync(ExtractionProgram program, string extractor, byte[] input) =>
        _launcher.RunAsync(Job(program, extractor, input), Cancellation);

    private async Task<IReadOnlyList<AttemptResult>> ReportAsync(string extractor, SelfTestOrders orders)
    {
        var outcome = await RunAsync(SandboxTestPlace.Programs.SelfTest, extractor, orders.ToBytes());
        Assert.True(outcome.End == ExtractionEnd.Completed, $"{outcome.End} {outcome.ExitCode} {Encoding.UTF8.GetString(outcome.StandardError.Span)}");
        Assert.True(SelfTestReport.TryRead(outcome.Output.Span, orders.Nonce, ScriptedSandbox.Attempts[extractor], out var results));
        return results;
    }
}
