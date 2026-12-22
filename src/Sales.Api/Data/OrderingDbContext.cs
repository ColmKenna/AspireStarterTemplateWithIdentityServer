using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Orders;

namespace Sales.Api.Data;

/// <summary>
///     The sample API's database. An order copies the item's name and price and holds its id without a
///     foreign key, so the Catalog and Orders features can later move to separate databases.
/// </summary>
internal sealed class OrderingDbContext(DbContextOptions<OrderingDbContext> options) : DbContext(options)
{
    // SQL Server compares text without regard to case by default. Subject ids are case-sensitive, so
    // one customer could otherwise read another's orders. SKUs are stored in upper case and use the
    // same collation so that their sort order matches the catalog cursor.
    private const string CaseSensitiveCollation = "Latin1_General_100_BIN2";

    public DbSet<CatalogItem> CatalogItems => Set<CatalogItem>();
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CatalogItem>(item =>
        {
            UseCaseSensitiveCollation(item.Property(i => i.Sku).HasMaxLength(CatalogItem.MaxSkuLength));
            item.Property(i => i.Name).HasMaxLength(CatalogItem.MaxNameLength);
            item.Property(i => i.UnitPrice).HasPrecision(18, 2);
            item.HasIndex(i => i.Sku).IsUnique();
        });

        modelBuilder.Entity<Order>(order =>
        {
            // The sequence is the key because it breaks ties between orders created at the same instant.
            order.HasKey(o => o.Sequence);
            order.HasIndex(o => o.Id).IsUnique();
            UseCaseSensitiveCollation(order.Property(o => o.CustomerSubjectId).HasMaxLength(Order.MaxSubjectIdLength));
            order.Property(o => o.ItemName).HasMaxLength(CatalogItem.MaxNameLength);
            order.Property(o => o.UnitPrice).HasPrecision(18, 2);
            order.Property(o => o.TotalPrice).HasPrecision(18, 2);
            order.Property(o => o.CreatedAtUtc).HasConversion(
                value => value.UtcDateTime,
                value => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)));

            // One index for each list: a customer's own orders, and every order for administrators.
            order.HasIndex(o => new { o.CustomerSubjectId, o.CreatedAtUtc, o.Sequence });
            order.HasIndex(o => new { o.CreatedAtUtc, o.Sequence });
        });
    }

    private void UseCaseSensitiveCollation(PropertyBuilder<string> property)
    {
        if (Database.IsSqlServer())
            property.UseCollation(CaseSensitiveCollation);
    }
}
