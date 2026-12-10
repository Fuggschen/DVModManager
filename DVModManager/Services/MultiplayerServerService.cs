using System.Text.Json;
using System.Xml;
using DVModManager.Models;
using Microsoft.Extensions.Logging;

namespace DVModManager.Services;

/// <summary>
/// Reads the public server list of the Multiplayer mod's lobby server
/// (<c>GET {lobby}/list_game_servers</c>, no authentication).
/// </summary>
public class MultiplayerServerService : IMultiplayerServerService
{
    /// <summary>The Multiplayer mod's own default lobby server.</summary>
    public const string DefaultLobbyAddress = "https://dv.mineit.space";

    public const string ServerListPath = "/list_game_servers";

    /// <summary>What the Multiplayer mod sends for a mod without a version.</summary>
    private const string UnknownVersion = "Unknown";

    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<MultiplayerServerService> _logger;

    public MultiplayerServerService(IHttpClientFactory httpFactory, ILogger<MultiplayerServerService> logger)
    {
        _httpFactory = httpFactory;
        _logger = logger;
    }

    public static string MultiplayerSettingsPath(string gamePath) =>
        Path.Combine(gamePath, "Mods", "Multiplayer", "Settings.xml");

    public string ResolveLobbyAddress(string? gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath)) return DefaultLobbyAddress;

        var path = MultiplayerSettingsPath(gamePath);
        if (!File.Exists(path)) return DefaultLobbyAddress;

        // The file also holds the player's Steam id: read only the lobby address.
        var address = ReadLobbyAddress(path);
        if (address != null) return address;

        _logger.LogWarning("No usable lobby server address in {Path}, using {Default}", path, DefaultLobbyAddress);
        return DefaultLobbyAddress;
    }

    /// <summary>The http(s) lobby address in a Multiplayer Settings.xml, without a trailing slash; null when absent or invalid.</summary>
    internal static string? ReadLobbyAddress(string settingsPath)
    {
        try
        {
            var readerSettings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(settingsPath, readerSettings);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "LobbyServerAddress") continue;

                var value = reader.ReadElementContentAsString().Trim().TrimEnd('/');
                return Uri.TryCreate(value, UriKind.Absolute, out var uri)
                       && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                    ? value
                    : null;
            }
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            // Unreadable file: the caller falls back to the default lobby.
        }
        return null;
    }

    public async Task<IReadOnlyList<MultiplayerServer>> GetServersAsync(string? gamePath, CancellationToken ct = default)
    {
        var url = ResolveLobbyAddress(gamePath) + ServerListPath;
        try
        {
            var http = _httpFactory.CreateClient("lobby");
            using var response = await http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
                throw new LobbyUnavailableException($"The lobby server answered HTTP {(int)response.StatusCode}");

            var servers = Parse(await response.Content.ReadAsStringAsync(ct));
            _logger.LogInformation("Lobby server {Url} lists {Count} servers", url, servers.Count);
            return servers;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (LobbyUnavailableException ex)
        {
            _logger.LogWarning("Could not read the server list from {Url}: {Reason}", url, ex.Message);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            // TaskCanceledException without a cancelled token is the client timeout.
            _logger.LogWarning(ex, "Could not read the server list from {Url}", url);
            throw new LobbyUnavailableException(ex.Message, ex);
        }
    }

    /// <summary>
    /// Servers in a lobby server list. Entries without a name are skipped;
    /// a root that is not an array gives an empty list.
    /// </summary>
    /// <exception cref="JsonException">The text is not JSON.</exception>
    public static IReadOnlyList<MultiplayerServer> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];

        var servers = new List<MultiplayerServer>();
        foreach (var entry in doc.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;

            var name = ReadString(entry, "server_name");
            if (string.IsNullOrWhiteSpace(name)) continue;

            servers.Add(new MultiplayerServer
            {
                Id = ReadString(entry, "game_server_id"),
                Name = name,
                HasPassword = ReadBool(entry, "password_protected"),
                GameMode = ReadInt(entry, "game_mode"),
                Difficulty = ReadInt(entry, "difficulty"),
                TimePassed = ReadString(entry, "time_passed"),
                CurrentPlayers = ReadInt(entry, "current_players"),
                MaxPlayers = ReadInt(entry, "max_players"),
                RequiredMods = TryGetProperty(entry, "required_mods", out var mods) ? ParseRequiredMods(mods) : [],
                GameVersion = ReadString(entry, "game_version"),
                MultiplayerVersion = ReadString(entry, "multiplayer_version"),
                Details = ReadString(entry, "server_info")
            });
        }
        return servers;
    }

    /// <summary>
    /// A server's required mods. Lobby servers send them as an array of
    /// <c>{Id, Version, Url}</c>, as that array encoded in a string, or (older
    /// hosts) as a comma-separated list of ids without versions.
    /// </summary>
    public static IReadOnlyList<ServerMod> ParseRequiredMods(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                return element.EnumerateArray().Select(ReadMod).OfType<ServerMod>().ToList();

            case JsonValueKind.String:
                var text = element.GetString()?.Trim() ?? "";
                if (text.StartsWith('['))
                {
                    try
                    {
                        using var inner = JsonDocument.Parse(text);
                        return ParseRequiredMods(inner.RootElement);
                    }
                    catch (JsonException)
                    {
                        return [];
                    }
                }
                return text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(id => new ServerMod(id, null, null))
                    .ToList();

            default:
                return [];
        }
    }

    private static ServerMod? ReadMod(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            var bareId = element.GetString()?.Trim();
            return string.IsNullOrEmpty(bareId) ? null : new ServerMod(bareId, null, null);
        }
        if (element.ValueKind != JsonValueKind.Object) return null;

        var id = ReadString(element, "Id").Trim();
        if (id.Length == 0) return null;

        var version = ReadString(element, "Version").Trim();
        var url = ReadString(element, "Url").Trim();
        return new ServerMod(id,
            version.Length == 0 || version.Equals(UnknownVersion, StringComparison.OrdinalIgnoreCase) ? null : version,
            url.Length == 0 ? null : url);
    }

    // Lobby servers are not consistent about key case or value types, so every
    // read is case-insensitive and accepts numbers sent as strings.
    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var property in obj.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string ReadString(JsonElement obj, string name) =>
        TryGetProperty(obj, name, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? (value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText())
            : "";

    private static int ReadInt(JsonElement obj, string name)
    {
        if (!TryGetProperty(obj, name, out var value)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        return value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out number) ? number : 0;
    }

    private static bool ReadBool(JsonElement obj, string name) =>
        TryGetProperty(obj, name, out var value)
        && (value.ValueKind == JsonValueKind.True
            || (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var flag) && flag));
}
