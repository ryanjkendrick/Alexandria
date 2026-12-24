using System.Text.RegularExpressions;

namespace Alexandria.Core.Extraction;

/// <summary>
/// The file systems of Linux that a search for files does not enter: what the kernel makes up as it is asked holds
/// no file of anybody and has no end, and a file system of another machine or of a program may not answer.
/// </summary>
public static partial class MountTable
{
    private static readonly HashSet<string> Kinds = new(StringComparer.Ordinal)
    {
        "proc", "sysfs", "cgroup", "cgroup2", "devpts", "debugfs", "tracefs", "securityfs", "pstore", "bpf", "configfs", "binfmt_misc",
        "hugetlbfs", "mqueue", "efivarfs", "nsfs", "selinuxfs", "rpc_pipefs", "nfsd",
        "autofs", "nfs", "nfs4", "cifs", "smb3", "smbfs", "ncpfs", "afs", "coda", "ceph", "lustre", "glusterfs", "gfs2", "ocfs2", "beegfs", "gpfs",
        "9p", "virtiofs",
    };

    /// <summary>
    /// The mount points not to enter, of a table in the form of <c>/proc/self/mountinfo</c>. The root is never
    /// one of them.
    /// </summary>
    public static IEnumerable<string> NotToSearch(IEnumerable<string> mounts)
    {
        ArgumentNullException.ThrowIfNull(mounts);
        foreach (var mount in mounts)
        {
            // number parent device root POINT options optional... - KIND source options
            var fields = mount.Split(' ');
            var separator = Array.IndexOf(fields, "-");
            if (separator > 4 && separator + 1 < fields.Length && fields[4] != "/"
                && (Kinds.Contains(fields[separator + 1]) || fields[separator + 1].StartsWith("fuse", StringComparison.Ordinal)))
            {
                // A space and the like stand there as three octal digits.
                yield return Octal().Replace(fields[4], m => ((char)Convert.ToInt32(m.Value[1..], 8)).ToString());
            }
        }
    }

    [GeneratedRegex(@"\\[0-7]{3}")]
    private static partial Regex Octal();
}
