using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Sales.Api.Data;

/// <summary>Lets <c>dotnet ef</c> build the model without starting the API or Aspire.</summary>
internal sealed class OrderingDbContextFactory : IDesignTimeDbContextFactory<OrderingDbContext>
{
    public OrderingDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=OrderingDb_DesignTime;Trusted_Connection=True")
            .Options);
}
