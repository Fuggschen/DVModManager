using Microsoft.Extensions.Logging;

namespace DVModManager.Services;

/// <summary>
/// Log levels per category, shared by the app and its tests.
/// </summary>
public static class LoggingSetup
{
    /// <summary>
    /// The app's own categories log from Debug. HttpClient logs four Information lines per
    /// request and the client factory a Debug line per handler cleanup, which buried every
    /// user action, so framework categories only log warnings and errors.
    /// </summary>
    public static void ConfigureFilters(ILoggingBuilder builder)
    {
        builder.SetMinimumLevel(LogLevel.Debug);
        builder.AddFilter("System", LogLevel.Warning);
        builder.AddFilter("Microsoft", LogLevel.Warning);
    }
}
