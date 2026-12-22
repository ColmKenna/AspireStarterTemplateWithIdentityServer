using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityServerProject.Migrations.Configuration;

/// <inheritdoc />
public partial class _20261222211647_AddOpenIdScope : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Every sign-in needs this scope. The Development seeder adds it too, but nothing else can: the
        // admin console refuses to create a protected name. The values match IdentityResources.OpenId().
        migrationBuilder.Sql("""
            IF NOT EXISTS (SELECT 1 FROM IdentityResources WHERE Name = N'openid')
            BEGIN
                INSERT INTO IdentityResources
                    (Name, DisplayName, Enabled, Required, Emphasize, ShowInDiscoveryDocument, NonEditable, Created)
                VALUES
                    (N'openid', N'Your user identifier', 1, 1, 0, 1, 1, SYSUTCDATETIME());

                INSERT INTO IdentityResourceClaims (IdentityResourceId, Type)
                VALUES (SCOPE_IDENTITY(), N'sub');
            END
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Leaves the scope in place. It may have been there before, and removing it stops every sign-in.
    }
}
