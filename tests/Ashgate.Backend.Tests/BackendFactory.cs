using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ashgate.Backend.Tests;

// Runs the app in the "Testing" environment, so a developer's appsettings.Development.local.json is never used.
public sealed class BackendFactory(
    string? connectionString = null,
    IReadOnlyDictionary<string, string?>? settings = null,
    TimeProvider? clock = null) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration(config =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"ConnectionStrings:{Database.ConnectionStringName}"] = connectionString,
            });
            if (settings is not null)
            {
                config.AddInMemoryCollection(settings);
            }
        });
        if (clock is not null)
        {
            builder.ConfigureTestServices(services => services.AddSingleton(clock));
        }
    }
}

public static class StartupAssert
{
    // A failed ValidateOnStart surfaces as OptionsValidationException or, when the app's own Run() disposes the host first,
    // ObjectDisposedException, depending on timing. Anything else is a real crash and fails the test.
    public static void Fails(BackendFactory factory)
    {
        var error = Record.Exception(() => factory.Services);
        Assert.NotNull(error);
        Assert.True(error is OptionsValidationException or ObjectDisposedException, $"Unexpected startup failure: {error}");
    }
}

// Keeps every log entry of the app it's added to, so tests can count them.
public sealed class ListLoggerProvider : ILoggerProvider
{
    private readonly List<(string Category, LogLevel Level, string Message)> _entries = [];

    public (string Category, LogLevel Level, string Message)[] Entries
    {
        get { lock (_entries) { return _entries.ToArray(); } }
    }

    public string[] Messages => Entries.Select(e => e.Message).ToArray();

    public ILogger CreateLogger(string categoryName) => new ListLogger(this, categoryName);

    public void Dispose() { }

    private sealed class ListLogger(ListLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (provider._entries)
            {
                provider._entries.Add((category, logLevel, formatter(state, exception)));
            }
        }
    }
}

// A clock tests can move forward.
public sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
