using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ashgate.Backend.Data.Migrations
{
    /// <inheritdoc />
    public partial class SkillState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "Skillbar",
                table: "Characters",
                type: "text[]",
                nullable: false,
                defaultValueSql: "array_fill(NULL::text, ARRAY[9])");

            migrationBuilder.CreateTable(
                name: "CharacterSkills",
                columns: table => new
                {
                    CharacterId = table.Column<Guid>(type: "uuid", nullable: false),
                    SkillId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Rank = table.Column<int>(type: "integer", nullable: false),
                    Modifiers = table.Column<List<string>>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CharacterSkills", x => new { x.CharacterId, x.SkillId });
                    table.CheckConstraint("CK_CharacterSkills_Rank", "\"Rank\" BETWEEN 1 AND 10");
                    table.ForeignKey(
                        name: "FK_CharacterSkills_Characters_CharacterId",
                        column: x => x.CharacterId,
                        principalTable: "Characters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Characters_AdvancedClass",
                table: "Characters",
                sql: "\"AdvancedClass\" IS NULL OR (\"AdvancedClass\" IN ('BranchA', 'BranchB') AND \"Level\" >= 10)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Characters_Skillbar",
                table: "Characters",
                sql: "cardinality(\"Skillbar\") = 9");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CharacterSkills");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Characters_AdvancedClass",
                table: "Characters");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Characters_Skillbar",
                table: "Characters");

            migrationBuilder.DropColumn(
                name: "Skillbar",
                table: "Characters");
        }
    }
}
