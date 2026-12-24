using Xunit;
using System.Reflection;

namespace Alexandria.Testing;

/// <summary>One test that names rules or a case, as found by <see cref="TestScanner"/>.</summary>
public sealed record DeclaredTest(string Location, string? CaseId, IReadOnlyList<string> Rules, string? Phase)
{
    /// <summary>The subject of a package the test is attached to, or null.</summary>
    public string? Subject { get; init; }

    /// <summary>The decisions of the log the test names, by number.</summary>
    public IReadOnlyList<string> Decisions { get; init; } = [];

    /// <summary>Whether the test is marked as asking the product alone (<see cref="ProductOnlyMark"/>).</summary>
    public bool ProductOnly { get; init; }

    /// <summary>The method xUnit runs, where the test was found by a scan.</summary>
    public MethodInfo? Method { get; init; }
}

/// <summary>Something wrong with a catalogue attribute that the scan itself can see.</summary>
public sealed record ScanProblem(FindingKind Kind, string Message);

/// <summary>What <see cref="TestScanner"/> found: the tests xUnit runs, and the attributes that are wrong.</summary>
public sealed record ScanResult(IReadOnlyList<DeclaredTest> Tests, IReadOnlyList<ScanProblem> Problems);

/// <summary>
/// Finds the tests of assemblies that name rules or a case, the way xUnit would run them: the public
/// methods, inherited ones included, of public, concrete, non-generic classes. A test that carries an
/// argument that skips it is a problem and is not counted.
/// </summary>
public static class TestScanner
{
    private static readonly HashSet<string> SkippingArguments =
    [
        "Skip", "SkipUnless", "SkipWhen", "SkipType", "SkipExceptions", "Explicit", "SkipTestWithoutData",
    ];

    private static readonly HashSet<string> SkippingDataArguments = ["Skip", "Explicit"];

    /// <summary>Every runnable method of the assemblies that carries a catalogue attribute.</summary>
    public static ScanResult Scan(IEnumerable<Assembly> assemblies)
    {
        var tests = new List<DeclaredTest>();
        var problems = new List<ScanProblem>();

        foreach (var assembly in assemblies)
        {
            var types = TypesOf(assembly);
            var exposed = new HashSet<(Module, int)>();
            var reported = new HashSet<(Module, int)>();

            foreach (var type in types.Where(IsRunnable))
            {
                const BindingFlags runnable = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static |
                    BindingFlags.FlattenHierarchy;
                foreach (var method in type.GetMethods(runnable))
                {
                    // xUnit looks attributes up through the chain of overrides, so an override that does
                    // not repeat the attribute is still run, and one that repeats it is run once.
                    var chain = OverrideChain(method);
                    var holder = chain.FirstOrDefault(HasCatalogueAttribute);
                    if (holder is null)
                    {
                        continue;
                    }

                    foreach (var link in chain.Where(HasCatalogueAttribute))
                    {
                        exposed.Add((link.Module, link.MetadataToken));
                    }

                    var key = (method.Module, method.MetadataToken);
                    var location = $"{type.FullName}.{method.Name}";
                    var broken = reported.Contains(key) || InspectAttributes(holder, chain, location, problems);
                    reported.Add(key);
                    if (broken)
                    {
                        continue;
                    }

                    tests.AddRange(holder.GetCustomAttributes(inherit: false).OfType<ICatalogueTest>()
                        .Select(a => new DeclaredTest(location, a.CaseId, a.Rules, a.Phase) { Subject = a.Subject, Decisions = a.Decisions, ProductOnly = a.ProductOnly, Method = method }));
                }
            }

            const BindingFlags every = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var type in types)
            {
                foreach (var method in type.GetMethods(every))
                {
                    if (!HasCatalogueAttribute(method) || exposed.Contains((method.Module, method.MetadataToken)))
                    {
                        continue;
                    }

                    problems.Add(new ScanProblem(
                        FindingKind.UnreachableTest,
                        $"{type.FullName}.{method.Name} carries a catalogue attribute but no public, concrete, " +
                        "non-generic class exposes it as a public method, so xUnit never runs it."));
                }
            }
        }

        return new ScanResult(tests, problems);
    }

    // The method and the methods it overrides, nearest first.
    private static List<MethodInfo> OverrideChain(MethodInfo method)
    {
        var chain = new List<MethodInfo> { method };
        if (!method.IsVirtual || (method.Attributes & MethodAttributes.NewSlot) != 0)
        {
            return chain;
        }

        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var parameters = method.GetParameters().Select(p => p.ParameterType).ToArray();
        for (var type = method.DeclaringType?.BaseType; type is not null; type = type.BaseType)
        {
            var next = type.GetMethod(method.Name, all, null, parameters, null);
            if (next is { IsVirtual: true })
            {
                chain.Add(next);
                if ((next.Attributes & MethodAttributes.NewSlot) != 0)
                {
                    break;
                }
            }
        }

        return chain;
    }

    private static bool IsRunnable(Type type) =>
        type.IsClass && type.IsVisible && !type.IsGenericTypeDefinition && (!type.IsAbstract || type.IsSealed);

    private static bool HasCatalogueAttribute(MethodInfo method) =>
        method.GetCustomAttributesData().Any(d => typeof(ICatalogueTest).IsAssignableFrom(d.AttributeType));

    // Returns true when the method must not count as a test. Reads attribute data, not attribute
    // properties, so that what the author wrote is what is checked.
    private static bool InspectAttributes(MethodInfo method, List<MethodInfo> chain, string location, List<ScanProblem> problems)
    {
        var broken = false;
        var catalogue = method.GetCustomAttributesData()
            .Where(d => typeof(ICatalogueTest).IsAssignableFrom(d.AttributeType)).ToList();
        var data = chain.SelectMany(m => m.GetCustomAttributesData()).ToList();
        var isTheory = catalogue.Any(d => typeof(TheoryAttribute).IsAssignableFrom(d.AttributeType));

        foreach (var attribute in catalogue)
        {
            foreach (var argument in attribute.NamedArguments.Where(a => SkippingArguments.Contains(a.MemberName)))
            {
                broken = true;
                problems.Add(new ScanProblem(
                    FindingKind.SkipDeclared,
                    $"{location} sets {argument.MemberName} on {attribute.AttributeType.Name}; only the pending list may skip a catalogue test."));
            }
        }

        foreach (var instance in method.GetCustomAttributes(inherit: false).OfType<ICatalogueTest>())
        {
            if (instance.Rules.Count == 0 && instance.Decisions.Count == 0)
            {
                broken = true;
                problems.Add(new ScanProblem(FindingKind.NoRules, instance.Subject is null ? $"{location} names no rules." : $"{location} names no rule and no decision."));
            }
        }

        if (isTheory)
        {
            foreach (var attribute in data.Where(d => !typeof(ICatalogueTest).IsAssignableFrom(d.AttributeType)))
            {
                foreach (var argument in attribute.NamedArguments.Where(a => SkippingDataArguments.Contains(a.MemberName)))
                {
                    broken = true;
                    problems.Add(new ScanProblem(
                        FindingKind.SkipDeclared,
                        $"{location} sets {argument.MemberName} on a {attribute.AttributeType.Name} data row; only the pending list may skip a catalogue test."));
                }
            }
        }

        return broken;
    }

    private static Type[] TypesOf(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            throw new CatalogueException(
                $"Cannot read the types of {assembly.GetName().Name}: " +
                string.Join("; ", exception.LoaderExceptions.Select(e => e?.Message)));
        }
    }
}
