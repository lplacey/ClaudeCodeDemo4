namespace TomeFoundry.Domain.Preferences;

/// <summary>A user's appearance, typography and editor preferences as JSON (one row per user, keyed by OwnerId).</summary>
public class UserPreferences : EntityBase
{
    public string Json { get; set; } = "{}";
}
