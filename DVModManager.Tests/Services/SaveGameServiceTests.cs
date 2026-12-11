using System.Security.Cryptography;
using System.Text;
using DVModManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DVModManager.Tests.Services;

public class SaveGameServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Saves_" + Guid.NewGuid().ToString("N"));
    private readonly SaveGameService _service = new(NullLogger<SaveGameService>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private const string SaveJson =
        """{"Game_version_latest":"99","ModManagers":{"loadedMods":[{"name":"ModA","version":"1.2.0","timestamp":1},{"name":"ModB","version":"0.3.0","timestamp":2}],"previousMods":[{"name":"OldMod","version":"9.0.0"}]}}""";

    private static byte[] Encrypt(string json)
    {
        using var aes = Aes.Create();
        aes.Key = SaveGameService.Key;
        return aes.EncryptCbc(Encoding.UTF8.GetBytes(json), SaveGameService.Iv, PaddingMode.PKCS7);
    }

    private static string Metadata(DateTimeOffset time, string type, string name) =>
        $$"""{"Timestamp":"{{time:O}}","Type":"{{type}}","Name":"{{name}}","World":"World1","GameMode":"Career","DataVersion":1}""";

    /// <summary>Builds a PAKY save the way the game lays it out, with an unknown chunk type 10 in between.</summary>
    private static byte[] BuildSave(byte[] saveData, string? metadata = null, byte version = 1)
    {
        var chunks = new List<(int Type, byte[] Data)>();
        if (metadata != null) chunks.Add((2, Encoding.UTF8.GetBytes(metadata)));
        chunks.Add((1, saveData));
        chunks.Add((10, [1, 2, 3]));

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(Encoding.ASCII.GetBytes("PAKY\0SAVE\0"));
        w.Write([version, (byte)0, (byte)1, (byte)0]);
        w.Write(chunks.Count);
        long offset = 10 + 4 + 4 + chunks.Count * 20 + 1;
        foreach (var (type, data) in chunks)
        {
            w.Write(type);
            w.Write(offset);
            w.Write(offset + data.Length);
            offset += data.Length;
        }
        w.Write((byte)0);
        foreach (var (_, data) in chunks) w.Write(data);
        w.Flush();
        return ms.ToArray();
    }

    private string WriteSave(string relativeDir, string fileName, byte[] bytes)
    {
        var dir = Path.Combine(_root, relativeDir);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private void WriteSession(string sessionDir, string name, string mode)
    {
        Directory.CreateDirectory(Path.Combine(_root, sessionDir));
        File.WriteAllText(Path.Combine(_root, sessionDir, "sessionData.json"),
            $$"""{"DataVersion":1,"Name":"{{name}}","GameMode":"{{mode}}","World":"World1"}""");
    }

    [Fact]
    public async Task ReadLoadedModsAsync_EncryptedSave_ReturnsLoadedModsOnly()
    {
        var path = WriteSave("s", "00001_a.save", BuildSave(Encrypt(SaveJson), Metadata(DateTimeOffset.Now, "Auto", "x")));

        var mods = await _service.ReadLoadedModsAsync(path);

        Assert.Equal([new SaveGameMod("ModA", "1.2.0"), new SaveGameMod("ModB", "0.3.0")], mods);
    }

    [Fact]
    public async Task ReadLoadedModsAsync_PlainJsonChunk_IsReadWithoutDecrypting()
    {
        var path = WriteSave("s", "00001_a.save", BuildSave(Encoding.UTF8.GetBytes(SaveJson)));

        var mods = await _service.ReadLoadedModsAsync(path);

        Assert.Equal(2, mods.Count);
    }

    [Fact]
    public async Task ReadLoadedModsAsync_DoesNotChangeTheFile()
    {
        var bytes = BuildSave(Encrypt(SaveJson));
        var path = WriteSave("s", "00001_a.save", bytes);
        var written = File.GetLastWriteTimeUtc(path);

        await _service.ReadLoadedModsAsync(path);

        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void ParseLoadedMods_EmptyOrMissingLoadedMods_ReturnsEmpty()
    {
        Assert.Empty(SaveGameService.ParseLoadedMods(Encrypt("""{"ModManagers":{"loadedMods":[]}}""")));
        Assert.Empty(SaveGameService.ParseLoadedMods(Encrypt("""{"ModManagers":{}}""")));
    }

    [Fact]
    public void ParseLoadedMods_MissingModManagers_Throws()
    {
        Assert.Throws<SaveGameFormatException>(() =>
            SaveGameService.ParseLoadedMods(Encrypt("""{"Game_version_latest":"99"}""")));
    }

    [Fact]
    public void ParseLoadedMods_CorruptCipher_Throws()
    {
        var cipher = Encrypt(SaveJson);
        cipher[^1] ^= 0xFF;
        Assert.Throws<SaveGameFormatException>(() => SaveGameService.ParseLoadedMods(cipher));
        Assert.Throws<SaveGameFormatException>(() => SaveGameService.ParseLoadedMods(cipher[..^3]));
    }

    [Fact]
    public void ParseLoadedMods_InvalidUtf8InModName_Throws()
    {
        var json = Encoding.UTF8.GetBytes("""{"ModManagers":{"loadedMods":[{"name":"ModX","version":"1"}]}}""");
        json[Array.IndexOf(json, (byte)'X')] = 0xC3;

        Assert.Throws<SaveGameFormatException>(() => SaveGameService.ParseLoadedMods(json));
    }

    [Fact]
    public async Task ReadLoadedModsAsync_BadHeader_Throws()
    {
        var bytes = BuildSave(Encrypt(SaveJson));
        bytes[0] = (byte)'X';
        var path = WriteSave("s", "00001_a.save", bytes);

        await Assert.ThrowsAsync<SaveGameFormatException>(() => _service.ReadLoadedModsAsync(path));
    }

    [Fact]
    public async Task ReadLoadedModsAsync_UnknownVersion_Throws()
    {
        var path = WriteSave("s", "00001_a.save", BuildSave(Encrypt(SaveJson), version: 2));

        await Assert.ThrowsAsync<SaveGameFormatException>(() => _service.ReadLoadedModsAsync(path));
    }

    [Fact]
    public async Task ReadLoadedModsAsync_TruncatedFile_Throws()
    {
        var bytes = BuildSave(Encrypt(SaveJson));
        var path = WriteSave("s", "00001_a.save", bytes[..^10]);

        await Assert.ThrowsAsync<SaveGameFormatException>(() => _service.ReadLoadedModsAsync(path));
    }

    [Fact]
    public async Task ReadLoadedModsAsync_HeaderOnly_Throws()
    {
        var path = WriteSave("s", "00001_a.save", Encoding.ASCII.GetBytes("PAKY\0SAVE\0"));

        await Assert.ThrowsAsync<SaveGameFormatException>(() => _service.ReadLoadedModsAsync(path));
    }

    [Fact]
    public void ListSessions_ReadsSessionAndMetadata_NewestFirst_SkipsOtherFiles()
    {
        var old = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
        var recent = old.AddDays(5);
        var career = Path.Combine("000_Player", "Career", "001_Career_1");
        WriteSession(career, "My Career", "Career");
        WriteSave(Path.Combine(career, "Saves"), "00000_old.save", BuildSave(Encrypt(SaveJson), Metadata(old, "Manual", "Before the trip")));
        WriteSave(Path.Combine(career, "Saves"), "00001_new.save", BuildSave(Encrypt(SaveJson), Metadata(recent, "Auto", "auto")));
        WriteSave(Path.Combine(career, "Saves"), "00001_new.json", [1]);
        WriteSave(Path.Combine(career, "Saves"), "lastLoaded_00001_new.bak", [1]);
        WriteSave(Path.Combine(career, "Saves"), "notes.save", [1]);

        var freeRoam = Path.Combine("000_Player", "FreeRoam", "000_FreeRoam_1");
        WriteSession(freeRoam, "Sandbox", "FreeRoam");
        WriteSave(Path.Combine(freeRoam, "Saves"), "00000_x.save", BuildSave(Encrypt(SaveJson), Metadata(old.AddDays(1), "Auto", "auto")));

        // A session without saves is not offered.
        WriteSession(Path.Combine("000_Player", "FreeRoam", "001_FreeRoam_2"), "Empty", "FreeRoam");

        var sessions = _service.ListSessions([_root]);

        Assert.Equal(["My Career", "Sandbox"], sessions.Select(s => s.Name));
        var first = sessions[0];
        Assert.Equal("Player", first.UserFolder);
        Assert.Equal("Career", first.GameMode);
        Assert.Equal(2, first.Saves.Count);
        Assert.Equal(recent, first.Saves[0].Timestamp);
        Assert.Equal("Auto", first.Saves[0].Type);
        Assert.Equal("Manual", first.Saves[1].Type);
        Assert.Equal("Before the trip", first.Saves[1].Name);
    }

    [Fact]
    public void ListSessions_UnreadableMetadataAndSessionData_StillListsTheSave()
    {
        var session = Path.Combine("001_Other", "FreeRoam", "002_FreeRoam_3");
        WriteSave(Path.Combine(session, "Saves"), "00000_broken.save", [0, 1, 2]);
        File.WriteAllText(Path.Combine(_root, session, "sessionData.json"), "not json");

        var sessions = _service.ListSessions([_root]);

        var only = Assert.Single(sessions);
        Assert.Equal("Other", only.UserFolder);
        Assert.Equal("FreeRoam_3", only.Name);
        Assert.Equal("FreeRoam", only.GameMode);
        Assert.Equal("", only.Saves[0].Type);
        Assert.Equal("00000_broken", only.Saves[0].Name);
    }

    [Fact]
    public void GetSaveRootCandidates_Windows_UsesLocalLowUnderTheUserProfile()
    {
        var userProfile = Path.Combine(_root, "home");

        var roots = SaveGameService.GetSaveRootCandidates(null, isWindows: true, userProfile);

        Assert.Equal([Path.GetFullPath(Path.Combine(userProfile, "AppData", "LocalLow", "Altfuture", "Derail Valley", "Users"))], roots);
    }

    [Fact]
    public void GetSaveRootCandidates_SteamLibrary_AddsTheProtonPrefix()
    {
        var library = Path.Combine(_root, "SteamLibrary");
        var gamePath = Path.Combine(library, "steamapps", "common", "Derail Valley");

        var roots = SaveGameService.GetSaveRootCandidates(gamePath, isWindows: false, "/home/someone");

        Assert.Equal([Path.GetFullPath(Path.Combine(library, "steamapps", "compatdata", "588030", "pfx", "drive_c",
            "users", "steamuser", "AppData", "LocalLow", "Altfuture", "Derail Valley", "Users"))], roots);
    }

    [Fact]
    public void GetSaveRootCandidates_GameOutsideSteam_HasNoProtonPrefix()
    {
        var roots = SaveGameService.GetSaveRootCandidates(Path.Combine(_root, "Games", "Derail Valley"), isWindows: false, "/home/someone");

        Assert.Empty(roots);
    }
}
