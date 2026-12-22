using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sales.Api.Migrations;

/// <inheritdoc />
public partial class InitialCreate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CatalogItems",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Sku = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false, collation: "Latin1_General_100_BIN2"),
                Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                UnitPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CatalogItems", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Orders",
            columns: table => new
            {
                Sequence = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CustomerSubjectId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_BIN2"),
                CatalogItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ItemName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Quantity = table.Column<int>(type: "int", nullable: false),
                UnitPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                TotalPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Orders", x => x.Sequence);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CatalogItems_Sku",
            table: "CatalogItems",
            column: "Sku",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CreatedAtUtc_Sequence",
            table: "Orders",
            columns: new[] { "CreatedAtUtc", "Sequence" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CustomerSubjectId_CreatedAtUtc_Sequence",
            table: "Orders",
            columns: new[] { "CustomerSubjectId", "CreatedAtUtc", "Sequence" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_Id",
            table: "Orders",
            column: "Id",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CatalogItems");

        migrationBuilder.DropTable(
            name: "Orders");
    }
}
