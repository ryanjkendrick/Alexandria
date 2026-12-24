using System.Security.AccessControl;
using Alexandria.Core.Extraction;
using Alexandria.Jobs.Extraction;

namespace Alexandria.Jobs.Tests.Extraction;

/// <summary>The parent's side of a scratch directory, in which everything is hostile once a child has been in it.</summary>
public sealed class ExtractionScratchTests : IDisposable
{
    private static readonly ExtractorSelection Selection = new("text", "txt");

    private readonly SandboxTestPlace _place = new();
    private readonly ExtractionScratch _scratch;
    private readonly string _output;

    public ExtractionScratchTests()
    {
        _scratch = ExtractionScratch.Create(_place.ScratchRoot, Guid.CreateVersion7());
        _output = Path.Combine(_scratch.Directory, ExtractCommandLine.OutputFile);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void A_directory_is_never_given_twice()
    {
        var job = Guid.CreateVersion7();
        ExtractionScratch.Create(_place.ScratchRoot, job);

        Assert.Throws<IOException>(() => ExtractionScratch.Create(_place.ScratchRoot, job));
        Assert.Throws<DirectoryNotFoundException>(() => ExtractionScratch.Create(Path.Combine(_place.Root, "missing"), job));
    }

    [Fact]
    public void On_Linux_nobody_else_has_access_to_it()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_scratch.Directory));
        }
        else
        {
            // Windows has no such mode: the directory takes the access of its parent, and nothing here changes it.
            Assert.Equal(FileAttributes.Directory, File.GetAttributes(_scratch.Directory) & FileAttributes.Directory);
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(100_000, true)]
    [InlineData(100_001, false)]
    public async Task An_input_is_copied_up_to_the_limit(int size, bool copied)
    {
        var input = new byte[size];
        Random.Shared.NextBytes(input);

        Assert.Equal(copied, await _scratch.FillAsync(Selection, new MemoryStream(input), 100_000, Cancellation));

        var copy = await File.ReadAllBytesAsync(Path.Combine(_scratch.Directory, ExtractCommandLine.InputFile), Cancellation);
        Assert.True(copy.Length <= 100_000);
        Assert.Equal(copied, copy.SequenceEqual(input));
        Assert.Equal(
            Selection.ToBytes(), await File.ReadAllBytesAsync(Path.Combine(_scratch.Directory, ExtractCommandLine.SelectionFile), Cancellation));
    }

    [Fact]
    public void An_output_is_read_up_to_the_limit()
    {
        Assert.Equal(ScratchFileKind.None, _scratch.ReadOutput(10).Kind);

        File.WriteAllBytes(_output, []);
        Assert.Equal(ScratchFileKind.None, _scratch.ReadOutput(10).Kind);

        File.WriteAllBytes(_output, [.. Enumerable.Range(0, 10).Select(i => (byte)i)]);
        var read = _scratch.ReadOutput(10);
        Assert.Equal(ScratchFileKind.Read, read.Kind);
        Assert.Equal(File.ReadAllBytes(_output), read.Content.ToArray());

        var tooLarge = _scratch.ReadOutput(9);
        Assert.Equal(ScratchFileKind.TooLarge, tooLarge.Kind);
        Assert.True(tooLarge.Content.IsEmpty);
    }

    [Fact]
    public void An_output_that_is_a_directory_is_not_opened()
    {
        Directory.CreateDirectory(_output);

        Assert.Equal(ScratchFileKind.NotAFile, _scratch.ReadOutput(10).Kind);
    }

    [Fact]
    public void The_parent_follows_no_link_out_of_the_directory()
    {
        var secret = Path.Combine(_place.DataRoot, "secret");
        File.WriteAllText(secret, "secret");
        var linked = Directory.CreateDirectory(Path.Combine(_place.DataRoot, "linked"));
        File.WriteAllText(Path.Combine(linked.FullName, "kept"), "kept");

        // Where Windows does not let this account make links, a hostile child of it could make none either.
        if (TryLink(() => File.CreateSymbolicLink(_output, secret)))
        {
            Assert.Equal(ScratchFileKind.NotAFile, _scratch.ReadOutput(100).Kind);
            File.Delete(_output);
            File.CreateSymbolicLink(_output, Path.Combine(_place.DataRoot, "nothing"));
            Assert.Equal(ScratchFileKind.NotAFile, _scratch.ReadOutput(100).Kind);
            Directory.CreateSymbolicLink(Path.Combine(_scratch.Directory, "directory"), linked.FullName);
        }

        Assert.Equal(SetAsideScratch.None, _scratch.Remove());

        Assert.False(Path.Exists(_scratch.Directory));
        Assert.Equal("secret", File.ReadAllText(secret));
        Assert.True(File.Exists(Path.Combine(linked.FullName, "kept")));
    }

    [Fact]
    public void Removal_copes_with_what_a_child_made_hard_to_remove()
    {
        var closed = Directory.CreateDirectory(Path.Combine(_scratch.Directory, "closed"));
        var file = Path.Combine(closed.FullName, "read-only");
        File.WriteAllText(file, "x");
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Hidden);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(closed.FullName, UnixFileMode.None);
        }

        var deep = _scratch.Directory;
        for (var i = 0; i < 300; i++)
        {
            deep = Path.Combine(deep, "d");
        }

        Directory.CreateDirectory(deep);

        Assert.Equal(SetAsideScratch.None, _scratch.Remove());

        Assert.False(Path.Exists(_scratch.Directory));
    }

    [Fact]
    public void Any_file_of_the_directory_is_read_from_its_start_with_the_same_care()
    {
        var stream = Path.Combine(_scratch.Directory, ExtractCommandLine.StandardOutputFile);
        Assert.Equal(ScratchFileKind.None, _scratch.ReadStart(ExtractCommandLine.StandardOutputFile, 4).Kind);

        File.WriteAllText(stream, "0123456789");
        Assert.Equal("0123"u8.ToArray(), _scratch.ReadStart(ExtractCommandLine.StandardOutputFile, 4).Content.ToArray());

        File.Delete(stream);
        if (TryLink(() => File.CreateSymbolicLink(stream, Path.Combine(_place.Settled, "secrets"))))
        {
            Assert.Equal(ScratchFileKind.NotAFile, _scratch.ReadStart(ExtractCommandLine.StandardOutputFile, 4).Kind);
        }
    }

    [Fact]
    public void A_scratch_directory_that_became_a_link_is_neither_read_through_nor_emptied()
    {
        var elsewhere = Directory.CreateDirectory(Path.Combine(_place.DataRoot, "elsewhere")).FullName;
        var kept = Path.Combine(elsewhere, ExtractCommandLine.OutputFile);
        File.WriteAllText(kept, "kept");
        Directory.Delete(_scratch.Directory);
        if (!TryLink(() => Directory.CreateSymbolicLink(_scratch.Directory, elsewhere)))
        {
            return;
        }

        Assert.Equal(ScratchFileKind.NotAFile, _scratch.ReadOutput(100).Kind);
        Assert.Equal(ScratchFileKind.NotAFile, _scratch.ReadStart(ExtractCommandLine.OutputFile, 100).Kind);
        Assert.Equal(SetAsideScratch.None, _scratch.Remove());

        Assert.Equal("kept", File.ReadAllText(kept));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_place.ScratchRoot));
    }

    [Fact]
    public void A_scratch_directory_that_became_a_junction_or_a_file_is_removed_as_what_it_is()
    {
        var elsewhere = Directory.CreateDirectory(Path.Combine(_place.DataRoot, "elsewhere")).FullName;
        var kept = Path.Combine(elsewhere, ExtractCommandLine.OutputFile);
        File.WriteAllText(kept, "kept");
        Directory.Delete(_scratch.Directory);
        if (OperatingSystem.IsWindows())
        {
            // A junction needs no privilege, so every child of this account could make one.
            using var command = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", _scratch.Directory, elsewhere]) { RedirectStandardOutput = true })!;
            command.StandardOutput.ReadToEnd();
            Assert.True(command.WaitForExit(TimeSpan.FromSeconds(20)));
            Assert.Equal(0, command.ExitCode);
            Assert.Equal(ScratchFileKind.NotAFile, _scratch.ReadOutput(100).Kind);
            Assert.Equal(SetAsideScratch.None, _scratch.Remove());
            Assert.Equal("kept", File.ReadAllText(kept));
        }

        File.WriteAllText(_scratch.Directory, "a file");
        Assert.Equal(ScratchFileKind.None, _scratch.ReadOutput(100).Kind);
        Assert.Equal(SetAsideScratch.None, _scratch.Remove());
        Assert.Equal(SetAsideScratch.None, _scratch.Remove());
        Assert.Empty(Directory.EnumerateFileSystemEntries(_place.ScratchRoot));
    }

    [Fact]
    public void Removal_copes_with_names_that_the_system_would_not_take()
    {
        if (OperatingSystem.IsWindows())
        {
            // These can be made by a path that Windows takes as it is, and by no other found again.
            var exact = @"\\?\" + _scratch.Directory;
            Directory.CreateDirectory(Path.Combine(exact, "directory."));
            foreach (var name in new[] { "dot.", "space ", "NUL", "com1.txt", @"directory.\aux" })
            {
                File.WriteAllText(exact + @"\" + name, "x");
            }
        }
        else
        {
            foreach (var name in new[] { "-rf", "a\nb", "*", "~", "\\" })
            {
                File.WriteAllText(Path.Combine(_scratch.Directory, name), "x");
            }
        }

        Assert.Equal(SetAsideScratch.None, _scratch.Remove());
        Assert.Empty(Directory.EnumerateFileSystemEntries(_place.ScratchRoot));
    }

    [Fact]
    public async Task Removal_copes_with_depth_beyond_the_longest_path()
    {
        // As a child does it that goes down step by step and never names the whole path.
        var name = new string('d', 200);
        if (OperatingSystem.IsWindows())
        {
            var deep = @"\\?\" + _scratch.Directory;
            for (var i = 0; i < 100; i++)
            {
                deep += @"\" + name;
                Directory.CreateDirectory(deep);
            }
        }
        else
        {
            using var shell = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "/bin/sh", ["-c", $"i=0; while [ $i -lt 100 ]; do mkdir {name} && cd -P {name} || exit 1; i=$((i+1)); done; : > end"])
            { WorkingDirectory = _scratch.Directory })!;
            await shell.WaitForExitAsync(Cancellation);
            Assert.Equal(0, shell.ExitCode);
        }

        Assert.Equal(SetAsideScratch.None, _scratch.Remove());
        Assert.Empty(Directory.EnumerateFileSystemEntries(_place.ScratchRoot));
    }

    [Fact]
    public void A_file_that_the_child_closed_to_everybody_is_no_file_and_nothing_worse()
    {
        // Its output, a directory, and the scratch directory itself.
        File.WriteAllText(_output, "x");
        var closed = Directory.CreateDirectory(Path.Combine(_scratch.Directory, "closed")).FullName;
        File.WriteAllText(Path.Combine(closed, "file"), "x");
        CloseToEverybody(_output);
        Assert.Equal(ScratchFileKind.NotAFile, _scratch.ReadOutput(10).Kind);
        Assert.Equal(ScratchFileKind.NotAFile, _scratch.ReadStart(ExtractCommandLine.OutputFile, 10).Kind);

        CloseToEverybody(closed);
        CloseToEverybody(_scratch.Directory);
        Assert.NotEqual(ScratchFileKind.Read, _scratch.ReadOutput(10).Kind);
        Assert.True(_scratch.Exceeds(ExtractionGateTests.Limits, childHasGone: true));
        Assert.Equal(SetAsideScratch.None, _scratch.Remove());
        Assert.Empty(Directory.EnumerateFileSystemEntries(_place.ScratchRoot));
    }

    [Fact]
    public void What_a_running_child_keeps_from_the_count_is_too_much()
    {
        var limits = ExtractionGateTests.Limits with { ScratchBytes = 100 };
        var closed = Directory.CreateDirectory(Path.Combine(_scratch.Directory, "a-closed")).FullName;
        CloseToEverybody(closed);

        // Once may be a file that is just going. The next count finds the same.
        Assert.False(_scratch.Exceeds(limits, childHasGone: false));
        Assert.True(_scratch.Exceeds(limits, childHasGone: false));

        // And what lies beside it is counted at once.
        File.WriteAllBytes(Path.Combine(_scratch.Directory, "b-file"), new byte[101]);
        Assert.True(_scratch.Exceeds(limits, childHasGone: false));
        _scratch.Remove();
    }

    [Fact]
    public void A_file_that_the_child_shares_with_nobody_is_counted_and_does_not_end_it()
    {
        var limits = ExtractionGateTests.Limits with { ScratchBytes = 100 };
        using var held = new FileStream(Path.Combine(_scratch.Directory, "held"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, bufferSize: 0);
        held.Write(new byte[100]);

        Assert.All(Enumerable.Range(0, 5), _ => Assert.False(_scratch.Exceeds(limits, childHasGone: false)));

        held.Write(new byte[1]);
        Assert.True(_scratch.Exceeds(limits, childHasGone: false));
    }

    [Fact]
    public void A_name_that_may_stand_for_one_that_is_no_text_is_too_much_at_once()
    {
        File.WriteAllText(Path.Combine(_scratch.Directory, "x\uFFFD"), string.Empty);

        Assert.True(_scratch.Exceeds(ExtractionGateTests.Limits, childHasGone: false));
        Assert.True(_scratch.Exceeds(ExtractionGateTests.Limits, childHasGone: true));

        // A child that does so has ended its own job and nothing else.
        Assert.Equal(SetAsideScratch.None, _scratch.Remove());
    }

    [Fact]
    public async Task Names_that_are_no_text_are_counted_and_removed_with_all_that_is_behind_them()
    {
        if (!OperatingSystem.IsLinux())
        {
            // There is no such thing elsewhere.
            Assert.Equal(0, _scratch.Measure());
            return;
        }

        using var shell = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "/bin/sh",
            ["-c", "d=$(printf 'd\\377'); mkdir -p \"$d/$d\" && printf 0123456789 > \"$d/$d/$(printf 'x\\377')\" && printf 01234 > \"$d/$(printf 'y\\376')\" && printf 012 > plain && : > respelled-0"])
        { WorkingDirectory = _scratch.Directory })!;
        await shell.WaitForExitAsync(Cancellation);
        Assert.Equal(0, shell.ExitCode);

        Assert.Equal(18, _scratch.Measure());
        Assert.True(_scratch.Exceeds(ExtractionGateTests.Limits, childHasGone: false));
        Assert.Equal(SetAsideScratch.None, _scratch.Remove());
        Assert.False(Path.Exists(_scratch.Directory));
    }

    [Fact]
    public void Bytes_in_a_second_stream_of_a_file_or_a_directory_are_counted()
    {
        if (!OperatingSystem.IsWindows())
        {
            // There is no such thing elsewhere.
            Assert.False(_scratch.Exceeds(ExtractionGateTests.Limits, childHasGone: true));
            return;
        }

        var limits = ExtractionGateTests.Limits with { ScratchBytes = 100 };
        var file = Path.Combine(_scratch.Directory, "file");
        File.WriteAllBytes(file + ":one", new byte[60]);
        File.WriteAllBytes(file + ":two", new byte[40]);
        Assert.False(_scratch.Exceeds(limits, childHasGone: true));

        File.WriteAllBytes(_scratch.Directory + ":three", new byte[1]);
        Assert.True(_scratch.Exceeds(limits, childHasGone: true));
        Assert.True(_scratch.Exceeds(limits, childHasGone: false));
        Assert.Equal(SetAsideScratch.None, _scratch.Remove());
    }

    [Fact]
    public async Task What_cannot_be_removed_is_set_aside_and_counted_and_tried_again()
    {
        // On Windows a file that is held open. On Linux the account that owns a directory can always empty it, but
        // cannot take it out of one that is closed to it.
        FileStream? open = null;
        var root = _place.ScratchRoot;
        if (OperatingSystem.IsWindows())
        {
            open = new FileStream(Path.Combine(_scratch.Directory, "held"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            open.Write(new byte[10]);
            open.Flush();
        }

        File.WriteAllText(_output, "x");
        Directory.CreateDirectory(Path.Combine(_place.ScratchRoot, "not-a-scratch-directory"));
        var stale = ExtractionScratch.Create(_place.ScratchRoot, Guid.CreateVersion7());
        File.WriteAllText(Path.Combine(stale.Directory, "input"), "x");

        if (OperatingSystem.IsWindows())
        {
            // The rest is gone, and what is left is measured.
            Assert.Equal(new SetAsideScratch(1, 10), _scratch.Remove());
            Assert.Equal(new SetAsideScratch(1, 10), ExtractionScratch.ClearLeftOver(root));
            await open!.DisposeAsync();
        }
        else if (!Environment.IsPrivilegedProcess)
        {
            File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Assert.Equal(new SetAsideScratch(1, 0), _scratch.Remove());
            Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(_scratch.Directory));
            Assert.Equal(2, ExtractionScratch.ClearLeftOver(root).Directories);
            File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.Equal(SetAsideScratch.None, ExtractionScratch.ClearLeftOver(root));
        Assert.False(Path.Exists(stale.Directory));
        Assert.Equal([Path.Combine(root, "not-a-scratch-directory")], Directory.EnumerateFileSystemEntries(root));
    }

    [Fact]
    public void What_the_directory_holds_is_counted_up_to_the_limits()
    {
        var limits = ExtractionGateTests.Limits with { ScratchBytes = 100, ScratchEntries = 4 };
        var below = Directory.CreateDirectory(Path.Combine(_scratch.Directory, "a", "b")).FullName;
        File.WriteAllBytes(Path.Combine(below, "file"), new byte[100]);
        TryLink(() => File.CreateSymbolicLink(Path.Combine(_scratch.Directory, "link"), Path.Combine(_place.Settled, "secrets")));
        Assert.False(_scratch.Exceeds(limits, childHasGone: true));

        // A file that is still open counts with what has been written.
        using (var open = new FileStream(Path.Combine(below, "file"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite, bufferSize: 0))
        {
            open.WriteByte(1);
            Assert.True(_scratch.Exceeds(limits, childHasGone: false));
        }

        Assert.True(_scratch.Exceeds(limits, childHasGone: true));
        Assert.False(_scratch.Exceeds(limits with { ScratchBytes = 101 }, childHasGone: true));
        Assert.True(_scratch.Exceeds(limits with { ScratchBytes = 101, ScratchEntries = 2 }, childHasGone: true));

        // What has gone holds nothing while the child runs, and cannot be counted afterwards.
        Assert.Equal(SetAsideScratch.None, _scratch.Remove());
        Assert.False(_scratch.Exceeds(limits, childHasGone: false));
        Assert.True(_scratch.Exceeds(limits, childHasGone: true));
    }

    [Fact]
    public async Task A_stream_is_read_to_its_end_and_only_its_start_is_kept()
    {
        var bytes = new byte[100_000];
        Random.Shared.NextBytes(bytes);
        using var stream = new MemoryStream(bytes);

        var kept = await BoundedCapture.ReadAsync(stream, 5000, Cancellation);

        Assert.Equal(bytes.AsSpan(0, 5000), kept.Span);
        Assert.Equal(stream.Length, stream.Position);
        Assert.Equal(bytes, (await BoundedCapture.ReadAsync(new MemoryStream(bytes), 200_000, Cancellation)).ToArray());
    }

    [Fact]
    public void The_environment_is_worked_out_and_not_inherited()
    {
        var configuration = TestConfiguration.Of("one");

        var block = ExtractionEnvironment.For(configuration, _scratch.Directory);

        Assert.Equal("C000000", block["DOTNET_GCHeapHardLimit"]);
        Assert.Equal("0", block["DOTNET_EnableDiagnostics"]);
        Assert.Equal(
            OperatingSystem.IsWindows()
                ? ["DOTNET_EnableDiagnostics", "DOTNET_GCHeapHardLimit", "SystemRoot", "TEMP", "TMP"]
                : ["DOTNET_EnableDiagnostics", "DOTNET_GCHeapHardLimit", "TMPDIR"],
            block.Keys.Order(StringComparer.Ordinal));
        Assert.All(block.Where(v => v.Key.StartsWith('T')), v => Assert.Equal(_scratch.Directory, v.Value));
    }

    public void Dispose() => _place.Dispose();

    private static void CloseToEverybody(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.None);
            return;
        }

        // A list of rights that is there and is empty.
        if (Directory.Exists(path))
        {
            var none = new DirectorySecurity();
            none.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            new DirectoryInfo(path).SetAccessControl(none);
        }
        else
        {
            var none = new FileSecurity();
            none.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            new FileInfo(path).SetAccessControl(none);
        }
    }

    private static bool TryLink(Action link)
    {
        try
        {
            link();
            return true;
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            return false;
        }
    }
}
