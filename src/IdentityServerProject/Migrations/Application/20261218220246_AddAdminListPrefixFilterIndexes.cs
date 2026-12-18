using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityServerProject.Migrations.Application;

/// <inheritdoc />
public partial class _20261218220246_AddAdminListPrefixFilterIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "NormalizedFullName",
            table: "AspNetUsers",
            type: "nvarchar(256)",
            maxLength: 256,
            nullable: true);

        migrationBuilder.Sql(
            """
            UPDATE [AspNetUsers]
            SET [NormalizedFullName] = LEFT(UPPER(LTRIM(RTRIM([FullName]))), 256)
            WHERE [FullName] IS NOT NULL AND LTRIM(RTRIM([FullName])) <> N'';
            """);

        migrationBuilder.CreateIndex(
            name: "IX_AuditLogEntries_Action_Timestamp",
            table: "AuditLogEntries",
            columns: new[] { "Action", "Timestamp" });

        migrationBuilder.CreateIndex(
            name: "IX_AuditLogEntries_Outcome_Timestamp",
            table: "AuditLogEntries",
            columns: new[] { "Outcome", "Timestamp" });

        migrationBuilder.CreateIndex(
            name: "FullNameIndex",
            table: "AspNetUsers",
            column: "NormalizedFullName");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_AuditLogEntries_Action_Timestamp",
            table: "AuditLogEntries");

        migrationBuilder.DropIndex(
            name: "IX_AuditLogEntries_Outcome_Timestamp",
            table: "AuditLogEntries");

        migrationBuilder.DropIndex(
            name: "FullNameIndex",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "NormalizedFullName",
            table: "AspNetUsers");
    }
}
