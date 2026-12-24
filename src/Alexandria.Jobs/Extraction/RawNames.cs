using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Alexandria.Jobs.Extraction;

/// <summary>
/// Names of Linux that are no text. A name there is any bytes but two, while the runtime reads every name as
/// UTF-8 and puts a replacement for what is none, so that it lists such a file and can neither open, measure nor remove it.
/// </summary>
internal static class RawNames
{
    private const string Prefix = "respelled-";
    private const char Replacement = '\uFFFD';

    // Of the system's directory entry, whose layout is the same in both C libraries of a 64-bit Linux.
    private const int NameInEntry = 19;

    // Of the system's extended status, whose layout is the same everywhere.
    private const int StatusLength = 256;
    private const int ModeInStatus = 28;
    private const int SizeInStatus = 40;
    private const int CurrentDirectory = -100;
    private const int NotTheTarget = 0x100;
    private const uint BasicStatus = 0x7FF;
    private const int KindOfFile = 0xF000;
    private const int Directory = 0x4000;
    private const int PlainFile = 0x8000;

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>True for a listed name that may stand for another: one that is not text, or one that holds the replacement itself.</summary>
    public static bool IsDoubtful(string name) => name.Contains(Replacement, StringComparison.Ordinal);

    /// <summary>
    /// Gives every entry of a directory that has no name in text such a name, so that it can be treated like any
    /// other. What the worker may not rename keeps its name. Elsewhere than on Linux there is nothing to do.
    /// </summary>
    public static void Respell(string directory)
    {
        if (!OperatingSystem.IsLinux() || !Environment.Is64BitProcess)
        {
            return;
        }

        var number = 0;
        var raw = Encoding.UTF8.GetBytes(directory);
        foreach (var name in List(raw).Where(n => !IsText(n)).ToList())
        {
            string target;
            while (Path.Exists(target = Path.Combine(directory, Prefix + number.ToString(System.Globalization.CultureInfo.InvariantCulture))))
            {
                number++;
            }

            // A target that is there would be replaced, and a file lost. It was not there just now, and nobody but the
            // worker is left who could make it.
            _ = Rename(In(raw, name), Terminated(Encoding.UTF8.GetBytes(target)));
        }
    }

    /// <summary>
    /// How many bytes the files under a directory hold, by names as they are. What lies behind a directory that
    /// the worker may not list, or at the end of a path too long for the system, is not among them.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static long BytesUnder(string directory)
    {
        long bytes = 0;
        var pending = new Stack<byte[]>([Encoding.UTF8.GetBytes(directory)]);
        while (pending.TryPop(out var path))
        {
            foreach (var name in List(path))
            {
                var status = new byte[StatusLength];
                var entry = In(path, name);
                if (StatusOf(CurrentDirectory, entry, NotTheTarget, BasicStatus, status) != 0)
                {
                    continue;
                }

                switch (BitConverter.ToUInt16(status, ModeInStatus) & KindOfFile)
                {
                    case Directory:
                        pending.Push(entry[..^1]);
                        break;
                    case PlainFile:
                        bytes += BitConverter.ToInt64(status, SizeInStatus);
                        break;
                }
            }
        }

        return bytes;
    }

    private static List<byte[]> List(byte[] directory)
    {
        var names = new List<byte[]>();
        var open = Open(Terminated(directory));
        if (open == 0)
        {
            return names;
        }

        try
        {
            while (Next(open) is var entry and not 0)
            {
                var name = new List<byte>();
                for (var at = NameInEntry; Marshal.ReadByte(entry, at) is var next and not 0; at++)
                {
                    name.Add(next);
                }

                if (name is not ([(byte)'.'] or [(byte)'.', (byte)'.']))
                {
                    names.Add([.. name]);
                }
            }
        }
        finally
        {
            _ = Close(open);
        }

        return names;
    }

    private static bool IsText(byte[] name)
    {
        try
        {
            _ = Strict.GetCharCount(name);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static byte[] In(byte[] directory, byte[] name) => [.. directory, (byte)'/', .. name, 0];

    private static byte[] Terminated(byte[] path) => [.. path, 0];

    [DllImport("libc", EntryPoint = "opendir", SetLastError = true)]
    private static extern nint Open(byte[] path);

    [DllImport("libc", EntryPoint = "readdir", SetLastError = true)]
    private static extern nint Next(nint directory);

    [DllImport("libc", EntryPoint = "closedir", SetLastError = true)]
    private static extern int Close(nint directory);

    [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
    private static extern int Rename(byte[] from, byte[] to);

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int StatusOf(int directory, byte[] path, int flags, uint mask, [Out] byte[] status);
}
