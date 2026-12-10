using System.Net;
using System.Text.Json;
using DVModManager.Models;
using DVModManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DVModManager.Tests.Services;

public class MultiplayerServerServiceTests : IDisposable
{
    private readonly string _gamePath = Path.Combine(Path.GetTempPath(), "Lobby_" + Guid.NewGuid().ToString("N"));

    public MultiplayerServerServiceTests() => Directory.CreateDirectory(_gamePath);

    public void Dispose() => TestData.DeleteDirectory(_gamePath);

    private static readonly string DefaultListUrl =
        MultiplayerServerService.DefaultLobbyAddress + MultiplayerServerService.ServerListPath;

    private static MultiplayerServerService CreateService(HttpMessageHandler handler) =>
        new(new StubHttpClientFactory(handler), NullLogger<MultiplayerServerService>.Instance);

    private void WriteMultiplayerSettings(string body)
    {
        var path = MultiplayerServerService.MultiplayerSettingsPath(_gamePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Settings xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
              <SettingsVer>3</SettingsVer>
              {body}
            </Settings>
            """);
    }

    private static IReadOnlyList<ServerMod> ModsFrom(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return MultiplayerServerService.ParseRequiredMods(doc.RootElement);
    }

    // ── Parse ──────────────────────────────────────────────────

    [Fact]
    public void Parse_ReadsEveryField()
    {
        var json = """
        [ {
            "ipv4": "203.0.113.5", "port": 7777, "server_name": "Freight Club",
            "password_protected": true, "game_mode": 1, "difficulty": 3,
            "time_passed": "0d 23h 11m 46s", "current_players": 2, "max_players": 4,
            "required_mods": [ { "Id": "Multiplayer", "Version": "0.1.16.0", "Url": "https://www.nexusmods.com/derailvalley/mods/1070" } ],
            "game_version": "99.7", "multiplayer_version": "0.1.16.0", "server_info": "Be nice",
            "game_server_id": "73438928-48b0-406f-861f-0e6ab25a6610", "ipv6": ""
        } ]
        """;

        var server = Assert.Single(MultiplayerServerService.Parse(json));

        Assert.Equal("73438928-48b0-406f-861f-0e6ab25a6610", server.Id);
        Assert.Equal("Freight Club", server.Name);
        Assert.True(server.HasPassword);
        Assert.Equal(1, server.GameMode);
        Assert.Equal(3, server.Difficulty);
        Assert.Equal("0d 23h 11m 46s", server.TimePassed);
        Assert.Equal(2, server.CurrentPlayers);
        Assert.Equal(4, server.MaxPlayers);
        Assert.Equal("99.7", server.GameVersion);
        Assert.Equal("0.1.16.0", server.MultiplayerVersion);
        Assert.Equal("Be nice", server.Details);
        Assert.Equal(new ServerMod("Multiplayer", "0.1.16.0", "https://www.nexusmods.com/derailvalley/mods/1070"),
            Assert.Single(server.RequiredMods));
    }

    [Fact]
    public void Parse_MissingFields_GetDefaults()
    {
        var server = Assert.Single(MultiplayerServerService.Parse("""[ { "server_name": "Bare" } ]"""));

        Assert.Equal("Bare", server.Name);
        Assert.False(server.HasPassword);
        Assert.Equal(0, server.MaxPlayers);
        Assert.Empty(server.RequiredMods);
        Assert.Equal("", server.MultiplayerVersion);
    }

    [Fact]
    public void Parse_NumbersSentAsStrings_AreRead()
    {
        var server = Assert.Single(MultiplayerServerService.Parse(
            """[ { "server_name": "S", "current_players": "3", "max_players": "8", "password_protected": "true" } ]"""));

        Assert.Equal(3, server.CurrentPlayers);
        Assert.Equal(8, server.MaxPlayers);
        Assert.True(server.HasPassword);
    }

    [Fact]
    public void Parse_SkipsEntriesWithoutAName_AndNonObjects()
    {
        var servers = MultiplayerServerService.Parse(
            """[ { "server_name": "" }, { "port": 7777 }, 42, "text", { "server_name": "Kept" } ]""");

        Assert.Equal("Kept", Assert.Single(servers).Name);
    }

    [Fact]
    public void Parse_RootNotAnArray_ReturnsEmpty()
    {
        Assert.Empty(MultiplayerServerService.Parse("""{ "servers": [] }"""));
    }

    [Fact]
    public void Parse_NotJson_Throws()
    {
        Assert.ThrowsAny<JsonException>(() => MultiplayerServerService.Parse("<html>Bad gateway</html>"));
    }

    // ── Required mods ──────────────────────────────────────────

    [Fact]
    public void ParseRequiredMods_Array_EmptyUrlAndUnknownVersionBecomeNull()
    {
        var mods = ModsFrom("""
            [ { "Id": "DoubleTrack", "Version": "2.2.0", "Url": "" },
              { "Id": "Legacy", "Version": "Unknown", "Url": "https://github.com/someone/legacy" },
              { "Id": "NoVersion" } ]
            """);

        Assert.Equal(
        [
            new ServerMod("DoubleTrack", "2.2.0", null),
            new ServerMod("Legacy", null, "https://github.com/someone/legacy"),
            new ServerMod("NoVersion", null, null)
        ], mods);
    }

    [Fact]
    public void ParseRequiredMods_ArrayEncodedInAString()
    {
        var mods = ModsFrom("""
            "[{\"Id\":\"PassengerJobs\",\"Version\":\"5.3.1\",\"Url\":\"\"}]"
            """);

        Assert.Equal(new ServerMod("PassengerJobs", "5.3.1", null), Assert.Single(mods));
    }

    [Fact]
    public void ParseRequiredMods_LegacyCommaList_HasNoVersions()
    {
        var mods = ModsFrom("\"Multiplayer, DoubleTrack,,SkinManagerMod\"");

        Assert.Equal(
        [
            new ServerMod("Multiplayer", null, null),
            new ServerMod("DoubleTrack", null, null),
            new ServerMod("SkinManagerMod", null, null)
        ], mods);
    }

    [Fact]
    public void ParseRequiredMods_SkipsEntriesWithoutAnId()
    {
        var mods = ModsFrom("""[ { "Id": "" }, { "Version": "1.0" }, 7, { "id": "lowercase", "version": "1.0" } ]""");

        Assert.Equal(new ServerMod("lowercase", "1.0", null), Assert.Single(mods));
    }

    [Fact]
    public void ParseRequiredMods_BrokenStringArray_ReturnsEmpty()
    {
        Assert.Empty(ModsFrom("\"[{not json\""));
    }

    // ── Lobby address ──────────────────────────────────────────

    [Fact]
    public void ResolveLobbyAddress_ReadsTheMultiplayerSetting_WithoutATrailingSlash()
    {
        WriteMultiplayerSettings("""
            <SteamId>76561190000000000</SteamId>
            <LobbyServerAddress> https://lobby.example.test/ </LobbyServerAddress>
            """);

        var address = CreateService(new StubHttpMessageHandler()).ResolveLobbyAddress(_gamePath);

        Assert.Equal("https://lobby.example.test", address);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<LobbyServerAddress></LobbyServerAddress>")]
    [InlineData("<LobbyServerAddress>file:///C:/evil</LobbyServerAddress>")]
    [InlineData("<LobbyServerAddress>not a url</LobbyServerAddress>")]
    public void ResolveLobbyAddress_MissingOrInvalidSetting_UsesTheDefault(string body)
    {
        WriteMultiplayerSettings(body);

        var address = CreateService(new StubHttpMessageHandler()).ResolveLobbyAddress(_gamePath);

        Assert.Equal(MultiplayerServerService.DefaultLobbyAddress, address);
    }

    [Fact]
    public void ResolveLobbyAddress_NoSettingsFile_UsesTheDefault()
    {
        var service = CreateService(new StubHttpMessageHandler());

        Assert.Equal(MultiplayerServerService.DefaultLobbyAddress, service.ResolveLobbyAddress(_gamePath));
        Assert.Equal(MultiplayerServerService.DefaultLobbyAddress, service.ResolveLobbyAddress(null));
    }

    [Fact]
    public void ResolveLobbyAddress_BrokenXml_UsesTheDefault()
    {
        var path = MultiplayerServerService.MultiplayerSettingsPath(_gamePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "<Settings><LobbyServerAddress>https://x.test");

        Assert.Equal(MultiplayerServerService.DefaultLobbyAddress,
            CreateService(new StubHttpMessageHandler()).ResolveLobbyAddress(_gamePath));
    }

    // ── Fetching ───────────────────────────────────────────────

    [Fact]
    public async Task GetServersAsync_UsesTheConfiguredLobby()
    {
        WriteMultiplayerSettings("<LobbyServerAddress>https://lobby.example.test</LobbyServerAddress>");
        var handler = new StubHttpMessageHandler();
        handler.Map("https://lobby.example.test" + MultiplayerServerService.ServerListPath,
            """[ { "server_name": "Mine" } ]""");

        var servers = await CreateService(handler).GetServersAsync(_gamePath);

        Assert.Equal("Mine", Assert.Single(servers).Name);
    }

    [Fact]
    public async Task GetServersAsync_EmptyList_ReturnsEmpty()
    {
        var handler = new StubHttpMessageHandler();
        handler.Map(DefaultListUrl, "[]");

        Assert.Empty(await CreateService(handler).GetServersAsync(null));
    }

    [Fact]
    public async Task GetServersAsync_HttpError_ThrowsLobbyUnavailable()
    {
        var handler = new FixedResponseHandler(() => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        await Assert.ThrowsAsync<LobbyUnavailableException>(() => CreateService(handler).GetServersAsync(null));
    }

    [Fact]
    public async Task GetServersAsync_NotJson_ThrowsLobbyUnavailable()
    {
        var handler = new StubHttpMessageHandler();
        handler.Map(DefaultListUrl, "<html>Bad gateway</html>");

        await Assert.ThrowsAsync<LobbyUnavailableException>(() => CreateService(handler).GetServersAsync(null));
    }

    [Fact]
    public async Task GetServersAsync_Timeout_ThrowsLobbyUnavailable()
    {
        var handler = new FixedResponseHandler(() => throw new TaskCanceledException("The request timed out"));

        await Assert.ThrowsAsync<LobbyUnavailableException>(() => CreateService(handler).GetServersAsync(null));
    }

    [Fact]
    public async Task GetServersAsync_NoConnection_ThrowsLobbyUnavailable()
    {
        var handler = new FixedResponseHandler(() => throw new HttpRequestException("No such host"));

        await Assert.ThrowsAsync<LobbyUnavailableException>(() => CreateService(handler).GetServersAsync(null));
    }

    [Fact]
    public async Task GetServersAsync_Cancelled_ThrowsCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var handler = new FixedResponseHandler(() => throw new TaskCanceledException());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CreateService(handler).GetServersAsync(null, cts.Token));
    }

    private sealed class FixedResponseHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond());
    }
}
