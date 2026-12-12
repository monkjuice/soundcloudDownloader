using System.Globalization;
using System.Text;

namespace SoundCloudDownloader;

static class FileNaming
{
    /// <summary>
    /// "Artist - Title", unless the title already names the artist, as SoundCloud titles often do
    /// ("Artist - Song").
    /// </summary>
    public static string BaseName(string artist, string title)
    {
        var cleanTitle = title.Trim();
        var cleanArtist = artist.Trim();
        var titleNamesArtist = cleanTitle.Contains(" - ")
            || cleanTitle.StartsWith(cleanArtist + " ", StringComparison.OrdinalIgnoreCase);
        var name = cleanArtist.Length == 0 || titleNamesArtist ? cleanTitle : $"{cleanArtist} - {cleanTitle}";
        return Sanitize(name);
    }

    /// <summary>
    /// Makes a string safe as a Windows file or folder name. The limit keeps a playlist folder plus
    /// a track name well inside the 260-character paths that Explorer and DJ software still expect.
    /// </summary>
    public static string Sanitize(string raw, int maxLength = 120)
    {
        var builder = new StringBuilder(raw.Length);
        foreach (var c in raw)
        {
            switch (c)
            {
                // Path separators and the characters Windows forbids in names.
                case '/' or '\\' or ':' or '|':
                    builder.Append('-');
                    break;
                case '"':
                    builder.Append('\'');
                    break;
                case '?' or '*' or '<' or '>':
                    break;
                default:
                    var category = char.GetUnicodeCategory(c);
                    if (category is not (UnicodeCategory.Control or UnicodeCategory.Format))
                    {
                        builder.Append(c);
                    }
                    break;
            }
        }
        var name = string.Join(' ', builder.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        // Windows drops trailing dots and spaces itself, which would break the "already downloaded"
        // check; a leading dot is trimmed as on the Mac, where it would hide the file.
        name = name.Trim('.', ' ');
        if (name.Length > maxLength)
        {
            name = name[..maxLength];
            if (char.IsHighSurrogate(name[^1]))
            {
                name = name[..^1];
            }
        }
        name = name.Trim('.', ' ');
        if (name.Length == 0)
        {
            return "Untitled";
        }
        return IsReservedName(name) ? "_" + name : name;
    }

    /// <summary>CON, NUL, COM1 and the like are devices on Windows, also with an extension ("con.aiff").</summary>
    static bool IsReservedName(string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] is >= '1' and <= '9');
    }

    public static string? ExistingAudioFile(string baseName, IEnumerable<string> extensions, string directory)
    {
        foreach (var extension in extensions)
        {
            var candidate = Path.Combine(directory, $"{baseName}.{extension}");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    /// <summary><paramref name="path"/> itself if nothing is there yet, otherwise "Name (2).ext", "Name (3).ext", …</summary>
    public static string AvailablePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return path;
        }
        var directory = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var number = 2; ; number++)
        {
            var candidate = Path.Combine(directory, $"{name} ({number}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }
    }
}
