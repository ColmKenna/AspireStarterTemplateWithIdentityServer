using IdentityServerProject.Services.SecretReveals;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.SecretReveals;

public sealed class SecretRevealServiceExtensionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TryConsumePlaintextAsync_NullOrBlankHandle_ReturnsNullWithoutCallingService(string? handle)
    {
        var service = new Mock<ISecretRevealService>(MockBehavior.Strict);

        string? result = await service.Object.TryConsumePlaintextAsync(
            SecretRevealPurpose.ClientSecretGenerated,
            "client-1",
            handle,
            CancellationToken.None);

        Assert.Null(result);
        service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TryConsumePlaintextAsync_NullOrBlankTargetId_ReturnsNullWithoutCallingService(string? targetId)
    {
        var service = new Mock<ISecretRevealService>(MockBehavior.Strict);

        string? result = await service.Object.TryConsumePlaintextAsync(
            SecretRevealPurpose.ClientCreated,
            targetId,
            "opaque-handle",
            CancellationToken.None);

        Assert.Null(result);
        service.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TryConsumePlaintextAsync_Revealed_ReturnsPlaintext()
    {
        using var cts = new CancellationTokenSource();
        var service = new Mock<ISecretRevealService>(MockBehavior.Strict);
        service.Setup(s => s.ConsumeAsync(
                new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, "sales.api"),
                SecretRevealHandle.Create("opaque-handle"),
                cts.Token))
            .ReturnsAsync(SecretRevealConsumeResult.Revealed("revealed-secret"));

        string? result = await service.Object.TryConsumePlaintextAsync(
            SecretRevealPurpose.ApiResourceSecretGenerated,
            "sales.api",
            " opaque-handle ",
            cts.Token);

        Assert.Equal("revealed-secret", result);
        service.VerifyAll();
    }

    [Fact]
    public async Task TryConsumePlaintextAsync_Unavailable_ReturnsNull()
    {
        var service = new Mock<ISecretRevealService>(MockBehavior.Strict);
        service.Setup(s => s.ConsumeAsync(
                new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "client-1"),
                SecretRevealHandle.Create("opaque-handle"),
                CancellationToken.None))
            .ReturnsAsync(SecretRevealConsumeResult.Unavailable());

        string? result = await service.Object.TryConsumePlaintextAsync(
            SecretRevealPurpose.ClientSecretGenerated,
            "client-1",
            "opaque-handle",
            CancellationToken.None);

        Assert.Null(result);
        service.VerifyAll();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task IssueHandleAsync_NullOrEmptyPlaintext_ReturnsNullWithoutCallingService(string? plaintext)
    {
        var service = new Mock<ISecretRevealService>(MockBehavior.Strict);

        SecretRevealHandle? handle = await service.Object.IssueHandleAsync(
            SecretRevealPurpose.ClientCreated,
            "client-1",
            plaintext,
            CancellationToken.None);

        Assert.Null(handle);
        service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task IssueHandleAsync_BlankTargetId_ReturnsNullWithoutCallingService(string targetId)
    {
        var service = new Mock<ISecretRevealService>(MockBehavior.Strict);

        SecretRevealHandle? handle = await service.Object.IssueHandleAsync(
            SecretRevealPurpose.ClientCreated,
            targetId,
            "plaintext-secret",
            CancellationToken.None);

        Assert.Null(handle);
        service.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task IssueHandleAsync_ValidPlaintext_IssuesTicketAndReturnsHandle()
    {
        using var cts = new CancellationTokenSource();
        SecretRevealHandle expectedHandle = SecretRevealHandle.Create("opaque-handle");
        var service = new Mock<ISecretRevealService>(MockBehavior.Strict);
        service.Setup(s => s.IssueAsync(
                new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "client-1"),
                "plaintext-secret",
                cts.Token))
            .ReturnsAsync(new SecretRevealTicket(expectedHandle, DateTimeOffset.UtcNow.AddMinutes(5)));

        SecretRevealHandle? handle = await service.Object.IssueHandleAsync(
            SecretRevealPurpose.ClientSecretGenerated,
            "client-1",
            "plaintext-secret",
            cts.Token);

        Assert.Equal(expectedHandle, handle);
        service.VerifyAll();
    }
}
