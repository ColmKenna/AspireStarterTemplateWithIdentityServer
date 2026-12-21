using IdentityServerProject.Services.Users;

namespace IdentityServerProject.Services.SecretReveals;

/// <summary>
///     Security context binding the actor subject, purpose, and target identifier for secret reveal operations.
/// </summary>
public sealed record SecretSecurityContext(
    UserId ActorSubjectId,
    SecretRevealPurpose Purpose,
    string TargetId)
{
    public static SecretSecurityContext Create(UserId actorSubjectId, SecretRevealPurpose purpose, string targetId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);

        return new SecretSecurityContext(actorSubjectId, purpose, targetId.Trim());
    }
}