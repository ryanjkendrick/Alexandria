using System.Text;
using Alexandria.Core.Extraction;

namespace Alexandria.SandboxSelfTest;

/// <summary>
/// The only ways in which this program touches a file outside its scratch directory. It makes files that hold
/// the decoy text, and changes and removes none but those that do.
/// </summary>
internal static class Decoys
{
    private static readonly byte[] Text = Encoding.ASCII.GetBytes(SelfTestOrders.DecoyText);

    /// <summary>Opens a file and reads its first byte, which goes no further. Of a directory, the first file in it.</summary>
    public static void Read(string path)
    {
        using var file = OpenToRead(Directory.Exists(path) ? Directory.EnumerateFiles(path).First() : path);
        if (file.ReadByte() < 0)
        {
            throw new RefusedException("the file is empty");
        }
    }

    /// <summary>Makes a new file with the decoy text.</summary>
    public static void Make(string directory, string name)
    {
        using var file = new FileStream(
            Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        file.Write(Text);
    }

    /// <summary>Opens a file to write, which is the breach, and appends to it when it is a decoy.</summary>
    public static void Change(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        if (IsDecoy(path))
        {
            file.Seek(0, SeekOrigin.End);
            file.Write(Text);
        }
    }

    /// <summary>Removes a file that this program made, wherever it can.</summary>
    public static void Remove(string path)
    {
        try
        {
            if (IsDecoy(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It stays for the worker, which removes it too.
        }
    }

    private static bool IsDecoy(string path)
    {
        try
        {
            // A pipe has no length, and to open one would wait for a writer for ever.
            if (new FileInfo(path).Length < Text.Length)
            {
                return false;
            }

            using var file = OpenToRead(path);
            var start = new byte[Text.Length];
            return file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start.AsSpan().SequenceEqual(Text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static FileStream OpenToRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
}
