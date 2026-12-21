using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.AuditLogs;

public class EfAdminAuditStoreTests(AdminWebFactory factory) : IClassFixture<AdminWebFactory>
{
    [Fact]
    public async Task Should_PersistActorAndOutcomeAcrossScopes_When_WritingAuditEntry()
    {
        var record = new AuditLogRecord(new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc),
            "trace", UserId.Create("user-42"), "Alice", null, AuditCategory.Client, AuditAction.Create,
            AuditOutcome.Succeeded, AuditReasonCode.Succeeded, true, "client-id", "Client", null, null, "Created");
        await factory.RunInScopeAsync(sp => sp.GetRequiredService<IAdminAuditStore>().WriteAsync(record));
        await factory.RunInScopeAsync(async sp =>
        {
            var entry = await sp.GetRequiredService<ApplicationDbContext>().AuditLogEntries.SingleAsync();
            Assert.Equal("user-42", entry.ActorSubjectId);
            Assert.Equal("Alice", entry.ActorName);
            Assert.Equal("client-id", entry.TargetId);
            Assert.Equal(AuditOutcome.Succeeded, entry.Outcome);
            Assert.Equal("trace", entry.CorrelationId);
            Assert.True(entry.IsSuccess);
        });
    }
}
