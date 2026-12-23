using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>One use of a banned member: the assembly and type that uses it, and what it uses.</summary>
internal sealed record BannedUse(string Assembly, string Type, string Member, string Method);

/// <summary>What a scan of one assembly found.</summary>
internal sealed record IlScan(string Assembly, string? EntryPointType, IReadOnlyList<BannedUse> Uses);

/// <summary>
/// Finds, in the compiled IL of an assembly, every call of a member that reaches the wall clock, a
/// stopwatch or tick count, a new identifier, a random source, or a timer or wait that bypasses an
/// injected <c>TimeProvider</c>, and every string literal that names a database-side clock or identifier
/// function. The IL is read directly (System.Reflection.Metadata), so no way of writing the call in C#
/// hides it: <c>using static</c>, aliases, line breaks, target-typed <c>new()</c>, method groups,
/// lambdas, async methods and local functions all compile to the same instructions, and Razor files are
/// scanned as the C# they compile to.
/// </summary>
/// <remarks>
/// A use is attributed to the nearest type the author declared: the closures and state machines the
/// compiler generates (names starting with an angle bracket) count as the type that holds them, while a
/// nested type the author wrote is its own type (<c>Outer+Inner</c>).
///
/// Knowingly out of scope: reflection by name (<c>Type.GetType("System.Random")</c>, <c>GetMethod</c>),
/// P/Invoke, the internals of libraries (for example <c>HttpClient.Timeout</c>, caches without an
/// injected clock, host-level timers), code compiled only in a configuration other than the one under
/// test, and code that runs in the database (a stored function, a column default, a trigger).
/// </remarks>
internal static partial class IlScanner
{
    private const string TimeProvider = "System.TimeProvider";
    private const string TypeUse = "<type>";

    private sealed record Rule(string Type, string Member, Func<IReadOnlyList<string>, bool>? Applies = null);

    private static bool HasTimeout(IReadOnlyList<string> p) => p.Any(t => t is "System.Int32" or "System.TimeSpan");

    private static bool HasTimeoutAndNoProvider(IReadOnlyList<string> p) => HasTimeout(p) && !p.Contains(TimeProvider);

    /// <summary>
    /// The banned members. <c>*</c> matches any member of the type; a predicate narrows a rule to the
    /// overloads whose parameter types it accepts. Types the receiver derives from are listed by their
    /// own names, because the compiler names the type of the expression, not the declaring base.
    /// </summary>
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
        new("System.Threading.Thread", "Join", HasTimeout),
        new("System.Threading.Tasks.Task", "Delay", p => !p.Contains(TimeProvider)),
        new("System.Threading.Tasks.Task", "WaitAsync", HasTimeoutAndNoProvider),
        new("System.Threading.Tasks.Task", "Wait", HasTimeout),
        new("System.Threading.Tasks.Task", "WaitAll", HasTimeout),
        new("System.Threading.Tasks.Task", "WaitAny", HasTimeout),
        new("System.Threading.PeriodicTimer", ".ctor", p => !p.Contains(TimeProvider)),
        new("System.Threading.Timer", ".ctor"),
        new("System.Timers.Timer", ".ctor"),

        // A source created without a TimeProvider and then armed would bypass injection. The sanctioned
        // pattern is new CancellationTokenSource(delay, timeProvider).
        new("System.Threading.CancellationTokenSource", ".ctor", HasTimeoutAndNoProvider),
        new("System.Threading.CancellationTokenSource", "CancelAfter"),

        // Waits with a timeout read the real clock. Overloads with no timeout, or only a CancellationToken, are allowed.
        new("System.Threading.SemaphoreSlim", "Wait", HasTimeout),
        new("System.Threading.SemaphoreSlim", "WaitAsync", HasTimeout),
        new("System.Threading.ManualResetEventSlim", "Wait", HasTimeout),
        new("System.Threading.WaitHandle", "WaitOne", HasTimeout),
        new("System.Threading.WaitHandle", "WaitAll", HasTimeout),
        new("System.Threading.WaitHandle", "WaitAny", HasTimeout),
        new("System.Threading.EventWaitHandle", "WaitOne", HasTimeout),
        new("System.Threading.ManualResetEvent", "WaitOne", HasTimeout),
        new("System.Threading.AutoResetEvent", "WaitOne", HasTimeout),
        new("System.Threading.Semaphore", "WaitOne", HasTimeout),
        new("System.Threading.Mutex", "WaitOne", HasTimeout),
        new("System.Threading.Monitor", "Wait", HasTimeout),
        new("System.Threading.Monitor", "TryEnter", HasTimeout),
        new("System.Threading.SpinWait", "SpinUntil", HasTimeout),
    ];

    // Types that must not be named at all as a type token, a type argument or a generic instantiation:
    // that closes Activator.CreateInstance<Random>(), typeof(Random) and new T() with T = Random.
    private static readonly string[] BannedTypes =
    [
        "System.Random",
        "System.Diagnostics.Stopwatch",
        "System.Security.Cryptography.RandomNumberGenerator",
    ];

    // Database-side clock and identifier functions, matched in string literals without regard to case.
    // Each is reported as sql::<name>, so an exception can be granted to one type for one function.
    private static readonly (string Name, string[] AllOf)[] SqlFunctions =
    [
        ("now()", ["now()"]),
        ("current_timestamp", ["current_timestamp"]),
        ("clock_timestamp", ["clock_timestamp"]),
        ("statement_timestamp", ["statement_timestamp"]),
        ("transaction_timestamp", ["transaction_timestamp"]),
        ("gen_random_uuid", ["gen_random_uuid"]),
        ("uuid_generate", ["uuid_generate"]),
        ("uuidv7(", ["uuidv7("]),
        ("uuidv4(", ["uuidv4("]),
        ("random()", ["random()"]),
        ("datetime('now'", ["datetime('now'"]),
        ("julianday('now'", ["julianday('now'"]),
        ("strftime('now')", ["strftime(", "'now'"]),
        ("randomblob(", ["randomblob("]),
        ("newid(", ["newid("]),
        ("getutcdate(", ["getutcdate("]),
        ("getdate(", ["getdate("]),
    ];

    /// <summary>The banned members as the scanner sees them, for reports and for documentation.</summary>
    public static IReadOnlyList<string> BannedMembers() =>
    [
        .. Banned.Select(r => $"{r.Type}::{r.Member}{(r.Applies is null ? string.Empty : " (overloads without a time provider / with a timeout)")}"),
        .. BannedTypes.Select(t => $"{t}::{TypeUse} (type token, type argument, generic instantiation)"),
        .. SqlFunctions.Select(f => $"sql::{f.Name} (string literal)"),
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
            var owner = UserTypeName(reader, typeHandle);
            foreach (var methodHandle in type.GetMethods())
            {
                var method = reader.GetMethodDefinition(methodHandle);
                if (method.RelativeVirtualAddress == 0)
                {
                    continue;
                }

                var body = pe.GetMethodBody(method.RelativeVirtualAddress);
                var methodName = $"{TypeName(reader, typeHandle)}.{reader.GetString(method.Name)}";
                foreach (var member in BannedMembersUsed(reader, body.GetILReader()))
                {
                    uses.Add(new BannedUse(assembly, owner, member, methodName));
                }
            }
        }

        return new IlScan(assembly, EntryPointType(pe, reader), uses);
    }

    private static IEnumerable<string> BannedMembersUsed(MetadataReader reader, BlobReader il)
    {
        foreach (var (operand, token) in Instructions(il))
        {
            if (operand == OperandType.InlineString)
            {
                var text = reader.GetUserString(MetadataTokens.UserStringHandle(token & 0x00FFFFFF));
                foreach (var (name, allOf) in SqlFunctions)
                {
                    if (allOf.All(part => text.Contains(part, StringComparison.OrdinalIgnoreCase)))
                    {
                        yield return $"sql::{name}";
                    }
                }

                continue;
            }

            var handle = MetadataTokens.EntityHandle(token);
            if (operand == OperandType.InlineTok)
            {
                foreach (var banned in TypesNamed(reader, handle))
                {
                    yield return $"{banned}::{TypeUse}";
                }
            }

            if (Resolve(reader, handle) is { } call)
            {
                if (Banned.Any(r => r.Type == call.Type
                    && (r.Member == "*" || r.Member == call.Member)
                    && (r.Applies is null || r.Applies(call.Parameters))))
                {
                    yield return $"{call.Type}::{call.Member}";
                }

                foreach (var banned in call.BannedTypeArguments)
                {
                    yield return $"{banned}::{TypeUse}";
                }
            }
        }
    }

    private static string? EntryPointType(PEReader pe, MetadataReader reader)
    {
        var header = pe.PEHeaders.CorHeader;
        if (header is null || header.Flags.HasFlag(CorFlags.NativeEntryPoint) || header.EntryPointTokenOrRelativeVirtualAddress == 0)
        {
            return null;
        }

        var handle = MetadataTokens.EntityHandle(header.EntryPointTokenOrRelativeVirtualAddress);
        return handle.Kind == HandleKind.MethodDefinition
            ? UserTypeName(reader, reader.GetMethodDefinition((MethodDefinitionHandle)handle).GetDeclaringType())
            : null;
    }

    // The operands of every instruction that carries a metadata token: methods, tokens and strings.
    private static List<(OperandType Operand, int Token)> Instructions(BlobReader il) =>
        Instructions(il.ReadBytes(il.RemainingBytes));

    /// <summary>
    /// Decodes a method body given as bytes. Every operand is stepped over by its exact length; a
    /// jump table is a count followed by that many four-byte targets, and a decoder that resumes
    /// inside the table reads targets as instructions and can miss, or misread, what follows.
    /// </summary>
    internal static List<(OperandType Operand, int Token)> Instructions(ReadOnlySpan<byte> il)
    {
        var tokens = new List<(OperandType, int)>();
        var at = 0;
        while (at < il.Length)
        {
            var first = il[at++];
            var code = first == 0xFE ? (ushort)(0xFE00 | il[at++]) : first;
            var operand = Operands[code];
            switch (operand)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    at += 1;
                    break;
                case OperandType.InlineVar:
                    at += 2;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    at += 8;
                    break;
                case OperandType.ShortInlineR:
                    at += 4;
                    break;
                case OperandType.InlineSwitch:
                    var targets = BinaryPrimitives.ReadInt32LittleEndian(il[at..]);
                    at += 4 + (4 * targets);
                    break;
                case OperandType.InlineMethod:
                case OperandType.InlineTok:
                case OperandType.InlineString:
                    tokens.Add((operand, BinaryPrimitives.ReadInt32LittleEndian(il[at..])));
                    at += 4;
                    break;
                default:
                    at += 4;
                    break;
            }
        }

        return tokens;
    }

    private sealed record Call(
        string Type,
        string Member,
        IReadOnlyList<string> Parameters,
        IReadOnlyList<string> BannedTypeArguments,
        IReadOnlyList<string>? MethodArguments = null);

    private static Call? Resolve(MetadataReader reader, EntityHandle handle)
    {
        switch (handle.Kind)
        {
            case HandleKind.MethodSpecification:
                var specification = reader.GetMethodSpecification((MethodSpecificationHandle)handle);
                var decoded = specification.DecodeSignature(SignatureNames.Instance, null);
                var arguments = decoded.SelectMany(BannedTypesIn).ToList();
                var inner = Resolve(reader, specification.Method);
                return (inner ?? new Call(string.Empty, string.Empty, [], [])) with
                {
                    BannedTypeArguments = [.. inner?.BannedTypeArguments ?? [], .. arguments],
                    MethodArguments = [.. decoded],
                };

            case HandleKind.MemberReference:
                var member = reader.GetMemberReference((MemberReferenceHandle)handle);
                if (member.GetKind() != MemberReferenceKind.Method)
                {
                    return null;
                }

                var parent = member.Parent;
                string type;
                IReadOnlyList<string> bannedArguments = [];
                if (parent.Kind == HandleKind.TypeReference)
                {
                    type = TypeName(reader, (TypeReferenceHandle)parent);
                }
                else if (parent.Kind == HandleKind.TypeSpecification)
                {
                    var specified = reader.GetTypeSpecification((TypeSpecificationHandle)parent).DecodeSignature(SignatureNames.Instance, null);
                    type = GenericDefinition(specified);
                    bannedArguments = [.. BannedTypesIn(specified)];
                }
                else
                {
                    return null;
                }

                var parameters = member.DecodeMethodSignature(SignatureNames.Instance, null).ParameterTypes;
                return new Call(type, reader.GetString(member.Name), parameters, bannedArguments);

            case HandleKind.MethodDefinition:
                // A method of the scanned assembly itself, which a reference from outside would name the same way.
                var definition = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
                return new Call(
                    TypeName(reader, definition.GetDeclaringType()),
                    reader.GetString(definition.Name),
                    definition.DecodeSignature(SignatureNames.Instance, null).ParameterTypes,
                    []);

            default:
                return null;
        }
    }

    // The banned types a type token names, as typeof(Random) or typeof(List<Random>) does.
    private static IEnumerable<string> TypesNamed(MetadataReader reader, EntityHandle handle) => handle.Kind switch
    {
        HandleKind.TypeReference => BannedTypesIn(TypeName(reader, (TypeReferenceHandle)handle)),
        HandleKind.TypeSpecification => BannedTypesIn(
            reader.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(SignatureNames.Instance, null)),
        _ => [],
    };

    // A generic type is written Name`1<Argument,...>: the definition is the part before the arguments,
    // without the arity, so that Task<T> is matched as Task.
    private static string GenericDefinition(string type)
    {
        var open = type.IndexOf('<', StringComparison.Ordinal);
        var definition = open < 0 ? type : type[..open];
        return ArityRegex().Replace(definition, string.Empty);
    }

    private static IEnumerable<string> BannedTypesIn(string text) =>
        BannedTypes.Where(t => Regex.IsMatch(text, @"(?<![\w.])" + Regex.Escape(t) + @"(?![\w.])"));

    private static string UserTypeName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        var declaring = type.GetDeclaringType();
        return !declaring.IsNil && reader.GetString(type.Name).StartsWith('<')
            ? UserTypeName(reader, declaring)
            : TypeName(reader, handle);
    }

    internal static string TypeName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        var declaring = type.GetDeclaringType();
        var name = reader.GetString(type.Name);
        return declaring.IsNil
            ? Join(reader.GetString(type.Namespace), name)
            : $"{TypeName(reader, declaring)}+{name}";
    }

    internal static string TypeName(MetadataReader reader, TypeReferenceHandle handle)
    {
        var type = reader.GetTypeReference(handle);
        var name = reader.GetString(type.Name);
        return type.ResolutionScope.Kind == HandleKind.TypeReference
            ? $"{TypeName(reader, (TypeReferenceHandle)type.ResolutionScope)}+{name}"
            : Join(reader.GetString(type.Namespace), name);
    }

    private static string Join(string ns, string name) => ns.Length == 0 ? name : $"{ns}.{name}";

    [GeneratedRegex(@"`\d+")]
    private static partial Regex ArityRegex();

    // Names the types of a method signature, so that overloads can be told apart.
    internal sealed class SignatureNames : ISignatureTypeProvider<string, object?>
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
