using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityServerProject.Migrations.Configuration;

/// <inheritdoc />
public partial class _20261221111500_AddAdminListDisplayNameIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Clients_ClientName",
            table: "Clients",
            column: "ClientName");

        migrationBuilder.CreateIndex(
            name: "IX_ApiResources_DisplayName",
            table: "ApiResources",
            column: "DisplayName");

        migrationBuilder.CreateIndex(
            name: "IX_ApiScopes_DisplayName",
            table: "ApiScopes",
            column: "DisplayName");

        migrationBuilder.CreateIndex(
            name: "IX_IdentityResources_DisplayName",
            table: "IdentityResources",
            column: "DisplayName");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_IdentityResources_DisplayName",
            table: "IdentityResources");

        migrationBuilder.DropIndex(
            name: "IX_ApiScopes_DisplayName",
            table: "ApiScopes");

        migrationBuilder.DropIndex(
            name: "IX_ApiResources_DisplayName",
            table: "ApiResources");

        migrationBuilder.DropIndex(
            name: "IX_Clients_ClientName",
            table: "Clients");
    }
}
