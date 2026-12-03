namespace TomeFoundry.Desktop;

internal static class AppIcon
{
    private static Icon? icon;

    /// <summary>The application icon embedded in the executable (set by ApplicationIcon in the project file).</summary>
    public static Icon? Load() => icon ??= Icon.ExtractAssociatedIcon(System.Windows.Forms.Application.ExecutablePath);
}
