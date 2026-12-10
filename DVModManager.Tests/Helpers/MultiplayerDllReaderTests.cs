using System.Reflection;
using System.Reflection.Emit;
using DVModManager.Helpers;
using DVModManager.Models;
using Xunit;

namespace DVModManager.Tests.Helpers;

public class MultiplayerDllReaderTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dvmm-mpdll-" + Guid.NewGuid().ToString("N"));

    public MultiplayerDllReaderTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>
    /// Writes a Multiplayer.dll shaped like the real one: the Multiplayer mod's enum order
    /// (Undefined, Incompatible, All, Host, Client) and an Awake that registers each mod.
    /// </summary>
    private void WriteMultiplayerDll(params (string ModId, int Value)[] entries)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("Multiplayer"), typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("Multiplayer");

        var compat = module.DefineEnum("MPAPI.Types.MultiplayerCompatibility", TypeAttributes.Public, typeof(byte));
        string[] names = ["Undefined", "Incompatible", "All", "Host", "Client"];
        for (var i = 0; i < names.Length; i++) compat.DefineLiteral(names[i], (byte)i);
        compat.CreateType();

        var manager = module.DefineType("Multiplayer.API.ModCompatibilityManager", TypeAttributes.Public);
        var register = manager.DefineMethod("RegisterCompatibility", MethodAttributes.Public, typeof(void),
            [typeof(string), compat]);
        register.GetILGenerator().Emit(OpCodes.Ret);
        var log = manager.DefineMethod("Log", MethodAttributes.Public | MethodAttributes.Static, typeof(void),
            [typeof(string), typeof(int)]);
        log.GetILGenerator().Emit(OpCodes.Ret);

        var awake = manager.DefineMethod("Awake", MethodAttributes.Family, typeof(void), Type.EmptyTypes);
        var il = awake.GetILGenerator();
        // A call with the same argument shape that isn't a registration
        il.Emit(OpCodes.Ldstr, "NotAMod");
        il.Emit(OpCodes.Ldc_I4_4);
        il.Emit(OpCodes.Call, log);
        foreach (var (modId, value) in entries)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldstr, modId);
            il.Emit(OpCodes.Ldc_I4_S, (sbyte)value);
            il.Emit(OpCodes.Call, register);
        }
        il.Emit(OpCodes.Ret);
        manager.CreateType();

        assembly.Save(Path.Combine(_folder, MultiplayerDllReader.MultiplayerDll));
    }

    [Fact]
    public void Read_ReturnsEveryRegistration_ByTheMultiplayerModsEnumNames()
    {
        WriteMultiplayerDll(("Multiplayer", 2), ("BookletOrganizer", 3), ("RuntimeUnityEditor", 4), ("Broken", 1));

        var list = MultiplayerDllReader.Read(_folder);

        Assert.NotNull(list);
        Assert.Equal(4, list.Count);
        Assert.Equal(MultiplayerCompatibility.All, list["Multiplayer"]);
        Assert.Equal(MultiplayerCompatibility.Host, list["BookletOrganizer"]);
        Assert.Equal(MultiplayerCompatibility.Client, list["RuntimeUnityEditor"]);
        Assert.Equal(MultiplayerCompatibility.Incompatible, list["Broken"]);
        Assert.False(list.ContainsKey("NotAMod"));
    }

    [Fact]
    public void Read_WithoutMultiplayerDll_IsNull()
    {
        Assert.Null(MultiplayerDllReader.Read(_folder));
    }

    [Fact]
    public void Read_WithoutRegistrations_IsNull()
    {
        WriteMultiplayerDll();

        Assert.Null(MultiplayerDllReader.Read(_folder));
    }

    [Fact]
    public void Catalog_ReadsTheInstalledMultiplayerMod_AndIsNullWithoutIt()
    {
        WriteMultiplayerDll(("BookletOrganizer", 3));
        var multiplayer = new ModInfo { Id = "Multiplayer", FolderPath = _folder };

        Assert.Equal(MultiplayerCompatibility.Host,
            MultiplayerCompatibilityCatalog.ForInstalled([multiplayer])!["BookletOrganizer"]);
        Assert.Null(MultiplayerCompatibilityCatalog.ForInstalled([new ModInfo { Id = "Other", FolderPath = _folder }]));
        Assert.Null(MultiplayerCompatibilityCatalog.ForInstalled(
            [new ModInfo { Id = "Multiplayer", FolderPath = _folder, IsPlaceholder = true }]));
    }
}
