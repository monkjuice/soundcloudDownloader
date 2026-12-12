namespace SoundCloudDownloader;

/// <summary>
/// The app icon (AppIcon.ico, drawn by windows\make-icon.ps1) for the window's title bar and taskbar button. The
/// .exe's own icon resource only shows in Explorer and on shortcuts; a form shows WinForms' default icon unless given one.
/// </summary>
static class AppIcon
{
    public const string ResourceName = "SoundCloudDownloader.AppIcon.ico";

    public static Icon Load()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The app icon resource {ResourceName} is missing from the build.");
        return new Icon(stream);
    }
}
