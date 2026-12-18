using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityServerProject.Migrations.Operational;

/// <inheritdoc />
public partial class _20261217212658_AddPersistedGrantsCreationTimeCoveringIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_PersistedGrants_CreationTime_Covering",
            table: "PersistedGrants",
            columns: new[] { "CreationTime", "Id" },
            descending: new[] { true, true })
            .Annotation("SqlServer:Include", new[]
            {
                "Key",
                "Type",
                "SubjectId",
                "SessionId",
                "ClientId",
                "Description",
                "Expiration"
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_PersistedGrants_CreationTime_Covering",
            table: "PersistedGrants");
    }
}
