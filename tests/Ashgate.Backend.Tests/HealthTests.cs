using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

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
        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("Auth:SessionLifetime", error.ToString());
    }

    [Fact]
    public async Task Tests_run_in_the_Testing_environment_so_local_settings_are_not_loaded()
    {
        await using var factory = new BackendFactory();
        Assert.Equal("Testing", factory.Services.GetRequiredService<IHostEnvironment>().EnvironmentName);
    }
}
