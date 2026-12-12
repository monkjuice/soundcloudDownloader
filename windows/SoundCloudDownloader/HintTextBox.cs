namespace SoundCloudDownloader;

/// <summary>
/// A text box that shows a grey hint while it is empty, also while it has the focus (WinForms'
/// PlaceholderText hides on focus, and the links box has the focus from the start).
/// </summary>
sealed class HintTextBox : TextBox
{
    const int PaintMessage = 0x000F; // WM_PAINT

    string hint = "";

    public string Hint
    {
        get => hint;
        set
        {
            hint = value;
            Invalidate();
        }
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == PaintMessage && TextLength == 0 && hint.Length > 0)
        {
            using var g = CreateGraphics();
            var bounds = Rectangle.Inflate(ClientRectangle, -1, -1);
            TextRenderer.DrawText(g, hint, Font, bounds, SystemColors.GrayText,
                TextFormatFlags.TextBoxControl | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }
}
