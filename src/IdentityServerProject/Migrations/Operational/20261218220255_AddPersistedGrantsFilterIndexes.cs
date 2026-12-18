using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityServerProject.Migrations.Operational;

/// <inheritdoc />
public partial class _20261218220255_AddPersistedGrantsFilterIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_PersistedGrants_SubjectId_CreationTime_Id",
            table: "PersistedGrants",
            columns: new[] { "SubjectId", "CreationTime", "Id" },
            descending: new[] { false, true, true })
            .Annotation("SqlServer:Include", new[]
            {
                "Key",
                "Type",
                "SessionId",
                "ClientId",
                "Description",
                "Expiration"
            });

        migrationBuilder.CreateIndex(
            name: "IX_PersistedGrants_ClientId_CreationTime_Id",
            table: "PersistedGrants",
            columns: new[] { "ClientId", "CreationTime", "Id" },
            descending: new[] { false, true, true })
            .Annotation("SqlServer:Include", new[]
            {
                "Key",
                "Type",
                "SubjectId",
                "SessionId",
                "Description",
                "Expiration"
            });

        migrationBuilder.CreateIndex(
            name: "IX_PersistedGrants_Type_CreationTime_Id",
            table: "PersistedGrants",
            columns: new[] { "Type", "CreationTime", "Id" },
            descending: new[] { false, true, true })
            .Annotation("SqlServer:Include", new[]
            {
                "Key",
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
            name: "IX_PersistedGrants_SubjectId_CreationTime_Id",
            table: "PersistedGrants");

        migrationBuilder.DropIndex(
            name: "IX_PersistedGrants_ClientId_CreationTime_Id",
            table: "PersistedGrants");

        migrationBuilder.DropIndex(
            name: "IX_PersistedGrants_Type_CreationTime_Id",
            table: "PersistedGrants");
    }
}
