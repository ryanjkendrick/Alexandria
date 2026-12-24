using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>One way in which a type starts a process: a member it calls, or a function of the system it imports.</summary>
internal sealed record ProcessStart(string Assembly, string Type, string Member);

/// <summary>
/// Finds in compiled assemblies whatever starts a process, and whatever runs a job in a sandbox, so that the
/// extraction child of ADR-0015 is started in one way only.
/// </summary>
/// <remarks>
/// Known gaps, which review must cover: a call made by reflection; a function of the system looked up by name while
/// the program runs, or called through a pointer; an object of COM, the management interface (WMI), the service
/// manager and the task scheduler, which start a program for whoever asks; a unit of systemd started over D-Bus,
/// which is a message on a socket and nothing else; a script engine; and what a library starts by itself. A function
/// imported by its number has no name to go by, so any such import is found, whatever it does.
/// </remarks>
internal static class ProcessStarts
{
    /// <summary>The interface that is the one way to a child.</summary>
    public const string Sandbox = "Alexandria.Core.Extraction.IExtractionSandbox";

    /// <summary>The two types that may ask a sandbox to run a job: the gate, and the self-test that opens it.</summary>
    public static readonly IReadOnlySet<string> MayRunJobs = new HashSet<string>
    {
        "Alexandria.Jobs.Extraction.ExtractionGate",
        "Alexandria.Jobs.Extraction.SandboxSelfTest",
    };

    private static readonly string[] ProcessTypes = ["System.Diagnostics.Process", "Microsoft.Win32.SafeHandles.SafeProcessHandle"];

    // By their beginnings, which covers the variants for narrow and wide text and for other users. The C library of
    // Windows puts an underscore before its own, which is not looked at.
    private static readonly string[] SystemFunctions =
    [
        "CreateProcess", "NtCreateUserProcess", "NtCreateProcess", "ZwCreateUserProcess", "ZwCreateProcess", "RtlCreateUserProcess",
        "ShellExecute", "WinExec", "LoadModule",
        "fork", "vfork", "clone", "exec", "fexecve", "posix_spawn", "pidfd_spawn", "system", "popen", "syscall", "unshare", "wordexp",
        "spawn", "wspawn", "wexec", "wsystem", "wpopen",
    ];

    /// <summary>Every use in the assembly of something that starts a process.</summary>
    public static IReadOnlyList<ProcessStart> In(string path)
    {
        var calls = IlScanner.CallSites(path, StartsProcess)
            .Select(c => new ProcessStart(c.Assembly, c.Type, $"{c.Declaring}::{c.Member}"));
        return [.. calls.Concat(Imports(path)).Distinct()];
    }

    /// <summary>
    /// The types of the assemblies that are sandboxes: they implement the interface themselves or derive from
    /// a type that does, in whichever of the assemblies that lies. Interfaces that extend it count too.
    /// </summary>
    public static IReadOnlySet<string> SandboxesIn(IEnumerable<string> paths)
    {
        var parents = paths.SelectMany(ParentsIn).ToList();
        var sandboxes = new HashSet<string> { Sandbox };
        while (parents.FindAll(p => sandboxes.Contains(p.Parent) && !sandboxes.Contains(p.Type)) is { Count: > 0 } more)
        {
            sandboxes.UnionWith(more.Select(m => m.Type));
        }

        sandboxes.Remove(Sandbox);
        return sandboxes;
    }

    /// <summary>
    /// Every call that runs a job in a sandbox, through the interface or on one of <paramref name="sandboxes"/>
    /// directly, by a type that may not.
    /// </summary>
    public static IReadOnlyList<CallSite> JobsRunElsewhere(string path, IReadOnlySet<string> sandboxes) =>
        [.. IlScanner.CallSites(path, (type, member) => member.EndsWith("RunAsync", StringComparison.Ordinal) && (type == Sandbox || sandboxes.Any(s => WithoutArity(s) == WithoutArity(type))))
            .Where(c => !IsOrLiesIn(c.Type, MayRunJobs))];

    /// <summary>True when the type is one of these, or is nested in one.</summary>
    public static bool IsOrLiesIn(string type, IReadOnlySet<string> types) => types.Contains(type.Split('+')[0]) || types.Contains(type);

    private static bool StartsProcess(string type, string member) =>
        (ProcessTypes.Contains(type) && (member.StartsWith("Start", StringComparison.Ordinal) || member.StartsWith("Run", StringComparison.Ordinal)))
        || (type == "System.Diagnostics.ProcessStartInfo" && member == ".ctor")
        || (type == "Microsoft.VisualBasic.Interaction" && member == "Shell");

    /// <summary>What each type of the assembly derives from and implements, by name.</summary>
    private static List<(string Type, string Parent)> ParentsIn(string path)
    {
        using var pe = new PEReader(File.OpenRead(path));
        var reader = pe.GetMetadataReader();
        var found = new List<(string, string)>();
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            var parents = type.GetInterfaceImplementations().Select(i => reader.GetInterfaceImplementation(i).Interface).Append(type.BaseType);
            found.AddRange(parents.Where(p => !p.IsNil).Select(p => (NameOf(reader, handle), NameOf(reader, p))));
        }

        return found;
    }

    private static List<ProcessStart> Imports(string path)
    {
        using var pe = new PEReader(File.OpenRead(path));
        var reader = pe.GetMetadataReader();
        var assembly = reader.GetString(reader.GetAssemblyDefinition().Name);
        var found = new List<ProcessStart>();
        foreach (var handle in reader.TypeDefinitions)
        {
            foreach (var method in reader.GetTypeDefinition(handle).GetMethods().Select(reader.GetMethodDefinition))
            {
                if (!method.Attributes.HasFlag(MethodAttributes.PinvokeImpl))
                {
                    continue;
                }

                var name = reader.GetString(method.GetImport().Name);
                if (name.StartsWith('#') || SystemFunctions.Any(f => name.TrimStart('_').StartsWith(f, StringComparison.Ordinal)))
                {
                    found.Add(new ProcessStart(assembly, NameOf(reader, handle), $"import::{name}"));
                }
            }
        }

        return found;
    }

    private static string NameOf(MetadataReader reader, EntityHandle handle) => handle.Kind switch
    {
        HandleKind.TypeReference => IlScanner.TypeName(reader, (TypeReferenceHandle)handle),
        HandleKind.TypeDefinition => IlScanner.TypeName(reader, (TypeDefinitionHandle)handle),

        // A generic type with its arguments, by the name of the type itself.
        HandleKind.TypeSpecification => reader.GetTypeSpecification((TypeSpecificationHandle)handle)
            .DecodeSignature(IlScanner.SignatureNames.Instance, null).Split('<')[0],
        _ => string.Empty,
    };

    // The scan of calls names a generic type without the number of its arguments.
    private static string WithoutArity(string type) => type.Split('`')[0];
}
