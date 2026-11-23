using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>One call of a method the IL names: who calls it, what it is, and its generic arguments.</summary>
internal sealed record CallSite(
    string Assembly,
    string Type,
    string Method,
    string Declaring,
    string Member,
    IReadOnlyList<string> TypeArguments);

internal static partial class IlScanner
{
    /// <summary>
    /// Every call, newobj or method-group reference in the assembly at <paramref name="path"/> to a member
    /// that <paramref name="wanted"/> accepts (given the declaring type and the member name). Calls are
    /// attributed as in <see cref="Scan"/>; the type arguments of a generic method are named in full,
    /// and are a generic parameter (<c>!!0</c>) when the call site does not fix them.
    /// </summary>
    public static IReadOnlyList<CallSite> CallSites(string path, Func<string, string, bool> wanted)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var assembly = reader.GetString(reader.GetAssemblyDefinition().Name);
        var sites = new List<CallSite>();

        foreach (var typeHandle in reader.TypeDefinitions)
        {
            var owner = UserTypeName(reader, typeHandle);
            foreach (var methodHandle in reader.GetTypeDefinition(typeHandle).GetMethods())
            {
                var method = reader.GetMethodDefinition(methodHandle);
                if (method.RelativeVirtualAddress == 0)
                {
                    continue;
                }

                var methodName = $"{TypeName(reader, typeHandle)}.{reader.GetString(method.Name)}";
                var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
                foreach (var (operand, token) in Instructions(il))
                {
                    if (operand != System.Reflection.Emit.OperandType.InlineMethod
                        || Resolve(reader, MetadataTokens.EntityHandle(token)) is not { } call
                        || !wanted(call.Type, call.Member))
                    {
                        continue;
                    }

                    sites.Add(new CallSite(assembly, owner, methodName, call.Type, call.Member, call.MethodArguments ?? []));
                }
            }
        }

        return sites;
    }
}
