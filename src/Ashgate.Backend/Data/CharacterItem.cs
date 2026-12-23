using Ashgate.Backend.Characters;

namespace Ashgate.Backend.Data;

// One item a character holds (the game's ItemInstance), in exactly one place: an inventory slot, an equipment slot or a
// rune board slot. Ids are unique within a character; the same id may sit on two characters for a while, since items
// change hands (ground drops) and each character is written on its own.
public sealed class CharacterItem
{
    public Guid CharacterId { get; set; }

    public long ItemId { get; set; }

    public required string DefinitionId { get; set; }

    public Rarity Rarity { get; set; }

    public int Level { get; set; }

    public int Count { get; set; }

    public int? InventorySlot { get; set; }

    public string? EquipmentSlot { get; set; }

    public int? RuneSlot { get; set; }
}

// One row of a pending reward chest (the game's LootDrop). Chest is the chest's place in the list, oldest first.
public sealed class CharacterChestItem
{
    public Guid CharacterId { get; set; }

    public int Chest { get; set; }

    public int Row { get; set; }

    public required string DefinitionId { get; set; }

    public Rarity Rarity { get; set; }

    public int Count { get; set; }
}

// One row: the lowest item id a game server may issue next. Item writes only ever raise it.
public sealed class ItemIdCounter
{
    public const int RowId = 1;

    public int Id { get; set; }

    public long Next { get; set; }
}
