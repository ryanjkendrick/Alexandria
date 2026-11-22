using System.Reflection;
using System.Reflection.Emit;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Catalogue;

/// <summary>Builds an in-memory assembly whose methods carry the catalogue attributes.</summary>
internal sealed class FakeAssembly
{
    private readonly List<(Type Attribute, string? CaseId, string[] Rules, string? Phase)> _methods = [];

    public FakeAssembly CaseFact(string caseId, string[] rules, string? phase = null) =>
        Add(typeof(CaseFactAttribute), caseId, rules, phase);

    public FakeAssembly CaseTheory(string caseId, string[] rules, string? phase = null) =>
        Add(typeof(CaseTheoryAttribute), caseId, rules, phase);

    public FakeAssembly RuleFact(params string[] rules) => Add(typeof(RuleFactAttribute), null, rules, null);

    public FakeAssembly RuleTheory(params string[] rules) => Add(typeof(RuleTheoryAttribute), null, rules, null);

    public Assembly Build()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName($"Fake{Guid.NewGuid():N}"), AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("Fake");
        var type = module.DefineType("FakeTests", TypeAttributes.Public | TypeAttributes.Class);

        for (var i = 0; i < _methods.Count; i++)
        {
            var (attribute, caseId, rules, phase) = _methods[i];
            var method = type.DefineMethod($"Test{i}", MethodAttributes.Public);
            method.GetILGenerator().Emit(OpCodes.Ret);

            var constructor = caseId is null
                ? attribute.GetConstructor([typeof(string[])])!
                : attribute.GetConstructor([typeof(string), typeof(string[])])!;
            object[] arguments = caseId is null ? [rules] : [caseId, rules];

            var builder = phase is null
                ? new CustomAttributeBuilder(constructor, arguments)
                : new CustomAttributeBuilder(
                    constructor, arguments, [attribute.GetProperty("Phase")!], [phase]);
            method.SetCustomAttribute(builder);
        }

        type.CreateType();
        return assembly;
    }

    private FakeAssembly Add(Type attribute, string? caseId, string[] rules, string? phase)
    {
        _methods.Add((attribute, caseId, rules, phase));
        return this;
    }
}
