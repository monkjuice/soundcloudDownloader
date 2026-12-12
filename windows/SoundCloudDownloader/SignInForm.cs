namespace SoundCloudDownloader;

/// <summary>Where the person pastes soundcloud.com's sign-in cookies (see <see cref="SoundCloudAccount"/>).</summary>
sealed class SignInForm : Form
{
    readonly DownloadQueue queue;
    readonly TextBox refreshBox;
    readonly TextBox accessBox;
    readonly Label messageLabel;
    readonly Button signInButton;
    readonly CancellationTokenSource closing = new();

    public SignInForm(DownloadQueue queue)
    {
        this.queue = queue;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Font;
        Text = "Sign in to SoundCloud";
        Icon = AppIcon.Load();
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16, 14, 16, 12);

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        var intro = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            UseMnemonic = false,
            Margin = new Padding(0, 0, 0, 10),
            Text = "Signed in, the app uses SoundCloud's HQ streams (AAC 256 kbps) where your plan and the track have them.\r\n\r\n" +
                   "1. Open a private window (Chrome, Edge: Ctrl+Shift+N; Firefox: Ctrl+Shift+P) and sign in on soundcloud.com.\r\n" +
                   "2. Press F12 and open Application (Firefox: Storage) > Cookies > https://soundcloud.com.\r\n" +
                   "3. Copy the value of oauth_refresh_token into the first box.\r\n" +
                   "4. Close the private window without signing out. The app now keeps that sign-in fresh by itself.\r\n\r\n" +
                   "Can't sign in privately? Paste only oauth_token from your normal browser into the second box. That works for up to a day.",
        };
        refreshBox = TokenBox();
        accessBox = TokenBox();
        messageLabel = new Label { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Color.Firebrick, Visible = false, UseMnemonic = false, Margin = new Padding(0, 4, 0, 0) };
        var privacy = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 8, 0, 8),
            Text = "Stored encrypted for your Windows user and only sent to SoundCloud. Anyone with these values can use your account: don't share them.",
        };

        signInButton = new Button { Text = "Sign In", AutoSize = true, Enabled = false };
        signInButton.Click += async (_, _) => await SignInAsync();
        var cancelButton = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        buttons.Controls.Add(cancelButton);
        buttons.Controls.Add(signInButton);
        AcceptButton = signInButton;
        CancelButton = cancelButton;

        foreach (var control in new Control[]
        {
            intro,
            new Label { Text = "oauth_refresh_token (renews itself):", AutoSize = true, UseMnemonic = false, Margin = new Padding(0) },
            refreshBox,
            new Label { Text = "oauth_token (only valid for a day):", AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 8, 0, 0) },
            accessBox,
            messageLabel,
            privacy,
            buttons,
        })
        {
            layout.Controls.Add(control);
        }
        Controls.Add(layout);
        ResumeLayout(false);
        PerformLayout();
    }

    TextBox TokenBox()
    {
        var box = new TextBox { UseSystemPasswordChar = true, Width = 520, Margin = new Padding(0, 2, 0, 2) };
        box.TextChanged += (_, _) => signInButton.Enabled = refreshBox.TextLength > 0 || accessBox.TextLength > 0;
        return box;
    }

    async Task SignInAsync()
    {
        signInButton.Enabled = false;
        refreshBox.Enabled = accessBox.Enabled = false;
        ShowMessage("Checking with SoundCloud…", SystemColors.GrayText);
        try
        {
            var warning = await queue.SignInAsync(refreshBox.Text, accessBox.Text, closing.Token);
            if (warning != null)
            {
                MessageBox.Show(this, warning, "Sign in to SoundCloud", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            DialogResult = DialogResult.OK;
        }
        catch (OperationCanceledException)
        {
            // The dialog was closed while checking.
        }
        catch (Exception error) when (error is SignInException or SCException or HttpRequestException or TimeoutException)
        {
            ShowMessage(error.Message, Color.Firebrick);
            refreshBox.Enabled = accessBox.Enabled = true;
            signInButton.Enabled = true;
        }
    }

    void ShowMessage(string message, Color color)
    {
        messageLabel.Text = message;
        messageLabel.ForeColor = color;
        messageLabel.Visible = true;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        closing.Cancel();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing.Dispose();
        }
        base.Dispose(disposing);
    }
}
