using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SoundCloudDownloader;

/// <summary>Explorer and the default browser, the counterparts of NSWorkspace in the Mac app.</summary>
static class Shell
{
    /// <summary>Opens a web page in the default browser. Only http(s): the address may come from an uploader.</summary>
    public static void OpenWebPage(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp)
        {
            return;
        }
        Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })?.Dispose();
    }

    public static void OpenFolder(string folder)
    {
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>Opens the file's folder in Explorer with the file selected.</summary>
    public static void ShowInExplorer(string path)
    {
        var item = ILCreateFromPathW(path);
        if (item == IntPtr.Zero)
        {
            // The file was moved or deleted; show its folder if that still exists.
            if (Path.GetDirectoryName(path) is { } folder && Directory.Exists(folder))
            {
                OpenFolder(folder);
            }
            return;
        }
        try
        {
            Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0));
        }
        finally
        {
            ILFree(item);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr ILCreateFromPathW(string path);

    [DllImport("shell32.dll")]
    static extern void ILFree(IntPtr item);

    [DllImport("shell32.dll")]
    static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr items, uint flags);
}
