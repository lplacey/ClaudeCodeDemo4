using TomeFoundry.Application.Abstractions;

namespace TomeFoundry.Infrastructure.Identity;

/// <summary>
/// The single local user used until Phase 1.8 introduces registration and login.
/// All data created before then belongs to this id.
/// </summary>
public sealed class PlaceholderCurrentUser : ICurrentUser
{
    public static readonly Guid LocalUserId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    public Guid UserId => LocalUserId;

    public string DisplayName { get; } = string.IsNullOrWhiteSpace(Environment.UserName) ? "Writer" : Environment.UserName;
}
