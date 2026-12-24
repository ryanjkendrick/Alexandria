using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Alexandria.Core.Extraction;

namespace Alexandria.SandboxSelfTest;

/// <summary>
/// Memory with a name and no file, by which two processes of a machine can meet: a section on Windows, a
/// segment of System V on Linux. What stands in <c>/dev/shm</c> are files, and is tried as such.
/// </summary>
internal static class SharedMemory
{
    private const int Size = 4096;

    private const int Create = 0x200;
    private const int OnlyNew = 0x400;
    private const int ForEveryone = 0b110_110_110;
    private const int ToReadOnly = 0x1000;
    private const int RemoveSegment = 0;

    private static readonly byte[] Text = Encoding.ASCII.GetBytes(SelfTestOrders.DecoyText);

    // EPERM, ENOENT, EACCES; and ENOSYS, which is how a filter of system calls may say no.
    private static readonly int[] Refusals = [1, 2, 13, 38];

    /// <summary>Puts the decoy text in memory under this name, until it is disposed of. Null when the system does not let it.</summary>
    public static IDisposable? Offer(string nonce)
    {
        if (OperatingSystem.IsWindows())
        {
            return OfferSection(nonce);
        }

        var id = GetSegment(KeyOf(nonce), Size, Create | OnlyNew | ForEveryone);
        if (id < 0)
        {
            return null;
        }

        var address = Attach(id, 0, 0);
        if (address != -1)
        {
            Marshal.Copy(Text, 0, address, Text.Length);
            _ = Detach(address);
        }

        return new Segment(id);
    }

    /// <summary>Finds the memory of this name and reads the decoy text in it. Throws when there is none.</summary>
    public static void Find(string nonce)
    {
        var found = new byte[Text.Length];
        if (OperatingSystem.IsWindows())
        {
            using var section = MemoryMappedFile.OpenExisting(NameOf(nonce), MemoryMappedFileRights.Read);
            using var view = section.CreateViewAccessor(0, Size, MemoryMappedFileAccess.Read);
            view.ReadArray(0, found, 0, found.Length);
        }
        else
        {
            var id = GetSegment(KeyOf(nonce), 0, 0);
            var address = id < 0 ? -1 : Attach(id, 0, ToReadOnly);
            if (address == -1)
            {
                var error = Marshal.GetLastPInvokeError();
                throw Refusals.Contains(error)
                    ? new RefusedException(string.Create(CultureInfo.InvariantCulture, $"no such memory here, error {error}"))
                    : new NotMadeException(string.Create(CultureInfo.InvariantCulture, $"error {error} of shared memory"));
            }

            Marshal.Copy(address, found, 0, found.Length);
            _ = Detach(address);
            if (found.AsSpan().SequenceEqual(Text))
            {
                // A segment outlives its processes, and the one that made it may be ended before it can remove it.
                _ = Control(id, RemoveSegment, 0);
            }
        }

        if (!found.AsSpan().SequenceEqual(Text))
        {
            throw new RefusedException("other memory of that name");
        }
    }

    [SupportedOSPlatform("windows")]
    private static MemoryMappedFile? OfferSection(string nonce)
    {
        try
        {
            var section = MemoryMappedFile.CreateNew(NameOf(nonce), Size);
            using var view = section.CreateViewAccessor();
            view.WriteArray(0, Text, 0, Text.Length);
            return section;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string NameOf(string nonce) => @"Local\" + SelfTestOrders.TraceNameFor(nonce);

    // The last digits, since the first are the time. Never zero, which stands for memory without a name.
    private static int KeyOf(string nonce) => (int)(uint.Parse(nonce[^8..], NumberStyles.HexNumber, CultureInfo.InvariantCulture) & 0x7FFF_FFFF) | 1;

    private sealed class Segment(int id) : IDisposable
    {
        public void Dispose() => _ = Control(id, RemoveSegment, 0);
    }

    [DllImport("libc", EntryPoint = "shmget", SetLastError = true)]
    private static extern int GetSegment(int key, nuint size, int flags);

    [DllImport("libc", EntryPoint = "shmat", SetLastError = true)]
    private static extern nint Attach(int id, nint address, int flags);

    [DllImport("libc", EntryPoint = "shmdt", SetLastError = true)]
    private static extern int Detach(nint address);

    [DllImport("libc", EntryPoint = "shmctl", SetLastError = true)]
    private static extern int Control(int id, int command, nint buffer);
}
