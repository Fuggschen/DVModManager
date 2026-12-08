using DVModManager.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DVModManager.Tests.Services;

public class LoggingSetupTests
{
    private sealed class CapturingProvider : ILoggerProvider
    {
        public List<(string Category, LogLevel Level)> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, Entries);
        public void Dispose() { }

        private sealed class CapturingLogger(string category, List<(string, LogLevel)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
                Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Add((category, logLevel));
        }
    }

    private static (ILoggerFactory Factory, CapturingProvider Provider) CreateFactory()
    {
        var provider = new CapturingProvider();
        var services = new ServiceCollection();
        services.AddLogging(b =>
        {
            b.AddProvider(provider);
            LoggingSetup.ConfigureFilters(b);
        });
        return (services.BuildServiceProvider().GetRequiredService<ILoggerFactory>(), provider);
    }

    [Theory]
    [InlineData("System.Net.Http.HttpClient.github.LogicalHandler")]
    [InlineData("System.Net.Http.HttpClient.nexus.ClientHandler")]
    [InlineData("Microsoft.Extensions.Http.DefaultHttpClientFactory")]
    public void FrameworkCategories_DropInformationAndDebug_KeepWarnings(string category)
    {
        var (factory, provider) = CreateFactory();
        var logger = factory.CreateLogger(category);

        logger.LogDebug("cleanup cycle");
        logger.LogInformation("Sending HTTP request");
        logger.LogWarning("warning");
        logger.LogError("error");

        Assert.Equal([LogLevel.Warning, LogLevel.Error], provider.Entries.Select(e => e.Level));
    }

    [Theory]
    [InlineData("DVModManager.ViewModels.MainWindowViewModel")]
    [InlineData("DVModManager.Services.ModInstallService")]
    public void AppCategories_LogFromDebug(string category)
    {
        var (factory, provider) = CreateFactory();
        var logger = factory.CreateLogger(category);

        logger.LogTrace("trace");
        logger.LogDebug("debug");
        logger.LogInformation("info");

        Assert.Equal([LogLevel.Debug, LogLevel.Information], provider.Entries.Select(e => e.Level));
    }
}
