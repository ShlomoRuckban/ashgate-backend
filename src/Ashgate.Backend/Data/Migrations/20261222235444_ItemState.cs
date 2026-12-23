using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ashgate.Backend.Data.Migrations
{
    /// <inheritdoc />
    public partial class ItemState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "EnhancementRng0",
                table: "Characters",
                type: "numeric(20,0)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "EnhancementRng1",
                table: "Characters",
                type: "numeric(20,0)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "EnhancementRng2",
                table: "Characters",
                type: "numeric(20,0)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "EnhancementRng3",
                table: "Characters",
                type: "numeric(20,0)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CharacterChestItems",
                columns: table => new
                {
                    CharacterId = table.Column<Guid>(type: "uuid", nullable: false),
                    Chest = table.Column<int>(type: "integer", nullable: false),
                    Row = table.Column<int>(type: "integer", nullable: false),
                    DefinitionId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Rarity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CharacterChestItems", x => new { x.CharacterId, x.Chest, x.Row });
                    table.CheckConstraint("CK_CharacterChestItems_Chest", "\"Chest\" BETWEEN 0 AND 99999");
                    table.CheckConstraint("CK_CharacterChestItems_Count", "\"Count\" BETWEEN 1 AND 9999");
                    table.CheckConstraint("CK_CharacterChestItems_Rarity", "\"Rarity\" IN ('Common', 'Uncommon', 'Rare', 'Epic', 'Mythic')");
                    table.CheckConstraint("CK_CharacterChestItems_Row", "\"Row\" BETWEEN 0 AND 499");
                    table.ForeignKey(
                        name: "FK_CharacterChestItems_Characters_CharacterId",
                        column: x => x.CharacterId,
                        principalTable: "Characters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CharacterItems",
                columns: table => new
                {
                    CharacterId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<long>(type: "bigint", nullable: false),
                    DefinitionId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Rarity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Level = table.Column<int>(type: "integer", nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false),
                    InventorySlot = table.Column<int>(type: "integer", nullable: true),
                    EquipmentSlot = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    RuneSlot = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CharacterItems", x => new { x.CharacterId, x.ItemId });
                    table.CheckConstraint("CK_CharacterItems_Count", "\"Count\" BETWEEN 1 AND 9999");
                    table.CheckConstraint("CK_CharacterItems_EquipmentSlot", "\"EquipmentSlot\" IS NULL OR \"Count\" = 1");
                    table.CheckConstraint("CK_CharacterItems_InventorySlot", "\"InventorySlot\" BETWEEN 0 AND 499");
                    table.CheckConstraint("CK_CharacterItems_ItemId", "\"ItemId\" BETWEEN 1 AND 9007199254740991");
                    table.CheckConstraint("CK_CharacterItems_Level", "\"Level\" BETWEEN 0 AND 20");
                    table.CheckConstraint("CK_CharacterItems_Place", "num_nonnulls(\"InventorySlot\", \"EquipmentSlot\", \"RuneSlot\") = 1");
                    table.CheckConstraint("CK_CharacterItems_Rarity", "\"Rarity\" IN ('Common', 'Uncommon', 'Rare', 'Epic', 'Mythic')");
                    table.CheckConstraint("CK_CharacterItems_RuneSlot", "\"RuneSlot\" IS NULL OR (\"RuneSlot\" BETWEEN 0 AND 99 AND \"Count\" = 1 AND \"Level\" = 0)");
                    table.ForeignKey(
                        name: "FK_CharacterItems_Characters_CharacterId",
                        column: x => x.CharacterId,
                        principalTable: "Characters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ItemIdCounter",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Next = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ItemIdCounter", x => x.Id);
                    table.CheckConstraint("CK_ItemIdCounter_Id", "\"Id\" = 1");
                    table.CheckConstraint("CK_ItemIdCounter_Next", "\"Next\" >= 1");
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Characters_EnhancementRng",
                table: "Characters",
                sql: "num_nulls(\"EnhancementRng0\", \"EnhancementRng1\", \"EnhancementRng2\", \"EnhancementRng3\") = 4 OR (num_nulls(\"EnhancementRng0\", \"EnhancementRng1\", \"EnhancementRng2\", \"EnhancementRng3\") = 0 AND (\"EnhancementRng0\" <> 0)::int + (\"EnhancementRng1\" <> 0)::int + (\"EnhancementRng2\" <> 0)::int + (\"EnhancementRng3\" <> 0)::int >= 2)");

            migrationBuilder.CreateIndex(
                name: "IX_CharacterItems_CharacterId_EquipmentSlot",
                table: "CharacterItems",
                columns: new[] { "CharacterId", "EquipmentSlot" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CharacterItems_CharacterId_InventorySlot",
                table: "CharacterItems",
                columns: new[] { "CharacterId", "InventorySlot" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CharacterItems_CharacterId_RuneSlot",
                table: "CharacterItems",
                columns: new[] { "CharacterId", "RuneSlot" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CharacterItems_ItemId",
                table: "CharacterItems",
                column: "ItemId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CharacterChestItems");

            migrationBuilder.DropTable(
                name: "CharacterItems");

            migrationBuilder.DropTable(
                name: "ItemIdCounter");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Characters_EnhancementRng",
                table: "Characters");

            migrationBuilder.DropColumn(
                name: "EnhancementRng0",
                table: "Characters");

            migrationBuilder.DropColumn(
                name: "EnhancementRng1",
                table: "Characters");

            migrationBuilder.DropColumn(
                name: "EnhancementRng2",
                table: "Characters");

            migrationBuilder.DropColumn(
                name: "EnhancementRng3",
                table: "Characters");
        }
    }
}
