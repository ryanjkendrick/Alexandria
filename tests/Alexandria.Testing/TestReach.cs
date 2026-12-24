using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace Alexandria.Testing;

/// <summary>
/// Whether a test reaches a member of a certain kind, read from the compiled code: from the test's method and
/// its class's constructor through every method of the test's own assembly that is called, or that a delegate is
/// taken of, on the way. An async method and an iterator are followed into their state machines, a type into its
/// static constructor, and a type that is constructed into the methods it overrides or implements an interface
/// with, since those may be called through the base. Code of other assemblies is not followed: a member of one is
/// judged where it is named. What is reached by reflection alone, or named by a data attribute, is not seen.
/// </summary>
public static class TestReach
{
    private const BindingFlags Declared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(c => c.Value);

    /// <summary>The first member <paramref name="wanted"/> holds of that the test reaches, with the method that names it, or null.</summary>
    public static string? Find(MethodInfo test, Func<MemberInfo, bool> wanted)
    {
        ArgumentNullException.ThrowIfNull(test);
        ArgumentNullException.ThrowIfNull(wanted);
        var assembly = test.Module.Assembly;
        var seen = new HashSet<(Module, int)>();
        var waiting = new Queue<MethodBase>();
        Add(test);
        foreach (var constructor in (test.ReflectedType ?? test.DeclaringType!).GetConstructors(Declared))
        {
            Add(constructor);
        }

        while (waiting.TryDequeue(out var method))
        {
            if (method.GetCustomAttribute<StateMachineAttribute>() is { } machine)
            {
                AddAll(machine.StateMachineType, _ => true);
            }

            foreach (var (member, constructs) in NamedBy(method))
            {
                if (wanted(member))
                {
                    return $"{(member is Type ? member : $"{member.DeclaringType}.{member.Name}")}, named by {method.DeclaringType}.{method.Name}";
                }

                switch (member)
                {
                    case MethodBase called:
                        Add(called);
                        if (constructs)
                        {
                            for (var type = called.DeclaringType; type is not null && type.Assembly == assembly; type = type.BaseType)
                            {
                                AddAll(type, m => m.IsVirtual);
                            }
                        }

                        break;
                    case FieldInfo { IsStatic: true, DeclaringType: { } owner }:
                        AddAll(owner, m => m is ConstructorInfo { IsStatic: true });
                        break;
                }
            }
        }

        return null;

        void Add(MethodBase method)
        {
            if (method.Module.Assembly == assembly && seen.Add((method.Module, method.MetadataToken)))
            {
                waiting.Enqueue(method.Module.ResolveMethod(method.MetadataToken, Arguments(method.DeclaringType), null) ?? method);
                AddAll(method.DeclaringType!, m => m is ConstructorInfo { IsStatic: true });
            }
        }

        void AddAll(Type type, Func<MethodBase, bool> which)
        {
            foreach (var method in type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared)).Where(which))
            {
                Add(method);
            }
        }
    }

    private static Type[]? Arguments(Type? type) => type is { IsGenericType: true } ? type.GetGenericArguments() : null;

    // Every member an instruction of the method names, the type arguments of a generic one included, and whether
    // the instruction constructs an object with it.
    private static IEnumerable<(MemberInfo Member, bool Constructs)> NamedBy(MethodBase method)
    {
        if (method.GetMethodBody()?.GetILAsByteArray() is not { } il)
        {
            yield break;
        }

        var typeArguments = Arguments(method.DeclaringType);
        var methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        for (var at = 0; at < il.Length;)
        {
            var value = (short)il[at++];
            if (value == 0xFE)
            {
                value = (short)(0xFE00 | il[at++]);
            }

            var code = Codes[value];
            if (code.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineType or OperandType.InlineTok
                && method.Module.ResolveMember(BitConverter.ToInt32(il, at), typeArguments, methodArguments) is { } member)
            {
                yield return (member, code == OpCodes.Newobj);
                if (member is MethodInfo { IsGenericMethod: true } generic)
                {
                    foreach (var argument in generic.GetGenericArguments().Where(a => !a.IsGenericParameter))
                    {
                        yield return (argument, false);
                    }
                }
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
}
