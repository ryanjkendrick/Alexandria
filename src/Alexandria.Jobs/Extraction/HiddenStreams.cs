using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Alexandria.Jobs.Extraction;

/// <summary>
/// The streams that a file or a directory of Windows can have besides its content. They take room, and neither
/// a listing nor the size of the file shows them.
/// </summary>
internal static class HiddenStreams
{
    private const string Content = "::$DATA";
    private const nint None = -1;

    // Not there any more; no more streams; and a file system that has none.
    private static readonly int[] Nothing = [2, 3, 38, 87];

    /// <summary>How many bytes there are in all such streams of a path; none elsewhere than on Windows.</summary>
    /// <exception cref="IOException">They cannot be counted.</exception>
    public static long BytesOf(string path) => OperatingSystem.IsWindows() ? Count(path) : 0;

    [SupportedOSPlatform("windows")]
    private static long Count(string path)
    {
        var found = FindFirstStreamW(path, 0, out var stream, 0);
        if (found == None)
        {
            ThrowUnlessNothing();
            return 0;
        }

        try
        {
            long bytes = 0;
            do
            {
                bytes += stream.Name == Content ? 0 : stream.Size;
            }
            while (FindNextStreamW(found, out stream));

            ThrowUnlessNothing();
            return bytes;
        }
        finally
        {
            FindClose(found);
        }
    }

    private static void ThrowUnlessNothing()
    {
        var error = Marshal.GetLastPInvokeError();
        if (!Nothing.Contains(error))
        {
            throw new IOException("The streams of a file cannot be counted.", new Win32Exception(error));
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint FindFirstStreamW(string path, int level, out StreamData stream, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindNextStreamW(nint found, out StreamData stream);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(nint found);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StreamData
    {
        public long Size;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)]
        public string Name;
    }
}
