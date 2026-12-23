using Ashgate.Backend.Auth;
using Ashgate.Backend.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ashgate.Backend.Characters;

// A character's inventory, equipment, rune board, pending reward chests and enhancement generator. The owner and game
// servers read it; only game servers write it, with the character's version, the same one progress and skill writes use.
public static class ItemEndpoints
{
    public static void MapItemEndpoints(this IEndpointRouteBuilder app)
    {
        var items = app.MapGroup("/characters/{id:guid}/items").WithTags("Characters");
        items.MapGet("/", Get)
            .RequireAuthorization(AuthPolicies.PlayerOrGameServer)
            .Produces(StatusCodes.Status401Unauthorized);
        items.MapPut("/", Set)
            .RequireAuthorization(AuthPolicies.GameServer)
            .WithJsonBody<ItemStateRequest>()
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapGet("/items/next-id", NextId)
            .WithTags("Items")
            .RequireAuthorization(AuthPolicies.GameServer)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    // A game server reads any character's; a player only their own (another account's is a 404), without the server-only parts.
    private static async Task<Results<Ok<ItemStateResponse>, NotFound>> Get(Guid id, HttpContext http, AshgateDbContext db, CancellationToken ct)
    {
        var server = AuthPolicies.IsGameServer(http.User);
        var query = db.Characters.AsNoTracking().Where(c => c.Id == id);
        if (!server)
        {
            var accountId = SessionAuthenticationHandler.AccountId(http.User);
            query = query.Where(c => c.AccountId == accountId);
        }
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var character = await query.SingleOrDefaultAsync(ct);
        if (character is null)
        {
            return TypedResults.NotFound();
        }
        var items = await db.CharacterItems.AsNoTracking().Where(i => i.CharacterId == id).ToListAsync(ct);
        var chests = await db.CharacterChestItems.AsNoTracking().Where(r => r.CharacterId == id).ToListAsync(ct);
        return TypedResults.Ok(Response(character, items, chests, server));
    }

    // Replaces the whole item state. A version that changed since the server read it is a 409, as for progress.
    private static async Task<Results<Ok<ItemStateResponse>, ValidationProblem, NotFound, ProblemHttpResult>> Set(
        Guid id, HttpRequest http, AshgateDbContext db, IOptions<ItemOptions> options, CancellationToken ct)
    {
        var request = await JsonBody.ReadAsync<ItemStateRequest>(http, ct);
        if (request is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["body"] = [$"Expected a JSON object with \"inventory\", \"equipment\", \"runeBoard\", \"pendingChests\", \"enhancementRng\" (null or "
                    + $"four unsigned integers \"s0\" to \"s3\") and integer \"version\"; rarity one of (exact case): {string.Join(", ", Enum.GetNames<Rarity>())}."],
            });
        }
        var errors = ItemLimits.Validate(request);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Locks the row, so a parallel write waits here and then sees the new version. xmin isn't part of "*".
        var character = await db.Characters
            .FromSql($"SELECT *, xmin FROM \"Characters\" WHERE \"Id\" = {id} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (character is null)
        {
            return TypedResults.NotFound();
        }
        if (character.Version != request.Version)
        {
            return CharacterEndpoints.StaleVersion();
        }
        // A player already over a lowered cap can still save, as long as their chest count doesn't grow.
        var cap = options.Value.PendingChestCap;
        if (request.PendingChests.Length > cap)
        {
            var stored = await db.CharacterChestItems.Where(r => r.CharacterId == id).Select(r => r.Chest).Distinct().CountAsync(ct);
            if (request.PendingChests.Length > stored)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["pendingChests"] = [$"At most {cap} pending chests, or no more than the {stored} already stored."],
                });
            }
        }

        await db.CharacterItems.Where(i => i.CharacterId == id).ExecuteDeleteAsync(ct);
        await db.CharacterChestItems.Where(r => r.CharacterId == id).ExecuteDeleteAsync(ct);
        var items = request.Inventory.Select(e => Row(id, e.Item, inventorySlot: e.Slot))
            .Concat(request.Equipment.Select(e => Row(id, e.Item, equipmentSlot: e.Slot)))
            .Concat(request.RuneBoard.Select(e => Row(id, e.Item, runeSlot: e.Slot)))
            .ToList();
        var chests = request.PendingChests
            .SelectMany((chest, c) => chest.Contents.Select((drop, r) => new CharacterChestItem
            {
                CharacterId = id,
                Chest = c,
                Row = r,
                DefinitionId = drop.DefinitionId,
                Rarity = drop.Rarity,
                Count = drop.Count,
            }))
            .ToList();
        db.CharacterItems.AddRange(items);
        db.CharacterChestItems.AddRange(chests);
        var rng = request.EnhancementRng;
        (character.EnhancementRng0, character.EnhancementRng1, character.EnhancementRng2, character.EnhancementRng3) =
            (rng?.S0, rng?.S1, rng?.S2, rng?.S3);
        // Forces the UPDATE, and so a new version, even when only the item rows changed.
        db.Entry(character).Property(c => c.Level).IsModified = true;
        try
        {
            await db.SaveChangesAsync(ct);
            if (items.Count > 0)
            {
                // Keeps the counter above every id ever stored, so a deleted or used-up item's id isn't issued again.
                var next = items.Max(i => i.ItemId) + 1;
                await db.Database.ExecuteSqlAsync(
                    $"INSERT INTO \"ItemIdCounter\" (\"Id\", \"Next\") VALUES ({ItemIdCounter.RowId}, {next}) ON CONFLICT (\"Id\") DO UPDATE SET \"Next\" = GREATEST(\"ItemIdCounter\".\"Next\", EXCLUDED.\"Next\")",
                    ct);
            }
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CharacterEndpoints.StaleVersion();
        }
        return TypedResults.Ok(Response(character, items, chests, server: true));
    }

    // Game servers only: where a new ItemIdAuthority starts. Above the counter and above every stored id, so it holds even
    // for rows the counter missed.
    private static async Task<Ok<NextItemIdResponse>> NextId(AshgateDbContext db, CancellationToken ct)
    {
        var next = await db.Database.SqlQuery<long>(
            $"SELECT GREATEST(COALESCE((SELECT \"Next\" FROM \"ItemIdCounter\" WHERE \"Id\" = {ItemIdCounter.RowId}), 1), COALESCE((SELECT MAX(\"ItemId\") FROM \"CharacterItems\"), 0) + 1) AS \"Value\"")
            .SingleAsync(ct);
        return TypedResults.Ok(new NextItemIdResponse(next));
    }

    private static CharacterItem Row(Guid characterId, ItemState item, int? inventorySlot = null, string? equipmentSlot = null, int? runeSlot = null) => new()
    {
        CharacterId = characterId,
        ItemId = item.Id,
        DefinitionId = item.DefinitionId,
        Rarity = item.Rarity,
        Level = item.Level,
        Count = item.Count,
        InventorySlot = inventorySlot,
        EquipmentSlot = equipmentSlot,
        RuneSlot = runeSlot,
    };

    private static ItemState Item(CharacterItem row) => new(row.ItemId, row.DefinitionId, row.Rarity, row.Level, row.Count);

    private static ItemStateResponse Response(Character character, List<CharacterItem> items, List<CharacterChestItem> chests, bool server)
    {
        var rng = character.EnhancementRng0 is { } s0 && server
            ? new RngState(s0, character.EnhancementRng1!.Value, character.EnhancementRng2!.Value, character.EnhancementRng3!.Value)
            : null;
        return new ItemStateResponse(
            items.Where(i => i.InventorySlot is not null).OrderBy(i => i.InventorySlot)
                .Select(i => new InventorySlotState(i.InventorySlot!.Value, Item(i))).ToArray(),
            items.Where(i => i.EquipmentSlot is not null).OrderBy(i => i.EquipmentSlot, StringComparer.Ordinal)
                .Select(i => new EquipmentSlotState(i.EquipmentSlot!, Item(i))).ToArray(),
            items.Where(i => i.RuneSlot is not null).OrderBy(i => i.RuneSlot)
                .Select(i => new RuneBoardSlotState(i.RuneSlot!.Value, Item(i))).ToArray(),
            chests.GroupBy(r => r.Chest).OrderBy(g => g.Key)
                .Select(g => new ChestState(server
                    ? g.OrderBy(r => r.Row).Select(r => new ChestItemState(r.DefinitionId, r.Rarity, r.Count)).ToArray()
                    : []))
                .ToArray(),
            rng,
            character.Version);
    }
}
