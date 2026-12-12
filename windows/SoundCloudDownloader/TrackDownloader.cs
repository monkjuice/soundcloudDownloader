using System.Globalization;

namespace SoundCloudDownloader;

enum DownloadStage
{
    Preparing,
    Downloading,
    Finishing,
}

readonly record struct DownloadProgress(DownloadStage Stage, double Fraction = 0, string Format = "");

enum OutputFormat
{
    /// <summary>Uncompressed AIFF: plays in rekordbox and on every CDJ, keeps tags and artwork.</summary>
    Aiff,
    /// <summary>The stream exactly as SoundCloud serves it (.m4a or .mp3), only tagged.</summary>
    Original,
}

static class OutputFormatInfo
{
    public static string Title(this OutputFormat format) => format switch
    {
        OutputFormat.Aiff => "AIFF (rekordbox, CDJs)",
        _ => "As streamed (.m4a / .mp3)",
    };

    /// <summary>
    /// A file with one of these extensions counts as "already downloaded" in this format.
    /// Opus can't be converted to AIFF, so an .opus file is the final result in both formats.
    /// </summary>
    public static string[] ExistingFileExtensions(this OutputFormat format) => format switch
    {
        OutputFormat.Aiff => new[] { "aiff", "aif", "opus" },
        _ => new[] { "m4a", "mp3", "opus", "aac", "ts" },
    };
}

abstract record DownloadOutcome
{
    public sealed record Saved(string Path, string Format) : DownloadOutcome;
    public sealed record AlreadyInFolder(string Path) : DownloadOutcome;
}

/// <summary>
/// Downloads one track in the best quality SoundCloud streams it in, tags it, and moves it into
/// the destination folder. Partial files never land in the destination: everything is assembled
/// in a scratch folder on the same drive first.
/// </summary>
sealed class TrackDownloader
{
    readonly SoundCloudClient client;

    public TrackDownloader(SoundCloudClient client)
    {
        this.client = client;
    }

    public async Task<DownloadOutcome> DownloadAsync(
        SCTrack track,
        string directory,
        string? album,
        OutputFormat outputFormat,
        IProgress<DownloadProgress> progress,
        CancellationToken cancellation)
    {
        var baseName = FileNaming.BaseName(track.DisplayArtist, track.DisplayTitle);
        if (FileNaming.ExistingAudioFile(baseName, outputFormat.ExistingFileExtensions(), directory) is { } existing)
        {
            return new DownloadOutcome.AlreadyInFolder(existing);
        }

        var candidates = StreamSelector.Candidates(track);
        if (candidates.Count == 0)
        {
            throw SCException.NoStream(StreamSelector.UnavailableReason(track));
        }

        // If the best stream fails for some reason, the next best is still better than nothing.
        Exception lastError = SCException.NoStream(StreamSelector.UnavailableReason(track));
        foreach (var candidate in candidates)
        {
            try
            {
                return await DownloadAsync(track, candidate, baseName, directory, album, outputFormat, progress, cancellation).ConfigureAwait(false);
            }
            catch (Exception error) when (!Net.IsCancellation(error))
            {
                lastError = error;
            }
        }
        throw lastError;
    }

    async Task<DownloadOutcome> DownloadAsync(
        SCTrack track,
        StreamCandidate candidate,
        string baseName,
        string directory,
        string? album,
        OutputFormat outputFormat,
        IProgress<DownloadProgress> progress,
        CancellationToken cancellation)
    {
        progress.Report(new DownloadProgress(DownloadStage.Preparing));
        var streamUrl = await client.StreamUrlAsync(candidate, cancellation).ConfigureAwait(false);

        var workFolder = MakeWorkFolder(directory);
        try
        {
            var format = candidate.Label;
            progress.Report(new DownloadProgress(DownloadStage.Downloading, 0, format));
            string rawFile;
            if (candidate.IsHls)
            {
                var partial = Path.Combine(workFolder, "stream.download");
                var playlist = await HlsDownloader.DownloadAsync(streamUrl, partial,
                    fraction => progress.Report(new DownloadProgress(DownloadStage.Downloading, fraction, format)), cancellation).ConfigureAwait(false);
                // Media Foundation picks a file's reader by its extension.
                rawFile = Path.Combine(workFolder, $"stream.{RawExtension(playlist, candidate.Codec)}");
                File.Move(partial, rawFile);
            }
            else
            {
                rawFile = Path.Combine(workFolder, $"stream.{candidate.Codec.FileExtension()}");
                await Net.DownloadAsync(streamUrl, rawFile,
                    fraction => progress.Report(new DownloadProgress(DownloadStage.Downloading, fraction, format)), cancellation).ConfigureAwait(false);
            }

            progress.Report(new DownloadProgress(DownloadStage.Finishing, 1, format));
            var artwork = await ArtworkAsync(track, cancellation).ConfigureAwait(false);
            var metadata = new TrackMetadata(track.DisplayTitle, track.DisplayArtist, album, artwork);

            (string File, string? Note) finished;
            if (outputFormat == OutputFormat.Aiff)
            {
                var aiffFile = Path.Combine(workFolder, $"{baseName}.aiff");
                try
                {
                    var conversion = await AiffWriter.ConvertAsync(rawFile, aiffFile, metadata, cancellation).ConfigureAwait(false);
                    finished = (aiffFile, AiffLabel(conversion));
                }
                catch (Exception error) when (!Net.IsCancellation(error))
                {
                    // Keep the audio in its streamed format rather than losing the download.
                    File.Delete(aiffFile);
                    var kept = await SaveAsStreamedAsync(rawFile, candidate.Codec, baseName, workFolder, metadata, cancellation).ConfigureAwait(false);
                    finished = (kept.File, $"(AIFF failed: {error.Message})");
                }
            }
            else
            {
                finished = await SaveAsStreamedAsync(rawFile, candidate.Codec, baseName, workFolder, metadata, cancellation).ConfigureAwait(false);
            }

            var destination = FileNaming.AvailablePath(Path.Combine(directory, Path.GetFileName(finished.File)));
            File.Move(finished.File, destination);
            var label = finished.Note is { } note ? $"{format} {note}" : format;
            return new DownloadOutcome.Saved(destination, label);
        }
        finally
        {
            RemoveWorkFolder(workFolder);
        }
    }

    /// <summary>Says so when peaks were clipped by Windows' decoder or limited to fit 16 bits.</summary>
    public static string AiffLabel(AiffConversion conversion)
    {
        if (conversion.ClippedSamples > 0)
        {
            return $"→ AIFF, {conversion.ClippedSamples.ToString("N0", CultureInfo.InvariantCulture)} samples clipped by Windows' decoder";
        }
        return conversion.GainReductionDecibels < -0.05
            ? $"→ AIFF, peaks limited by {(-conversion.GainReductionDecibels).ToString("0.0", CultureInfo.InvariantCulture)} dB"
            : "→ AIFF";
    }

    /// <summary>Tags the stream in its own format: ID3 for MP3, a remux into a regular .m4a for AAC.</summary>
    static async Task<(string File, string? Note)> SaveAsStreamedAsync(
        string rawFile,
        AudioCodec codec,
        string baseName,
        string workFolder,
        TrackMetadata metadata,
        CancellationToken cancellation)
    {
        var file = Path.Combine(workFolder, $"{baseName}.{codec.FileExtension()}");
        switch (codec)
        {
            case AudioCodec.Mp3:
                Id3Writer.Write(rawFile, file, metadata);
                return (file, null);
            case AudioCodec.Aac:
                try
                {
                    await M4aWriter.ExportAsync(rawFile, file, metadata, cancellation).ConfigureAwait(false);
                    return (file, null);
                }
                catch (Exception error) when (!Net.IsCancellation(error))
                {
                    // Keep the audio even if Windows can't remux it; it is still playable, just untagged.
                    File.Delete(file);
                    var rawExtension = Path.GetExtension(rawFile).TrimStart('.');
                    var extension = rawExtension is "mp4" or "m4a" ? "m4a" : rawExtension;
                    var untagged = Path.Combine(workFolder, $"{baseName}.{extension}");
                    File.Move(rawFile, untagged);
                    return (untagged, "(untagged)");
                }
            default:
                File.Move(rawFile, file);
                return (file, null);
        }
    }

    /// <summary>
    /// fMP4 streams have an init segment; other streams keep their segments' own extension
    /// (".mp3", ".opus", ".aac"), which tells Media Foundation how to read the file.
    /// </summary>
    static string RawExtension(HlsMediaPlaylist playlist, AudioCodec codec)
    {
        if (playlist.InitSegment != null)
        {
            return "mp4";
        }
        var segmentExtension = playlist.Segments.Count > 0
            ? Path.GetExtension(playlist.Segments[0].AbsolutePath).TrimStart('.').ToLowerInvariant()
            : "";
        return segmentExtension.Length == 0 ? codec.FileExtension() : segmentExtension;
    }

    async Task<byte[]?> ArtworkAsync(SCTrack track, CancellationToken cancellation)
    {
        if (track.ArtworkUrlFor("t500x500") is not { } url)
        {
            return null;
        }
        try
        {
            return await Net.DataAsync(url, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (!Net.IsCancellation(error))
        {
            return null; // the track is saved without a cover rather than not at all
        }
    }

    /// <summary>
    /// A scratch folder on the destination's drive, so the final move is an instant, atomic rename:
    /// in %TEMP% when that is on the same drive, otherwise a hidden folder in the destination.
    /// </summary>
    static string MakeWorkFolder(string directory)
    {
        var name = $"SoundCloudDownloader-{Guid.NewGuid():N}";
        var temp = Path.GetTempPath();
        if (string.Equals(Path.GetPathRoot(Path.GetFullPath(temp)), Path.GetPathRoot(Path.GetFullPath(directory)), StringComparison.OrdinalIgnoreCase))
        {
            return Directory.CreateDirectory(Path.Combine(temp, name)).FullName;
        }
        var folder = Directory.CreateDirectory(Path.Combine(directory, "." + name));
        folder.Attributes |= FileAttributes.Hidden;
        return folder.FullName;
    }

    static void RemoveWorkFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A leftover scratch folder is harmless; the download's own result matters more.
            System.Diagnostics.Debug.WriteLine($"Couldn't remove {folder}: {error.Message}");
        }
    }
}
