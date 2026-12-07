using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace DVModManager.Services;

/// <summary>
/// Reads Derail Valley save files without changing them. A <c>.save</c> file is a PAKY container:
/// "PAKY\0", "SAVE\0", two version byte pairs, an int32 chunk count, then per chunk an int32 type
/// and int64 start and end offsets, then a 0 byte. Chunk 1 holds the save data as JSON, AES-256-CBC
/// encrypted unless it starts with '{'. Chunk 2 holds plain JSON metadata (Timestamp, Type, Name).
/// </summary>
public partial class SaveGameService : ISaveGameService
{
    internal const int SaveDataChunk = 1;
    internal const int MetadataChunk = 2;

    internal static readonly byte[] Key =
        Convert.FromHexString("00420B30C1C6B05160B8B94AC325192064D1744A6892A0008CC72F5756E814C2");
    internal static readonly byte[] Iv = Encoding.UTF8.GetBytes("pemgail9uzpgzl88");

    private const string GameDataPath = "AppData/LocalLow/Altfuture/Derail Valley/Users";
    private const string SteamAppId = "588030";
    private static readonly string[] GameModeFolders = ["Career", "FreeRoam"];

    private readonly ILogger<SaveGameService> _logger;

    public SaveGameService(ILogger<SaveGameService> logger) => _logger = logger;

    [GeneratedRegex(@"^\d{5}_.*\.save$", RegexOptions.IgnoreCase)]
    private static partial Regex SaveFileName();

    [GeneratedRegex(@"^\d+_")]
    private static partial Regex NumberPrefix();

    public IReadOnlyList<string> GetSaveRoots(string? gamePath) =>
        GetSaveRootCandidates(gamePath, OperatingSystem.IsWindows(),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            .Where(Directory.Exists)
            .ToList();

    /// <summary>
    /// The Windows save folder under the user profile, and the Proton prefix under the
    /// <c>steamapps</c> folder that contains <paramref name="gamePath"/>.
    /// </summary>
    internal static IReadOnlyList<string> GetSaveRootCandidates(string? gamePath, bool isWindows, string userProfile)
    {
        var roots = new List<string>();
        if (isWindows && !string.IsNullOrEmpty(userProfile))
            roots.Add(Path.GetFullPath(Path.Combine(userProfile, GameDataPath)));

        for (var dir = string.IsNullOrEmpty(gamePath) ? null : new DirectoryInfo(gamePath); dir != null; dir = dir.Parent)
        {
            if (!dir.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase)) continue;
            roots.Add(Path.GetFullPath(Path.Combine(dir.FullName, "compatdata", SteamAppId, "pfx", "drive_c",
                "users", "steamuser", GameDataPath)));
            break;
        }

        return roots.Distinct(isWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToList();
    }

    public Task<IReadOnlyList<SaveSession>> ListSessionsAsync(IReadOnlyList<string> saveRoots) =>
        Task.Run(() => ListSessions(saveRoots));

    internal IReadOnlyList<SaveSession> ListSessions(IReadOnlyList<string> saveRoots)
    {
        var sessions = new List<SaveSession>();
        foreach (var root in saveRoots)
        foreach (var userDir in SafeDirectories(root))
        foreach (var mode in GameModeFolders)
        foreach (var sessionDir in SafeDirectories(Path.Combine(userDir, mode)))
        {
            var saves = ListSaves(Path.Combine(sessionDir, "Saves"));
            if (saves.Count == 0) continue;

            var (name, gameMode) = ReadSessionData(sessionDir, mode);
            sessions.Add(new SaveSession(StripNumberPrefix(Path.GetFileName(userDir)), name, gameMode, saves));
        }

        return sessions.OrderByDescending(s => s.Saves[0].Timestamp).ToList();
    }

    private List<SaveGameInfo> ListSaves(string savesDir)
    {
        var saves = new List<SaveGameInfo>();
        IEnumerable<string> files;
        try
        {
            files = Directory.Exists(savesDir) ? Directory.EnumerateFiles(savesDir, "*.save").ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not list saves in {Path}", savesDir);
            return saves;
        }

        foreach (var file in files)
        {
            if (!SaveFileName().IsMatch(Path.GetFileName(file))) continue;
            saves.Add(ReadSaveInfo(file));
        }

        return saves.OrderByDescending(s => s.Timestamp).ToList();
    }

    /// <summary>Reads only the chunk table and the metadata chunk, not the save data.</summary>
    private SaveGameInfo ReadSaveInfo(string file)
    {
        try
        {
            using var stream = OpenSave(file);
            var metadata = ReadChunk(stream, ReadChunkTable(stream), MetadataChunk);
            if (metadata != null)
            {
                using var doc = JsonDocument.Parse(metadata);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("Timestamp", out var ts) && ts.ValueKind == JsonValueKind.String
                    && ts.TryGetDateTimeOffset(out var timestamp))
                {
                    return new SaveGameInfo(file, timestamp,
                        GetString(root, "Type"), GetString(root, "Name"));
                }
            }
        }
        // InvalidOperationException: a JSON string that is not valid UTF-8.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or SaveGameFormatException or JsonException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Could not read the metadata of {Path}", file);
        }

        // Still listed: the user may know the save by its file name.
        return new SaveGameInfo(file, File.GetLastWriteTime(file), "", Path.GetFileNameWithoutExtension(file));
    }

    private (string Name, string GameMode) ReadSessionData(string sessionDir, string modeFolder)
    {
        var fallback = StripNumberPrefix(Path.GetFileName(sessionDir));
        var file = Path.Combine(sessionDir, "sessionData.json");
        try
        {
            if (!File.Exists(file)) return (fallback, modeFolder);
            using var stream = OpenSave(file);
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (fallback, modeFolder);
            var name = GetString(doc.RootElement, "Name");
            var mode = GetString(doc.RootElement, "GameMode");
            return (name.Trim().Length > 0 ? name.Trim() : fallback, mode.Length > 0 ? mode : modeFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Could not read {Path}", file);
            return (fallback, modeFolder);
        }
    }

    public Task<IReadOnlyList<SaveGameMod>> ReadLoadedModsAsync(string savePath) =>
        Task.Run(() =>
        {
            using var stream = OpenSave(savePath);
            var data = ReadChunk(stream, ReadChunkTable(stream), SaveDataChunk)
                       ?? throw new SaveGameFormatException("The save has no save data chunk.");
            return ParseLoadedMods(data);
        });

    /// <summary>
    /// Returns <c>ModManagers.loadedMods</c> of a save data chunk, decrypting it first unless it is plain JSON.
    /// An absent or empty <c>loadedMods</c> gives an empty list; a missing <c>ModManagers</c> is a format error.
    /// </summary>
    internal static IReadOnlyList<SaveGameMod> ParseLoadedMods(byte[] saveData)
    {
        var json = saveData.Length > 0 && saveData[0] == (byte)'{' ? saveData : Decrypt(saveData);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("ModManagers", out var managers)
                || managers.ValueKind != JsonValueKind.Object)
            {
                throw new SaveGameFormatException("The save data has no ModManagers section.");
            }

            if (!managers.TryGetProperty("loadedMods", out var loaded) || loaded.ValueKind != JsonValueKind.Array)
                return [];

            var mods = new List<SaveGameMod>();
            foreach (var mod in loaded.EnumerateArray())
            {
                if (mod.ValueKind != JsonValueKind.Object) continue;
                var id = GetString(mod, "name");
                if (id.Length > 0) mods.Add(new SaveGameMod(id, GetString(mod, "version")));
            }
            return mods;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new SaveGameFormatException("The save data is not valid JSON.", ex);
        }
    }

    private static byte[] Decrypt(byte[] cipher)
    {
        try
        {
            using var aes = Aes.Create();
            aes.Key = Key;
            return aes.DecryptCbc(cipher, Iv, PaddingMode.PKCS7);
        }
        catch (CryptographicException ex)
        {
            throw new SaveGameFormatException("The save data could not be decrypted.", ex);
        }
    }

    internal readonly record struct SaveChunk(int Type, long Start, long End);

    /// <summary>Reads the PAKY chunk table from the start of <paramref name="stream"/>.</summary>
    internal static IReadOnlyList<SaveChunk> ReadChunkTable(Stream stream)
    {
        try
        {
            stream.Position = 0;
            using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
            ExpectMagic(reader, "PAKY");
            ExpectMagic(reader, "SAVE");
            // Container version, then save version: a byte of 0 or 1 followed by 0 each.
            for (var i = 0; i < 2; i++)
            {
                if (reader.ReadByte() > 1 || reader.ReadByte() != 0)
                    throw new SaveGameFormatException("Unknown save file version.");
            }

            var count = reader.ReadInt32();
            if (count is < 0 or > 256) throw new SaveGameFormatException("Invalid chunk count.");

            var chunks = new List<SaveChunk>(count);
            for (var i = 0; i < count; i++)
            {
                var chunk = new SaveChunk(reader.ReadInt32(), reader.ReadInt64(), reader.ReadInt64());
                // A save the game is still writing can be shorter than its table says.
                if (chunk.Start < 0 || chunk.End < chunk.Start || chunk.End > stream.Length
                    || chunk.End - chunk.Start > int.MaxValue)
                {
                    throw new SaveGameFormatException("A chunk lies outside the file.");
                }
                chunks.Add(chunk);
            }

            if (reader.ReadByte() != 0) throw new SaveGameFormatException("Invalid chunk table end.");
            return chunks;
        }
        catch (EndOfStreamException ex)
        {
            throw new SaveGameFormatException("The save file ends inside its header.", ex);
        }
    }

    private static void ExpectMagic(BinaryReader reader, string magic)
    {
        var bytes = reader.ReadBytes(magic.Length + 1);
        if (bytes.Length != magic.Length + 1 || Encoding.ASCII.GetString(bytes, 0, magic.Length) != magic
            || bytes[^1] != 0)
        {
            throw new SaveGameFormatException("Not a Derail Valley save file.");
        }
    }

    /// <summary>The bytes of the first chunk of <paramref name="type"/>, or null when there is none.</summary>
    internal static byte[]? ReadChunk(Stream stream, IReadOnlyList<SaveChunk> chunks, int type)
    {
        foreach (var chunk in chunks)
        {
            if (chunk.Type != type) continue;
            var bytes = new byte[chunk.End - chunk.Start];
            stream.Position = chunk.Start;
            try
            {
                stream.ReadExactly(bytes);
            }
            catch (EndOfStreamException ex)
            {
                throw new SaveGameFormatException("The save file ends inside a chunk.", ex);
            }
            return bytes;
        }
        return null;
    }

    // The game may write a save, or delete its oldest autosave, while this reads it.
    private static FileStream OpenSave(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static IEnumerable<string> SafeDirectories(string path)
    {
        try
        {
            return Directory.Exists(path) ? Directory.GetDirectories(path) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string GetString(JsonElement obj, string property) =>
        obj.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static string StripNumberPrefix(string folderName)
    {
        var stripped = NumberPrefix().Replace(folderName, "");
        return stripped.Length > 0 ? stripped : folderName;
    }
}
