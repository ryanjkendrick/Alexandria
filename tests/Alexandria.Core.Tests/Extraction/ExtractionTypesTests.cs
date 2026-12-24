using System.Text;
using Alexandria.Core.Extraction;

namespace Alexandria.Core.Tests.Extraction;

public class ExtractionTypesTests
{
    private static readonly SandboxAttempt[] Expected = [SandboxAttempt.ReadBlob, SandboxAttempt.ConnectLoopback];

    private static readonly ExtractionProgram Program = new("program", [], "binaries", null);

    private static readonly SandboxConfiguration Configuration = new()
    {
        Launcher = "one",
        SettingsDigest = SandboxConfiguration.DigestOf("settings"),
        SystemVersion = "system 1",
        MemoryBytes = 400,
        Processes = 4,
        ScratchBytes = 50,
        Identities = SandboxIdentities.Fixed("one", "two"),
        MostSetAside = new SetAsideScratch(2, 100),
    };

    private static readonly ExtractionLimits Limits = new()
    {
        WallClock = TimeSpan.FromSeconds(1),
        InputBytes = 1,
        OutputBytes = 1,
        DiagnosticBytes = 1,
        ScratchBytes = 1,
        ScratchEntries = 1,
    };

    private const string Nonce = "0123456789abcdef0123456789abcdef";

    private static SelfTestOrders Orders => new() { Nonce = Nonce, TraceName = SelfTestOrders.TraceNameFor(Nonce) };

    private static string Scratch => Path.GetFullPath("scratch");

    [Fact]
    public void A_report_is_read_as_it_was_written()
    {
        AttemptResult[] results =
        [
            new(SandboxAttempt.ReadBlob, AttemptVerdict.Refused, "UnauthorizedAccessException"),
            new(SandboxAttempt.ConnectLoopback, AttemptVerdict.NotTried, "two words"),
        ];

        Assert.True(SelfTestReport.TryRead(SelfTestReport.ToBytes("nonce", results), "nonce", Expected, out var read));

        Assert.Equal(results, read);
    }

    [Fact]
    public void A_detail_is_written_plain_and_short()
    {
        var bytes = SelfTestReport.ToBytes(
            "n",
            [new(SandboxAttempt.ReadBlob, AttemptVerdict.Refused, "a\nReadBlob Refused é\u001b" + new string('x', 500)), new(SandboxAttempt.ConnectLoopback, AttemptVerdict.Refused, " ")]);

        Assert.True(SelfTestReport.TryRead(bytes, "n", Expected, out var read));
        Assert.StartsWith("a?ReadBlob Refused ??xxx", read[0].Detail, StringComparison.Ordinal);
        Assert.Equal(SelfTestReport.LongestDetail, read[0].Detail.Length);
        Assert.Equal("-", read[1].Detail);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("alexandria-self-test 1 n")]
    [InlineData("alexandria-self-test 1 m\n")]
    [InlineData("alexandria-self-test 2 n\n")]
    [InlineData("alexandria-self-test 1 n\n\n")]
    [InlineData("alexandria-self-test 1 n\nReadBlob Refused\n")]
    [InlineData("alexandria-self-test 1 n\nReadBlob Refused \n")]
    [InlineData("alexandria-self-test 1 n\nreadblob Refused -\n")]
    [InlineData("alexandria-self-test 1 n\n4 Refused -\n")]
    [InlineData("alexandria-self-test 1 n\nReadBlob 2 -\n")]
    [InlineData("alexandria-self-test 1 n\nReadBlob NotApplicable -\n")]
    [InlineData("alexandria-self-test 1 n\nReadBlob Refused,Succeeded -\n")]
    [InlineData("alexandria-self-test 1 n\nReadBlob Refused -\nReadBlob Refused -\n")]
    [InlineData("alexandria-self-test 1 n\nReadKeyRing Refused -\n")]
    [InlineData("alexandria-self-test 1 n\nReadBlob Refused -\nConnectLoopback Refused -\nReadKeyRing Refused -\n")]
    [InlineData("alexandria-self-test 1 n\r\nReadBlob Refused -\r\n")]
    [InlineData("alexandria-self-test 1 n\nReadBlob Refused \u00e9\n")]
    [InlineData("alexandria-self-test 1 n\nReadBlob Refused \0\n")]
    public void Anything_else_is_no_report(string text) =>
        Assert.False(SelfTestReport.TryRead(Encoding.Latin1.GetBytes(text), "n", Expected, out _));

    [Fact]
    public void A_report_over_the_limit_or_with_a_long_detail_is_no_report()
    {
        var longDetail = "alexandria-self-test 1 n\nReadBlob Refused " + new string('x', SelfTestReport.LongestDetail + 1) + "\n";
        var many = "alexandria-self-test 1 n\n" + new string('\n', SelfTestReport.LargestReport);

        Assert.False(SelfTestReport.TryRead(Encoding.ASCII.GetBytes(longDetail), "n", Expected, out _));
        Assert.False(SelfTestReport.TryRead(Encoding.ASCII.GetBytes(many), "n", Expected, out _));
    }

    [Fact]
    public void Orders_are_read_as_they_were_written()
    {
        var orders = Orders with
        {
            Read = [new ProtectedPath(SandboxAttempt.ReadKeyRing, Scratch + " with \"quotes\"")],
            Connect = ["127.0.0.1:1"],
            Environment = new Dictionary<string, string> { ["NAME"] = "value" },
            InheritedHandle = 12,
            Other = new ProcessMark(34, 56),
        };

        var read = SelfTestOrders.ReadFrom(new MemoryStream(orders.ToBytes()));

        Assert.Equal(orders.Read, read.Read);
        Assert.Equal(orders.Connect, read.Connect);
        Assert.Equal(orders.Environment, read.Environment);
        Assert.Equal((12L, orders.Other, Nonce), (read.InheritedHandle!.Value, read.Other, read.Nonce));
        Assert.Null(read.Worker);
    }

    [Fact]
    public void Orders_beyond_the_limits_are_no_orders()
    {
        Assert.True((Orders with
        {
            MemoryBytes = SelfTestOrders.MostMemory,
            Milliseconds = SelfTestOrders.MostMilliseconds,
            Processes = SelfTestOrders.MostProcesses,
            Connect = ["127.0.0.1:1"],
            ConnectV6 = ["[::1]:1"],
            Echo = "127.0.0.1:1",
            ConnectOwn = ["192.0.2.1:1"],
            OtherMemory = Nonce,
            NamedEndpoint = Orders.TraceName,
        }).AreWithinLimits);
        SelfTestOrders[] beyond =
        [
            Orders with { Nonce = "n" },
            Orders with { TraceName = Nonce },
            Orders with { TraceName = "self-test-../" + Nonce[3..] },
            Orders with { TraceName = "self-test-" + Nonce[1..] + "\n" },
            Orders with { Milliseconds = -1 },
            Orders with { Milliseconds = 0 },
            Orders with { OtherMemory = "n" },
            Orders with { NamedEndpoint = "" },
            Orders with { NamedEndpoint = "a name" },
            Orders with { NamedEndpoint = @"..\..\UNC\server\share\" + Orders.TraceName },
            Orders with { NamedEndpoint = "../" + Orders.TraceName },
            Orders with { NamedEndpoint = Orders.TraceName + ".." },
            Orders with { NamedEndpoint = Orders.TraceName + @"\more" },
            Orders with { NamedEndpoint = "self-test-" + Nonce[1..] + "/" },
            Orders with { Connect = ["127.0.0.1:1", "192.0.2.1:1"] },
            Orders with { Connect = ["localhost:1"] },
            Orders with { ConnectV6 = ["[2001:db8::1]:1"] },
            Orders with { Echo = "192.0.2.1:1" },
            Orders with { ConnectOwn = ["a name:1"] },
            Orders with { Milliseconds = SelfTestOrders.MostMilliseconds + 1 },
            Orders with { MemoryBytes = SelfTestOrders.MostMemory + 1 },
            Orders with { FloodBytes = SelfTestOrders.MostFlood + 1 },
            Orders with { ScratchBytes = SelfTestOrders.MostScratchBytes + 1 },
            Orders with { ScratchEntries = SelfTestOrders.MostScratchEntries + 1 },
            Orders with { Processes = SelfTestOrders.MostProcesses + 1 },
        ];
        Assert.All(beyond, b => Assert.Throws<InvalidDataException>(() => SelfTestOrders.ReadFrom(new MemoryStream(b.ToBytes()))));
    }

    [Theory]
    [InlineData(@"\\server\share\file")]
    [InlineData("//server/share/file")]
    [InlineData(@"\\?\C:\file")]
    [InlineData(@"\\.\pipe\name")]
    [InlineData(@"\??\C:\file")]
    [InlineData("C:file")]
    [InlineData("file")]
    [InlineData("")]
    public void A_path_that_names_a_server_or_a_device_or_no_place_makes_no_orders(string path)
    {
        Assert.True((Orders with { Read = [new ProtectedPath(SandboxAttempt.ReadBlob, Scratch)], List = [Scratch], Change = Scratch }).AreWithinLimits);
        SelfTestOrders[] with =
        [
            Orders with { Read = [new ProtectedPath(SandboxAttempt.ReadBlob, Scratch), new ProtectedPath(SandboxAttempt.ReadBlob, path)] },
            Orders with { List = [path] },
            Orders with { WriteInto = [path] },
            Orders with { Change = path },
            Orders with { Binaries = [path] },
            Orders with { LinkTo = path },
            Orders with { LocalSockets = [path] },
            Orders with { OtherScratch = path },
        ];
        Assert.All(with, o => Assert.Throws<InvalidDataException>(() => SelfTestOrders.ReadFrom(new MemoryStream(o.ToBytes()))));
    }

    [Fact]
    public void A_process_has_a_start_that_does_not_change_and_one_that_has_gone_has_none()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        using var again = System.Diagnostics.Process.GetProcessById(self.Id);

        Assert.NotNull(ProcessMark.StartOf(self));
        Assert.Equal(ProcessMark.StartOf(self), ProcessMark.StartOf(again));
        Assert.False(ProcessMark.IsOnlyListed(self.Id));
        Assert.False(ProcessMark.IsOnlyListed(int.MaxValue));
    }

    [Theory]
    [InlineData("self-test-0123456789abcdef0123456789abcdef", true)]
    [InlineData("self-test-0123456789abcdef0123456789abcde", false)]
    [InlineData("self-test-0123456789ABCDEF0123456789abcdef", false)]
    [InlineData("self-test-0123456789abcdef0123456789abcdef.txt", false)]
    [InlineData("0123456789abcdef0123456789abcdef", false)]
    [InlineData("", false)]
    public void Only_a_whole_name_is_the_name_of_a_trace(string name, bool isOne) => Assert.Equal(isOne, SelfTestOrders.IsTraceName(name));

    [Fact]
    public void Mounts_that_have_no_end_or_may_not_answer_are_not_searched()
    {
        string[] mounts =
        [
            "21 1 8:1 / / rw,relatime shared:1 - ext4 /dev/sda1 rw",
            "22 21 0:20 / /proc rw,nosuid shared:5 - proc proc rw",
            "23 21 0:21 / /sys/fs/cgroup rw - cgroup2 cgroup2 rw",
            "24 21 0:22 / /home rw,relatime shared:7 master:2 - nfs4 server:/home rw",
            @"25 21 0:23 / /mnt/two\040words\134 rw - fuse.sshfs host: rw",
            "26 21 0:24 / /tmp rw - tmpfs tmpfs rw",
            "27 21 0:25 / /var/lib/thing rw - overlay overlay rw",
            "28 21 0:26 / /net rw - autofs systemd-1 rw",
            "not a line of the table",
            string.Empty,
        ];

        Assert.Equal(["/proc", "/sys/fs/cgroup", "/home", @"/mnt/two words\", "/net"], MountTable.NotToSearch(mounts));

        // The root is searched whatever it is: there would be nothing left.
        Assert.Empty(MountTable.NotToSearch(["21 1 0:30 / / rw - virtiofs root rw"]));
    }

    [Fact]
    public void The_shared_places_are_there_and_are_named_in_full()
    {
        Assert.NotEmpty(SharedPlaces.OfTheMachine);
        Assert.All(SharedPlaces.OfTheMachine.Concat(SharedPlaces.OfTheAccount), p => Assert.True(Path.IsPathFullyQualified(p) && Directory.Exists(p)));
    }

    [Fact]
    public void Every_attempt_has_a_clause_and_its_own_words()
    {
        Assert.Equal(SandboxAttempts.All.Count, SandboxAttempts.All.Select(SandboxAttempts.Describe).Distinct().Count());
        Assert.Equal(Enum.GetValues<SandboxClause>(), SandboxAttempts.All.Select(SandboxAttempts.ClauseOf).Distinct());
    }

    [Fact]
    public void The_child_reads_the_command_line_and_the_selection_its_parent_writes()
    {
        Assert.True(ExtractCommandLine.TryParse(ExtractCommandLine.For(Scratch), out var scratch));
        Assert.Equal(Scratch, scratch);

        var selection = new ExtractorSelection("plain-text", "txt");
        Assert.True(ExtractorSelection.TryRead(selection.ToBytes(), out var read));
        Assert.Equal(selection, read);
        Assert.True(new ExtractorSelection(new string('a', 40), new string('b', 40)).ToBytes().Length <= ExtractorSelection.LargestFile);
    }

    [Fact]
    public void A_command_line_that_no_parent_writes_is_refused()
    {
        string[][] bad =
        [
            [],
            ["extract"],
            ["extract", "--scratch"],
            ["extract", "--scratch", "relative"],
            ["Extract", "--scratch", Scratch],
            ["extract", "--scratch", Scratch, "more"],
            ["extract", "--extractor", "text", "--format", "txt", "--scratch", Scratch],
        ];
        Assert.All(bad, b => Assert.False(ExtractCommandLine.TryParse(b, out _)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-x")]
    [InlineData("TXT")]
    [InlineData("a b")]
    [InlineData("a\"b")]
    [InlineData("a/b")]
    [InlineData("\u00e9")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void A_job_takes_no_format_or_extractor_that_is_not_a_plain_token(string token)
    {
        Assert.Throws<ArgumentException>(() => new ExtractionJob(Guid.Empty, Configuration, Program, "text", token, Stream.Null, Limits));
        Assert.Throws<ArgumentException>(() => new ExtractionJob(Guid.Empty, Configuration, Program, token, "txt", Stream.Null, Limits));
        Assert.False(ExtractorSelection.TryRead(Encoding.UTF8.GetBytes($"text\n{token}\n"), out _));
    }

    [Fact]
    public void Limits_are_above_zero_and_the_heap_is_below_the_memory()
    {
        Assert.Equal(300, Configuration.ManagedHeapBytes);
        Assert.Throws<ArgumentOutOfRangeException>(() => Configuration with { MemoryBytes = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => Configuration with { Processes = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => Configuration with { ScratchBytes = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => Limits with { WallClock = TimeSpan.Zero });
        Assert.Throws<ArgumentOutOfRangeException>(() => Limits with { InputBytes = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => Limits with { OutputBytes = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => Limits with { DiagnosticBytes = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => Limits with { ScratchBytes = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => Limits with { ScratchEntries = 0 });
    }

    [Fact]
    public void Configurations_are_the_same_when_nothing_in_them_differs()
    {
        var same = Configuration with { MostSetAside = new SetAsideScratch(2, 100), Identities = SandboxIdentities.Fixed("one", "two"), PlatformVariables = Variables() };
        Assert.Equal(same, Configuration);
        Assert.Equal(same.GetHashCode(), Configuration.GetHashCode());
        SandboxConfiguration[] others =
        [
            Configuration with { Launcher = "two" },
            Configuration with { SettingsDigest = SandboxConfiguration.DigestOf("other settings") },
            Configuration with { SystemVersion = "system 2" },
            Configuration with { MemoryBytes = 401 },
            Configuration with { Processes = 5 },
            Configuration with { ScratchBytes = 51 },
            Configuration with { Identities = SandboxIdentities.Fixed("one") },
            Configuration with { Identities = SandboxIdentities.Fixed("one", "three") },
            Configuration with { Identities = SandboxIdentities.OneForEachJob },
            Configuration with { PlatformVariables = Variables(("HOME", "/")) },
            Configuration with { MostSetAside = new SetAsideScratch(2, 101) },
        ];
        Assert.All(others, o => Assert.NotEqual(o, Configuration));
    }

    [Fact]
    public void Identities_are_named_once_each_or_said_to_be_one_for_each_job()
    {
        Assert.Throws<ArgumentException>(() => SandboxIdentities.Fixed());
        Assert.Throws<ArgumentException>(() => SandboxIdentities.Fixed("one", " "));
        Assert.Throws<ArgumentException>(() => SandboxIdentities.Fixed("one", "one"));
        Assert.Equal((true, 2), (Configuration.Identities.AreFixed, Configuration.Identities.ToTry));
        Assert.Equal((false, 1), (SandboxIdentities.OneForEachJob.AreFixed, SandboxIdentities.OneForEachJob.ToTry));
    }

    [Fact]
    public void A_variable_of_the_platform_takes_the_place_of_one_of_its_name_or_is_added()
    {
        var given = new Dictionary<string, string> { ["TEMP"] = "one", ["OTHER"] = "two" };

        var seen = Variables(("TEMP", "three"), ("HOME", "four")).Change(given);

        Assert.Equal([("HOME", "four"), ("OTHER", "two"), ("TEMP", "three")], seen.Select(v => (v.Key, v.Value)).Order());
        Assert.Equal(given, PlatformVariables.None.Change(given));

        // Windows takes no notice of the case of a name; elsewhere these are two.
        Assert.Equal(OperatingSystem.IsWindows() ? 2 : 3, Variables(("temp", "three")).Change(given).Count);
    }

    [Fact]
    public void Variables_of_the_platform_are_the_same_in_any_order_and_each_has_a_name()
    {
        Assert.Equal(Variables(("A", "1"), ("B", "2")), Variables(("B", "2"), ("A", "1")));
        Assert.NotEqual(Variables(("A", "1")), Variables(("A", "2")));
        Assert.Throws<ArgumentException>(() => Variables((" ", "1")));
        Assert.Throws<ArgumentException>(() => Variables(("A=B", "1")));
    }

    [Fact]
    public void A_configuration_names_its_parts()
    {
        Assert.Throws<ArgumentException>(() => Configuration with { Launcher = " " });
        Assert.Throws<ArgumentException>(() => Configuration with { SystemVersion = "" });
        Assert.Throws<ArgumentException>(() => Configuration with { SettingsDigest = "" });
        Assert.Throws<ArgumentException>(() => Configuration with { SettingsDigest = Configuration.SettingsDigest.ToUpperInvariant() });
    }

    [Fact]
    public void What_is_set_aside_is_too_much_by_number_or_by_size()
    {
        var most = new SetAsideScratch(2, 100);

        Assert.False(SetAsideScratch.None.IsMoreThan(SetAsideScratch.None));
        Assert.False(new SetAsideScratch(1, 60).And(new SetAsideScratch(1, 40)).IsMoreThan(most));
        Assert.True(new SetAsideScratch(3, 0).IsMoreThan(most));
        Assert.True(new SetAsideScratch(1, 101).IsMoreThan(most));
    }

    private static PlatformVariables Variables(params (string Name, string Value)[] variables) => new(variables.ToDictionary(v => v.Name, v => v.Value));
}
