namespace IdentityServerProject.Services.SecretReveals;

public static class SecretRevealServiceExtensions
{
    public static async Task<string?> TryConsumePlaintextAsync(
        this ISecretRevealService secretRevealService,
        SecretRevealPurpose purpose,
        string? targetId,
        string? handle,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(secretRevealService);

        if (string.IsNullOrWhiteSpace(handle) || string.IsNullOrWhiteSpace(targetId))
            return null;

        SecretRevealConsumeResult reveal = await secretRevealService.ConsumeAsync(
            new SecretRevealTarget(purpose, targetId),
            SecretRevealHandle.Create(handle),
            cancellationToken);

        return reveal.Status == SecretRevealConsumeStatus.Revealed ? reveal.Plaintext : null;
    }

    public static async Task<SecretRevealHandle?> IssueHandleAsync(
        this ISecretRevealService secretRevealService,
        SecretRevealPurpose purpose,
        string targetId,
        string? plaintext,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(secretRevealService);

        if (string.IsNullOrEmpty(plaintext) || string.IsNullOrWhiteSpace(targetId))
            return null;

        SecretRevealTicket ticket = await secretRevealService.IssueAsync(
            new SecretRevealTarget(purpose, targetId),
            plaintext,
            cancellationToken);

        return ticket.Handle;
    }
}
