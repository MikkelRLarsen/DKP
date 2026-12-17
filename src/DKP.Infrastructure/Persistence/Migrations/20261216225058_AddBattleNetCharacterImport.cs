using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DKP.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBattleNetCharacterImport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "BattleNetCharacterId",
                table: "Characters",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BattleNetRegion",
                table: "Characters",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "BattleNetVerifiedAtUtc",
                table: "Characters",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Characters_BattleNetVerifiedAtUtc",
                table: "Characters",
                column: "BattleNetVerifiedAtUtc",
                filter: "\"BattleNetVerifiedAtUtc\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Characters_BattleNetVerifiedAtUtc",
                table: "Characters");

            migrationBuilder.DropColumn(
                name: "BattleNetCharacterId",
                table: "Characters");

            migrationBuilder.DropColumn(
                name: "BattleNetRegion",
                table: "Characters");

            migrationBuilder.DropColumn(
                name: "BattleNetVerifiedAtUtc",
                table: "Characters");
        }
    }
}
