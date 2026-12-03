namespace TomeFoundry.Application.Abstractions;

/// <summary>The signed-in user. Phase 0 uses a single placeholder user; Phase 1.8 replaces it with ASP.NET Core Identity.</summary>
public interface ICurrentUser
{
    Guid UserId { get; }

    string DisplayName { get; }
}
