using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityServerProject.Migrations.Configuration;

/// <inheritdoc />
public partial class _20261218220026_AddClientScopesScopeIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_ClientScopes_Scope",
            table: "ClientScopes",
            column: "Scope");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ClientScopes_Scope",
            table: "ClientScopes");
    }
}
