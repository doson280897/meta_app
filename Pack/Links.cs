using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Tooliko.Pack;

/// <summary>
/// Finds out whether a tool that was built with one version of the app works with another one. .NET only notices a missing method when it is needed,
/// so without this check the user would be the first to see it.
/// </summary>
internal static class Links
{
    public static void Check(string app, IReadOnlyList<string> tools)
    {
        var offered = new[] { "Tooliko.Core", "Tooliko.Web" }.ToDictionary(n => n, n => Offered(Path.Combine(app, n + ".dll")));
        List<string> missing = [];
        var files = tools.SelectMany(t => Directory.GetFiles(t, "Tooliko.*.dll", SearchOption.AllDirectories)).Where(f => !offered.ContainsKey(Path.GetFileNameWithoutExtension(f))).ToList();
        if (files.Count == 0) throw new InvalidOperationException($"There are no tools in {string.Join(" and ", tools)}.");
        // The app gives all tools the newest library that one of them brings, so older tools have to work with it too.
        foreach (var name in files.SelectMany(References).Distinct().Where(n => n.StartsWith("Tooliko.") && !offered.ContainsKey(n)).ToList())
        {
            var newest = files.Where(f => Path.GetFileNameWithoutExtension(f) == name).MaxBy(f => Version.Parse(FileVersionInfo.GetVersionInfo(f).FileVersion!)) ?? throw new InvalidOperationException($"{name} is missing.");
            offered[name] = Offered(newest);
            Console.WriteLine($"{name}: {FileVersionInfo.GetVersionInfo(newest).FileVersion} is the newest");
        }
        foreach (var file in files)
        {
            var used = Used(file).Where(u => offered.ContainsKey(u.From)).Distinct().ToList();
            var without = used.Where(u => !offered[u.From].Contains(u.What)).ToList();
            var name = Path.GetRelativePath(".", file).Replace('\\', '/');
            Console.WriteLine($"{name}: uses {used.Count} parts of the app, {without.Count} are missing");
            missing.AddRange(without.Select(u => $"  {name} needs {u.What}"));
        }
        if (missing.Count > 0) throw new InvalidOperationException("These tools don't work with this version of the app or of a library that they share. Keep what they use, or raise the numbers in ToolApi.\n" + string.Join("\n", missing));
    }

    private static List<string> References(string file)
    {
        using var reader = new PEReader(File.OpenRead(file));
        var data = reader.GetMetadataReader();
        return [.. data.AssemblyReferences.Select(r => data.GetString(data.GetAssemblyReference(r).Name))];
    }

    /// <summary>All types, methods and fields that others may use.</summary>
    private static HashSet<string> Offered(string file)
    {
        using var reader = new PEReader(File.OpenRead(file));
        var data = reader.GetMetadataReader();
        var names = new Names();
        HashSet<string> all = [];
        foreach (var handle in data.TypeDefinitions)
        {
            var type = data.GetTypeDefinition(handle);
            var name = names.GetTypeFromDefinition(data, handle, 0);
            all.Add(name);
            foreach (var method in type.GetMethods().Select(data.GetMethodDefinition))
                if ((method.Attributes & System.Reflection.MethodAttributes.MemberAccessMask) is System.Reflection.MethodAttributes.Public or System.Reflection.MethodAttributes.Family or System.Reflection.MethodAttributes.FamORAssem)
                    all.Add($"{name}.{data.GetString(method.Name)}{TextOf(method.DecodeSignature(names, null))}");
            foreach (var field in type.GetFields().Select(data.GetFieldDefinition))
                if ((field.Attributes & System.Reflection.FieldAttributes.FieldAccessMask) is System.Reflection.FieldAttributes.Public or System.Reflection.FieldAttributes.Family or System.Reflection.FieldAttributes.FamORAssem)
                    all.Add($"{name}.{data.GetString(field.Name)} {field.DecodeSignature(names, null)}");
        }
        return all;
    }

    /// <summary>What a DLL uses of others, and from which DLL it is.</summary>
    private static List<(string From, string What)> Used(string file)
    {
        using var reader = new PEReader(File.OpenRead(file));
        var data = reader.GetMetadataReader();
        var names = new Names();
        List<(string, string)> all = [];
        string? Home(EntityHandle handle)
        {
            while (true)
            {
                if (handle.Kind == HandleKind.TypeSpecification)
                {
                    // Only the type itself is needed, not what it is made with.
                    var bytes = data.GetBlobReader(data.GetTypeSpecification((TypeSpecificationHandle)handle).Signature);
                    if (bytes.ReadByte() != (byte)SignatureTypeCode.GenericTypeInstance) return null;
                    bytes.ReadByte();
                    handle = bytes.ReadTypeHandle();
                }
                else if (handle.Kind != HandleKind.TypeReference) return null;
                else if (data.GetTypeReference((TypeReferenceHandle)handle).ResolutionScope is { Kind: HandleKind.AssemblyReference } home) return data.GetString(data.GetAssemblyReference((AssemblyReferenceHandle)home).Name);
                else handle = data.GetTypeReference((TypeReferenceHandle)handle).ResolutionScope;
            }
        }
        foreach (var handle in data.TypeReferences) if (Home(handle) is { } home) all.Add((home, names.GetTypeFromReference(data, handle, 0)));
        foreach (var member in data.MemberReferences.Select(data.GetMemberReference))
        {
            if (Home(member.Parent) is not { } home) continue;
            var parent = member.Parent;
            if (parent.Kind == HandleKind.TypeSpecification)
            {
                var bytes = data.GetBlobReader(data.GetTypeSpecification((TypeSpecificationHandle)parent).Signature);
                bytes.ReadByte();
                bytes.ReadByte();
                parent = bytes.ReadTypeHandle();
            }
            var type = names.GetTypeFromReference(data, (TypeReferenceHandle)parent, 0);
            all.Add((home, member.GetKind() == MemberReferenceKind.Method ? $"{type}.{data.GetString(member.Name)}{TextOf(member.DecodeMethodSignature(names, null))}"
                : $"{type}.{data.GetString(member.Name)} {member.DecodeFieldSignature(names, null)}"));
        }
        return all;
    }

    private static string TextOf(MethodSignature<string> method) => $"{(method.GenericParameterCount > 0 ? $"<{method.GenericParameterCount}>" : "")}({string.Join(", ", method.ParameterTypes)}) {method.ReturnType}";

    /// <summary>Writes types in the same way for the one who has them and the one who uses them.</summary>
    private sealed class Names : ISignatureTypeProvider<string, object?>
    {
        public string GetTypeFromDefinition(MetadataReader data, TypeDefinitionHandle handle, byte kind)
        {
            var type = data.GetTypeDefinition(handle);
            var name = data.GetString(type.Name);
            return type.GetDeclaringType() is { IsNil: false } outer ? $"{GetTypeFromDefinition(data, outer, 0)}/{name}" : $"{data.GetString(type.Namespace)}.{name}";
        }

        public string GetTypeFromReference(MetadataReader data, TypeReferenceHandle handle, byte kind)
        {
            var type = data.GetTypeReference(handle);
            var name = data.GetString(type.Name);
            return type.ResolutionScope.Kind == HandleKind.TypeReference ? $"{GetTypeFromReference(data, (TypeReferenceHandle)type.ResolutionScope, 0)}/{name}" : $"{data.GetString(type.Namespace)}.{name}";
        }

        public string GetTypeFromSpecification(MetadataReader data, object? context, TypeSpecificationHandle handle, byte kind) => data.GetTypeSpecification(handle).DecodeSignature(this, context);
        public string GetPrimitiveType(PrimitiveTypeCode type) => type.ToString();
        public string GetSZArrayType(string type) => type + "[]";
        public string GetArrayType(string type, ArrayShape shape) => $"{type}[{shape.Rank}]";
        public string GetByReferenceType(string type) => type + "&";
        public string GetPointerType(string type) => type + "*";
        public string GetPinnedType(string type) => type;
        public string GetGenericInstantiation(string type, ImmutableArray<string> arguments) => $"{type}<{string.Join(", ", arguments)}>";
        public string GetGenericMethodParameter(object? context, int index) => $"!!{index}";
        public string GetGenericTypeParameter(object? context, int index) => $"!{index}";
        public string GetFunctionPointerType(MethodSignature<string> signature) => $"*{TextOf(signature)}";
        public string GetModifiedType(string modifier, string type, bool required) => required ? $"{type} {modifier}" : type;
    }
}
