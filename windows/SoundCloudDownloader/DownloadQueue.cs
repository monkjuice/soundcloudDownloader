namespace SoundCloudDownloader;

enum TrackStatus
{
    Resolving,
    Queued,
    Preparing,
    Downloading,
    Finishing,
    Done,
    Skipped,
    Failed,
    Stopped,
}

sealed class TrackItem
{
    /// <summary>What is needed to look a pasted link up again (Retry Failed).</summary>
    public sealed record ResolveRequest(Uri Link, string Folder, bool PlaylistsInSubfolders, OutputFormat OutputFormat);

    public TrackItem(string title, string subtitle, TrackStatus status)
    {
        Title = title;
        Subtitle = subtitle;
        Status = status;
    }

    public Guid Id { get; } = Guid.NewGuid();
    public string Title { get; set; }
    public string Subtitle { get; set; }
    public TrackStatus Status { get; set; }
    /// <summary>While downloading: how much is done, 0 to 1.</summary>
    public double Fraction { get; set; }
    /// <summary>When done or skipped: the file in the download folder.</summary>
    public string? FilePath { get; set; }
    /// <summary>When failed: why, for the person using the app.</summary>
    public string? FailureMessage { get; set; }
    public Uri? ArtworkUrl { get; set; }
    public Uri? PurchaseUrl { get; set; }
    public string? FormatLabel { get; set; }
    public SCTrack? Track { get; set; }
    public string? Album { get; set; }
    public string? Directory { get; set; }
    public OutputFormat OutputFormat { get; set; } = OutputFormat.Aiff;
    public ResolveRequest? Resolve { get; set; }

    public void Configure(SCTrack track, string directory, string? album, OutputFormat format)
    {
        Track = track;
        Title = track.DisplayTitle;
        Subtitle = track.DisplayArtist;
        ArtworkUrl = track.ArtworkUrlFor("large");
        PurchaseUrl = track.PurchasePageUrl;
        Directory = directory;
        Album = album;
        OutputFormat = format;
    }

    public void Fail(string message)
    {
        Status = TrackStatus.Failed;
        FailureMessage = message;
    }

    public bool IsActive => Status is TrackStatus.Preparing or TrackStatus.Downloading or TrackStatus.Finishing;
    public bool IsFinished => Status is TrackStatus.Done or TrackStatus.Skipped or TrackStatus.Failed or TrackStatus.Stopped;
    public bool IsFailed => Status == TrackStatus.Failed;
    public bool IsSaved => Status is TrackStatus.Done or TrackStatus.Skipped;
    public bool IsRetryable => (Status is TrackStatus.Failed or TrackStatus.Stopped) && (Track != null || Resolve != null);
}

/// <summary>
/// The list of tracks shown in the window and the work behind it: links are looked up one at a
/// time (to stay well under SoundCloud's rate limit), then up to three tracks download at once.
/// </summary>
/// <remarks>
/// Use it from the window's thread only. Its async work resumes on that thread (WinForms'
/// synchronization context), so the list is never touched from two threads; the downloads
/// themselves run on the thread pool and report back through <see cref="Progress{T}"/>.
/// </remarks>
sealed class DownloadQueue
{
    public const int MaxParallelDownloads = 3;

    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "SoundCloud");

    readonly SoundCloudClient client;
    readonly List<TrackItem> items = new();
    // Replaced, not reset, by Stop: work started earlier keeps its cancelled token. The old
    // sources aren't disposed because requests still running may hold their tokens.
    CancellationTokenSource stopSource = new();
    Task? workersTask;
    int activeResolves;

    /// <param name="account">The sign-in the downloads use; null downloads signed out (the free streams).</param>
    public DownloadQueue(SoundCloudAccount? account = null)
    {
        Account = account;
        client = new SoundCloudClient(account: account);
    }

    /// <summary>Raised after every change to the list or to an item.</summary>
    public event EventHandler? Changed;

    public SoundCloudAccount? Account { get; }

    /// <summary>Signs <see cref="Account"/> in with pasted cookie values; returns a warning to show, if any.</summary>
    public Task<string?> SignInAsync(string refreshText, string accessText, CancellationToken cancellation) =>
        client.SignInAsync(refreshText, accessText, cancellation);

    public IReadOnlyList<TrackItem> Items => items;
    public bool IsWorking { get; private set; }
    public int SavedCount => items.Count(item => item.IsSaved);
    public int FailedCount => items.Count(item => item.IsFailed);
    public bool HasFinished => items.Any(item => item.IsFinished);
    public bool HasRetryable => items.Any(item => item.IsRetryable);

    // Actions (called from the UI)

    /// <summary>Adds every SoundCloud link found in <paramref name="text"/>. Returns false if there were none.</summary>
    public bool Add(string text, string folder, bool playlistsInSubfolders, OutputFormat format)
    {
        var links = LinkParser.Links(text);
        if (links.Count == 0)
        {
            return false;
        }
        var toResolve = new List<Guid>();
        foreach (var link in links)
        {
            var item = new TrackItem(link.Text, "", TrackStatus.Resolving);
            if (link.Url is { } url)
            {
                item.Resolve = new TrackItem.ResolveRequest(url, folder, playlistsInSubfolders, format);
                toResolve.Add(item.Id);
            }
            else
            {
                item.Fail("Only soundcloud.com track and playlist links are supported.");
            }
            items.Add(item);
        }
        NotifyChanged();
        StartResolving(toResolve);
        return true;
    }

    public void Stop()
    {
        stopSource.Cancel();
        stopSource = new CancellationTokenSource();
        foreach (var item in items.Where(item => item.Status is TrackStatus.Queued or TrackStatus.Resolving))
        {
            item.Status = TrackStatus.Stopped;
        }
        NotifyChanged();
    }

    public void RetryFailed()
    {
        var toResolve = new List<Guid>();
        foreach (var item in items.Where(item => item.IsRetryable))
        {
            if (item.Track != null)
            {
                item.Status = TrackStatus.Queued;
            }
            else
            {
                item.Status = TrackStatus.Resolving;
                toResolve.Add(item.Id);
            }
        }
        NotifyChanged();
        StartResolving(toResolve);
        StartWorkersIfNeeded();
    }

    public void ClearFinished()
    {
        items.RemoveAll(item => item.IsFinished);
        NotifyChanged();
    }

    // Looking links up

    void StartResolving(List<Guid> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }
        activeResolves += 1;
        RefreshIsWorking();
        _ = ResolveAllAsync(ids, stopSource.Token);
    }

    async Task ResolveAllAsync(List<Guid> ids, CancellationToken cancellation)
    {
        try
        {
            foreach (var id in ids)
            {
                if (cancellation.IsCancellationRequested)
                {
                    Update(id, item => item.Status = TrackStatus.Stopped);
                }
                else
                {
                    await ResolveAsync(id, cancellation);
                }
            }
        }
        finally
        {
            activeResolves -= 1;
            RefreshIsWorking();
        }
    }

    async Task ResolveAsync(Guid id, CancellationToken cancellation)
    {
        if (Find(id)?.Resolve is not { } request)
        {
            return;
        }
        try
        {
            var link = request.Link;
            if (LinkParser.IsShortLink(link))
            {
                link = await client.ExpandShortLinkAsync(link, cancellation);
            }
            var resolved = await client.ResolveAsync(link, cancellation);
            // Stop may have been pressed while the answer was on its way.
            cancellation.ThrowIfCancellationRequested();
            switch (resolved)
            {
                case ResolvedLink.Track(var track):
                    Update(id, item =>
                    {
                        item.Configure(track, request.Folder, null, request.OutputFormat);
                        item.Status = TrackStatus.Queued;
                    });
                    break;
                case ResolvedLink.Playlist(var playlist):
                    var entries = await client.TracksAsync(playlist, cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    var title = Strings.NonEmpty(playlist.Title) ?? "Playlist";
                    var directory = request.PlaylistsInSubfolders ? Path.Combine(request.Folder, FileNaming.Sanitize(title)) : request.Folder;
                    var newItems = entries.Select(entry =>
                    {
                        var item = new TrackItem($"Track {entry.Id}", title, TrackStatus.Failed)
                        {
                            FailureMessage = "Unavailable — the track was removed, made private or is blocked.",
                        };
                        if (entry.Track is { } track)
                        {
                            item.Configure(track, directory, title, request.OutputFormat);
                            item.Status = TrackStatus.Queued;
                        }
                        return item;
                    }).ToList();
                    if (newItems.Count == 0)
                    {
                        Update(id, item => item.Fail("This playlist is empty."));
                    }
                    else
                    {
                        Replace(id, newItems);
                    }
                    break;
                case ResolvedLink.Unsupported(var kind):
                    var message = kind == "user"
                        ? "This is a profile link. Paste a track or playlist link instead."
                        : $"This kind of SoundCloud link isn't supported ({(kind.Length == 0 ? "unknown" : kind)}).";
                    Update(id, item => item.Fail(message));
                    break;
            }
        }
        catch (Exception error)
        {
            if (Net.IsCancellation(error) || cancellation.IsCancellationRequested)
            {
                Update(id, item => item.Status = TrackStatus.Stopped);
            }
            else
            {
                Update(id, item => item.Fail(error.Message));
            }
        }
        StartWorkersIfNeeded();
    }

    // Downloading

    void StartWorkersIfNeeded()
    {
        if (workersTask != null || !items.Any(item => item.Status == TrackStatus.Queued))
        {
            return;
        }
        workersTask = RunWorkersAsync(stopSource.Token);
        RefreshIsWorking();
    }

    async Task RunWorkersAsync(CancellationToken cancellation)
    {
        // Let StartWorkersIfNeeded store this task before any worker can finish.
        await Task.Yield();
        await Task.WhenAll(Enumerable.Range(0, MaxParallelDownloads).Select(_ => RunWorkerAsync(cancellation)));
        workersTask = null;
        RefreshIsWorking();
        // Links resolved while the last workers were wrapping up.
        StartWorkersIfNeeded();
    }

    async Task RunWorkerAsync(CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested && items.FirstOrDefault(item => item.Status == TrackStatus.Queued) is { } item)
        {
            item.Status = TrackStatus.Preparing;
            NotifyChanged();
            await DownloadAsync(item.Id, cancellation);
        }
    }

    async Task DownloadAsync(Guid id, CancellationToken cancellation)
    {
        if (Find(id) is not { Track: { } track, Directory: { } directory } item)
        {
            return;
        }
        // Created on the window's thread, so its callbacks arrive there too.
        var progress = new Progress<DownloadProgress>(update => Apply(update, id));
        var album = item.Album;
        var format = item.OutputFormat;
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            var downloader = new TrackDownloader(client);
            var outcome = await Task.Run(() => downloader.DownloadAsync(track, directory, album, format, progress, cancellation), cancellation);
            switch (outcome)
            {
                case DownloadOutcome.Saved(var path, var label):
                    Update(id, done =>
                    {
                        done.FormatLabel = label;
                        done.FilePath = path;
                        done.Status = TrackStatus.Done;
                    });
                    break;
                case DownloadOutcome.AlreadyInFolder(var path):
                    Update(id, skipped =>
                    {
                        skipped.FilePath = path;
                        skipped.Status = TrackStatus.Skipped;
                    });
                    break;
            }
        }
        catch (Exception error)
        {
            if (Net.IsCancellation(error) || cancellation.IsCancellationRequested)
            {
                Update(id, stopped => stopped.Status = TrackStatus.Stopped);
            }
            else
            {
                Update(id, failed => failed.Fail(error.Message));
            }
        }
    }

    void Apply(DownloadProgress progress, Guid id)
    {
        Update(id, item =>
        {
            // A progress tick that arrives late must not overwrite a finished state.
            if (!item.IsActive)
            {
                return;
            }
            switch (progress.Stage)
            {
                case DownloadStage.Preparing:
                    item.Status = TrackStatus.Preparing;
                    break;
                case DownloadStage.Downloading:
                    item.FormatLabel = progress.Format;
                    item.Fraction = progress.Fraction;
                    item.Status = TrackStatus.Downloading;
                    break;
                case DownloadStage.Finishing:
                    item.Status = TrackStatus.Finishing;
                    break;
            }
        });
    }

    // Helpers

    TrackItem? Find(Guid id) => items.FirstOrDefault(item => item.Id == id);

    void Update(Guid id, Action<TrackItem> change)
    {
        if (Find(id) is { } item)
        {
            change(item);
            NotifyChanged();
        }
    }

    void Replace(Guid id, List<TrackItem> newItems)
    {
        var index = items.FindIndex(item => item.Id == id);
        if (index < 0)
        {
            return;
        }
        items.RemoveAt(index);
        items.InsertRange(index, newItems);
        NotifyChanged();
    }

    void RefreshIsWorking()
    {
        var working = activeResolves > 0 || workersTask != null;
        if (IsWorking != working)
        {
            IsWorking = working;
        }
        NotifyChanged();
    }

    void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
