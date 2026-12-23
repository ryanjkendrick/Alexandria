using System.Diagnostics;
using Alexandria.Core.Extraction;
using Alexandria.Jobs.Extraction;

namespace Alexandria.Jobs.Tests.Extraction;

/// <summary>What the worker sees of a process that is there, one that has gone, and one it takes for another.</summary>
[Collection(ExtractionChildren.Name)]
public sealed class ProcessTableTests
{
    private readonly SystemProcessTable _table = new();

    [Theory]
    [InlineData("Alexandria.SandboxSelfTest", "Alexandria.SandboxSelfTest")]
    [InlineData("Alexandria.SandboxSelfTest.exe", "Alexandria.SandboxSelfTest")]
    [InlineData("dotnet", "dotnet")]
    [InlineData("dotnet.exe", "dotnet")]
    public void Only_the_ending_of_a_windows_program_is_no_part_of_its_name(string file, string name) =>
        Assert.Equal(name, SystemProcessTable.NameOf(new ExtractionProgram(Path.Combine("directory", file), [], "directory", null)));

    [Fact]
    public void A_process_is_found_by_number_and_by_start_until_it_has_gone()
    {
        var program = SandboxTestPlace.Programs.SelfTest;
        using var process = Process.Start(
            new ProcessStartInfo(program.FileName, [.. program.LeadingArguments, "linger", "20000"]) { RedirectStandardOutput = true })!;
        Assert.Equal("ready", process.StandardOutput.ReadLine());

        var mark = _table.Mark(process.Id);
        Assert.NotNull(mark);
        var another = mark with { Started = mark.Started - 1 };
        var elsewhere = mark with { Id = int.MaxValue };
        Assert.Equal(ProcessPresence.Running, _table.Find(mark));
        Assert.Equal(ProcessPresence.Running, _table.Find(process.Id));
        Assert.Equal(ProcessPresence.Running, _table.FindByStart(program, mark));

        // On Linux it has another number inside a sandbox; and a number alone may be another's.
        Assert.Equal(OperatingSystem.IsWindows() ? ProcessPresence.Gone : ProcessPresence.Running, _table.FindByStart(program, elsewhere));
        Assert.Equal(ProcessPresence.Gone, _table.Find(another));

        // Nothing is ended but the process that is meant.
        _table.End(program, another);
        _table.End(program, elsewhere);
        _table.End(program with { FileName = "another" }, mark);
        Assert.False(process.WaitForExit(TimeSpan.FromMilliseconds(300)));
        _table.End(program, mark);
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(20)));

        Assert.Equal(ProcessPresence.Gone, _table.Find(mark));
        Assert.Equal(ProcessPresence.Gone, _table.Find(process.Id));
        Assert.Equal(ProcessPresence.Gone, _table.Find(int.MaxValue));
        Assert.Null(_table.Mark(int.MaxValue));
    }

    [Fact]
    public void The_owner_of_a_process_is_named_as_the_system_does()
    {
        var own = _table.OwnerOf(Environment.ProcessId);

        if (OperatingSystem.IsWindows())
        {
            using var self = System.Security.Principal.WindowsIdentity.GetCurrent();
            Assert.Equal(self.User!.Value, own);
        }
        else
        {
            using var command = Process.Start(new ProcessStartInfo("/usr/bin/id", ["-u"]) { RedirectStandardOutput = true })!;
            Assert.Equal(command.StandardOutput.ReadToEnd().Trim(), own);
        }

        Assert.Null(_table.OwnerOf(int.MaxValue));
    }

    [Fact]
    public async Task On_Linux_a_process_that_only_waits_to_be_asked_for_its_end_has_gone()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Equal(ProcessPresence.Running, _table.Find(Environment.ProcessId));
            return;
        }

        // A shell that has become another program does not ask after the child it started before.
        using var shell = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", "sleep 0.1 & echo $!; exec sleep 5"]) { RedirectStandardOutput = true })!;
        var id = int.Parse((await shell.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken))!, System.Globalization.CultureInfo.InvariantCulture);
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Assert.True(File.Exists($"/proc/{id}/stat"));

        Assert.Equal(ProcessPresence.Gone, _table.Find(id));
        shell.Kill();
        await shell.WaitForExitAsync(TestContext.Current.CancellationToken);
    }
}
