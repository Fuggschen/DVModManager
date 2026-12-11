using DVModManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DVModManager.Tests.Services;

public class GameDetectionServiceTests : IDisposable
{
    private readonly GameDetectionService _service;

    public GameDetectionServiceTests()
    {
        _service = new GameDetectionService(NullLogger<GameDetectionService>.Instance);
    }

    public void Dispose()
    {
        _service.Dispose();
    }

    [Fact]
    public void ValidateGamePath_WhenValid_ReturnsTrue()
    {
        // Arrange
        string tempDir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        string dataDir = Path.Combine(tempDir, "DerailValley_Data");
        Directory.CreateDirectory(dataDir);

        try
        {
            // Act
            bool isValid = _service.ValidateGamePath(tempDir);

            // Assert
            Assert.True(isValid);
        }
        finally
        {
            // Cleanup
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ValidateGamePath_WhenInvalid_ReturnsFalse()
    {
        // Arrange
        string tempDir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(tempDir);

        try
        {
            // Act
            bool isValid = _service.ValidateGamePath(tempDir);

            // Assert
            Assert.False(isValid);
        }
        finally
        {
            // Cleanup
            Directory.Delete(tempDir, true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateGamePath_WhenNullOrEmpty_ReturnsFalse(string? path)
    {
        bool isValid = _service.ValidateGamePath(path!);
        Assert.False(isValid);
    }

    [Fact]
    public void ValidateGamePath_WhenNonExistentPath_ReturnsFalse()
    {
        string nonExistent = Path.Combine(Path.GetTempPath(), "NonExistent_" + Guid.NewGuid());
        bool isValid = _service.ValidateGamePath(nonExistent);
        Assert.False(isValid);
    }

    [Fact]
    public void IsGameRunning_DoesNotThrow()
    {
        // Should execute cleanly without exceptions
        var running = _service.IsGameRunning();
        Assert.IsType<bool>(running);
    }

    [Theory]
    [InlineData("DerailValley", true)]
    [InlineData("DerailValley.exe", true)]
    [InlineData("DerailValley.ex", true)] // Linux comm truncated to 15 chars under Proton
    [InlineData("derailvalley.ex", true)]
    [InlineData("wine64-preloader", false)]
    [InlineData("steam", false)]
    public void IsGameProcessName_MatchesGameNames(string name, bool expected)
    {
        Assert.Equal(expected, GameDetectionService.IsGameProcessName(name));
    }

    [Theory]
    [InlineData(@"Z:\home\user\.steam\steam\steamapps\common\Derail Valley\DerailValley.exe", true)]
    [InlineData(@"C:\Games\DerailValley.exe", true)]
    [InlineData("/home/user/.steam/steam/steamapps/common/Derail Valley/DerailValley.exe", true)]
    [InlineData("DerailValley.exe", true)]
    [InlineData(@"C:\windows\system32\winedevice.exe", false)]
    [InlineData(@"Z:\games\Derail Valley\UnityCrashHandler64.exe", false)]
    [InlineData("", false)]
    public void IsGameCommandLine_MatchesWineArgv0(string argv0, bool expected)
    {
        Assert.Equal(expected, GameDetectionService.IsGameCommandLine(argv0));
    }

    [Fact]
    public void ParseRunningAppId_ReadsSteamRegistryVdf()
    {
        const string vdf = """
            "Registry"
            {
                "HKCU"
                {
                    "Software"
                    {
                        "Valve"
                        {
                            "Steam"
                            {
                                "language"		"english"
                                "RunningAppID"		"588030"
                            }
                        }
                    }
                }
            }
            """;
        Assert.Equal(588030, GameDetectionService.ParseRunningAppId(vdf));
    }

    [Theory]
    [InlineData("\"RunningAppID\"\t\t\"0\"", 0)]
    [InlineData("\"runningappid\" \"588030\"", 588030)]
    public void ParseRunningAppId_ReadsValue(string vdf, int expected)
    {
        Assert.Equal(expected, GameDetectionService.ParseRunningAppId(vdf));
    }

    [Fact]
    public void ParseRunningAppId_WhenKeyMissing_ReturnsNull()
    {
        Assert.Null(GameDetectionService.ParseRunningAppId("\"Registry\" { \"HKCU\" { } }"));
    }
}
