using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

/// <summary>
/// Finds the callers of methods in compiled assemblies, by the type and member a person wrote: a call in a
/// lambda, a local function or the state machine of an async method belongs to the member that holds it.
/// </summary>
internal static class CallersOf
{
    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(c => c.Value);

    /// <summary>Every member of <paramref name="types"/> that calls, or takes a delegate of, a method that <paramref name="wanted"/> holds of.</summary>
    public static IReadOnlyList<(string Caller, string Called)> Find(IEnumerable<Type> types, Func<MethodBase, bool> wanted)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var found = new HashSet<(string, string)>();
        foreach (var type in types)
        {
            foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
            {
                foreach (var called in CalledBy(method).Where(wanted))
                {
                    found.Add((NameOf(method), $"{Plain(called.DeclaringType!).Name}.{called.Name}"));
                }
            }
        }

        return [.. found.OrderBy(f => f.Item1, StringComparer.Ordinal).ThenBy(f => f.Item2, StringComparer.Ordinal)];
    }

    private static IEnumerable<MethodBase> CalledBy(MethodBase method)
    {
        if (method.GetMethodBody()?.GetILAsByteArray() is not { } il)
        {
            yield break;
        }

        var typeArguments = method.DeclaringType is { IsGenericType: true } generic ? generic.GetGenericArguments() : null;
        var methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        for (var at = 0; at < il.Length;)
        {
            var value = (short)il[at++];
            if (value == 0xFE)
            {
                value = (short)(0xFE00 | il[at++]);
            }

            var code = Codes[value];
            if (code.OperandType == OperandType.InlineMethod)
            {
                yield return method.Module.ResolveMethod(BitConverter.ToInt32(il, at), typeArguments, methodArguments)!;
            }

            at += code.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, at)),
                _ => 4,
            };
        }
    }

    // The member a compiler-made type or method was made for stands between angle brackets in its name.
    private static string NameOf(MethodBase method)
    {
        var member = method.Name;
        var type = Plain(method.DeclaringType!);
        while (type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) && type.DeclaringType is { } outer)
        {
            member = Within(type.Name) ?? Within(member) ?? member;
            type = outer;
        }

        member = Within(member) ?? member;
        return $"{(type.FullName ?? type.Name)[((type.Namespace?.Length ?? -1) + 1)..]}.{member}";
    }

    private static string? Within(string name) =>
        name.StartsWith('<') && name.LastIndexOf('>') is > 1 and var end && name[1..end] is var inner && inner.Length > 0
            ? inner.Trim('<').Split('>')[0]
            : null;

    private static Type Plain(Type type) => type.IsConstructedGenericType ? type.GetGenericTypeDefinition() : type;
}
