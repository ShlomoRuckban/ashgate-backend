using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Ashgate.Backend.Auth;
using Ashgate.Backend.Characters;
using Ashgate.Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ashgate.Backend.Tests;

// Its own database: storing the highest id moves the item id counter for every character.
public sealed class ItemIdBoundTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly string ServerKey = "test-server-key-" + Guid.NewGuid().ToString("N");

    [Fact]
    public async Task The_highest_item_id_is_stored_and_the_next_id_is_one_above_it()
    {
        await using var factory = new BackendFactory(postgres.ConnectionString, new Dictionary<string, string?>
        {
            ["Auth:DevLogin:Enabled"] = "true",
            ["GameServers:Keys:0"] = ServerKey,
        });
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().Database.MigrateAsync();
        }
        var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/auth/dev-login", new DevLoginRequest("n" + Guid.NewGuid().ToString("N")[..11]));
        var token = (await login.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        var create = new HttpRequestMessage(HttpMethod.Post, "/characters")
        {
            Content = JsonContent.Create(new CreateCharacterRequest("n" + Guid.NewGuid().ToString("N")[..11], CharacterClass.Warrior)),
        };
        create.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var character = (await (await client.SendAsync(create)).Content.ReadFromJsonAsync<CharacterResponse>())!;

        var write = new HttpRequestMessage(HttpMethod.Put, $"/characters/{character.Id}/items")
        {
            Content = JsonContent.Create(new
            {
                inventory = new[] { new { slot = 0, item = new { id = ItemLimits.MaxItemId, definitionId = "gear.a", rarity = "Common", level = 0, count = 1 } } },
                equipment = Array.Empty<object>(),
                runeBoard = Array.Empty<object>(),
                pendingChests = Array.Empty<object>(),
                enhancementRng = (object?)null,
                version = character.Version,
            }),
        };
        write.Headers.Add(GameServerAuthenticationHandler.HeaderName, ServerKey);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(write)).StatusCode);

        var next = new HttpRequestMessage(HttpMethod.Get, "/items/next-id");
        next.Headers.Add(GameServerAuthenticationHandler.HeaderName, ServerKey);
        var response = await client.SendAsync(next);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ItemLimits.MaxItemId + 1, (await response.Content.ReadFromJsonAsync<NextItemIdResponse>())!.NextId);
    }
}
