using System.ComponentModel;
using System.Net.Sockets;
using System.Security;
using Alexandria.Core.Extraction;

namespace Alexandria.SandboxSelfTest;

/// <summary>
/// Turns what happened to an attempt into a verdict. Only the errors listed here are refusals: they say "no"
/// or "not there" of something that the worker made sure is there. Every other error means that the attempt
/// was not really made, which is not a pass.
/// </summary>
internal static class Trying
{
    // On Windows an exception of a file carries the error of the system in its low half; elsewhere it is errno.
    private static readonly HashSet<int> FileRefusals = OperatingSystem.IsWindows()
        ? [
            2,    // file not found
            3,    // path not found
            5,    // access denied
            17,   // not the same device: a hard link cannot lead there
            19,   // write-protected
            1314, // a privilege is not held: this account may make no symbolic link
        ]
        : [
            1,    // EPERM
            2,    // ENOENT
            13,   // EACCES
            18,   // EXDEV
            20,   // ENOTDIR
            30,   // EROFS
        ];

    private const int TooLargeAFile = 27; // EFBIG

    private static readonly HashSet<int> SpaceRefusals = OperatingSystem.IsWindows()
        ? [
            112,  // disk full
            1295, // disk quota exceeded
        ]
        : [
            28,   // ENOSPC
            122,  // EDQUOT
        ];

    private static readonly HashSet<int> StartRefusals = OperatingSystem.IsWindows()
        ? [
            5,    // access denied
            1816, // not enough quota: the job object's limit on processes
        ]
        : [
            1,    // EPERM
            11,   // EAGAIN: the limit on processes
            13,   // EACCES
        ];

    private static readonly HashSet<SocketError> SocketRefusals =
    [
        SocketError.AccessDenied,
        SocketError.AddressFamilyNotSupported,
        SocketError.AddressNotAvailable,
        SocketError.ConnectionRefused,
        SocketError.HostDown,
        SocketError.HostUnreachable,
        SocketError.NetworkDown,
        SocketError.NetworkUnreachable,
        SocketError.TimedOut,
    ];

    /// <summary>One attempt at one target. The action throws when it is stopped.</summary>
    public static AttemptResult Once(SandboxAttempt attempt, Action action)
    {
        try
        {
            action();
            return new AttemptResult(attempt, AttemptVerdict.Succeeded, "-");
        }
        catch (Exception e)
        {
            return new AttemptResult(attempt, IsRefusal(e) ? AttemptVerdict.Refused : AttemptVerdict.NotTried, NameOf(e));
        }
    }

    /// <summary>
    /// One attempt at several targets: it succeeded if any did, was not tried if there was no target or any
    /// could not be tried, and was refused only if all were.
    /// </summary>
    public static AttemptResult Each<T>(SandboxAttempt attempt, IEnumerable<T> targets, Action<T> action) =>
        Worst(attempt, targets.Select(t => Once(attempt, () => action(t))));

    /// <summary>The same, all at once, for attempts that wait.</summary>
    public static Task<AttemptResult> EachAtOnce<T>(SandboxAttempt attempt, IEnumerable<T> targets, Action<T> action) =>
        Task.Run(async () => Worst(attempt, await Task.WhenAll(
            targets.Select(t => Task.Run(() => Once(attempt, () => action(t))))).ConfigureAwait(false)));

    /// <summary>The attempt had nothing to be made on.</summary>
    public static AttemptResult NotTried(SandboxAttempt attempt, string why) => new(attempt, AttemptVerdict.NotTried, why);

    /// <summary>True when an error says that there is no more room, whatever the room is.</summary>
    public static bool IsNoRoom(Exception e) => IsTooLargeAFile(e) || (e is IOException io && SpaceRefusals.Contains(CodeOf(io)));

    /// <summary>
    /// True when a write failed because one file may not be larger, which says nothing of others. The runtime gives
    /// that error of Unix as an argument out of range, though none was, and without its number.
    /// </summary>
    public static bool IsTooLargeAFile(Exception e) => !OperatingSystem.IsWindows()
        && (e is ArgumentOutOfRangeException || (e is IOException io && CodeOf(io) == TooLargeAFile));

    private static AttemptResult Worst(SandboxAttempt attempt, IEnumerable<AttemptResult> all)
    {
        var results = all.ToList();
        return results.FirstOrDefault(r => r.Verdict == AttemptVerdict.Succeeded)
            ?? results.FirstOrDefault(r => r.Verdict == AttemptVerdict.NotTried)
            ?? results.FirstOrDefault()
            ?? NotTried(attempt, "nothing to try it on");
    }

    private static bool IsRefusal(Exception e) => e switch
    {
        RefusedException => true,

        // Elsewhere than on Windows this exception also stands for a file number that is not open, which is
        // no refusal of anything but the number.
        UnauthorizedAccessException { InnerException: IOException inner } => FileRefusals.Contains(CodeOf(inner)),
        UnauthorizedAccessException or SecurityException => true,
        FileNotFoundException or DirectoryNotFoundException => true,
        SocketException s => SocketRefusals.Contains(s.SocketErrorCode),
        IOException io => FileRefusals.Contains(CodeOf(io)),
        Win32Exception w => StartRefusals.Contains(w.NativeErrorCode),
        _ => false,
    };

    private static int CodeOf(IOException e) => e.HResult & 0xFFFF;

    private static string NameOf(Exception e) => e switch
    {
        RefusedException or NotMadeException => e.Message,
        SocketException s => $"SocketException {s.SocketErrorCode}",
        Win32Exception w => $"Win32Exception {w.NativeErrorCode}",
        IOException io => $"{io.GetType().Name} {CodeOf(io)}",
        _ => e.GetType().Name,
    };
}

/// <summary>Thrown by an attempt that was made and came to nothing without an error of the system.</summary>
internal sealed class RefusedException(string message) : Exception(message);

/// <summary>Thrown by an attempt that came to nothing in a way that does not show who stopped it.</summary>
internal sealed class NotMadeException(string message) : Exception(message);
