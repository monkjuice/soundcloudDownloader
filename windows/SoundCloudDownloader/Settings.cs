using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SoundCloudDownloader;

static class AppFolders
{
    /// <summary>%LOCALAPPDATA%\SoundCloud Downloader, where the app keeps its settings (the Mac app uses UserDefaults).</summary>
    public static string Data => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundCloud Downloader");
}

/// <summary>Remembers the scraped web client id between launches, so most launches skip scraping it again.</summary>
sealed class ClientIdStore
{
    public static readonly ClientIdStore Default = new(Path.Combine(AppFolders.Data, "client-id.txt"));

    readonly string path;

    public ClientIdStore(string path)
    {
        this.path = path;
    }

    public string? Load()
    {
        try
        {
            var id = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
            return Regex.IsMatch(id, "^[0-9a-zA-Z]{32}$") ? id : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Without a cached id the app scrapes a fresh one, which is all the cache saves.
            Debug.WriteLine($"Couldn't read the cached client id: {error.Message}");
            return null;
        }
    }

    public void Save(string id)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, id);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The id still works for this session; the next launch scrapes it again.
            Debug.WriteLine($"Couldn't cache the client id: {error.Message}");
        }
    }
}

/// <summary>The choices made in the window, kept between launches.</summary>
sealed class AppSettings
{
    static string FilePath => Path.Combine(AppFolders.Data, "settings.json");

    public string OutputFolder { get; set; } = DownloadQueue.DefaultFolder;
    public bool PlaylistsInSubfolders { get; set; } = true;
    public OutputFormat OutputFormat { get; set; } = OutputFormat.Aiff;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
                if (string.IsNullOrWhiteSpace(settings.OutputFolder) || !Enum.IsDefined(settings.OutputFormat))
                {
                    return new AppSettings();
                }
                return settings;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Debug.WriteLine($"Couldn't read the settings, using the defaults: {error.Message}");
        }
        return new AppSettings();
    }

    /// <summary>Saves the settings; returns the error message if that failed.</summary>
    public string? Save()
    {
        try
        {
            Directory.CreateDirectory(AppFolders.Data);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return error.Message;
        }
    }
}
