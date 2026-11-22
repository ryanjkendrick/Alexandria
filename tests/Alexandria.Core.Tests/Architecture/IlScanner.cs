using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>One use of a banned member: the assembly and outermost type that uses it, and what it uses.</summary>
internal sealed record BannedUse(string Assembly, string Type, string Member, string Method);

/// <summary>What a scan of one assembly found.</summary>
internal sealed record IlScan(string Assembly, string? EntryPointType, IReadOnlyList<BannedUse> Uses);

/// <summary>
/// Finds, in the compiled IL of an assembly, every call of a member that reaches the wall clock, a
/// stopwatch or tick count, a new identifier, a random source, or a timer that bypasses an injected
/// <c>TimeProvider</c>. The IL is read directly (System.Reflection.Metadata), so no way of writing the
/// call in C# hides it: <c>using static</c>, aliases, line breaks, target-typed <c>new()</c>, method
/// groups, lambdas, async methods and local functions all compile to the same instructions, and Razor
/// files are scanned as the C# they compile to. A use is attributed to the outermost type that holds
/// the method, so the closures and state machines the compiler generates count as their owner.
/// </summary>
internal static class IlScanner
{
    private const string TimeProvider = "System.TimeProvider";

    private sealed record Rule(string Type, string Member, Func<IReadOnlyList<string>, bool>? Applies = null);

    private static readonly Rule[] Banned =
    [
        new("System.DateTime", "get_Now"),
        new("System.DateTime", "get_UtcNow"),
        new("System.DateTime", "get_Today"),
        new("System.DateTimeOffset", "get_Now"),
        new("System.DateTimeOffset", "get_UtcNow"),
        new("System.Diagnostics.Stopwatch", "*"),
        new("System.Environment", "get_TickCount"),
        new("System.Environment", "get_TickCount64"),
        new("System.Guid", "NewGuid"),
        new("System.Guid", "CreateVersion7"),
        new("System.Random", ".ctor"),
        new("System.Random", "get_Shared"),
        new("System.Security.Cryptography.RandomNumberGenerator", "*"),
        new("System.IO.Path", "GetRandomFileName"),
        new("System.IO.Path", "GetTempFileName"),
        new(TimeProvider, "get_System"),
        new("System.Threading.Thread", "Sleep"),
        new("System.Threading.Tasks.Task", "Delay", p => !p.Contains(TimeProvider)),
        new("System.Threading.PeriodicTimer", ".ctor", p => !p.Contains(TimeProvider)),
        new("System.Threading.Timer", ".ctor"),
        new("System.Timers.Timer", ".ctor"),
        new("System.Threading.CancellationTokenSource", ".ctor",
            p => !p.Contains(TimeProvider) && p.Any(t => t is "System.Int32" or "System.TimeSpan")),
        new("System.Threading.CancellationTokenSource", "CancelAfter"),
    ];

    private static readonly Dictionary<ushort, OperandType> Operands = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.FieldType == typeof(OpCode))
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => (ushort)o.Value, o => o.OperandType);

    /// <summary>Scans the assembly file at <paramref name="path"/>.</summary>
    public static IlScan Scan(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var assembly = reader.GetString(reader.GetAssemblyDefinition().Name);
        var uses = new List<BannedUse>();

        foreach (var typeHandle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(typeHandle);
            var owner = OutermostName(reader, typeHandle);
            foreach (var methodHandle in type.GetMethods())
            {
                var method = reader.GetMethodDefinition(methodHandle);
                if (method.RelativeVirtualAddress == 0)
                {
                    continue;
                }

                var body = pe.GetMethodBody(method.RelativeVirtualAddress);
                var methodName = $"{TypeName(reader, typeHandle)}.{reader.GetString(method.Name)}";
                foreach (var token in MethodTokens(body.GetILReader()))
                {
                    var target = Resolve(reader, MetadataTokens.EntityHandle(token));
                    if (target is { } call && Matches(call.Type, call.Member, call.Parameters))
                    {
                        uses.Add(new BannedUse(assembly, owner, $"{call.Type}::{call.Member}", methodName));
                    }
                }
            }
        }

        return new IlScan(assembly, EntryPointType(pe, reader), uses);
    }

    private static bool Matches(string type, string member, IReadOnlyList<string> parameters) =>
        Banned.Any(r => r.Type == type
            && (r.Member == "*" || r.Member == member)
            && (r.Applies is null || r.Applies(parameters)));

    private static string? EntryPointType(PEReader pe, MetadataReader reader)
    {
        var header = pe.PEHeaders.CorHeader;
        if (header is null || header.Flags.HasFlag(CorFlags.NativeEntryPoint) || header.EntryPointTokenOrRelativeVirtualAddress == 0)
        {
            return null;
        }

        var handle = MetadataTokens.EntityHandle(header.EntryPointTokenOrRelativeVirtualAddress);
        return handle.Kind == HandleKind.MethodDefinition
            ? OutermostName(reader, reader.GetMethodDefinition((MethodDefinitionHandle)handle).GetDeclaringType())
            : null;
    }

    // The metadata tokens of every method an instruction names: call, callvirt, newobj, ldftn and
    // ldvirtftn, and ldtoken when it names a method.
    private static IEnumerable<int> MethodTokens(BlobReader il)
    {
        var tokens = new List<int>();
        while (il.RemainingBytes > 0)
        {
            var first = il.ReadByte();
            var code = first == 0xFE ? (ushort)(0xFE00 | il.ReadByte()) : first;
            switch (Operands[code])
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    il.Offset += 1;
                    break;
                case OperandType.InlineVar:
                    il.Offset += 2;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    il.Offset += 8;
                    break;
                case OperandType.ShortInlineR:
                    il.Offset += 4;
                    break;
                case OperandType.InlineSwitch:
                    il.Offset += 4 * il.ReadInt32();
                    break;
                case OperandType.InlineMethod:
                case OperandType.InlineTok:
                    tokens.Add(il.ReadInt32());
                    break;
                default:
                    il.Offset += 4;
                    break;
            }
        }

        return tokens;
    }

    private static (string Type, string Member, IReadOnlyList<string> Parameters)? Resolve(MetadataReader reader, EntityHandle handle)
    {
        switch (handle.Kind)
        {
            case HandleKind.MethodSpecification:
                return Resolve(reader, reader.GetMethodSpecification((MethodSpecificationHandle)handle).Method);

            case HandleKind.MemberReference:
                var member = reader.GetMemberReference((MemberReferenceHandle)handle);
                if (member.GetKind() != MemberReferenceKind.Method || member.Parent.Kind != HandleKind.TypeReference)
                {
                    return null;
                }

                var parameters = member.DecodeMethodSignature(SignatureNames.Instance, null).ParameterTypes;
                return (TypeName(reader, (TypeReferenceHandle)member.Parent), reader.GetString(member.Name), parameters);

            default:
                return null;
        }
    }

    private static string OutermostName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var declaring = reader.GetTypeDefinition(handle).GetDeclaringType();
        return declaring.IsNil ? TypeName(reader, handle) : OutermostName(reader, declaring);
    }

    private static string TypeName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        var declaring = type.GetDeclaringType();
        var name = reader.GetString(type.Name);
        return declaring.IsNil
            ? Join(reader.GetString(type.Namespace), name)
            : $"{TypeName(reader, declaring)}+{name}";
    }

    private static string TypeName(MetadataReader reader, TypeReferenceHandle handle)
    {
        var type = reader.GetTypeReference(handle);
        var name = reader.GetString(type.Name);
        return type.ResolutionScope.Kind == HandleKind.TypeReference
            ? $"{TypeName(reader, (TypeReferenceHandle)type.ResolutionScope)}+{name}"
            : Join(reader.GetString(type.Namespace), name);
    }

    private static string Join(string ns, string name) => ns.Length == 0 ? name : $"{ns}.{name}";

    // Names the types of a method signature, so that overloads can be told apart.
    private sealed class SignatureNames : ISignatureTypeProvider<string, object?>
    {
        public static readonly SignatureNames Instance = new();

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => $"System.{typeCode}";

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
            TypeName(reader, handle);

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) =>
            TypeName(reader, handle);

        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[" + new string(',', shape.Rank - 1) + "]";

        public string GetByReferenceType(string elementType) => elementType + "&";

        public string GetPointerType(string elementType) => elementType + "*";

        public string GetPinnedType(string elementType) => elementType;

        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;

        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) =>
            $"{genericType}<{string.Join(",", typeArguments)}>";

        public string GetGenericMethodParameter(object? genericContext, int index) => $"!!{index}";

        public string GetGenericTypeParameter(object? genericContext, int index) => $"!{index}";

        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
    }
}
