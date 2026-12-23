using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ashgate.Backend.Json;

namespace Ashgate.Backend.Characters;

// The game's Rarity, lowest first.
[JsonConverter(typeof(ExactNameEnumConverter<Rarity>))]
public enum Rarity
{
    Common,
    Uncommon,
    Rare,
    Epic,
    Mythic,
}

// Basic invariants of a character's items. The bounds are the game's hard limits, which its tuning can't go past; the
// current sizes, stack sizes, item kinds and required levels are game data, so game servers check them.
public static partial class ItemLimits
{
    // The game's ItemTuning.MaxInventorySlots.
    public const int InventorySlots = 500;

    // The game's ItemTuning.MaxRuneBoardSlots.
    public const int RuneBoardSlots = 100;

    // Bounds the request; the game has 6 equipment slots.
    public const int MaxEquipmentSlots = 32;

    public const int EquipmentSlotMaxLength = 32;

    // The game's ItemData.MaxStackLimit.
    public const int MaxCount = 9999;

    // SR, 2026-12-23: the game caps enhancement at +10 for now and plans +20; game servers check the current cap.
    public const int MaxLevel = 20;

    public const int IdMaxLength = 64;

    // 2^53 - 1: exact in every JSON client, and the next id (one more) can't overflow.
    public const long MaxItemId = 9_007_199_254_740_991;

    // A chest holds at most the inventory's slot count of stacks (SR, 2026-12-23), and that count is at most 500.
    public const int MaxChestRows = InventorySlots;

    // The game's ItemData.IdPattern.
    [GeneratedRegex(@"^[a-z0-9_]+(\.[a-z0-9_]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex DefinitionIdPattern();

    // The game's ItemTuning slot pattern.
    [GeneratedRegex("^[a-z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex EquipmentSlotPattern();

    public static bool IsDefinitionId(string? id) => id is { Length: > 0 and <= IdMaxLength } && DefinitionIdPattern().IsMatch(id);

    public static bool IsEquipmentSlot(string? slot) => slot is { Length: > 0 and <= EquipmentSlotMaxLength } && EquipmentSlotPattern().IsMatch(slot);

    // The game's LootRng.TryRestore: a state with fewer than two non-zero words is refused.
    public static bool IsRestorable(RngState state) =>
        (state.S0 != 0 ? 1 : 0) + (state.S1 != 0 ? 1 : 0) + (state.S2 != 0 ? 1 : 0) + (state.S3 != 0 ? 1 : 0) >= 2;

    // Error messages keyed by field, empty when the state passes.
    public static Dictionary<string, string[]> Validate(ItemStateRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        var ids = new HashSet<long>();
        ValidatePlaced(request.Inventory, "inventory", InventorySlots, errors, ids, entry =>
            entry.Slot is < 0 or >= InventorySlots ? $"Slot must be 0 to {InventorySlots - 1}." : null);
        ValidatePlaced(request.Equipment, "equipment", MaxEquipmentSlots, errors, ids, entry =>
            IsEquipmentSlot(entry.Slot) ? null : $"Not an equipment slot id: a-z, 0-9 and '_', at most {EquipmentSlotMaxLength} characters.");
        ValidatePlaced(request.RuneBoard, "runeBoard", RuneBoardSlots, errors, ids, entry =>
            entry.Slot is < 0 or >= RuneBoardSlots ? $"Slot must be 0 to {RuneBoardSlots - 1}." : null);
        ValidateChests(request.PendingChests, errors);
        if (request.EnhancementRng is { } rng && !IsRestorable(rng))
        {
            errors["enhancementRng"] = ["A generator state needs at least two non-zero words (the game's LootRng.TryRestore), or null for none."];
        }
        return errors;
    }

    private static void ValidatePlaced<T>(
        T[]? entries, string list, int max, Dictionary<string, string[]> errors, HashSet<long> ids, Func<T, string?> slotError)
        where T : class, IPlacedItem
    {
        if (entries is null)
        {
            errors[list] = ["Expected an array of filled slots."];
            return;
        }
        if (entries.Length > max)
        {
            errors[list] = [$"At most {max} filled slots."];
            return;
        }
        var slots = new HashSet<object>();
        for (var i = 0; i < entries.Length; i++)
        {
            var key = $"{list}[{i}]";
            if (entries[i] is not { } entry)
            {
                errors[key] = ["Expected a slot object."];
                continue;
            }
            if (slotError(entry) is { } error)
            {
                errors[$"{key}.slot"] = [error];
            }
            else if (!slots.Add(entry.SlotKey))
            {
                errors[$"{key}.slot"] = [$"Slot {entry.SlotKey} is listed more than once."];
            }
            ValidateItem(entry.Item, list, $"{key}.item", errors, ids);
        }
    }

    private static void ValidateItem(ItemState? item, string list, string key, Dictionary<string, string[]> errors, HashSet<long> ids)
    {
        if (item is null)
        {
            errors[key] = ["Expected an item object."];
            return;
        }
        if (item.Id is < 1 or > MaxItemId)
        {
            errors[$"{key}.id"] = [$"Item ids are 1 to {MaxItemId}."];
        }
        else if (!ids.Add(item.Id))
        {
            errors[$"{key}.id"] = [$"Item {item.Id} is held more than once (inventory, equipment and rune board share the ids)."];
        }
        if (!IsDefinitionId(item.DefinitionId))
        {
            errors[$"{key}.definitionId"] = [$"Not an item id: lowercase dot-separated parts of a-z, 0-9 and '_', at most {IdMaxLength} characters."];
        }
        if (item.Level is < 0 or > MaxLevel)
        {
            errors[$"{key}.level"] = [$"Enhancement level must be 0 to {MaxLevel}."];
        }
        else if (list == "runeBoard" && item.Level != 0)
        {
            errors[$"{key}.level"] = ["A rune has no enhancement level."];
        }
        if (item.Count is < 1 or > MaxCount)
        {
            errors[$"{key}.count"] = [$"Count must be 1 to {MaxCount}."];
        }
        else if (list != "inventory" && item.Count != 1)
        {
            errors[$"{key}.count"] = ["Worn gear and placed runes are single items: count 1."];
        }
    }

    private static void ValidateChests(ChestState[]? chests, Dictionary<string, string[]> errors)
    {
        if (chests is null)
        {
            errors["pendingChests"] = ["Expected an array of chests."];
            return;
        }
        for (var i = 0; i < chests.Length; i++)
        {
            var key = $"pendingChests[{i}]";
            if (chests[i] is not { } chest)
            {
                errors[key] = ["Expected a chest object."];
                continue;
            }
            // A chest must fit an empty inventory: one slot per row, at most the game's largest inventory.
            if (chest.Contents is null || chest.Contents.Length is 0 or > MaxChestRows)
            {
                errors[$"{key}.contents"] = [$"A chest holds 1 to {MaxChestRows} items or stacks."];
                continue;
            }
            for (var j = 0; j < chest.Contents.Length; j++)
            {
                var row = $"{key}.contents[{j}]";
                if (chest.Contents[j] is not { } drop)
                {
                    errors[row] = ["Expected a chest item object."];
                    continue;
                }
                if (!IsDefinitionId(drop.DefinitionId))
                {
                    errors[$"{row}.definitionId"] = [$"Not an item id: lowercase dot-separated parts of a-z, 0-9 and '_', at most {IdMaxLength} characters."];
                }
                if (drop.Count is < 1 or > MaxCount)
                {
                    errors[$"{row}.count"] = [$"Count must be 1 to {MaxCount}."];
                }
            }
        }
    }
}

// Bound from the "Items" section when first resolved, after the host is built, so test overrides apply.
public sealed class ItemOptions
{
    public const string Section = "Items";

    // The game refuses picking up a chest past its own cap, which must not exceed this (SR, 2026-12-23: to be changed
    // later; 200 is the orchestrator's pick). At MaxChestRows a chest, 200 keeps a save at most 100,000 chest rows.
    public const int DefaultMaxPendingChests = 200;

    // At 500 full chests of 117-byte rows a save is about 29 MB, near Kestrel's 30,000,000-byte body limit (estimate,
    // unmeasured); more needs a body-limit change too. Game chests hold at most DropTable.MaxRolls (100) rows.
    public const int MaxSettablePendingChests = 500;

    // Missing or null uses the default.
    public int? MaxPendingChests { get; set; }

    public int PendingChestCap => MaxPendingChests ?? DefaultMaxPendingChests;
}

public interface IPlacedItem
{
    object SlotKey { get; }

    ItemState Item { get; }
}

// The game's ItemInstance. Level is the enhancement level (gear only), count the stack size (materials only; else 1).
public sealed record ItemState(
    [property: JsonRequired] long Id,
    [property: JsonRequired] string DefinitionId,
    [property: JsonRequired] Rarity Rarity,
    [property: JsonRequired] int Level,
    [property: JsonRequired] int Count);

// A filled inventory slot, 0 to 499 (the game's slot index). A slot that isn't listed is empty.
public sealed record InventorySlotState([property: JsonRequired] int Slot, [property: JsonRequired] ItemState Item) : IPlacedItem
{
    object IPlacedItem.SlotKey => Slot;
}

// A worn item in an equipment slot (the game's slot id, such as "weapon"). A slot that isn't listed is empty.
public sealed record EquipmentSlotState([property: JsonRequired] string Slot, [property: JsonRequired] ItemState Item) : IPlacedItem
{
    object IPlacedItem.SlotKey => Slot;
}

// A placed rune, slot 0 to 99 (the game's board index). A slot that isn't listed is empty.
public sealed record RuneBoardSlotState([property: JsonRequired] int Slot, [property: JsonRequired] ItemState Item) : IPlacedItem
{
    object IPlacedItem.SlotKey => Slot;
}

// One row of a chest: the game's LootDrop. Chest items get their ids when the chest is opened.
public sealed record ChestItemState(
    [property: JsonRequired] string DefinitionId,
    [property: JsonRequired] Rarity Rarity,
    [property: JsonRequired] int Count);

// The game's RewardChest.
public sealed record ChestState([property: JsonRequired] ChestItemState[] Contents);

// The game's LootRngState: the four words of the enhancement generator.
public sealed record RngState(
    [property: JsonRequired] ulong S0,
    [property: JsonRequired] ulong S1,
    [property: JsonRequired] ulong S2,
    [property: JsonRequired] ulong S3);

// The whole item state of a character, written at once. Every field is required; enhancementRng may be null.
public sealed record ItemStateRequest(
    [property: JsonRequired] InventorySlotState[] Inventory,
    [property: JsonRequired] EquipmentSlotState[] Equipment,
    [property: JsonRequired] RuneBoardSlotState[] RuneBoard,
    [property: JsonRequired] ChestState[] PendingChests,
    [property: JsonRequired] RngState? EnhancementRng,
    [property: JsonRequired] uint Version);

// Slots in order, chests oldest first. A player's read leaves out what only servers use: the chests' contents (empty
// lists; the game shows them when a chest is opened) and the enhancement generator (null), which would let a player
// predict attempts.
public sealed record ItemStateResponse(
    InventorySlotState[] Inventory,
    EquipmentSlotState[] Equipment,
    RuneBoardSlotState[] RuneBoard,
    ChestState[] PendingChests,
    RngState? EnhancementRng,
    uint Version);

// The first item id a game server's ItemIdAuthority may issue: above every id stored on any character, now or before.
public sealed record NextItemIdResponse(long NextId);
