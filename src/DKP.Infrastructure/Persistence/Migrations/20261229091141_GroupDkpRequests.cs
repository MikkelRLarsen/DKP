using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DKP.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GroupDkpRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "RequestGroupId",
                table: "DkpAwardRequests",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_DkpAwardRequests_RequestGroupId_UserId",
                table: "DkpAwardRequests",
                columns: new[] { "RequestGroupId", "UserId" },
                unique: true,
                filter: "\"RequestGroupId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DkpAwardRequests_RequestGroupId_UserId",
                table: "DkpAwardRequests");

            migrationBuilder.DropColumn(
                name: "RequestGroupId",
                table: "DkpAwardRequests");
        }
    }
}
