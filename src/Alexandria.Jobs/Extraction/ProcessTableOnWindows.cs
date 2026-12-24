using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace Alexandria.Jobs.Extraction;

/// <content>Whom a process of Windows runs as.</content>
public sealed partial class SystemProcessTable
{
    private const uint QueryLimitedInformation = 0x1000;
    private const uint QueryToken = 0x0008;
    private const int ContainerInformation = 31;

    // A pointer, and the longest identifier there is, which it points to.
    private const int LargestAnswer = 128;

    [SupportedOSPlatform("windows")]
    private static string? ContainerOrUser(int id)
    {
        var process = Opened(OpenProcess(QueryLimitedInformation, false, id));
        nint token = 0;
        var answer = Marshal.AllocHGlobal(LargestAnswer);
        try
        {
            if (!OpenProcessToken(process, QueryToken, out token)
                || !GetTokenInformation(token, ContainerInformation, answer, LargestAnswer, out _))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            var container = Marshal.ReadIntPtr(answer);
            if (container != 0)
            {
                return new SecurityIdentifier(container).Value;
            }

            using var user = new WindowsIdentity(token);
            return user.User?.Value;
        }
        finally
        {
            Marshal.FreeHGlobal(answer);
            if (token != 0)
            {
                CloseHandle(token);
            }

            CloseHandle(process);
        }
    }

    private static nint Opened(nint handle) => handle != 0 ? handle : throw new Win32Exception(Marshal.GetLastPInvokeError());

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint process, uint access, out nint token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(nint token, int kind, nint answer, int length, out int needed);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
