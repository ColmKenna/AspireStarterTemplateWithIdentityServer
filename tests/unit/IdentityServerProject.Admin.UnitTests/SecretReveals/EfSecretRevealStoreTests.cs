using IdentityServerProject.Data;
using IdentityServerProject.Data.Adapters;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Admin.UnitTests.SecretReveals;

public sealed class EfSecretRevealStoreTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Should_ThrowArgumentOutOfRangeException_When_CleanupExpiredAsyncBatchSizeIsNonPositive(int batchSize)
    {
        using var dbContext = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().Options);
        var store = new EfSecretRevealStore(dbContext);

        ArgumentOutOfRangeException ex = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            store.CleanupExpiredAsync(DateTimeOffset.UtcNow, batchSize));

        Assert.Equal("batchSize", ex.ParamName);
    }
}
