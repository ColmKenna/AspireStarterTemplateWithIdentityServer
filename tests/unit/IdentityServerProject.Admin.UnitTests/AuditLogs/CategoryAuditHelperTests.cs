using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Validation;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.AuditLogs;

public class CategoryAuditHelperTests
{
    [Fact]
    public async Task AuditDeniedAsync_WritesDeniedEventWithBoundCategoryAndNullableTargets()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.Role);

        await helper.AuditDeniedAsync(
            AuditAction.Create,
            AuditReasonCode.NameCollision,
            null,
            "SysAdmin",
            "A role with that name already exists.",
            CancellationToken.None);

        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal(AuditCategory.Role, evt.Category);
        Assert.Equal(AuditAction.Create, evt.Action);
        Assert.Equal(AuditOutcome.Denied, evt.Outcome);
        Assert.Equal(AuditReasonCode.NameCollision, evt.ReasonCode);
        Assert.Null(evt.TargetId);
        Assert.Equal("SysAdmin", evt.TargetName);
        Assert.Equal("A role with that name already exists.", evt.Details);
    }

    [Fact]
    public async Task AuditDeniedAsync_Generic_WritesDeniedEventAndReturnsNonNullResult()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.ApiScope);
        AdminMutationResult expected = AdminMutationResult.NotFoundResult();

        AdminMutationResult result = await helper.AuditDeniedAsync(
            AuditAction.Update,
            AuditReasonCode.NotFound,
            "scope-1",
            "Scope One",
            "API Scope 'scope-1' was not found.",
            expected,
            CancellationToken.None);

        Assert.Same(expected, result);
        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal(AuditCategory.ApiScope, evt.Category);
        Assert.Equal(AuditAction.Update, evt.Action);
        Assert.Equal(AuditOutcome.Denied, evt.Outcome);
        Assert.Equal(AuditReasonCode.NotFound, evt.ReasonCode);
        Assert.Equal("scope-1", evt.TargetId);
        Assert.Equal("Scope One", evt.TargetName);
        Assert.Equal("API Scope 'scope-1' was not found.", evt.Details);
    }

    [Fact]
    public async Task AuditDeniedAsync_Generic_WritesDeniedEventAndReturnsNullForNullableType()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.ApiResource);

        string? result = await helper.AuditDeniedAsync<string?>(
            AuditAction.UpdateBasics,
            AuditReasonCode.ValidationFailed,
            null,
            null,
            "API Resource validation failed.",
            null,
            CancellationToken.None);

        Assert.Null(result);
        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal(AuditCategory.ApiResource, evt.Category);
        Assert.Equal(AuditAction.UpdateBasics, evt.Action);
        Assert.Equal(AuditOutcome.Denied, evt.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, evt.ReasonCode);
        Assert.Null(evt.TargetId);
        Assert.Null(evt.TargetName);
        Assert.Equal("API Resource validation failed.", evt.Details);
    }

    [Fact]
    public async Task AuditDeniedAsync_AcceptsNullDetails()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.ApiScope);

        await helper.AuditDeniedAsync(
            AuditAction.Delete,
            AuditReasonCode.ReferencedResource,
            "scope-1",
            "Scope One",
            null,
            CancellationToken.None);

        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal(AuditCategory.ApiScope, evt.Category);
        Assert.Equal(AuditAction.Delete, evt.Action);
        Assert.Equal(AuditOutcome.Denied, evt.Outcome);
        Assert.Equal(AuditReasonCode.ReferencedResource, evt.ReasonCode);
        Assert.Equal("scope-1", evt.TargetId);
        Assert.Equal("Scope One", evt.TargetName);
        Assert.Null(evt.Details);
    }

    [Fact]
    public async Task AuditDeniedAsync_Generic_AcceptsNullDetailsAndReturnsResult()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.IdentityResource);
        AdminMutationResult expected = AdminMutationResult.NotFoundResult();

        AdminMutationResult result = await helper.AuditDeniedAsync(
            AuditAction.Delete,
            AuditReasonCode.NotFound,
            "profile",
            "Profile",
            null,
            expected,
            CancellationToken.None);

        Assert.Same(expected, result);
        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal(AuditCategory.IdentityResource, evt.Category);
        Assert.Equal(AuditAction.Delete, evt.Action);
        Assert.Equal(AuditOutcome.Denied, evt.Outcome);
        Assert.Equal(AuditReasonCode.NotFound, evt.ReasonCode);
        Assert.Equal("profile", evt.TargetId);
        Assert.Equal("Profile", evt.TargetName);
        Assert.Null(evt.Details);
    }

    [Fact]
    public async Task AuditSucceededAsync_WritesSucceededEventWithBoundCategoryAndNullableTargets()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.Role);

        await helper.AuditSucceededAsync(
            AuditAction.Create,
            null,
            "Support",
            "Role created",
            CancellationToken.None);

        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal(AuditCategory.Role, evt.Category);
        Assert.Equal(AuditAction.Create, evt.Action);
        Assert.Equal(AuditOutcome.Succeeded, evt.Outcome);
        Assert.Equal(AuditReasonCode.Succeeded, evt.ReasonCode);
        Assert.Null(evt.TargetId);
        Assert.Equal("Support", evt.TargetName);
        Assert.Null(evt.OldValues);
        Assert.Null(evt.NewValues);
        Assert.Equal("Role created", evt.Details);
    }

    [Fact]
    public async Task AuditSucceededAsync_WithOldAndNewValues_WritesSucceededEventPreservingValues()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.Client);
        var oldValues = new { AccessTokenLifetime = 3600 };
        var newValues = new { AccessTokenLifetime = 1800 };

        await helper.AuditSucceededAsync(
            AuditAction.UpdateTokenSettings,
            "client-1",
            "My Client",
            "Updated token and consent settings",
            oldValues,
            newValues,
            CancellationToken.None);

        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal(AuditCategory.Client, evt.Category);
        Assert.Equal(AuditAction.UpdateTokenSettings, evt.Action);
        Assert.Equal(AuditOutcome.Succeeded, evt.Outcome);
        Assert.Equal(AuditReasonCode.Succeeded, evt.ReasonCode);
        Assert.Equal("client-1", evt.TargetId);
        Assert.Equal("My Client", evt.TargetName);
        Assert.Same(oldValues, evt.OldValues);
        Assert.Same(newValues, evt.NewValues);
        Assert.Equal("Updated token and consent settings", evt.Details);
    }

    [Fact]
    public async Task AuditSucceededAsync_AcceptsNullDetails()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.ApiScope);

        await helper.AuditSucceededAsync(
            AuditAction.Delete,
            "scope-1",
            "Scope One",
            null,
            CancellationToken.None);

        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal(AuditCategory.ApiScope, evt.Category);
        Assert.Equal(AuditAction.Delete, evt.Action);
        Assert.Equal(AuditOutcome.Succeeded, evt.Outcome);
        Assert.Equal(AuditReasonCode.Succeeded, evt.ReasonCode);
        Assert.Equal("scope-1", evt.TargetId);
        Assert.Equal("Scope One", evt.TargetName);
        Assert.Null(evt.OldValues);
        Assert.Null(evt.NewValues);
        Assert.Null(evt.Details);
    }

    [Fact]
    public async Task AuditFailedAsync_CustomDetails_WritesFailedEventWithPersistenceFailureReason()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.SecretReveal);

        await helper.AuditFailedAsync(
            AuditAction.Issue,
            "client-1",
            "client-1",
            "Secret reveal handle allocation failed.",
            CancellationToken.None);

        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal(AuditCategory.SecretReveal, evt.Category);
        Assert.Equal(AuditAction.Issue, evt.Action);
        Assert.Equal(AuditOutcome.Failed, evt.Outcome);
        Assert.Equal(AuditReasonCode.PersistenceFailure, evt.ReasonCode);
        Assert.Equal("client-1", evt.TargetId);
        Assert.Equal("client-1", evt.TargetName);
        Assert.Equal("Secret reveal handle allocation failed.", evt.Details);
    }

    [Fact]
    public async Task AuditFailedAsync_CustomDetails_AcceptsNullTargetsAndDetails()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.SecretReveal);

        await helper.AuditFailedAsync(
            AuditAction.Consume,
            null,
            null,
            details: null,
            CancellationToken.None);

        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal(AuditCategory.SecretReveal, evt.Category);
        Assert.Equal(AuditAction.Consume, evt.Action);
        Assert.Equal(AuditOutcome.Failed, evt.Outcome);
        Assert.Equal(AuditReasonCode.PersistenceFailure, evt.ReasonCode);
        Assert.Null(evt.TargetId);
        Assert.Null(evt.TargetName);
        Assert.Null(evt.Details);
    }

    [Fact]
    public async Task AuditFailedAsync_WritesFailedEventAndMarksExceptionData()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.User);
        var ex = new InvalidOperationException("boom");

        await helper.AuditFailedAsync(
            AuditAction.DeleteUser,
            "user-1",
            "alice",
            ex,
            CancellationToken.None);

        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal(AuditCategory.User, evt.Category);
        Assert.Equal(AuditAction.DeleteUser, evt.Action);
        Assert.Equal(AuditOutcome.Failed, evt.Outcome);
        Assert.Equal(AuditReasonCode.PersistenceFailure, evt.ReasonCode);
        Assert.Equal("user-1", evt.TargetId);
        Assert.Equal("alice", evt.TargetName);
        Assert.Equal("Unexpected error (InvalidOperationException)", evt.Details);
        Assert.True(ex.Data.Contains("IdentityServerProject.Audit.User.Failed"));
    }

    [Fact]
    public async Task AuditFailedAsync_DeduplicatesRepeatedCallsForSameExceptionAndCategory()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.Client);
        var ex = new TimeoutException("db timeout");

        await helper.AuditFailedAsync(AuditAction.UpdateBasics, "client-1", "My Client", ex, CancellationToken.None);
        await helper.AuditFailedAsync(AuditAction.UpdateBasics, "client-1", "client-1", ex, CancellationToken.None);

        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal("My Client", evt.TargetName);
    }

    [Fact]
    public async Task AuditFailedAsync_UsesCategoryScopedDeduplicationKey()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var userHelper = new CategoryAuditHelper(writer.Object, AuditCategory.User);
        var grantHelper = new CategoryAuditHelper(writer.Object, AuditCategory.Grant);
        var ex = new InvalidOperationException("shared failure");

        await userHelper.AuditFailedAsync(AuditAction.DeleteUser, "user-1", "alice", ex, CancellationToken.None);
        await grantHelper.AuditFailedAsync(AuditAction.Revoke, "user-1", "user-1", ex, CancellationToken.None);

        Assert.Equal(2, recorded.Count);
        Assert.Equal(AuditCategory.User, recorded[0].Category);
        Assert.Equal(AuditCategory.Grant, recorded[1].Category);
    }

    [Fact]
    public async Task ExecuteAuditedAsync_ReturnsResultOnSuccessWithoutWritingAuditEvent()
    {
        var writer = new Mock<IAuditWriter>();
        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.ApiScope);

        int result = await helper.ExecuteAuditedAsync(
            AuditAction.Create,
            "scope-1",
            "Scope One",
            () => Task.FromResult(42),
            CancellationToken.None);

        Assert.Equal(42, result);
        writer.Verify(
            w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ExecuteAuditedAsync_LogsFailureAndRethrowsOnUnhandledException()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.ApiResource);
        var expected = new InvalidOperationException("persistence failed");

        InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            helper.ExecuteAuditedAsync<bool>(
                AuditAction.Delete,
                "api-1",
                "api-1",
                () => throw expected,
                CancellationToken.None));

        Assert.Same(expected, thrown);
        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal(AuditCategory.ApiResource, evt.Category);
        Assert.Equal(AuditAction.Delete, evt.Action);
        Assert.Equal(AuditOutcome.Failed, evt.Outcome);
        Assert.Equal(AuditReasonCode.PersistenceFailure, evt.ReasonCode);
        Assert.Equal("api-1", evt.TargetId);
        Assert.Equal("api-1", evt.TargetName);
    }

    [Fact]
    public async Task ExecuteAuditedAsync_NestedCatchPreservesInnermostTargetNameWithoutDuplicateEvent()
    {
        var recorded = new List<AdminAuditEvent>();
        var writer = new Mock<IAuditWriter>();
        writer
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((evt, _) => recorded.Add(evt))
            .Returns(Task.CompletedTask);

        var helper = new CategoryAuditHelper(writer.Object, AuditCategory.Client);
        var expected = new InvalidOperationException("save failed");

        InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            helper.ExecuteAuditedAsync<bool>(
                AuditAction.UpdateBasics,
                "client-1",
                "client-1",
                async () =>
                {
                    try
                    {
                        throw expected;
                    }
                    catch (Exception ex)
                    {
                        await helper.AuditFailedAsync(
                            AuditAction.UpdateBasics,
                            "client-1",
                            "Friendly Client Name",
                            ex,
                            CancellationToken.None);
                        throw;
                    }
                },
                CancellationToken.None));

        Assert.Same(expected, thrown);
        AdminAuditEvent evt = Assert.Single(recorded);
        Assert.Equal("client-1", evt.TargetId);
        Assert.Equal("Friendly Client Name", evt.TargetName);
        Assert.Equal(AuditOutcome.Failed, evt.Outcome);
    }
}
