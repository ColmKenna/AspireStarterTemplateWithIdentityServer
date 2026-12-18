using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IdentityServerProject.Migrations.Application;

/// <inheritdoc />
public partial class _20261217212807_AddUserClaimTypeIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "ClaimType",
            table: "AspNetUserClaims",
            type: "nvarchar(450)",
            maxLength: 450,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(max)",
            oldNullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_AspNetUserClaims_ClaimType_UserId",
            table: "AspNetUserClaims",
            columns: new[] { "ClaimType", "UserId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_AspNetUserClaims_ClaimType_UserId",
            table: "AspNetUserClaims");

        migrationBuilder.AlterColumn<string>(
            name: "ClaimType",
            table: "AspNetUserClaims",
            type: "nvarchar(max)",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "nvarchar(450)",
            oldMaxLength: 450,
            oldNullable: true);
    }
}
