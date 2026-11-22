using Xunit;
using System.Reflection;

namespace Alexandria.Testing;

/// <summary>One test that names rules or a case, as found by <see cref="TestScanner"/>.</summary>
public sealed record DeclaredTest(string Location, string? CaseId, IReadOnlyList<string> Rules, string? Phase);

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
                    var attributes = method.GetCustomAttributes(inherit: false).OfType<ICatalogueTest>().ToList();
                    if (attributes.Count == 0)
                    {
                        continue;
                    }

                    var key = (method.Module, method.MetadataToken);
                    exposed.Add(key);
                    var location = $"{type.FullName}.{method.Name}";
                    var broken = reported.Contains(key) || InspectAttributes(method, location, problems);
                    reported.Add(key);
                    if (broken)
                    {
                        continue;
                    }

                    tests.AddRange(attributes.Select(a => new DeclaredTest(location, a.CaseId, a.Rules, a.Phase)));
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

    private static bool IsRunnable(Type type) =>
        type.IsClass && type.IsVisible && !type.IsGenericTypeDefinition && (!type.IsAbstract || type.IsSealed);

    private static bool HasCatalogueAttribute(MethodInfo method) =>
        method.GetCustomAttributesData().Any(d => typeof(ICatalogueTest).IsAssignableFrom(d.AttributeType));

    // Returns true when the method must not count as a test. Reads attribute data, not attribute
    // properties, so that what the author wrote is what is checked.
    private static bool InspectAttributes(MethodInfo method, string location, List<ScanProblem> problems)
    {
        var broken = false;
        var data = method.GetCustomAttributesData();
        var catalogue = data.Where(d => typeof(ICatalogueTest).IsAssignableFrom(d.AttributeType)).ToList();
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
            if (instance.Rules.Count == 0)
            {
                broken = true;
                problems.Add(new ScanProblem(FindingKind.NoRules, $"{location} names no rules."));
            }
        }

        if (isTheory)
        {
            foreach (var attribute in data.Except(catalogue))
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
