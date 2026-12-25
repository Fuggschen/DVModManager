using System.IO.Compression;
using System.Text.Json;
using DVModManager.Helpers;
using DVModManager.Models;
using Microsoft.Extensions.Logging;

namespace DVModManager.Services;

public class ProfileService : IProfileService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private const string SettingsFileName = ModLocalFiles.SettingsFileName;
    private const string ConfigFolder = "config";
    private static readonly char[] WindowsInvalidFileNameChars = ['"', '<', '>', '|', ':', '*', '?', '\\', '/'];

    private readonly ILogger<ProfileService> _logger;

    public ProfileService(ILogger<ProfileService> logger) => _logger = logger;

    public async Task<IReadOnlyList<ModProfile>> GetProfilesAsync(string profilesPath)
    {
        if (!Directory.Exists(profilesPath)) return [];

        var profiles = new List<ModProfile>();
        foreach (var file in Directory.GetFiles(profilesPath, "*.json"))
        {
            try
            {
                var json = await File.ReadAllTextAsync(file);
                var profile = JsonSerializer.Deserialize<ModProfile>(json, JsonOptions);
                if (profile != null) profiles.Add(profile);
            }
            catch (Exception ex)
            {
                // Surface corrupt profiles in the log instead of silently hiding them (H13)
                _logger.LogWarning(ex, "Skipping unreadable profile {Path}", file);
            }
        }

        return profiles.OrderBy(p => p.Name).ToList();
    }

    public async Task<IReadOnlyList<ProfileModEntry>?> GetPinnedVersionsAsync(string profilesPath)
    {
        if (!Directory.Exists(profilesPath)) return [];

        var files = Directory.GetFiles(profilesPath, "*.json").Length;
        var profiles = await GetProfilesAsync(profilesPath);
        if (profiles.Count < files) return null;

        return profiles.SelectMany(p => p.Mods).Where(m => !string.IsNullOrWhiteSpace(m.Version)).ToList();
    }

    public async Task<ModProfile?> GetProfileAsync(string name, string profilesPath)
    {
        var filePath = GetProfileFilePath(name, profilesPath);
        if (!File.Exists(filePath)) return null;

        try
        {
            var json = await File.ReadAllTextAsync(filePath);
            return JsonSerializer.Deserialize<ModProfile>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read profile {Name} at {Path}", name, filePath);
            return null;
        }
    }

    public async Task SaveProfileAsync(ModProfile profile, string profilesPath)
    {
        Directory.CreateDirectory(profilesPath);
        profile.LastModifiedAt = DateTime.UtcNow;
        var json = JsonSerializer.Serialize(profile, JsonOptions);
        await File.WriteAllTextAsync(GetProfileFilePath(profile.Name, profilesPath), json);
        _logger.LogInformation("Saved profile {Name} with {Count} mod(s), {Active} active",
            profile.Name, profile.Mods.Count, profile.Mods.Count(m => m.IsActive));
    }

    public Task DeleteProfileAsync(string name, string profilesPath)
    {
        var filePath = GetProfileFilePath(name, profilesPath);
        if (File.Exists(filePath)) File.Delete(filePath);
        _logger.LogInformation("Deleted profile {Name}", name);
        return Task.CompletedTask;
    }

    public async Task RenameProfileAsync(string oldName, string newName, string profilesPath)
    {
        if (string.IsNullOrWhiteSpace(newName))
            throw new ArgumentException("A profile name can't be empty.", nameof(newName));
        if (oldName == newName) return;

        var oldPath = GetProfileFilePath(oldName, profilesPath);
        var newPath = GetProfileFilePath(newName, profilesPath);
        var json = await File.ReadAllTextAsync(oldPath);
        var profile = JsonSerializer.Deserialize<ModProfile>(json, JsonOptions)
            ?? throw new InvalidDataException($"Profile file {oldPath} is empty.");
        profile.Name = newName;
        profile.LastModifiedAt = DateTime.UtcNow;
        json = JsonSerializer.Serialize(profile, JsonOptions);
        // Names are compared ignoring case, so a name that only changes the case of this
        // profile's own name counts as taken too.
        if (IsFileNameTaken(newPath))
            throw new IOException($"A profile named {newName} already exists.");

        // Written before the old file goes, so a failed write leaves the profile as it was.
        // CreateNew still refuses a file that appears in the meantime.
        await using (var stream = new FileStream(newPath, FileMode.CreateNew))
        await using (var writer = new StreamWriter(stream))
            await writer.WriteAsync(json);
        File.Delete(oldPath);
        _logger.LogInformation("Renamed profile {OldName} to {NewName}", oldName, newName);
    }

    public async Task<string> ExportProfileAsync(ModProfile profile, string destinationFilePath)
    {
        var json = JsonSerializer.Serialize(profile, JsonOptions);
        await File.WriteAllTextAsync(destinationFilePath, json);
        _logger.LogInformation("Exported profile {Name} as JSON to {Path}", profile.Name, destinationFilePath);
        return destinationFilePath;
    }

    public async Task<ModProfile> ImportProfileAsync(string sourceFilePath)
    {
        var json = await File.ReadAllTextAsync(sourceFilePath);
        return JsonSerializer.Deserialize<ModProfile>(json, JsonOptions)
            ?? throw new InvalidDataException("File is not a valid profile.");
    }

    public async Task<string> ExportProfileAsZipAsync(ModProfile profile, string gamePath, string zipPath,
        bool includeMods = true, bool includeSettings = false, IReadOnlySet<string>? bundledModIds = null)
    {
        await Task.Run(() =>
        {
            // FileMode.Create: the save dialog already confirmed replacing an existing file.
            using var zipStream = new FileStream(zipPath, FileMode.Create);
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create);

            // Add profile.json at root
            var profileEntry = archive.CreateEntry("profile.json");
            using (var entryStream = profileEntry.Open())
            {
                var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(profile, JsonOptions);
                entryStream.Write(json, 0, json.Length);
            }

            if (includeMods)
            {
                // Add mod files under mods/<ModId>/
                foreach (var mod in profile.Mods)
                {
                    // Unselected mods stay in profile.json only, for applying the profile to download.
                    if (bundledModIds != null && !bundledModIds.Contains(mod.ModId)) continue;

                    var modFolder = FindBundleableModFolder(gamePath, mod.ModId);
                    if (modFolder == null) continue;

                    foreach (var file in Directory.EnumerateFiles(modFolder, "*", SearchOption.AllDirectories))
                    {
                        var relative = Path.GetRelativePath(modFolder, file)
                                           .Replace('\\', '/');
                        // Settings only travel in config/, and only when the user asked for them.
                        if (ModLocalFiles.IsLocal(mod.ModId, relative)) continue;
                        var entryName = $"mods/{mod.ModId}/{relative}";
                        archive.CreateEntryFromFile(file, entryName,
                            System.IO.Compression.CompressionLevel.Fastest);
                    }
                }
            }

            if (includeSettings)
            {
                foreach (var (modId, content) in CollectExportSettings(profile, gamePath))
                {
                    using var stream = archive.CreateEntry($"{ConfigFolder}/{modId}/{SettingsFileName}").Open();
                    stream.Write(content, 0, content.Length);
                }
            }
        });
        _logger.LogInformation(
            "Exported profile {Name} as ZIP to {Path} (mods bundled: {Bundled}, settings: {Settings})",
            profile.Name, zipPath, includeMods ? bundledModIds?.Count ?? profile.Mods.Count : 0, includeSettings);
        return zipPath;
    }

    /// <summary>
    /// Settings.xml content per profile mod: the DVModProfiles snapshot of this profile where it has
    /// one, else the file in the mod folder. Mods with neither are left out.
    /// </summary>
    internal Dictionary<string, byte[]> CollectExportSettings(ModProfile profile, string gamePath)
    {
        var snapshot = ReadCompanionSnapshot(gamePath, profile.Name);
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in profile.Mods)
        {
            if (!PathSafety.IsValidModId(mod.ModId) || result.ContainsKey(mod.ModId)) continue;

            if (snapshot.TryGetValue(mod.ModId, out var xml))
            {
                result[mod.ModId] = System.Text.Encoding.UTF8.GetBytes(xml);
                continue;
            }

            var modFolder = FindModFolder(gamePath, mod.ModId);
            var file = modFolder == null ? null : Path.Combine(modFolder, SettingsFileName);
            if (file == null || !File.Exists(file)) continue;
            try
            {
                result[mod.ModId] = File.ReadAllBytes(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Skipping unreadable settings {Path}", file);
            }
        }
        return result;
    }

    /// <summary>
    /// Reads the mod settings DVModProfiles stored for <paramref name="profileName"/> in its local
    /// storage. A companion using Steam Cloud keeps them out of reach, which reads as no snapshot.
    /// </summary>
    private Dictionary<string, string> ReadCompanionSnapshot(string gamePath, string profileName)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var companionFolder = FindModFolder(gamePath, ModLocalFiles.CompanionModId);
        if (companionFolder == null) return result;

        var path = Path.Combine(companionFolder, "profiles", CompanionSnapshotFileName(profileName));
        if (!File.Exists(path)) return result;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            // Written by Newtonsoft from ProfileSettings: { "Name": ..., "Settings": { "<ModId>": "<xml>" } }
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("Settings", out var settings)
                && settings.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in settings.EnumerateObject())
                    if (entry.Value.ValueKind == JsonValueKind.String)
                        result[entry.Name] = entry.Value.GetString()!;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Ignoring unreadable DVModProfiles snapshot {Path}", path);
        }
        return result;
    }

    /// <summary>
    /// Whether a file with the name of <paramref name="path"/> exists, ignoring case. Checked by
    /// listing the folder, so it holds on Linux too, where File.Exists tells "default.json" and
    /// "Default.json" apart.
    /// </summary>
    private static bool IsFileNameTaken(string path)
    {
        var fileName = Path.GetFileName(path);
        return Directory.EnumerateFiles(Path.GetDirectoryName(path)!)
            .Any(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase));
    }

    public bool RenameCompanionSnapshot(string gamePath, string oldName, string newName)
    {
        var companionFolder = FindModFolder(gamePath, ModLocalFiles.CompanionModId);
        if (companionFolder == null) return false;

        var snapshotDir = Path.Combine(companionFolder, "profiles");
        var oldPath = Path.Combine(snapshotDir, CompanionSnapshotFileName(oldName));
        var newPath = Path.Combine(snapshotDir, CompanionSnapshotFileName(newName));
        if (!File.Exists(oldPath))
        {
            _logger.LogInformation("No local DVModProfiles settings snapshot for profile {Name} to rename", oldName);
            return false;
        }

        // Written by Newtonsoft from ProfileSettings; only Name changes, other fields are kept.
        var snapshot = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(oldPath)) as System.Text.Json.Nodes.JsonObject
            ?? throw new InvalidDataException($"DVModProfiles snapshot {oldPath} is not a JSON object.");
        snapshot["Name"] = newName;
        var json = snapshot.ToJsonString(JsonOptions);
        if (IsFileNameTaken(newPath))
        {
            _logger.LogWarning(
                "Local DVModProfiles settings snapshot of profile {OldName} not renamed, one for {NewName} already exists",
                oldName, newName);
            return false;
        }

        using (var writer = new StreamWriter(new FileStream(newPath, FileMode.CreateNew)))
            writer.Write(json);
        File.Delete(oldPath);
        _logger.LogInformation(
            "Renamed the local DVModProfiles settings snapshot of profile {OldName} to {NewName}; a copy in Steam Cloud is left as it is",
            oldName, newName);
        return true;
    }

    /// <summary>
    /// The snapshot file name DVModProfiles' SettingsStore uses. It replaces the characters Windows
    /// forbids in file names, since the game runs as a Windows build (also under Proton); the host's
    /// own set is far smaller on Linux.
    /// </summary>
    internal static string CompanionSnapshotFileName(string profileName)
    {
        var chars = profileName.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (chars[i] < 32 || WindowsInvalidFileNameChars.Contains(chars[i]))
                chars[i] = '_';
        return new string(chars) + ".json";
    }

    private static string? FindModFolder(string gamePath, string modId)
    {
        var roots = new[] { Path.Combine(gamePath, "Mods"), Path.Combine(gamePath, "Mods.inactive") };
        foreach (var root in roots)
        {
            var byName = Path.Combine(root, modId);
            if (Directory.Exists(byName)) return byName;
        }

        // A mod's folder name can differ from the Id in its Info.json; the game and the
        // mod list go by the Id, so the export has to as well.
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                if (IsInstallerWorkDir(dir)) continue;
                if (string.Equals(ReadInfoJsonId(dir), modId, StringComparison.OrdinalIgnoreCase))
                    return dir;
            }
        }
        return null;
    }

    // Same set ModDiscoveryService skips: half-finished install steps, not a mod.
    private static bool IsInstallerWorkDir(string dir)
    {
        var name = Path.GetFileName(dir);
        return name.EndsWith(".staging", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".backup", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".update_staging", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".update_backup", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadInfoJsonId(string folder)
    {
        var infoPath = InfoJsonLocator.Locate(folder);
        if (infoPath == null) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(infoPath),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var prop in doc.RootElement.EnumerateObject())
                if (prop.Name.Equals("Id", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                    return prop.Value.GetString();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // An unreadable Info.json can't be matched to an Id.
        }
        return null;
    }

    /// <summary>The mod's folder when it holds mod files a modpack can bundle, else null.</summary>
    private static string? FindBundleableModFolder(string gamePath, string modId)
    {
        var modFolder = FindModFolder(gamePath, modId);
        if (modFolder == null) return null;
        // A placeholder has no mod files; profile.json already carries its id and links.
        if (InfoJsonLocator.Locate(modFolder) == null && ModPlaceholder.Locate(modFolder) != null) return null;
        return modFolder;
    }

    public IReadOnlyList<ZipExportCandidate> GetZipExportCandidates(ModProfile profile, string gamePath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ZipExportCandidate>();
        foreach (var mod in profile.Mods)
        {
            if (string.IsNullOrEmpty(mod.ModId) || !seen.Add(mod.ModId)) continue;
            var bundleable = PathSafety.IsValidModId(mod.ModId) && FindBundleableModFolder(gamePath, mod.ModId) != null;
            result.Add(new ZipExportCandidate(
                mod.ModId,
                string.IsNullOrWhiteSpace(mod.DisplayName) ? mod.ModId : mod.DisplayName,
                string.IsNullOrEmpty(mod.Version) ? null : mod.Version,
                HasDownloadSource: !string.IsNullOrEmpty(mod.RepositoryUrl),
                IsActive: mod.IsActive,
                IsBundleable: bundleable));
        }
        return result;
    }

    public IReadOnlyList<string> ListBundledModFolders(string extractedPackDir, ModProfile profile)
    {
        var modsDir = Path.Combine(extractedPackDir, "mods");
        if (!Directory.Exists(modsDir)) return [];

        // Folders the profile does not list are left out.
        var listed = profile.Mods.Select(m => m.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Directory.GetDirectories(modsDir)
            .Where(folder => listed.Contains(Path.GetFileName(folder)))
            .ToList();
    }

    public ModProfile? ReadModpackProfile(string zipPath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var entry = archive.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName, "profile.json", StringComparison.OrdinalIgnoreCase));
            if (entry == null) return null;

            using var stream = entry.Open();
            using var doc = JsonDocument.Parse(stream);
            // Any JSON deserializes to a ModProfile with defaults, so check the shape the exporter
            // writes; a mod that happens to ship a root profile.json still installs as a mod.
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty(nameof(ModProfile.Name), out var name)
                || name.ValueKind != JsonValueKind.String
                || !doc.RootElement.TryGetProperty(nameof(ModProfile.Mods), out var mods)
                || mods.ValueKind != JsonValueKind.Array)
                return null;

            return doc.RootElement.Deserialize<ModProfile>(JsonOptions);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "{Path} is not a modpack", zipPath);
            return null;
        }
    }

    public bool ModpackBundlesMods(string zipPath)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        return archive.Entries.Any(e => e.FullName.StartsWith("mods/", StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyDictionary<string, byte[]> ReadModpackSettings(string zipPath, ModProfile profile)
    {
        var profileIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in profile.Mods)
            if (PathSafety.IsValidModId(mod.ModId))
                profileIds.TryAdd(mod.ModId, mod.ModId);

        var fromConfig = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var fromMods = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            // Only <folder>/<ModId>/Settings.xml; a mod's nested Settings.xml is not UMM's.
            var parts = entry.FullName.Split('/');
            if (parts.Length != 3
                || !parts[2].Equals(SettingsFileName, StringComparison.OrdinalIgnoreCase)
                || !profileIds.TryGetValue(parts[1], out var modId))
                continue;

            var target = parts[0].Equals(ConfigFolder, StringComparison.OrdinalIgnoreCase) ? fromConfig
                       : parts[0].Equals("mods", StringComparison.OrdinalIgnoreCase) ? fromMods
                       : null;
            if (target == null) continue;

            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            target[modId] = buffer.ToArray();
        }

        foreach (var (modId, content) in fromMods)
            fromConfig.TryAdd(modId, content);
        return fromConfig;
    }

    public IReadOnlyList<string> FindExistingSettings(IEnumerable<string> modIds,
        IReadOnlyDictionary<string, string> modFolders) =>
        modIds
            .Where(id => modFolders.TryGetValue(id, out var folder)
                         && File.Exists(Path.Combine(folder, SettingsFileName)))
            .ToList();

    public ModSettingsWriteResult WriteModSettings(IReadOnlyDictionary<string, byte[]> settings,
        IReadOnlyDictionary<string, string> modFolders, IReadOnlySet<string> overwrite)
    {
        var written = new List<string>();
        var kept = new List<string>();
        var notInstalled = new List<string>();
        var failed = new List<string>();
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");

        foreach (var (modId, content) in settings)
        {
            if (!modFolders.TryGetValue(modId, out var folder))
            {
                notInstalled.Add(modId);
                continue;
            }

            var file = Path.Combine(folder, SettingsFileName);
            try
            {
                if (File.Exists(file))
                {
                    if (!overwrite.Contains(modId))
                    {
                        kept.Add(modId);
                        continue;
                    }
                    File.Copy(file, GetBackupPath(file, stamp));
                }
                File.WriteAllBytes(file, content);
                written.Add(modId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Writing settings {Path} failed", file);
                failed.Add(modId);
            }
        }

        return new ModSettingsWriteResult(written, kept, notInstalled, failed);
    }

    private static string GetBackupPath(string settingsFile, string stamp)
    {
        var candidate = $"{settingsFile}.bak-{stamp}";
        var n = 1;
        while (File.Exists(candidate))
            candidate = $"{settingsFile}.bak-{stamp}-{n++}";
        return candidate;
    }

    public Task<bool> ProfileExistsAsync(string name, string profilesPath) =>
        Task.FromResult(File.Exists(GetProfileFilePath(name, profilesPath)));

    /// <summary>
    /// Whether two names save to the same profile file. Case is ignored so "Default" and
    /// "default" match on Linux too, where they would otherwise be two files.
    /// </summary>
    public static bool IsSameProfileFile(string a, string b) =>
        string.Equals(ManagerStorage.ProfileFileName(a), ManagerStorage.ProfileFileName(b),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>The profile whose file a profile named <paramref name="name"/> would replace, if any.</summary>
    public static ModProfile? FindByFileName(IEnumerable<ModProfile> profiles, string name) =>
        profiles.FirstOrDefault(p => IsSameProfileFile(p.Name, name));

    public Task<string> GetUniqueProfileNameAsync(string name, string profilesPath)
    {
        var safeName = Path.GetFileNameWithoutExtension(ManagerStorage.ProfileFileName(name));
        var candidate = safeName;
        var counter = 2;
        while (File.Exists(Path.Combine(profilesPath, ManagerStorage.ProfileFileName(candidate))))
        {
            candidate = $"{safeName} ({counter++})";
        }
        return Task.FromResult(candidate);
    }

    /// <summary>The profile entry for an installed mod, as saving the current mod state writes it.</summary>
    public static ProfileModEntry EntryFromInstalledMod(ModInfo mod, bool isActive) => new()
    {
        ModId         = mod.Id,
        // A placeholder falls back to its id as name; that is not worth saving.
        DisplayName   = string.IsNullOrWhiteSpace(mod.DisplayName) || (mod.IsPlaceholder && mod.DisplayName == mod.Id)
                            ? null : mod.DisplayName,
        // A placeholder without a pinned version shows "0.0.0", which must not become a pin.
        Version       = mod.IsPlaceholder && mod.Version == "0.0.0" ? "" : mod.Version,
        IsActive      = isActive,
        RepositoryUrl = string.IsNullOrEmpty(mod.Repository) ? null : mod.Repository,
        HomePageUrl   = string.IsNullOrEmpty(mod.HomePage)   ? null : mod.HomePage,
        NexusModId    = mod.NexusModId ?? NexusLinks.TryParseModId(mod.HomePage)
    };

    public SaveGameProfile BuildProfileFromSave(string name, IReadOnlyList<ModInfo> installedMods,
        IReadOnlyList<SaveGameMod> savedMods)
    {
        var saved = savedMods.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // The first scan hit wins, which is the active copy when a mod sits in both Mods and Mods.inactive.
        var profile = new ModProfile { Name = name };
        var installedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in installedMods)
        {
            if (!mod.HasMetadata || mod.IsPlaceholder || string.IsNullOrEmpty(mod.Id) || !installedIds.Add(mod.Id))
                continue;
            profile.Mods.Add(EntryFromInstalledMod(mod, saved.Contains(mod.Id)));
        }

        var notInstalled = savedMods.Where(m => !installedIds.Contains(m.Id))
            .DistinctBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
        return new SaveGameProfile(profile, notInstalled);
    }

    /// <summary>
    /// Where the Multiplayer mod's own Info.json points. It lists only the newest release,
    /// so an older server version still fails to download and ends up as a placeholder.
    /// </summary>
    public const string MultiplayerReleasesUrl =
        "https://raw.githubusercontent.com/AMacro/dv-multiplayer/refs/heads/beta/releases.json";

    public const string MultiplayerModId = "Multiplayer";

    public ServerProfile BuildServerProfile(string name, MultiplayerServer server,
        IReadOnlyList<ModInfo> installedMods, IReadOnlyList<ModProfile> savedProfiles,
        IReadOnlyDictionary<string, MultiplayerCompatibility>? multiplayerList)
    {
        // Sides are only shown when the installed Multiplayer mod's list could be read
        MultiplayerCompatibility Side(ModInfo mod) => multiplayerList == null
            ? MultiplayerCompatibility.Undefined
            : MultiplayerCompatibilityRules.Classify(mod, multiplayerList);

        // The first scan hit wins, as in BuildProfileFromSave: the active copy when a mod is in both folders.
        var installed = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        var placeholders = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in installedMods)
        {
            if (string.IsNullOrEmpty(mod.Id)) continue;
            if (mod.IsPlaceholder) placeholders.TryAdd(mod.Id, mod);
            else if (mod.HasMetadata) installed.TryAdd(mod.Id, mod);
        }

        var required = server.RequiredMods
            .DistinctBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // Hosts on older Multiplayer versions leave the mod itself out of the list.
        if (!string.IsNullOrWhiteSpace(server.MultiplayerVersion)
            && !required.Any(m => m.Id.Equals(MultiplayerModId, StringComparison.OrdinalIgnoreCase)))
            required.Insert(0, new ServerMod(MultiplayerModId, server.MultiplayerVersion, null));

        var profile = new ModProfile { Name = name };
        var statuses = new List<ServerModStatus>();
        foreach (var mod in required)
        {
            installed.TryGetValue(mod.Id, out var copy);
            var entry = ServerModEntry(mod, copy, placeholders.GetValueOrDefault(mod.Id), savedProfiles);
            profile.Mods.Add(entry);

            var state = copy != null
                ? mod.Version == null || VersionMatcher.Matches(mod.Version, copy.Version)
                    ? ServerModState.Ready : ServerModState.OtherVersion
                : entry.RepositoryUrl != null ? ServerModState.Download
                : ServerModState.NoAutoDownload;
            statuses.Add(new ServerModStatus(mod.Id, copy?.EffectiveDisplayName ?? entry.DisplayName ?? mod.Id,
                mod.Version, copy?.Version, state,
                Side(copy ?? new ModInfo { Id = mod.Id })));
        }

        // The Multiplayer mod never compares client-only mods with the host, so they keep running.
        // Unpinned, so applying the profile leaves their version alone.
        var requiredIds = required.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in installed.Values.Where(m =>
                     m.IsActive && !requiredIds.Contains(m.Id) && MultiplayerCompatibilityRules.IsClientSafe(m, multiplayerList)))
        {
            var entry = EntryFromInstalledMod(mod, isActive: true);
            entry.Version = "";
            profile.Mods.Add(entry);
            statuses.Add(new ServerModStatus(mod.Id, mod.EffectiveDisplayName, null, mod.Version,
                ServerModState.Kept, Side(mod)));
        }

        return new ServerProfile(profile, statuses);
    }

    /// <summary>
    /// A required mod's profile entry, pinned to the server's version. Each link is taken
    /// from the first source that has one: the installed copy, its placeholder, a saved
    /// profile, then the server's link (GitHub as repository, anything else as a web page).
    /// </summary>
    private static ProfileModEntry ServerModEntry(ServerMod mod, ModInfo? installed, ModInfo? placeholder,
        IReadOnlyList<ModProfile> savedProfiles)
    {
        var sources = new List<ProfileModEntry>();
        if (installed != null) sources.Add(EntryFromInstalledMod(installed, isActive: true));
        if (placeholder != null) sources.Add(EntryFromInstalledMod(placeholder, isActive: true));
        sources.AddRange(savedProfiles.SelectMany(p => p.Mods)
            .Where(e => e.ModId.Equals(mod.Id, StringComparison.OrdinalIgnoreCase)));
        if (Uri.TryCreate(mod.Url, UriKind.Absolute, out var url)
            && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp))
        {
            var isGitHub = url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                           || url.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase);
            sources.Add(new ProfileModEntry
            {
                ModId = mod.Id,
                RepositoryUrl = isGitHub ? mod.Url : null,
                HomePageUrl = isGitHub ? null : mod.Url,
                NexusModId = NexusLinks.TryParseModId(mod.Url)
            });
        }
        if (mod.Id.Equals(MultiplayerModId, StringComparison.OrdinalIgnoreCase))
            sources.Add(new ProfileModEntry { ModId = mod.Id, RepositoryUrl = MultiplayerReleasesUrl });

        return new ProfileModEntry
        {
            ModId = mod.Id,
            DisplayName = sources.Select(e => NullIfBlank(e.DisplayName)).FirstOrDefault(v => v != null),
            Version = mod.Version ?? "",
            IsActive = true,
            RepositoryUrl = sources.Select(e => NullIfBlank(e.RepositoryUrl)).FirstOrDefault(v => v != null),
            HomePageUrl = sources.Select(e => NullIfBlank(e.HomePageUrl)).FirstOrDefault(v => v != null),
            NexusModId = sources.Select(e => e.NexusModId).FirstOrDefault(v => v != null)
        };
    }

    public ProfileDiff ComputeDiff(ModProfile profile, IReadOnlyList<ModInfo> currentMods)
    {
        // Use last-write-wins to tolerate duplicate mod IDs (e.g. same mod in both
        // Mods/ and Mods.inactive/ simultaneously after a failed move).
        // Placeholders count as not installed, so their downloads are retried.
        currentMods = currentMods.Where(m => !m.IsPlaceholder).ToList();
        var currentById = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in currentMods)
            if (!string.IsNullOrEmpty(m.Id))
                currentById[m.Id] = m;
        var toActivate = new List<string>();
        var toDeactivate = new List<string>();
        var toRollback = new List<(string, string, string)>();
        var toDownload = new List<ProfileModEntry>();
        var toRedownload = new List<ProfileModEntry>();

        foreach (var entry in profile.Mods)
        {
            if (!currentById.TryGetValue(entry.ModId, out var current))
            {
                // Only download mods that should be active in this profile
                if (entry.IsActive &&
                    (!string.IsNullOrEmpty(entry.RepositoryUrl) || !string.IsNullOrEmpty(entry.HomePageUrl)))
                    toDownload.Add(entry);
                continue;
            }

            if (entry.IsActive && !current.IsActive)
                toActivate.Add(entry.ModId);
            else if (!entry.IsActive && current.IsActive)
                toDeactivate.Add(entry.ModId);

            // Same rule as the install check, so "v1.4.0" vs "1.4.0" can't loop re-downloads
            if (!string.IsNullOrEmpty(entry.Version) && !VersionMatcher.Matches(entry.Version, current.Version))
            {
                // If a repository URL is available, prefer re-downloading the correct version
                // over a local rollback (which may not have the right version cached)
                if (!string.IsNullOrEmpty(entry.RepositoryUrl))
                    toRedownload.Add(entry);
                else
                    toRollback.Add((entry.ModId, current.Version, entry.Version));
            }
        }

        // Deactivate any mods that aren't in the profile at all.
        // Compare case-insensitively — currentById lookup is OrdinalIgnoreCase too,
        // so a casing difference must not deactivate an active mod (H2).
        var profileModIds = profile.Mods.Select(m => m.ModId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in currentMods.Where(m => m.IsActive && !profileModIds.Contains(m.Id)))
            toDeactivate.Add(mod.Id);

        return new ProfileDiff(toActivate, toDeactivate, toRollback, toDownload, toRedownload);
    }

    public ProfileApplyOverview BuildApplyOverview(ModProfile profile, ProfileDiff diff, IReadOnlyList<ModInfo> currentMods)
    {
        // Same last-write-wins lookup as ComputeDiff; placeholders are not installed mods.
        var installed = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        var placeholderIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in currentMods)
        {
            if (string.IsNullOrEmpty(m.Id)) continue;
            if (m.IsPlaceholder) placeholderIds.Add(m.Id);
            else installed[m.Id] = m;
        }

        var entries = new Dictionary<string, ProfileModEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in profile.Mods)
            if (!string.IsNullOrEmpty(e.ModId))
                entries[e.ModId] = e;

        string NameOf(string id) =>
            installed.TryGetValue(id, out var mod) ? mod.EffectiveDisplayName
            : entries.TryGetValue(id, out var entry) && !string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.DisplayName
            : id;

        OverviewMod Installed(string id) =>
            new(id, NameOf(id), installed.TryGetValue(id, out var mod) ? mod.Version : null);

        var versionSwitches = diff.ToRedownload
            .Where(e => installed.ContainsKey(e.ModId))
            .Select(e => new OverviewVersionSwitch(e.ModId, NameOf(e.ModId), installed[e.ModId].Version, e.Version))
            .Concat(diff.ToRollback.Select(r => new OverviewVersionSwitch(r.ModId, NameOf(r.ModId), r.FromVersion, r.ToVersion)))
            .ToList();

        // Built from the profile rather than the diff: ComputeDiff drops entries without any link.
        var notFound = profile.Mods
            .Where(e => e.IsActive && !installed.ContainsKey(e.ModId) && string.IsNullOrEmpty(e.RepositoryUrl))
            .Select(e =>
            {
                var nexusId = e.NexusModId ?? NexusLinks.TryParseModId(e.HomePageUrl);
                var pageUrl = nexusId is { } id ? NexusLinks.ModPageUrl(id)
                    : string.IsNullOrEmpty(e.HomePageUrl) ? null : e.HomePageUrl;
                return new OverviewMissing(e.ModId, NameOf(e.ModId), NullIfBlank(e.Version), pageUrl,
                    IsNexusPage: nexusId != null, HasPlaceholder: placeholderIds.Contains(e.ModId));
            })
            .ToList();

        return new ProfileApplyOverview
        {
            Activate = diff.ToActivate.Select(Installed).ToList(),
            Deactivate = diff.ToDeactivate.Select(Installed).ToList(),
            Download = diff.ToDownload
                .Where(e => !string.IsNullOrEmpty(e.RepositoryUrl))
                .Select(e => new OverviewMod(e.ModId, NameOf(e.ModId), NullIfBlank(e.Version)))
                .ToList(),
            VersionSwitches = versionSwitches,
            NotFound = notFound
        };
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static string GetProfileFilePath(string name, string profilesPath) =>
        Path.Combine(profilesPath, ManagerStorage.ProfileFileName(name));
}
