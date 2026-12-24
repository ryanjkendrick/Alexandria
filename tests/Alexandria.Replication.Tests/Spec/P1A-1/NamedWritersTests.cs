using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Sites;
using Alexandria.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Goal 4 (decision 111): a local write to a replicated table goes through StampedWriter, and eight other
// writers are permitted, each by its rule. The compiled assemblies are read and every caller of a way to
// write a replicated table is compared, by type and member, with Architecture/named-writer-exceptions.txt.
// A caller that is not in the list fails, and so does a line that nothing matches. Making an apply context and
// applying a change's rule are ways to write too: a handler that does both writes the rule's rows and logs nothing.
//
// The assemblies this project does not reference are read by their metadata, which says which members of another
// assembly they name and not from where: one that names a way to write is found as a whole.
public sealed class NamedWritersTests
{
    private static readonly string List =
        Path.Combine(RepoLayout.Tests, "Alexandria.Replication.Tests", "Spec", "P1A-1", "Architecture", "named-writer-exceptions.txt");

    private static readonly Assembly[] Product = [typeof(ISiteWriter).Assembly, typeof(EfSiteStore).Assembly, typeof(SiteService).Assembly];

    [SubjectFact(Subjects.NamedWritersHeld, "D-1", "I-9", "I-3", "I-5", "G-5", "G-6", "G-8", "K-3", "P-1", "P-9", "111", ProductOnly = true)]
    public void Nothing_but_the_one_path_and_the_named_writers_writes_a_replicated_table()
    {
        IReadOnlyList<string> found = [.. Callers(Product.SelectMany(a => a.GetTypes())).Concat(OtherAssemblies().SelectMany(Named)).Order(StringComparer.Ordinal)];
        var permitted = Permitted();
        var differences = found.Except(permitted).Select(f => $"not permitted: {f}").Concat(permitted.Except(found).Select(p => $"nothing matches the line: {p}"));
        Assert.True(found.SequenceEqual(permitted), string.Join(Environment.NewLine, differences));
    }

    [SubjectFact(Subjects.NamedWritersHeld, "111", ProductOnly = true)]
    public void Every_line_of_the_list_gives_its_rule() =>
        Assert.All(Lines(), l => Assert.True(l.Split('|') is [_, var why] && why.Trim().Length > 0, $"No rule or decision: {l}"));

    // The proof: each planted handler writes a row and logs no change, by another way, and each is seen.
    [SubjectFact(Subjects.NamedWritersHeld, "111", ProductOnly = true)]
    public void A_handler_that_writes_a_row_and_logs_no_change_is_seen()
    {
        var planted = Callers(typeof(PlantedHandlers).GetNestedTypes(BindingFlags.NonPublic).Append(typeof(PlantedHandlers)));
        Assert.Equal(
            [
                "ApplyContext..ctor <- NamedWritersTests+PlantedHandlers.ByTheRuleOfAChangeItNeverLogs",
                "ApplyContext.Add <- NamedWritersTests+PlantedHandlers.ThroughTheContext",
                "ApplyContext.Replace <- NamedWritersTests+PlantedHandlers.InALambdaOfAnAsyncMethod",
                "ChangeRule.Apply <- NamedWritersTests+PlantedHandlers.ByTheRuleOfAChangeItNeverLogs",
                "DbContext.Add <- NamedWritersTests+PlantedHandlers.RoundTheStore",
                "ISequenceAllocator.Run <- NamedWritersTests+PlantedHandlers.InATransactionOfItsOwn",
                "ISiteWriter.Remove <- NamedWritersTests+PlantedHandlers.ByADelegate",
            ],
            planted);
        Assert.Empty(planted.Intersect(Permitted()));
    }

    // A call on the class that implements the port, which only its own assembly can make and so none planted here can.
    [SubjectFact(Subjects.NamedWritersHeld, "111", ProductOnly = true)]
    public void A_call_on_the_stores_own_writer_counts_as_one_on_the_port()
    {
        var writers = typeof(EfSiteStore).Assembly.GetTypes().Where(t => t.IsClass && typeof(ISiteWriter).IsAssignableFrom(t)).ToList();
        Assert.NotEmpty(writers);
        Assert.All(writers, w => Assert.Equal(
            ["ISiteWriter.Add", "ISiteWriter.Remove", "ISiteWriter.Replace", "ISiteWriter.Store"],
            w.GetMethods().Select(WayToWrite).OfType<string>().Distinct().Order(StringComparer.Ordinal)));
    }

    // The same of an assembly that is read by its metadata: this one, which names what the planted handlers use.
    [SubjectFact(Subjects.NamedWritersHeld, "111", ProductOnly = true)]
    public void An_assembly_that_is_not_referenced_and_names_a_way_to_write_is_seen()
    {
        var assembly = typeof(NamedWritersTests).Assembly;
        var named = Named(assembly.Location);
        Assert.All(
            new[] { "ApplyContext..ctor", "ApplyContext.Add", "ChangeRule.Apply", "DbContext.Add", "ISequenceAllocator.Run", "ISiteWriter.Remove" },
            way => Assert.Contains($"{way} <- {assembly.GetName().Name}", named));
        Assert.True(OtherAssemblies().Count >= 8, "The assemblies under src that this project does not reference were not found.");
    }

    /// <summary>The built assemblies of the projects under src that <see cref="Product"/> does not have.</summary>
    private static IReadOnlyList<string> OtherAssemblies()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var paths = Directory.EnumerateFiles(RepoLayout.Source, "*.csproj", SearchOption.AllDirectories)
            .Select(p => Path.GetFileNameWithoutExtension(p))
            .Except(Product.Select(a => a.GetName().Name))
            .Select(p => Path.Combine(RepoLayout.Source, p!, "bin", output.Parent!.Name, output.Name, p + ".dll"))
            .ToList();
        Assert.All(paths, p => Assert.True(File.Exists(p), $"{p} is not built; build the solution."));
        return paths;
    }

    /// <summary>The ways to write that an assembly names, each with the assembly's own name for its caller.</summary>
    private static IReadOnlyList<string> Named(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in reader.MemberReferences.Select(reader.GetMemberReference))
        {
            var parent = member.Parent;
            if (parent.Kind == HandleKind.TypeSpecification)
            {
                // A generic type, as DbSet of a row: its definition is the one type reference looked for.
                var signature = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)parent).Signature);
                if (signature.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
                {
                    continue;
                }

                signature.ReadCompressedInteger();
                parent = signature.ReadTypeHandle();
            }

            if (parent.Kind != HandleKind.TypeReference)
            {
                continue;
            }

            var reference = reader.GetTypeReference((TypeReferenceHandle)parent);
            var type = Types.FirstOrDefault(t => t.Name == reader.GetString(reference.Name) && t.Namespace == reader.GetString(reference.Namespace));
            if (type is not null && WayToWrite(type, reader.GetString(member.Name)) is { } way)
            {
                found.Add($"{way} <- {Path.GetFileNameWithoutExtension(path)}");
            }
        }

        return [.. found];
    }

    private static readonly Type[] Types =
    [
        typeof(ISiteWriter), typeof(ISequenceAllocator), typeof(ApplyContext), typeof(IRuleContext), typeof(ChangeRule), typeof(StampedWriter),
        typeof(DbContext), typeof(DbSet<>), typeof(SiteDbContext),
    ];

    private static IReadOnlyList<string> Callers(IEnumerable<Type> types) =>
    [
        .. CallersOf.Find(types.Where(t => !IsTheStore(t)), m => WayToWrite(m) is not null)
            .Select(f => $"{WayToWrite(f.Called)} <- {f.Caller}").Distinct().Order(StringComparer.Ordinal),
    ];

    // A method of a class that implements the port, or the allocator, is the port's own method it implements.
    private static string? WayToWrite(MethodBase method)
    {
        var type = method.DeclaringType!;
        foreach (var port in new[] { typeof(ISiteWriter), typeof(ISequenceAllocator) }.Where(p => type.IsClass && p.IsAssignableFrom(type)))
        {
            var map = type.GetInterfaceMap(port);
            var at = Array.FindIndex(map.TargetMethods, m => m.MetadataToken == method.MetadataToken && m.Module == method.Module);
            if (at >= 0)
            {
                return WayToWrite(port, map.InterfaceMethods[at].Name);
            }
        }

        return WayToWrite(type, method.Name);
    }

    private static string? WayToWrite(Type type, string method)
    {
        var isOne = type == typeof(ISiteWriter) ? method is "Add" or "Replace" or "Remove" or "Store"
            : type == typeof(ISequenceAllocator) ? method == "Run"
            : type == typeof(ApplyContext) || type == typeof(IRuleContext) ? method is ".ctor" or "Add" or "Replace" or "Remove" or "RemoveDerived"
            : typeof(ChangeRule).IsAssignableFrom(type) ? method == "Apply"
            : type == typeof(StampedWriter) ? method == "get_Context"

            // Round the port altogether.
            : IsOfTheContext(type) && method.Replace("Async", string.Empty, StringComparison.Ordinal)
                is "Add" or "AddRange" or "Update" or "UpdateRange" or "Remove" or "RemoveRange" or "Attach" or "AttachRange" or "Entry";
        return !isOne ? null : $"{(typeof(ChangeRule).IsAssignableFrom(type) ? typeof(ChangeRule) : type).Name}.{method}";
    }

    // The port's implementation and the context are what the calls above end in.
    private static bool IsTheStore(Type type) =>
        typeof(ISiteWriter).IsAssignableFrom(type) || typeof(DbContext).IsAssignableFrom(type) || (type.IsNested && IsTheStore(type.DeclaringType!));

    private static bool IsOfTheContext(Type type) =>
        typeof(DbContext).IsAssignableFrom(type) || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(DbSet<>));

    private static IEnumerable<string> Lines() => File.ReadAllLines(List).Where(l => l.Trim().Length > 0 && !l.StartsWith('#'));

    private static IReadOnlyList<string> Permitted() => [.. Lines().Select(l => l.Split('|')[0].Trim()).Order(StringComparer.Ordinal)];

    // Never run: only its compiled form is read.
    private static class PlantedHandlers
    {
        public static void ThroughTheContext(ApplyContext context, ReplicatedRow row) => context.Add(row);

        public static async Task InALambdaOfAnAsyncMethod(ApplyContext context, IEnumerable<ReplicatedRow> rows)
        {
            await Task.Yield();
            rows.ToList().ForEach(r => context.Replace(r));
        }

        public static Action<ReplicatedRow, RemovalCause, EntityRef?> ByADelegate(ISiteWriter writer) => writer.Remove;

        public static Task<bool> InATransactionOfItsOwn(ISequenceAllocator transactions, ISiteTransaction<bool> work) => transactions.Run(work, default);

        public static Task<ChangeDisposition> ByTheRuleOfAChangeItNeverLogs(ISiteWriter writer, SiteCounter counter, ChangeRule rule, ChangeEnvelope change) =>
            rule.Apply(new ApplyContext(writer, counter, default), change);

        public static EntityEntry RoundTheStore(SiteDbContext context, ReplicatedRow row) => context.Add((object)row);
    }
}
