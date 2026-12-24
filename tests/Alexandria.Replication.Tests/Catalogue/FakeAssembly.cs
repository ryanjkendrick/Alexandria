using System.Reflection;
using System.Reflection.Emit;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Catalogue;

/// <summary>Where a made-up test method lives.</summary>
public enum Host
{
    /// <summary>A public, concrete class: xUnit runs the method.</summary>
    Concrete,

    /// <summary>An abstract class with no subclass: xUnit never runs the method.</summary>
    Abstract,

    /// <summary>An abstract class whose method a concrete subclass inherits: xUnit runs it.</summary>
    InheritedByConcrete,

    /// <summary>An abstract base with a virtual method; a concrete subclass overrides it without the attribute.</summary>
    OverriddenWithoutAttribute,

    /// <summary>An abstract base with a virtual method; a concrete subclass overrides it and repeats the attribute.</summary>
    OverriddenWithAttribute,

    /// <summary>An open generic class: xUnit never runs the method.</summary>
    OpenGeneric,

    /// <summary>A class that is not public: xUnit never runs the method.</summary>
    NonPublic,
}

/// <summary>Builds an in-memory assembly whose methods carry the catalogue attributes.</summary>
public sealed class FakeAssembly
{
    private readonly List<Spec> _methods = [];

    public FakeAssembly CaseFact(
        string caseId, string[] rules, string? phase = null, Host host = Host.Concrete, params (string Name, object Value)[] named) =>
        Add(new Spec(typeof(CaseFactAttribute), caseId, rules, phase, host, named, false));

    public FakeAssembly CaseTheory(
        string caseId, string[] rules, string? phase = null, Host host = Host.Concrete, bool skippedDataRow = false, params (string Name, object Value)[] named) =>
        Add(new Spec(typeof(CaseTheoryAttribute), caseId, rules, phase, host, named, skippedDataRow));

    public FakeAssembly RuleFact(params string[] rules) =>
        Add(new Spec(typeof(RuleFactAttribute), null, rules, null, Host.Concrete, [], false));

    public FakeAssembly RuleTheory(params string[] rules) =>
        Add(new Spec(typeof(RuleTheoryAttribute), null, rules, null, Host.Concrete, [], false));

    public FakeAssembly SubjectFact(string subject, string[] holds, params (string Name, object Value)[] named) =>
        Add(new Spec(typeof(SubjectFactAttribute), subject, holds, null, Host.Concrete, named, false));

    public Assembly Build()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName($"Fake{Guid.NewGuid():N}"), AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("Fake");
        var derived = new List<TypeBuilder>();
        var bases = new List<TypeBuilder>();

        for (var i = 0; i < _methods.Count; i++)
        {
            var spec = _methods[i];
            var visibility = spec.Host == Host.NonPublic ? TypeAttributes.NotPublic : TypeAttributes.Public;
            var overridden = spec.Host is Host.OverriddenWithoutAttribute or Host.OverriddenWithAttribute;
            var abstractness = spec.Host is Host.Abstract or Host.InheritedByConcrete || overridden ? TypeAttributes.Abstract : 0;
            var type = module.DefineType($"FakeTests{i}", visibility | TypeAttributes.Class | abstractness);
            if (spec.Host == Host.OpenGeneric)
            {
                type.DefineGenericParameters("T");
            }

            var method = type.DefineMethod(
                $"Test{i}",
                overridden ? MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.NewSlot : MethodAttributes.Public);
            method.GetILGenerator().Emit(OpCodes.Ret);
            method.SetCustomAttribute(Attribute(spec));
            if (spec.SkippedDataRow)
            {
                var data = typeof(InlineDataAttribute);
                method.SetCustomAttribute(new CustomAttributeBuilder(
                    data.GetConstructor([typeof(object[])])!,
                    [new object[] { 1 }],
                    [data.GetProperty("Skip")!],
                    ["not today"]));
            }

            bases.Add(type);
            if (spec.Host == Host.InheritedByConcrete)
            {
                derived.Add(module.DefineType($"FakeDerived{i}", TypeAttributes.Public | TypeAttributes.Class, type));
            }

            if (overridden)
            {
                var subclass = module.DefineType($"FakeDerived{i}", TypeAttributes.Public | TypeAttributes.Class, type);
                var over = subclass.DefineMethod($"Test{i}", MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig);
                over.GetILGenerator().Emit(OpCodes.Ret);
                if (spec.Host == Host.OverriddenWithAttribute)
                {
                    over.SetCustomAttribute(Attribute(spec));
                }

                derived.Add(subclass);
            }
        }

        foreach (var type in bases.Concat(derived))
        {
            type.CreateType();
        }

        return assembly;
    }

    private static CustomAttributeBuilder Attribute(Spec spec)
    {
        var type = spec.Attribute;
        var constructor = spec.CaseId is null
            ? type.GetConstructor([typeof(string[])])!
            : type.GetConstructor([typeof(string), typeof(string[])])!;
        object[] arguments = spec.CaseId is null ? [spec.Rules] : [spec.CaseId, spec.Rules];

        var properties = new List<PropertyInfo>();
        var values = new List<object>();
        if (spec.Phase is not null)
        {
            properties.Add(type.GetProperty("Phase")!);
            values.Add(spec.Phase);
        }

        foreach (var (name, value) in spec.Named)
        {
            properties.Add(type.GetProperty(name)!);
            values.Add(value);
        }

        return new CustomAttributeBuilder(constructor, arguments, [.. properties], [.. values]);
    }

    private FakeAssembly Add(Spec spec)
    {
        _methods.Add(spec);
        return this;
    }

    private sealed record Spec(
        Type Attribute,
        string? CaseId,
        string[] Rules,
        string? Phase,
        Host Host,
        (string Name, object Value)[] Named,
        bool SkippedDataRow);
}
