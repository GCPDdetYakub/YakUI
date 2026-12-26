using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace YakUI.Core.Install;

/// <summary>
/// Версия плагина из <c>GH_AssemblyInfo</c> без выполнения кода (FR-101b): читается IL геттера <c>Version</c>; версия
/// берётся, только если геттер просто возвращает строку-литерал (<c>ldstr … ret</c>, в том числе отладочная форма
/// <c>ldstr; stloc; br; ldloc; ret</c>). Любой другой код — null (версию тогда берут по другим правилам).
/// </summary>
public static class GhAssemblyInfoReader
{
    public static string? ReadVersion(string ghaPath) => ReadProperty(ghaPath, "Version");

    /// <summary>Свойство <c>GH_AssemblyInfo</c> (Version, Name…), если геттер просто возвращает строку-литерал; иначе null.</summary>
    public static string? ReadProperty(string ghaPath, string propertyName)
    {
        try
        {
            using var stream = File.OpenRead(ghaPath);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
                return null;
            var md = pe.GetMetadataReader();
            foreach (var th in md.TypeDefinitions)
            {
                var type = md.GetTypeDefinition(th);
                if (!DerivesFromGhAssemblyInfo(md, type))
                    continue;
                foreach (var ph in type.GetProperties())
                {
                    var property = md.GetPropertyDefinition(ph);
                    if (md.GetString(property.Name) != propertyName)
                        continue;
                    var getter = property.GetAccessors().Getter;
                    if (getter.IsNil)
                        continue;
                    var method = md.GetMethodDefinition(getter);
                    if (method.RelativeVirtualAddress == 0)
                        continue;
                    var body = pe.GetMethodBody(method.RelativeVirtualAddress);
                    return LiteralReturned(body.GetILReader(), md, pe, 0);
                }
            }

            return null;
        }
        catch (Exception e) when (e is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Версия сборки из метаданных (<c>AssemblyVersion</c>); null — не .NET-сборка.</summary>
    public static Version? ReadAssemblyVersion(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
                return null;
            var md = pe.GetMetadataReader();
            return md.IsAssembly ? md.GetAssemblyDefinition().Version : null;
        }
        catch (Exception e) when (e is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool DerivesFromGhAssemblyInfo(MetadataReader md, TypeDefinition type) =>
        type.BaseType.Kind == HandleKind.TypeReference
        && md.GetTypeReference((TypeReferenceHandle)type.BaseType) is var baseRef
        && md.GetString(baseRef.Name) == "GH_AssemblyInfo";

    /// <summary>Наибольшая вложенность вызовов (FR-101b, решение владельца 2026-12-13): Version → метод → метод.</summary>
    public const int MaxNesting = 2;

    /// <summary>
    /// Строка, если тело — только <c>nop* ldstr [stloc ([br] ldloc)] ret</c>, либо вместо <c>ldstr</c> — вызов метода без
    /// параметров этой же сборки (<c>[ldarg.0] call/callvirt MethodDef</c>), который сам так возвращает строку; вложенность —
    /// не больше <see cref="MaxNesting"/>. Только чтение IL, ничего не выполняется. Иначе null.
    /// </summary>
    internal static string? LiteralReturned(BlobReader il, MetadataReader md, PEReader? pe = null, int depth = 0)
    {
        string? literal = null;
        var stored = false;
        var thisLoaded = false;
        while (il.RemainingBytes > 0)
        {
            var op = il.ReadByte();
            switch (op)
            {
                case 0x00: // nop
                    break;
                case 0x72 when literal is null: // ldstr
                    literal = md.GetUserString(MetadataTokens.UserStringHandle(il.ReadInt32() & 0x00FFFFFF));
                    break;
                case 0x02 when literal is null && !thisLoaded: // ldarg.0 (this перед вызовом метода экземпляра)
                    thisLoaded = true;
                    break;
                case 0x28 or 0x6F when literal is null: // call / callvirt
                    literal = Called(il.ReadInt32(), md, pe, depth);
                    if (literal is null)
                        return null;
                    break;
                case 0x0A when literal is not null && !stored: // stloc.0
                    stored = true;
                    break;
                case 0x13 when literal is not null && !stored: // stloc.s
                    il.ReadByte();
                    stored = true;
                    break;
                case 0x2B when stored: // br.s
                    il.ReadSByte();
                    break;
                case 0x38 when stored: // br
                    il.ReadInt32();
                    break;
                case 0x06 when stored: // ldloc.0
                    break;
                case 0x11 when stored: // ldloc.s
                    il.ReadByte();
                    break;
                case 0x2A: // ret
                    return literal;
                default:
                    return null; // вызовы, вычисления — версию не угадываем
            }
        }

        return null;
    }

    /// <summary>Строка, которую возвращает вызванный метод этой же сборки (MethodDef, без параметров); иначе null.</summary>
    private static string? Called(int token, MetadataReader md, PEReader? pe, int depth)
    {
        if (pe is null || depth + 1 > MaxNesting || (token >> 24) != 0x06)
            return null; // только методы этой сборки (MemberRef — другая сборка), не глубже двух уровней
        var handle = MetadataTokens.MethodDefinitionHandle(token & 0x00FFFFFF);
        var method = md.GetMethodDefinition(handle);
        if (method.RelativeVirtualAddress == 0 || ParameterCount(md, method) != 0)
            return null;
        var body = pe.GetMethodBody(method.RelativeVirtualAddress);
        return LiteralReturned(body.GetILReader(), md, pe, depth + 1);
    }

    /// <summary>Число параметров из сигнатуры метода (соглашение о вызове, [число generic], число параметров).</summary>
    private static int ParameterCount(MetadataReader md, MethodDefinition method)
    {
        var sig = md.GetBlobReader(method.Signature);
        var header = sig.ReadSignatureHeader();
        if (header.IsGeneric)
            sig.ReadCompressedInteger();
        return sig.ReadCompressedInteger();
    }
}
