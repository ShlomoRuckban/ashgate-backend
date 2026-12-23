using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ashgate.Backend.Auth;
using Ashgate.Backend.Characters;
using Ashgate.Backend.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Ashgate.Backend.Tests;

// The test class shares one database, so every test uses fresh random account and character names.
public sealed class ItemStateTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly string ServerKey = "test-server-key-" + Guid.NewGuid().ToString("N");

    // Above long.MaxValue, so a signed store would show.
    private const ulong BigWord = 0xF000_0000_0000_0001;

    private static object Item(long id, string definitionId, string rarity = "Common", int level = 0, int count = 1) =>
        new { id, definitionId, rarity, level, count };

    // A state in the game's shapes: gear, a material stack and a rune in the inventory with gaps, worn gear, placed runes,
    // two pending chests and an enhancement generator.
    private static object FullState(uint version, long baseId = 1) => new
    {
        inventory = new object[]
        {
            new { slot = 0, item = Item(baseId, "gear.iron_sword", "Rare", level: 3) },
            new { slot = 2, item = Item(baseId + 1, "material.enhancement_stone", count: 57) },
            new { slot = 39, item = Item(baseId + 2, "rune.lunge_ember", "Epic") },
        },
        equipment = new object[]
        {
            new { slot = "weapon", item = Item(baseId + 3, "gear.bronze_sword", "Mythic", level: 10) },
            new { slot = "head", item = Item(baseId + 4, "gear.leather_cap", "Uncommon") },
        },
        runeBoard = new object[]
        {
            new { slot = 0, item = Item(baseId + 5, "rune.launcher_ember", "Mythic") },
            new { slot = 8, item = Item(baseId + 6, "rune.hook_frost") },
        },
        pendingChests = new object[]
        {
            new { contents = new object[] { new { definitionId = "gear.iron_helm", rarity = "Epic", count = 1 }, new { definitionId = "material.enhancement_stone", rarity = "Common", count = 12 } } },
            new { contents = new object[] { new { definitionId = "rune.lunge_ember", rarity = "Rare", count = 1 } } },
        },
        enhancementRng = new { s0 = BigWord, s1 = 2UL, s2 = 0UL, s3 = ulong.MaxValue },
        version,
    };

    private static object EmptyState(uint version) => new
    {
        inventory = Array.Empty<object>(),
        equipment = Array.Empty<object>(),
        runeBoard = Array.Empty<object>(),
        pendingChests = Array.Empty<object>(),
        enhancementRng = (object?)null,
        version,
    };

    [Fact]
    public async Task A_server_writes_an_item_state_and_reads_it_back_whole_and_the_owner_without_the_server_only_parts()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (token, character) = await NewOwnedCharacterAsync(client);

        var response = await WriteItemsAsync(client, character.Id, FullState(character.Version), ServerKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var written = (await response.Content.ReadFromJsonAsync<ItemStateResponse>())!;
        Assert.Equal([0, 2, 39], written.Inventory.Select(e => e.Slot));
        Assert.Equal(new ItemState(1, "gear.iron_sword", Rarity.Rare, 3, 1), written.Inventory[0].Item);
        Assert.Equal(new ItemState(2, "material.enhancement_stone", Rarity.Common, 0, 57), written.Inventory[1].Item);
        Assert.Equal(["head", "weapon"], written.Equipment.Select(e => e.Slot));
        Assert.Equal(new ItemState(4, "gear.bronze_sword", Rarity.Mythic, 10, 1), written.Equipment[1].Item);
        Assert.Equal([0, 8], written.RuneBoard.Select(e => e.Slot));
        Assert.Equal(2, written.PendingChests.Length);
        Assert.Equal(
            [new ChestItemState("gear.iron_helm", Rarity.Epic, 1), new ChestItemState("material.enhancement_stone", Rarity.Common, 12)],
            written.PendingChests[0].Contents);
        Assert.Equal([new ChestItemState("rune.lunge_ember", Rarity.Rare, 1)], written.PendingChests[1].Contents);
        Assert.Equal(new RngState(BigWord, 2, 0, ulong.MaxValue), written.EnhancementRng);
        Assert.NotEqual(character.Version, written.Version);

        var asServer = (await (await ReadItemsAsync(client, character.Id, serverKey: ServerKey)).Content.ReadFromJsonAsync<ItemStateResponse>())!;
        Assert.Equal(Json(written), Json(asServer));

        var ownerRead = await ReadItemsAsync(client, character.Id, token: token);
        Assert.Equal(HttpStatusCode.OK, ownerRead.StatusCode);
        var asOwner = (await ownerRead.Content.ReadFromJsonAsync<ItemStateResponse>())!;
        Assert.Equal(Json(written with { PendingChests = [new ChestState([]), new ChestState([])], EnhancementRng = null }), Json(asOwner));

        // The character read shows the same version.
        Assert.Equal(written.Version, (await ReadCharacterAsync(client, character.Id, token)).Version);
    }

    [Fact]
    public async Task A_new_character_reads_as_no_items_no_chests_and_no_generator()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (token, character) = await NewOwnedCharacterAsync(client);

        var state = (await (await ReadItemsAsync(client, character.Id, serverKey: ServerKey)).Content.ReadFromJsonAsync<ItemStateResponse>())!;

        Assert.Empty(state.Inventory);
        Assert.Empty(state.Equipment);
        Assert.Empty(state.RuneBoard);
        Assert.Empty(state.PendingChests);
        Assert.Null(state.EnhancementRng);
        Assert.Equal(character.Version, state.Version);
        Assert.Equal(HttpStatusCode.OK, (await ReadItemsAsync(client, character.Id, token: token)).StatusCode);
    }

    [Fact]
    public async Task Another_accounts_player_gets_404_and_reading_needs_auth()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;
        var other = await LoginAsync(client);

        Assert.Equal(HttpStatusCode.NotFound, (await ReadItemsAsync(client, character.Id, token: other)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReadItemsAsync(client, character.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReadItemsAsync(client, character.Id, serverKey: "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ReadItemsAsync(client, Guid.NewGuid(), serverKey: ServerKey)).StatusCode);
    }

    [Fact]
    public async Task An_item_write_without_auth_returns_401_and_with_a_player_session_403()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (token, character, before) = await CharacterWithItemsAsync(client);
        var body = EmptyState(character.Version);

        Assert.Equal(HttpStatusCode.Unauthorized, (await WriteItemsAsync(client, character.Id, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WriteItemsAsync(client, character.Id, body, serverKey: "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await WriteItemsAsync(client, character.Id, body, token: token)).StatusCode);

        await AssertUnchangedAsync(client, character.Id, before);
    }

    [Fact]
    public async Task A_second_write_replaces_the_whole_state()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;
        var first = (await (await WriteItemsAsync(client, character.Id, FullState(character.Version), ServerKey)).Content.ReadFromJsonAsync<ItemStateResponse>())!;

        // The sword moves from the inventory to the weapon slot, keeping its id, and the old weapon is gone.
        var second = await WriteItemsAsync(client, character.Id, new
        {
            inventory = Array.Empty<object>(),
            equipment = new[] { new { slot = "weapon", item = Item(1, "gear.iron_sword", "Rare", level: 4) } },
            runeBoard = Array.Empty<object>(),
            pendingChests = new[] { new { contents = new[] { new { definitionId = "gear.iron_helm", rarity = "Common", count = 1 } } } },
            enhancementRng = (object?)null,
            version = first.Version,
        }, ServerKey);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var stored = await StoredStateAsync(factory, character.Id);
        var sword = Assert.Single(stored.Items);
        Assert.Equal((1L, "weapon", (int?)null, 4), (sword.ItemId, sword.EquipmentSlot, sword.InventorySlot, sword.Level));
        var chest = Assert.Single(stored.Chests);
        Assert.Equal((0, 0, "gear.iron_helm"), (chest.Chest, chest.Row, chest.DefinitionId));
        Assert.Null(stored.Character.EnhancementRng0);
    }

    [Theory]
    [InlineData("""{"inventory":[{"slot":-1,"item":@ITEM}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].slot")]
    [InlineData("""{"inventory":[{"slot":500,"item":@ITEM}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].slot")]
    [InlineData("""{"inventory":[{"slot":1,"item":@ITEM},{"slot":1,"item":{"id":2,"definitionId":"gear.a","rarity":"Common","level":0,"count":1}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[1].slot")]
    [InlineData("""{"inventory":[{"slot":1,"item":@ITEM},{"slot":2,"item":@ITEM}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[1].item.id")]
    [InlineData("""{"inventory":[{"slot":1,"item":@ITEM}],"equipment":[{"slot":"weapon","item":@ITEM}],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "equipment[0].item.id")]
    [InlineData("""{"inventory":[{"slot":1,"item":@ITEM}],"equipment":[],"runeBoard":[{"slot":0,"item":@ITEM}],"pendingChests":[],"enhancementRng":null,"version":V}""", "runeBoard[0].item.id")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":0,"definitionId":"gear.a","rarity":"Common","level":0,"count":1}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].item.id")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":9007199254740992,"definitionId":"gear.a","rarity":"Common","level":0,"count":1}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].item.id")]
    [InlineData("""{"inventory":[],"equipment":[{"slot":"head","item":{"id":9223372036854775807,"definitionId":"gear.a","rarity":"Common","level":0,"count":1}}],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "equipment[0].item.id")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":-5,"definitionId":"gear.a","rarity":"Common","level":0,"count":1}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].item.id")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":1,"definitionId":"Gear.A","rarity":"Common","level":0,"count":1}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].item.definitionId")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":1,"definitionId":"gear..a","rarity":"Common","level":0,"count":1}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].item.definitionId")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":1,"definitionId":"","rarity":"Common","level":0,"count":1}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].item.definitionId")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":1,"definitionId":null,"rarity":"Common","level":0,"count":1}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].item.definitionId")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":1,"definitionId":"gear.a","rarity":"Common","level":-1,"count":1}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].item.level")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":1,"definitionId":"gear.a","rarity":"Common","level":21,"count":1}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].item.level")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":1,"definitionId":"gear.a","rarity":"Common","level":0,"count":0}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].item.count")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":1,"definitionId":"gear.a","rarity":"Common","level":0,"count":10000}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].item.count")]
    [InlineData("""{"inventory":[{"slot":0,"item":null}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0].item")]
    [InlineData("""{"inventory":[null],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory[0]")]
    [InlineData("""{"inventory":null,"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "inventory")]
    [InlineData("""{"inventory":[],"equipment":[{"slot":"Weapon","item":@ITEM}],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "equipment[0].slot")]
    [InlineData("""{"inventory":[],"equipment":[{"slot":"off.hand","item":@ITEM}],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "equipment[0].slot")]
    [InlineData("""{"inventory":[],"equipment":[{"slot":"","item":@ITEM}],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "equipment[0].slot")]
    [InlineData("""{"inventory":[],"equipment":[{"slot":"ssssssssssssssssssssssssssssssssx","item":@ITEM}],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "equipment[0].slot")]
    [InlineData("""{"inventory":[],"equipment":[{"slot":"head","item":@ITEM},{"slot":"head","item":{"id":2,"definitionId":"gear.a","rarity":"Common","level":0,"count":1}}],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "equipment[1].slot")]
    [InlineData("""{"inventory":[],"equipment":[{"slot":"head","item":{"id":1,"definitionId":"gear.a","rarity":"Common","level":0,"count":2}}],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "equipment[0].item.count")]
    [InlineData("""{"inventory":[],"equipment":null,"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "equipment")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[{"slot":100,"item":@ITEM}],"pendingChests":[],"enhancementRng":null,"version":V}""", "runeBoard[0].slot")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[{"slot":-1,"item":@ITEM}],"pendingChests":[],"enhancementRng":null,"version":V}""", "runeBoard[0].slot")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[{"slot":3,"item":@ITEM},{"slot":3,"item":{"id":2,"definitionId":"rune.b","rarity":"Common","level":0,"count":1}}],"pendingChests":[],"enhancementRng":null,"version":V}""", "runeBoard[1].slot")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[{"slot":0,"item":{"id":1,"definitionId":"rune.a","rarity":"Common","level":1,"count":1}}],"pendingChests":[],"enhancementRng":null,"version":V}""", "runeBoard[0].item.level")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[{"slot":0,"item":{"id":1,"definitionId":"rune.a","rarity":"Common","level":0,"count":2}}],"pendingChests":[],"enhancementRng":null,"version":V}""", "runeBoard[0].item.count")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":null,"pendingChests":[],"enhancementRng":null,"version":V}""", "runeBoard")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[{"contents":[]}],"enhancementRng":null,"version":V}""", "pendingChests[0].contents")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[{"contents":null}],"enhancementRng":null,"version":V}""", "pendingChests[0].contents")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[{"contents":[{"definitionId":"gear.a","rarity":"Common","count":0}]}],"enhancementRng":null,"version":V}""", "pendingChests[0].contents[0].count")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[{"contents":[{"definitionId":"gear.a","rarity":"Common","count":10000}]}],"enhancementRng":null,"version":V}""", "pendingChests[0].contents[0].count")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[{"contents":[{"definitionId":"Gear","rarity":"Common","count":1}]}],"enhancementRng":null,"version":V}""", "pendingChests[0].contents[0].definitionId")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[{"contents":[null]}],"enhancementRng":null,"version":V}""", "pendingChests[0].contents[0]")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[null],"enhancementRng":null,"version":V}""", "pendingChests[0]")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":null,"enhancementRng":null,"version":V}""", "pendingChests")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":{"s0":0,"s1":0,"s2":0,"s3":0},"version":V}""", "enhancementRng")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":{"s0":0,"s1":7,"s2":0,"s3":0},"version":V}""", "enhancementRng")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":{"s0":-1,"s1":7,"s2":1,"s3":0},"version":V}""", "body")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":{"s0":1,"s1":7},"version":V}""", "body")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[],"version":V}""", "body")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":1,"definitionId":"gear.a","rarity":"common","level":0,"count":1}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "body")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":1,"definitionId":"gear.a","rarity":4,"level":0,"count":1}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "body")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":1,"definitionId":"gear.a","rarity":"Common","level":0}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "body")]
    [InlineData("""{"inventory":[{"slot":0,"item":{"id":"1","definitionId":"gear.a","rarity":"Common","level":0,"count":1}}],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null,"version":V}""", "body")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[{"contents":[{"definitionId":"gear.a","rarity":"Legendary","count":1}]}],"enhancementRng":null,"version":V}""", "body")]
    [InlineData("""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[],"enhancementRng":null}""", "body")]
    [InlineData("""[]""", "body")]
    public async Task An_invalid_item_state_returns_a_400_problem_naming_the_field_and_changes_nothing(string body, string errorKey)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (_, character, before) = await CharacterWithItemsAsync(client);
        var json = body
            .Replace("@ITEM", """{"id":1,"definitionId":"gear.a","rarity":"Common","level":0,"count":1}""")
            .Replace("V", character.Version.ToString());

        var response = await WriteRawItemsAsync(client, character.Id, json, "application/json");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty(errorKey, out _), $"no '{errorKey}' error in {problem.RootElement}");
        await AssertUnchangedAsync(client, character.Id, before);
    }

    [Fact]
    public async Task Values_at_the_edges_of_the_bounds_are_accepted()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;
        var longId = "a." + new string('b', ItemLimits.IdMaxLength - 2);

        var response = await WriteItemsAsync(client, character.Id, new
        {
            inventory = Enumerable.Range(0, ItemLimits.InventorySlots)
                .Select(i => new { slot = i, item = Item(i + 1, i == 0 ? longId : "material.ore", count: i == 1 ? ItemLimits.MaxCount : 1, level: i == 2 ? ItemLimits.MaxLevel : 0) })
                .ToArray(),
            equipment = Enumerable.Range(0, ItemLimits.MaxEquipmentSlots)
                .Select(i => new { slot = i == 0 ? new string('s', ItemLimits.EquipmentSlotMaxLength) : $"slot_{i}", item = Item(1000 + i, "gear.a", level: ItemLimits.MaxLevel) })
                .ToArray(),
            runeBoard = Enumerable.Range(0, ItemLimits.RuneBoardSlots).Select(i => new { slot = i, item = Item(2000 + i, "rune.a", "Mythic") }).ToArray(),
            pendingChests = Enumerable.Range(0, 2)
                .Select(c => new { contents = Enumerable.Range(0, c == 0 ? ItemLimits.MaxChestRows : 1).Select(_ => new { definitionId = c == 1 ? longId : "material.ore", rarity = "Common", count = ItemLimits.MaxCount }).ToArray() })
                .ToArray(),
            enhancementRng = new { s0 = 0UL, s1 = 0UL, s2 = 1UL, s3 = ulong.MaxValue },
            version = character.Version,
        }, ServerKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await StoredStateAsync(factory, character.Id);
        Assert.Equal(ItemLimits.InventorySlots + ItemLimits.MaxEquipmentSlots + ItemLimits.RuneBoardSlots, stored.Items.Count);
        Assert.Equal(ItemLimits.MaxChestRows + 1, stored.Chests.Count);
        Assert.Equal((0UL, ulong.MaxValue), (stored.Character.EnhancementRng0!.Value, stored.Character.EnhancementRng3!.Value));
        Assert.Equal(longId, stored.Chests.Single(r => r.Chest == 1).DefinitionId);
    }

    [Fact]
    public async Task The_most_pending_chests_each_full_are_stored()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;

        var response = await WriteItemsAsync(client, character.Id, new
        {
            inventory = Array.Empty<object>(),
            equipment = Array.Empty<object>(),
            runeBoard = Array.Empty<object>(),
            pendingChests = FullChests(ItemOptions.DefaultMaxPendingChests, ItemLimits.MaxChestRows),
            enhancementRng = (object?)null,
            version = character.Version,
        }, ServerKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await StoredStateAsync(factory, character.Id);
        Assert.Equal(ItemOptions.DefaultMaxPendingChests * ItemLimits.MaxChestRows, stored.Chests.Count);
        Assert.Equal(ItemOptions.DefaultMaxPendingChests, stored.Chests.Select(r => r.Chest).Distinct().Count());
    }

    // A null setting falls back to the default, as a missing one does.
    [Theory]
    [InlineData("3", 3)]
    [InlineData(null, ItemOptions.DefaultMaxPendingChests)]
    [InlineData("500", ItemOptions.MaxSettablePendingChests)]
    public async Task The_chest_cap_comes_from_configuration(string? setting, int cap)
    {
        await using var factory = await StartAsync(new Dictionary<string, string?> { ["Items:MaxPendingChests"] = setting });
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;
        object Body(int chests, uint version) => new
        {
            inventory = Array.Empty<object>(),
            equipment = Array.Empty<object>(),
            runeBoard = Array.Empty<object>(),
            pendingChests = FullChests(chests, 1),
            enhancementRng = (object?)null,
            version,
        };

        var atCap = await WriteItemsAsync(client, character.Id, Body(cap, character.Version), ServerKey);
        Assert.Equal(HttpStatusCode.OK, atCap.StatusCode);
        var version = (await atCap.Content.ReadFromJsonAsync<ItemStateResponse>())!.Version;

        var pastCap = await WriteItemsAsync(client, character.Id, Body(cap + 1, version), ServerKey);
        Assert.Equal(HttpStatusCode.BadRequest, pastCap.StatusCode);
        using var problem = JsonDocument.Parse(await pastCap.Content.ReadAsStringAsync());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("pendingChests", out _), $"no 'pendingChests' error in {problem.RootElement}");
        Assert.Equal(cap, (await StoredStateAsync(factory, character.Id)).Chests.Count);
    }

    [Fact]
    public async Task A_player_over_a_lowered_chest_cap_can_still_save_without_more_chests()
    {
        await using var before = await StartAsync();
        var client = before.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;
        var version = await WriteChestsAsync(client, character.Id, 5, character.Version);
        Assert.NotNull(version);

        await using var lowered = await StartAsync(new Dictionary<string, string?> { ["Items:MaxPendingChests"] = "3" });
        var loweredClient = lowered.CreateClient();
        Assert.Null(await WriteChestsAsync(loweredClient, character.Id, 6, version!.Value));
        version = await WriteChestsAsync(loweredClient, character.Id, 5, version!.Value);
        Assert.NotNull(version);
        version = await WriteChestsAsync(loweredClient, character.Id, 4, version!.Value);
        Assert.NotNull(version);
        Assert.Null(await WriteChestsAsync(loweredClient, character.Id, 5, version!.Value));
        Assert.Equal(4, (await StoredStateAsync(lowered, character.Id)).Chests.Count);
    }

    // The new version on 200; null on a 400 naming pendingChests.
    private static async Task<uint?> WriteChestsAsync(HttpClient client, Guid id, int chests, uint version)
    {
        var response = await WriteItemsAsync(client, id, new
        {
            inventory = Array.Empty<object>(),
            equipment = Array.Empty<object>(),
            runeBoard = Array.Empty<object>(),
            pendingChests = FullChests(chests, 1),
            enhancementRng = (object?)null,
            version,
        }, ServerKey);
        if (response.StatusCode == HttpStatusCode.OK)
        {
            return (await response.Content.ReadFromJsonAsync<ItemStateResponse>())!.Version;
        }
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("pendingChests", out _), $"no 'pendingChests' error in {problem.RootElement}");
        return null;
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("501")]
    public async Task A_chest_cap_outside_1_to_500_stops_the_app_at_startup(string setting)
    {
        await using var factory = new BackendFactory(postgres.ConnectionString, new Dictionary<string, string?> { ["Items:MaxPendingChests"] = setting });
        StartupAssert.Fails(factory);
    }

    private static object[] FullChests(int chests, int rows) =>
        Enumerable.Range(0, chests)
            .Select(_ => (object)new
            {
                contents = Enumerable.Range(0, rows)
                    .Select(_ => new { definitionId = "material.ore", rarity = "Common", count = 1 }).ToArray(),
            })
            .ToArray();

    [Theory]
    [InlineData("inventory")]
    [InlineData("equipment")]
    [InlineData("runeBoard")]
    [InlineData("pendingChests")]
    [InlineData("chestRows")]
    [InlineData("definitionId")]
    [InlineData("chestDefinitionId")]
    public async Task One_past_each_size_bound_returns_400(string what)
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (_, character, before) = await CharacterWithItemsAsync(client);
        object[] None() => [];
        var body = new
        {
            inventory = what switch
            {
                "inventory" => Enumerable.Range(0, ItemLimits.InventorySlots + 1).Select(i => (object)new { slot = i % ItemLimits.InventorySlots, item = Item(i + 1, "material.ore") }).ToArray(),
                "definitionId" => [new { slot = 0, item = Item(1, "a." + new string('b', ItemLimits.IdMaxLength - 1)) }],
                _ => None(),
            },
            equipment = what == "equipment"
                ? Enumerable.Range(0, ItemLimits.MaxEquipmentSlots + 1).Select(i => (object)new { slot = $"slot_{i}", item = Item(i + 1, "gear.a") }).ToArray()
                : None(),
            runeBoard = what == "runeBoard"
                ? Enumerable.Range(0, ItemLimits.RuneBoardSlots + 1).Select(i => (object)new { slot = i % ItemLimits.RuneBoardSlots, item = Item(i + 1, "rune.a") }).ToArray()
                : None(),
            pendingChests = what switch
            {
                "pendingChests" => FullChests(ItemOptions.DefaultMaxPendingChests + 1, 1),
                "chestRows" => [new { contents = Enumerable.Range(0, ItemLimits.MaxChestRows + 1).Select(_ => new { definitionId = "gear.a", rarity = "Common", count = 1 }).ToArray() }],
                "chestDefinitionId" => [new { contents = new[] { new { definitionId = "a." + new string('b', ItemLimits.IdMaxLength - 1), rarity = "Common", count = 1 } } }],
                _ => None(),
            },
            enhancementRng = (object?)null,
            version = character.Version,
        };
        var key = what switch
        {
            "chestRows" => "pendingChests[0].contents",
            "definitionId" => "inventory[0].item.definitionId",
            "chestDefinitionId" => "pendingChests[0].contents[0].definitionId",
            _ => what,
        };

        var response = await WriteItemsAsync(client, character.Id, body, ServerKey);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty(key, out _), $"no '{key}' error in {problem.RootElement}");
        await AssertUnchangedAsync(client, character.Id, before);
    }

    [Fact]
    public async Task A_non_json_item_body_returns_a_400_problem()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (_, character, before) = await CharacterWithItemsAsync(client);

        var response = await WriteRawItemsAsync(client, character.Id, "inventory=1", "text/plain");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        await AssertUnchangedAsync(client, character.Id, before);
    }

    [Fact]
    public async Task The_database_refuses_items_and_chests_outside_the_invariants()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        var id = character.Id;

        async Task Refused(string constraint, FormattableString sql)
        {
            var e = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(sql));
            Assert.Equal(constraint, e.ConstraintName);
        }

        await Refused("CK_CharacterItems_Level", $"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\", \"InventorySlot\") VALUES ({id}, 1, 'gear.a', 'Common', 21, 1, 0)");
        await Refused("CK_CharacterItems_Count", $"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\", \"InventorySlot\") VALUES ({id}, 1, 'gear.a', 'Common', 0, 0, 0)");
        await Refused("CK_CharacterItems_ItemId", $"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\", \"InventorySlot\") VALUES ({id}, 0, 'gear.a', 'Common', 0, 1, 0)");
        await Refused("CK_CharacterItems_ItemId", $"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\", \"InventorySlot\") VALUES ({id}, {ItemLimits.MaxItemId + 1}, 'gear.a', 'Common', 0, 1, 0)");
        await Refused("CK_CharacterItems_Rarity", $"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\", \"InventorySlot\") VALUES ({id}, 1, 'gear.a', 'Legendary', 0, 1, 0)");
        await Refused("CK_CharacterItems_Place", $"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\") VALUES ({id}, 1, 'gear.a', 'Common', 0, 1)");
        await Refused("CK_CharacterItems_Place", $"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\", \"InventorySlot\", \"RuneSlot\") VALUES ({id}, 1, 'gear.a', 'Common', 0, 1, 0, 0)");
        await Refused("CK_CharacterItems_InventorySlot", $"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\", \"InventorySlot\") VALUES ({id}, 1, 'gear.a', 'Common', 0, 1, 500)");
        await Refused("CK_CharacterItems_EquipmentSlot", $"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\", \"EquipmentSlot\") VALUES ({id}, 1, 'gear.a', 'Common', 0, 2, 'head')");
        await Refused("CK_CharacterItems_RuneSlot", $"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\", \"RuneSlot\") VALUES ({id}, 1, 'rune.a', 'Common', 1, 1, 0)");
        await Refused("CK_CharacterChestItems_Count", $"INSERT INTO \"CharacterChestItems\" VALUES ({id}, 0, 0, 'gear.a', 'Common', 0)");
        await Refused("CK_CharacterChestItems_Chest", $"INSERT INTO \"CharacterChestItems\" VALUES ({id}, -1, 0, 'gear.a', 'Common', 1)");
        await Refused("CK_CharacterChestItems_Row",$"INSERT INTO \"CharacterChestItems\" VALUES ({id}, 0, 500, 'gear.a', 'Common', 1)");
        await Refused("CK_Characters_EnhancementRng", $"UPDATE \"Characters\" SET \"EnhancementRng0\" = 5 WHERE \"Id\" = {id}");
        await Refused("CK_Characters_EnhancementRng", $"UPDATE \"Characters\" SET \"EnhancementRng0\" = 5, \"EnhancementRng1\" = 0, \"EnhancementRng2\" = 0, \"EnhancementRng3\" = 0 WHERE \"Id\" = {id}");

        // Two items in one slot, and one id twice on one character.
        await db.Database.ExecuteSqlAsync($"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\", \"InventorySlot\") VALUES ({id}, 1, 'gear.a', 'Common', 0, 1, 0)");
        var slot = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
            $"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\", \"InventorySlot\") VALUES ({id}, 2, 'gear.a', 'Common', 0, 1, 0)"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, slot.SqlState);
        var twice = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
            $"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\", \"RuneSlot\") VALUES ({id}, 1, 'rune.a', 'Common', 0, 1, 0)"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, twice.SqlState);
    }

    [Fact]
    public async Task A_stale_version_returns_a_409_problem_and_changes_nothing()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;
        var first = (await (await WriteItemsAsync(client, character.Id, FullState(character.Version), ServerKey)).Content.ReadFromJsonAsync<ItemStateResponse>())!;

        var stale = await WriteItemsAsync(client, character.Id, EmptyState(character.Version), ServerKey);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("application/problem+json", stale.Content.Headers.ContentType?.MediaType);
        var stored = await StoredStateAsync(factory, character.Id);
        Assert.Equal((first.Version, 7, 3), (stored.Character.Version, stored.Items.Count, stored.Chests.Count));
    }

    [Fact]
    public async Task Item_skill_and_progress_writes_share_the_version()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;

        // An item write makes the version a progress or skill server holds stale...
        var items = (await (await WriteItemsAsync(client, character.Id, EmptyState(character.Version), ServerKey)).Content.ReadFromJsonAsync<ItemStateResponse>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await WriteProgressAsync(client, character.Id, new { level = 2, xp = 0L, currency = 0L, version = character.Version })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await WriteSkillsAsync(client, character.Id, character.Version)).StatusCode);

        // ...and a progress or skill write makes the version an item server holds stale.
        var progress = await WriteProgressAsync(client, character.Id, new { level = 2, xp = 0L, currency = 0L, version = items.Version });
        Assert.Equal(HttpStatusCode.OK, progress.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await WriteItemsAsync(client, character.Id, EmptyState(items.Version), ServerKey)).StatusCode);
        var afterProgress = (await progress.Content.ReadFromJsonAsync<CharacterResponse>())!.Version;
        var skills = await WriteSkillsAsync(client, character.Id, afterProgress);
        Assert.Equal(HttpStatusCode.OK, skills.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await WriteItemsAsync(client, character.Id, EmptyState(afterProgress), ServerKey)).StatusCode);
    }

    [Fact]
    public async Task An_item_write_with_an_unchanged_state_still_takes_a_new_version()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;

        var response = await WriteItemsAsync(client, character.Id, EmptyState(character.Version), ServerKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEqual(character.Version, (await response.Content.ReadFromJsonAsync<ItemStateResponse>())!.Version);
    }

    [Fact]
    public async Task Parallel_item_writes_with_the_same_version_give_one_200_and_409s()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        for (var round = 0; round < 10; round++)
        {
            var character = (await NewOwnedCharacterAsync(client)).Character;

            // Every write puts the same item id in its own slot, so two writes racing on the key, or a mix of two writes, would show.
            var responses = await Task.WhenAll(Enumerable.Range(1, 8).Select(i => WriteItemsAsync(client, character.Id, new
            {
                inventory = new[] { new { slot = i, item = Item(1, "gear.a", level: i) } },
                equipment = Array.Empty<object>(),
                runeBoard = Array.Empty<object>(),
                pendingChests = new[] { new { contents = Enumerable.Range(0, i).Select(_ => new { definitionId = "gear.a", rarity = "Common", count = 1 }).ToArray() } },
                enhancementRng = new { s0 = (ulong)i, s1 = 1UL, s2 = 0UL, s3 = 0UL },
                version = character.Version,
            }, ServerKey)));

            var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.All(responses.Where(r => r != winner), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
            var written = (await winner.Content.ReadFromJsonAsync<ItemStateResponse>())!;
            var stored = await StoredStateAsync(factory, character.Id);
            var slot = written.Inventory.Single().Slot;
            var item = Assert.Single(stored.Items);
            Assert.Equal((slot, slot), (item.InventorySlot!.Value, item.Level));
            Assert.Equal(slot, stored.Chests.Count);
            Assert.Equal((ulong)slot, stored.Character.EnhancementRng0);
            Assert.Equal(written.Version, stored.Character.Version);
        }
    }

    [Fact]
    public async Task An_item_write_for_an_unknown_character_returns_404()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();

        var response = await WriteItemsAsync(client, Guid.NewGuid(), EmptyState(1u), ServerKey);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Deleting_a_character_deletes_its_items_and_chests()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (token, character) = await NewOwnedCharacterAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await WriteItemsAsync(client, character.Id, FullState(character.Version), ServerKey)).StatusCode);

        var delete = new HttpRequestMessage(HttpMethod.Delete, $"/characters/{character.Id}");
        delete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(delete)).StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        Assert.False(await db.CharacterItems.AnyAsync(i => i.CharacterId == character.Id));
        Assert.False(await db.CharacterChestItems.AnyAsync(r => r.CharacterId == character.Id));
    }

    [Fact]
    public async Task The_same_item_id_may_sit_on_two_characters_while_it_changes_hands()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var giver = (await NewOwnedCharacterAsync(client)).Character;
        var taker = (await NewOwnedCharacterAsync(client)).Character;
        var id = await NextIdAsync(client);
        object Holding(uint version) => new
        {
            inventory = new[] { new { slot = 0, item = Item(id, "gear.iron_helm", "Epic") } },
            equipment = Array.Empty<object>(),
            runeBoard = Array.Empty<object>(),
            pendingChests = Array.Empty<object>(),
            enhancementRng = (object?)null,
            version,
        };
        Assert.Equal(HttpStatusCode.OK, (await WriteItemsAsync(client, giver.Id, Holding(giver.Version), ServerKey)).StatusCode);

        // The taker picked the thrown helm up and is saved before the giver.
        Assert.Equal(HttpStatusCode.OK, (await WriteItemsAsync(client, taker.Id, Holding(taker.Version), ServerKey)).StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().CharacterItems.CountAsync(i => i.ItemId == id));
    }

    [Fact]
    public async Task The_next_item_id_is_above_every_stored_id_and_never_goes_back()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var (token, first) = await NewOwnedCharacterAsync(client);
        var second = (await NewOwnedCharacterAsync(client)).Character;
        var start = await NextIdAsync(client);
        Assert.True(start >= 1);

        // The highest id sits on the rune board, then in the equipment: both count, not only the inventory.
        var highest = start + 1000;
        Assert.Equal(HttpStatusCode.OK, (await WriteItemsAsync(client, first.Id, new
        {
            inventory = new[] { new { slot = 0, item = Item(start, "gear.a") } },
            equipment = new[] { new { slot = "head", item = Item(highest - 1, "gear.a") } },
            runeBoard = new[] { new { slot = 0, item = Item(highest, "rune.a") } },
            pendingChests = new[] { new { contents = new[] { new { definitionId = "gear.a", rarity = "Common", count = 1 } } } },
            enhancementRng = (object?)null,
            version = first.Version,
        }, ServerKey)).StatusCode);
        Assert.Equal(highest + 1, await NextIdAsync(client));

        // Lower ids on another character don't lower it.
        Assert.Equal(HttpStatusCode.OK, (await WriteItemsAsync(client, second.Id, new
        {
            inventory = new[] { new { slot = 0, item = Item(start + 1, "gear.a") } },
            equipment = Array.Empty<object>(),
            runeBoard = Array.Empty<object>(),
            pendingChests = Array.Empty<object>(),
            enhancementRng = (object?)null,
            version = second.Version,
        }, ServerKey)).StatusCode);
        Assert.Equal(highest + 1, await NextIdAsync(client));

        // Neither does taking the items away or deleting the character, so a gone item's id isn't issued again.
        var firstVersion = (await (await ReadItemsAsync(client, first.Id, serverKey: ServerKey)).Content.ReadFromJsonAsync<ItemStateResponse>())!.Version;
        Assert.Equal(HttpStatusCode.OK, (await WriteItemsAsync(client, first.Id, EmptyState(firstVersion), ServerKey)).StatusCode);
        Assert.Equal(highest + 1, await NextIdAsync(client));
        var delete = new HttpRequestMessage(HttpMethod.Delete, $"/characters/{first.Id}");
        delete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(delete)).StatusCode);
        Assert.Equal(highest + 1, await NextIdAsync(client));
    }

    [Fact]
    public async Task The_next_item_id_is_above_a_stored_id_the_counter_missed()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var character = (await NewOwnedCharacterAsync(client)).Character;
        var above = await NextIdAsync(client) + 500;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().Database.ExecuteSqlAsync(
                $"INSERT INTO \"CharacterItems\" (\"CharacterId\", \"ItemId\", \"DefinitionId\", \"Rarity\", \"Level\", \"Count\", \"InventorySlot\") VALUES ({character.Id}, {above}, 'gear.a', 'Common', 0, 1, 0)");
        }

        Assert.Equal(above + 1, await NextIdAsync(client));
    }

    [Fact]
    public async Task The_next_item_id_is_for_game_servers_only()
    {
        await using var factory = await StartAsync();
        var client = factory.CreateClient();
        var token = await LoginAsync(client);

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetNextIdAsync(client)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetNextIdAsync(client, serverKey: "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetNextIdAsync(client, token: token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetNextIdAsync(client, serverKey: ServerKey)).StatusCode);
    }

    [Fact]
    public async Task The_contract_lists_the_rarities_and_marks_the_item_endpoints()
    {
        await using var factory = new BackendFactory();
        using var document = JsonDocument.Parse(await factory.CreateClient().GetStringAsync("/openapi/v1.json"));
        var root = document.RootElement;

        var rarity = root.GetProperty("components").GetProperty("schemas").GetProperty("Rarity");
        Assert.Equal(["Common", "Uncommon", "Rare", "Epic", "Mythic"], rarity.GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("string", rarity.GetProperty("type").GetString());

        string[] Schemes(string path, string method) =>
            root.GetProperty("paths").GetProperty(path).GetProperty(method).GetProperty("security").EnumerateArray()
                .SelectMany(s => s.EnumerateObject().Select(p => p.Name)).ToArray();
        Assert.Equal([GameServerAuthenticationHandler.SchemeName], Schemes("/characters/{id}/items", "put"));
        Assert.Equal([SessionAuthenticationHandler.SchemeName, GameServerAuthenticationHandler.SchemeName], Schemes("/characters/{id}/items", "get"));
        Assert.Equal([GameServerAuthenticationHandler.SchemeName], Schemes("/items/next-id", "get"));
    }

    private static string Json(ItemStateResponse state) => JsonSerializer.Serialize(state);

    private static string NewName() => "n" + Guid.NewGuid().ToString("N")[..11];

    private async Task<BackendFactory> StartAsync(IReadOnlyDictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Auth:DevLogin:Enabled"] = "true",
            ["GameServers:Keys:0"] = ServerKey,
        };
        foreach (var (key, value) in extra ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }
        var factory = new BackendFactory(postgres.ConnectionString, settings);
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AshgateDbContext>().Database.MigrateAsync();
        return factory;
    }

    private static async Task<string> LoginAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/auth/dev-login", new DevLoginRequest(NewName()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
    }

    private static async Task<(string Token, CharacterResponse Character)> NewOwnedCharacterAsync(HttpClient client)
    {
        var token = await LoginAsync(client);
        var request = new HttpRequestMessage(HttpMethod.Post, "/characters")
        {
            Content = JsonContent.Create(new CreateCharacterRequest(NewName(), CharacterClass.Warrior)),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (token, (await response.Content.ReadFromJsonAsync<CharacterResponse>())!);
    }

    private static async Task<long> NextIdAsync(HttpClient client)
    {
        var response = await GetNextIdAsync(client, serverKey: ServerKey);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<NextItemIdResponse>())!.NextId;
    }

    private static Task<HttpResponseMessage> GetNextIdAsync(HttpClient client, string? serverKey = null, string? token = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/items/next-id");
        Authorize(request, serverKey, token);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> WriteProgressAsync(HttpClient client, Guid id, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/characters/{id}/progress") { Content = JsonContent.Create(body) };
        Authorize(request, ServerKey, null);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> WriteSkillsAsync(HttpClient client, Guid id, uint version)
    {
        var body = new { advancedClass = (string?)null, skills = Array.Empty<object>(), skillbar = Array.Empty<object>(), version };
        var request = new HttpRequestMessage(HttpMethod.Put, $"/characters/{id}/skills") { Content = JsonContent.Create(body) };
        Authorize(request, ServerKey, null);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> WriteItemsAsync(HttpClient client, Guid id, object body, string? serverKey = null, string? token = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/characters/{id}/items") { Content = JsonContent.Create(body) };
        Authorize(request, serverKey, token);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> WriteRawItemsAsync(HttpClient client, Guid id, string body, string mediaType)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/characters/{id}/items") { Content = new StringContent(body, Encoding.UTF8, mediaType) };
        Authorize(request, ServerKey, null);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> ReadItemsAsync(HttpClient client, Guid id, string? serverKey = null, string? token = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/characters/{id}/items");
        Authorize(request, serverKey, token);
        return client.SendAsync(request);
    }

    private static async Task<CharacterResponse> ReadCharacterAsync(HttpClient client, Guid id, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/characters/{id}");
        Authorize(request, null, token);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CharacterResponse>())!;
    }

    private static void Authorize(HttpRequestMessage request, string? serverKey, string? token)
    {
        if (serverKey is not null)
        {
            request.Headers.Add(GameServerAuthenticationHandler.HeaderName, serverKey);
        }
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    private static async Task<(Character Character, List<CharacterItem> Items, List<CharacterChestItem> Chests)> StoredStateAsync(BackendFactory factory, Guid id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AshgateDbContext>();
        var character = await db.Characters.AsNoTracking().SingleAsync(c => c.Id == id);
        var items = await db.CharacterItems.AsNoTracking().Where(i => i.CharacterId == id).ToListAsync();
        var chests = await db.CharacterChestItems.AsNoTracking().Where(r => r.CharacterId == id).ToListAsync();
        return (character, items, chests);
    }

    // A character holding FullState, and its whole item state as a game server reads it.
    private static async Task<(string Token, CharacterResponse Character, string Before)> CharacterWithItemsAsync(HttpClient client)
    {
        var (token, character) = await NewOwnedCharacterAsync(client);
        var written = await WriteItemsAsync(client, character.Id, FullState(character.Version), ServerKey);
        Assert.Equal(HttpStatusCode.OK, written.StatusCode);
        var version = (await written.Content.ReadFromJsonAsync<ItemStateResponse>())!.Version;
        return (token, character with { Version = version }, await ServerReadJsonAsync(client, character.Id));
    }

    private static async Task<string> ServerReadJsonAsync(HttpClient client, Guid id)
    {
        var response = await ReadItemsAsync(client, id, serverKey: ServerKey);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    // The whole item state and the version, as a game server reads them.
    private static async Task AssertUnchangedAsync(HttpClient client, Guid id, string before) =>
        Assert.Equal(before, await ServerReadJsonAsync(client, id));
}
