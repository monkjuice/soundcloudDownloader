namespace SoundCloudDownloader;

/// <summary>The app's single window: the counterpart of the Mac app's ContentView.</summary>
sealed class MainForm : Form
{
    readonly DownloadQueue queue = new(SoundCloudAccount.Shared);
    readonly SoundCloudAccount account = SoundCloudAccount.Shared;
    readonly AppSettings settings = AppSettings.Load();
    readonly ToolTip toolTip = new() { AutoPopDelay = 15000 };
    readonly HintTextBox linksBox;
    readonly Label messageLabel;
    readonly Label folderLabel;
    readonly Label accountLabel;
    readonly Button accountButton;
    readonly ComboBox formatBox;
    readonly CheckBox subfoldersBox;
    readonly Button downloadButton;
    readonly Button stopButton;
    readonly ProgressBar busyBar;
    readonly Button retryButton;
    readonly Button clearButton;
    readonly TrackListView list;
    readonly Label footer;

    public MainForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Font;
        Text = "SoundCloud Downloader";
        Icon = AppIcon.Load();
        ClientSize = new Size(760, 680);
        MinimumSize = new Size(660, 580);
        StartPosition = FormStartPosition.CenterScreen;

        Padding = new Padding(14, 12, 14, 10);
        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1 };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        // Links
        var heading = new Label { Text = "SoundCloud links", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 0, 0, 4) };
        linksBox = new HintTextBox
        {
            Multiline = true,
            AcceptsReturn = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            Height = 120,
            Font = new Font("Consolas", Font.SizeInPoints + 0.75f),
            Hint = "Paste a playlist link, or track links (one per line)\r\nhttps://soundcloud.com/artist/sets/playlist-name\r\nhttps://soundcloud.com/artist/track-name",
            Margin = new Padding(0, 0, 0, 2),
        };
        linksBox.TextChanged += (_, _) => downloadButton!.Enabled = linksBox.Text.Trim().Length > 0;
        messageLabel = new Label { AutoSize = true, ForeColor = Color.Firebrick, Visible = false, Margin = new Padding(0, 0, 0, 2) };

        // Folder
        var saveToLabel = new Label { Text = "Save to:", AutoSize = true, Anchor = AnchorStyles.Left };
        folderLabel = new Label { AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
        var changeButton = new Button { Text = "Change…", AutoSize = true };
        changeButton.Click += (_, _) => ChooseFolder();
        var showButton = new Button { Text = "Show", AutoSize = true };
        showButton.Click += (_, _) => ShowFolder();
        var folderRow = Row(saveToLabel, folderLabel, changeButton, showButton);
        folderRow.ColumnStyles[1] = new ColumnStyle(SizeType.Percent, 100);

        // Account
        var accountTitle = new Label { Text = "Account:", AutoSize = true, Anchor = AnchorStyles.Left };
        accountLabel = new Label { AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
        accountButton = new Button { AutoSize = true };
        accountButton.Click += (_, _) => AccountButtonClicked();
        var accountRow = Row(accountTitle, accountLabel, accountButton);
        accountRow.ColumnStyles[1] = new ColumnStyle(SizeType.Percent, 100);

        // Options
        var saveAsLabel = new Label { Text = "Save as:", AutoSize = true, Anchor = AnchorStyles.Left };
        formatBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, Anchor = AnchorStyles.Left };
        formatBox.Items.AddRange(Enum.GetValues<OutputFormat>().Select(format => (object)format.Title()).ToArray());
        formatBox.SelectedIndex = (int)settings.OutputFormat;
        formatBox.SelectedIndexChanged += (_, _) =>
        {
            settings.OutputFormat = (OutputFormat)formatBox.SelectedIndex;
            SaveSettings();
        };
        toolTip.SetToolTip(formatBox, "AIFF is uncompressed (about 10 MB per minute) and works everywhere a DJ needs it. It keeps the streamed quality; it can't add quality SoundCloud didn't send.");
        subfoldersBox = new CheckBox { Text = "Put each playlist in its own folder", AutoSize = true, Checked = settings.PlaylistsInSubfolders, Anchor = AnchorStyles.Right };
        subfoldersBox.CheckedChanged += (_, _) =>
        {
            settings.PlaylistsInSubfolders = subfoldersBox.Checked;
            SaveSettings();
        };
        var optionsRow = Row(saveAsLabel, formatBox, new Panel { Width = 0, Height = 0 }, subfoldersBox);
        optionsRow.ColumnStyles[2] = new ColumnStyle(SizeType.Percent, 100);

        // Actions
        downloadButton = new Button
        {
            Text = "Download",
            AutoSize = true,
            Padding = new Padding(14, 4, 14, 4),
            FlatStyle = FlatStyle.Flat,
            BackColor = TrackListView.Accent,
            ForeColor = Color.White,
            Font = new Font(Font, FontStyle.Bold),
            Enabled = false,
        };
        downloadButton.FlatAppearance.BorderSize = 0;
        downloadButton.EnabledChanged += (_, _) => downloadButton.BackColor = downloadButton.Enabled ? TrackListView.Accent : Color.FromArgb(255, 190, 160);
        downloadButton.BackColor = Color.FromArgb(255, 190, 160);
        downloadButton.Click += (_, _) => StartDownload();
        toolTip.SetToolTip(downloadButton, "Download (Ctrl+Enter)");
        stopButton = new Button { Text = "Stop", AutoSize = true, Padding = new Padding(8, 4, 8, 4), Visible = false };
        stopButton.Click += (_, _) => queue.Stop();
        busyBar = new ProgressBar { Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30, Width = 70, Height = 10, Anchor = AnchorStyles.Left, Visible = false };
        retryButton = new Button { Text = "Retry Failed", AutoSize = true, Visible = false };
        retryButton.Click += (_, _) => queue.RetryFailed();
        clearButton = new Button { Text = "Clear Finished", AutoSize = true, Enabled = false };
        clearButton.Click += (_, _) => queue.ClearFinished();
        var actionRow = Row(downloadButton, stopButton, busyBar, new Panel { Width = 0, Height = 0 }, retryButton, clearButton);
        actionRow.ColumnStyles[3] = new ColumnStyle(SizeType.Percent, 100);
        actionRow.Margin = new Padding(0, 4, 0, 8);

        var separator = new Label { BorderStyle = BorderStyle.Fixed3D, AutoSize = false, Height = 2, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6) };
        var rows = new Control[] { heading, linksBox, messageLabel, folderRow, accountRow, optionsRow, actionRow, separator };
        top.RowCount = rows.Length;
        foreach (var control in rows)
        {
            top.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            top.Controls.Add(control);
        }

        list = new TrackListView { Dock = DockStyle.Fill, EmptyText = "Tracks you download will appear here." };
        footer = new Label { Dock = DockStyle.Bottom, AutoSize = false, Height = 26, TextAlign = ContentAlignment.BottomLeft, AutoEllipsis = true, ForeColor = SystemColors.GrayText };
        Controls.Add(list);
        Controls.Add(footer);
        Controls.Add(top);
        // The list takes whatever the top section and the footer leave.
        list.BringToFront();
        ResumeLayout(false);
        PerformLayout();

        ShowFolderPath();
        queue.Changed += (_, _) => RefreshQueueState();
        // Renewals happen during downloads, on the thread pool.
        account.Changed += (_, _) =>
        {
            if (IsHandleCreated && !IsDisposed)
            {
                BeginInvoke(RefreshAccountState);
            }
        };
        RefreshAccountState();
        RefreshQueueState();
    }

    /// <summary>A one-line row of controls; the caller picks the column that stretches.</summary>
    static TableLayoutPanel Row(params Control[] controls)
    {
        var row = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = controls.Length,
            RowCount = 1,
            Margin = new Padding(0, 2, 0, 2),
        };
        foreach (var control in controls)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            control.Margin = control.Margin with { Top = 2, Bottom = 2 };
            row.Controls.Add(control);
        }
        return row;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Enter))
        {
            if (downloadButton.Enabled)
            {
                StartDownload();
            }
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Cancels downloads in progress so their scratch files are removed where possible.
        queue.Stop();
        base.OnFormClosing(e);
    }

    void RefreshQueueState()
    {
        stopButton.Visible = queue.IsWorking;
        busyBar.Visible = queue.IsWorking;
        retryButton.Visible = queue.HasRetryable;
        clearButton.Enabled = queue.HasFinished;
        footer.Text = FooterText();
        list.SetItems(queue.Items);
    }

    void RefreshAccountState()
    {
        accountLabel.Text = AccountText(account.State, account.Username, account.EndsAt);
        toolTip.SetToolTip(accountLabel, accountLabel.Text);
        accountButton.Text = account.State == AccountState.SignedIn ? "Sign Out" : "Sign In…";
        footer.Text = FooterText();
    }

    public static string AccountText(AccountState state, string? username, DateTimeOffset? endsAt)
    {
        // The name is missing when SoundCloud's /me lookup failed during the sign-in.
        var name = username ?? "your account";
        return state switch
        {
            AccountState.SignedIn when endsAt is { } end =>
                $"Signed in as {name}: HQ streams (AAC 256 kbps) where SoundCloud has them, until {end.ToLocalTime():ddd HH:mm}",
            AccountState.SignedIn => $"Signed in as {name}: HQ streams (AAC 256 kbps) where SoundCloud has them",
            AccountState.Expired => $"The sign-in for {name} expired: free streams (AAC 160 kbps) until you sign in again",
            _ => "Not signed in: free streams (AAC 160 kbps)",
        };
    }

    void AccountButtonClicked()
    {
        if (account.State == AccountState.SignedIn)
        {
            var answer = MessageBox.Show(this,
                "Sign out of SoundCloud? Downloads then use the free streams (AAC 160 kbps). To sign in again you need a fresh token from soundcloud.com.",
                "Sign Out", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.OK)
            {
                account.SignOut();
            }
            return;
        }
        using var dialog = new SignInForm(queue);
        dialog.ShowDialog(this);
    }

    string FooterText()
    {
        if (queue.Items.Count == 0)
        {
            return account.State == AccountState.SignedIn
                ? "Signed in: tracks with an HQ stream download in AAC 256 kbps. For better files, use the uploader's buy / download page (the link icon next to a track)."
                : "Free SoundCloud streams top out at AAC 160 kbps. For better files, use the uploader's buy / download page (the link icon next to a track).";
        }
        var text = $"{queue.SavedCount} of {queue.Items.Count} saved";
        if (queue.FailedCount > 0)
        {
            text += $" · {queue.FailedCount} failed";
        }
        return text;
    }

    void StartDownload()
    {
        var folder = settings.OutputFolder;
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ShowMessage($"Can't use the download folder: {error.Message}");
            return;
        }
        if (queue.Add(linksBox.Text, folder, settings.PlaylistsInSubfolders, settings.OutputFormat))
        {
            linksBox.Clear();
            ShowMessage(null);
        }
        else
        {
            ShowMessage("No SoundCloud links found. They look like https://soundcloud.com/artist/track-name");
        }
    }

    void ChooseFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose where downloaded tracks are saved",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            InitialDirectory = Directory.Exists(settings.OutputFolder) ? settings.OutputFolder : "",
        };
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.SelectedPath.Length > 0)
        {
            settings.OutputFolder = dialog.SelectedPath;
            SaveSettings();
            ShowFolderPath();
        }
    }

    void ShowFolder()
    {
        try
        {
            Directory.CreateDirectory(settings.OutputFolder);
            Shell.OpenFolder(settings.OutputFolder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            ShowMessage($"Can't open the download folder: {error.Message}");
        }
    }

    void ShowFolderPath()
    {
        folderLabel.Text = settings.OutputFolder;
        toolTip.SetToolTip(folderLabel, settings.OutputFolder);
    }

    void SaveSettings()
    {
        if (settings.Save() is { } error)
        {
            ShowMessage($"Couldn't save your settings: {error}");
        }
    }

    void ShowMessage(string? message)
    {
        messageLabel.Text = message ?? "";
        messageLabel.Visible = message != null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            toolTip.Dispose();
        }
        base.Dispose(disposing);
    }
}
