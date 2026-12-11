using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DVModManager.Models;

namespace DVModManager.Helpers;

/// <summary>
/// Reads the Multiplayer mod's built-in compatibility list out of its installed Multiplayer.dll,
/// without loading it. <c>ModCompatibilityManager.Awake</c> registers each entry as
/// <c>RegisterCompatibility("ModId", MultiplayerCompatibility.X)</c>, which compiles to an
/// <c>ldstr</c>, an integer load and a call; the integers are mapped to names through the enum's
/// definition in MultiplayerAPI.dll.
/// </summary>
public static class MultiplayerDllReader
{
    public const string MultiplayerDll = "Multiplayer.dll";
    public const string ApiDll = "MultiplayerAPI.dll";

    private const string ManagerType = "ModCompatibilityManager";
    private const string RegisterMethod = "RegisterCompatibility";
    private const string EnumType = "MultiplayerCompatibility";

    /// <summary>
    /// The list from the Multiplayer mod in <paramref name="modFolder"/>, or null when its dlls are
    /// missing or don't have the expected shape.
    /// </summary>
    public static IReadOnlyDictionary<string, MultiplayerCompatibility>? Read(string modFolder)
    {
        var dll = Path.Combine(modFolder, MultiplayerDll);
        if (!File.Exists(dll)) return null;

        var registrations = ReadRegistrations(dll);
        if (registrations == null || registrations.Count == 0) return null;

        // The enum lives in MultiplayerAPI.dll; older builds may have kept it in Multiplayer.dll.
        var names = ReadEnumNames(Path.Combine(modFolder, ApiDll)) ?? ReadEnumNames(dll);
        if (names == null) return null;

        var list = new Dictionary<string, MultiplayerCompatibility>(StringComparer.Ordinal);
        foreach (var (modId, value) in registrations)
        {
            if (names.TryGetValue(value, out var name)
                && Enum.TryParse<MultiplayerCompatibility>(name, ignoreCase: false, out var parsed))
                list[modId] = parsed;
        }
        return list.Count > 0 ? list : null;
    }

    /// <summary>The (mod id, enum number) pairs registered in ModCompatibilityManager.Awake, in order.</summary>
    internal static List<(string ModId, long Value)>? ReadRegistrations(string dllPath)
    {
        using var stream = File.OpenRead(dllPath);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata) return null;
        var md = pe.GetMetadataReader();

        var awake = FindMethod(md, ManagerType, "Awake");
        if (awake == null) return null;
        var definition = md.GetMethodDefinition(awake.Value);
        if (definition.RelativeVirtualAddress == 0) return null;

        var il = pe.GetMethodBody(definition.RelativeVirtualAddress).GetILReader();
        var result = new List<(string, long)>();
        string? lastString = null;
        long? lastInt = null;
        while (il.RemainingBytes > 0)
        {
            int code = il.ReadByte();
            if (code == 0xFE)
            {
                if (!SkipTwoByteOperand(ref il, il.ReadByte())) return null;
                continue;
            }

            switch (code)
            {
                case >= 0x15 and <= 0x1E: // ldc.i4.m1 .. ldc.i4.8
                    lastInt = code - 0x16;
                    continue;
                case 0x1F: // ldc.i4.s
                    lastInt = il.ReadSByte();
                    continue;
                case 0x20: // ldc.i4
                    lastInt = il.ReadInt32();
                    continue;
                case 0x72: // ldstr
                    lastString = md.GetUserString(MetadataTokens.UserStringHandle(il.ReadInt32() & 0xFFFFFF));
                    continue;
                case 0x28 or 0x6F: // call, callvirt
                    var token = il.ReadInt32();
                    if (MethodName(md, token) == RegisterMethod && lastString != null && lastInt != null)
                        result.Add((lastString, lastInt.Value));
                    lastString = null;
                    lastInt = null;
                    continue;
            }

            if (!SkipOneByteOperand(ref il, code)) return null;
        }
        return result;
    }

    /// <summary>The enum's values by number, from the dll that defines it; null when it doesn't.</summary>
    internal static Dictionary<long, string>? ReadEnumNames(string dllPath)
    {
        if (!File.Exists(dllPath)) return null;
        using var stream = File.OpenRead(dllPath);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata) return null;
        var md = pe.GetMetadataReader();

        foreach (var handle in md.TypeDefinitions)
        {
            var type = md.GetTypeDefinition(handle);
            if (md.GetString(type.Name) != EnumType) continue;

            var names = new Dictionary<long, string>();
            foreach (var fieldHandle in type.GetFields())
            {
                var field = md.GetFieldDefinition(fieldHandle);
                var constant = field.GetDefaultValue();
                if (constant.IsNil) continue; // value__
                var blob = md.GetBlobReader(md.GetConstant(constant).Value);
                long? value = md.GetConstant(constant).TypeCode switch
                {
                    ConstantTypeCode.Byte => blob.ReadByte(),
                    ConstantTypeCode.SByte => blob.ReadSByte(),
                    ConstantTypeCode.Int16 => blob.ReadInt16(),
                    ConstantTypeCode.UInt16 => blob.ReadUInt16(),
                    ConstantTypeCode.Int32 => blob.ReadInt32(),
                    ConstantTypeCode.UInt32 => blob.ReadUInt32(),
                    ConstantTypeCode.Int64 => blob.ReadInt64(),
                    _ => null
                };
                if (value != null) names[value.Value] = md.GetString(field.Name);
            }
            return names.Count > 0 ? names : null;
        }
        return null;
    }

    private static MethodDefinitionHandle? FindMethod(MetadataReader md, string typeName, string methodName)
    {
        foreach (var handle in md.TypeDefinitions)
        {
            var type = md.GetTypeDefinition(handle);
            if (md.GetString(type.Name) != typeName) continue;
            foreach (var methodHandle in type.GetMethods())
            {
                if (md.GetString(md.GetMethodDefinition(methodHandle).Name) == methodName)
                    return methodHandle;
            }
        }
        return null;
    }

    private static string? MethodName(MetadataReader md, int token)
    {
        var handle = MetadataTokens.EntityHandle(token);
        return handle.Kind switch
        {
            HandleKind.MethodDefinition => md.GetString(md.GetMethodDefinition((MethodDefinitionHandle)handle).Name),
            HandleKind.MemberReference => md.GetString(md.GetMemberReference((MemberReferenceHandle)handle).Name),
            HandleKind.MethodSpecification => MethodName(md,
                MetadataTokens.GetToken(md.GetMethodSpecification((MethodSpecificationHandle)handle).Method)),
            _ => null
        };
    }

    // Operand sizes from ECMA-335 Partition III. False for an opcode not in the table.
    private static bool SkipOneByteOperand(ref BlobReader il, int code)
    {
        int size = code switch
        {
            >= 0x00 and <= 0x0D => 0,
            >= 0x0E and <= 0x13 => 1, // ldarg.s .. stloc.s
            0x14 => 0,                // ldnull
            0x21 or 0x23 => 8,        // ldc.i8, ldc.r8
            0x22 => 4,                // ldc.r4
            0x25 or 0x26 => 0,        // dup, pop
            0x27 or 0x29 => 4,        // jmp, calli
            0x2A => 0,                // ret
            >= 0x2B and <= 0x37 => 1, // short branches
            >= 0x38 and <= 0x44 => 4, // long branches
            0x45 => -1,               // switch
            >= 0x46 and <= 0x6E => 0,
            >= 0x70 and <= 0x75 => 4, // cpobj .. isinst
            0x76 => 0,                // conv.r.un
            0x79 => 4,                // unbox
            0x7A => 0,                // throw
            >= 0x7B and <= 0x81 => 4, // field access, stobj
            >= 0x82 and <= 0x8B => 0,
            0x8C or 0x8D => 4,        // box, newarr
            0x8E => 0,                // ldlen
            0x8F => 4,                // ldelema
            >= 0x90 and <= 0xA2 => 0,
            >= 0xA3 and <= 0xA5 => 4, // ldelem, stelem, unbox.any
            >= 0xB3 and <= 0xBA => 0,
            0xC2 or 0xC6 => 4,        // refanyval, mkrefany
            0xC3 => 0,                // ckfinite
            0xD0 => 4,                // ldtoken
            >= 0xD1 and <= 0xDC => 0,
            0xDD => 4,                // leave
            0xDE => 1,                // leave.s
            0xDF or 0xE0 => 0,
            _ => -2
        };
        if (size == -2) return false;
        if (size == -1)
        {
            var targets = il.ReadUInt32();
            size = checked((int)(targets * 4));
        }
        if (size > il.RemainingBytes) return false;
        il.Offset += size;
        return true;
    }

    private static bool SkipTwoByteOperand(ref BlobReader il, int code)
    {
        int size = code switch
        {
            >= 0x00 and <= 0x05 => 0, // arglist, comparisons
            0x06 or 0x07 => 4,        // ldftn, ldvirtftn
            >= 0x09 and <= 0x0E => 2, // ldarg .. stloc
            0x0F or 0x11 => 0,        // localloc, endfilter
            0x12 or 0x19 => 1,        // unaligned., no.
            0x13 or 0x14 => 0,        // volatile., tail.
            0x15 or 0x16 or 0x1C => 4, // initobj, constrained., sizeof
            0x17 or 0x18 or 0x1A or 0x1D or 0x1E => 0,
            _ => -1
        };
        if (size < 0 || size > il.RemainingBytes) return false;
        il.Offset += size;
        return true;
    }
}
