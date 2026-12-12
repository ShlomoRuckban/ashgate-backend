using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Ashgate.Backend.Auth;

namespace Ashgate.Backend.Tests;

public class HealthTests
{
    [Fact]
    public async Task Health_returns_ok()
    {
        await using var factory = new BackendFactory();
        var response = await factory.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"status\":\"ok\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Health_ignores_a_bearer_token_and_needs_no_database()
    {
        await using var factory = new BackendFactory(connectionString: null);
        var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", System.Buffers.Text.Base64Url.EncodeToString(new byte[32]));
        var response = await factory.CreateClient().SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-01:00:00")]
    public async Task A_non_positive_session_lifetime_stops_the_app_at_startup(string lifetime)
    {
        await using var factory = new BackendFactory(settings: new Dictionary<string, string?> { ["Auth:SessionLifetime"] = lifetime });
        StartupAssert.Fails(factory);
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-01:00:00")]
    public async Task The_session_lifetime_validation_rejects_non_positive_values_and_names_the_setting(string lifetime)
    {
        await using var factory = new BackendFactory();
        var validators = factory.Services.GetServices<IValidateOptions<AuthOptions>>().ToArray();

        var results = validators.Select(v => v.Validate(Options.DefaultName, new AuthOptions { SessionLifetime = TimeSpan.Parse(lifetime) })).ToArray();

        var failure = Assert.Single(results, r => r.Failed);
        Assert.Contains("Auth:SessionLifetime", failure.FailureMessage);
        Assert.All(validators, v => Assert.False(v.Validate(Options.DefaultName, new AuthOptions { SessionLifetime = TimeSpan.FromMinutes(1) }).Failed));
    }

    [Fact]
    public async Task Tests_run_in_the_Testing_environment_so_local_settings_are_not_loaded()
    {
        await using var factory = new BackendFactory();
        Assert.Equal("Testing", factory.Services.GetRequiredService<IHostEnvironment>().EnvironmentName);
    }
}
