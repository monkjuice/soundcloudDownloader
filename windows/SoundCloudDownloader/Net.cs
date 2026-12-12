using System.Net;
using System.Text;

namespace SoundCloudDownloader;

static class Net
{
    /// <summary>soundcloud.com serves its normal web page (which holds the client id) to a regular browser.</summary>
    public const string UserAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/15.2 Safari/605.1.15";

    /// <summary>How long a server may stay silent: for the response headers, and between two reads of the body.</summary>
    static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);

    public static readonly HttpClient Client = CreateClient();

    static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = IdleTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        // HttpClient.Timeout limits the whole transfer, which would cut long downloads short; the
        // idle timeout below is what the Mac app's URLSession applies.
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }

    /// <summary>
    /// Sends a GET request and returns once the response headers have arrived. <paramref name="authorization"/> is
    /// the Authorization header's value; HttpClient doesn't forward it when it follows a redirect.
    /// </summary>
    public static async Task<HttpResponseMessage> GetAsync(Uri url, CancellationToken cancellation, string? authorization = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(IdleTimeout);
        // Not disposed: the response keeps it as RequestMessage, whose final URI ExpandShortLinkAsync reads.
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (authorization != null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }
        try
        {
            return await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw TimedOut(url);
        }
    }

    /// <summary>Copies the response body to <paramref name="destination"/>, reporting the fraction done when the size is known.</summary>
    public static async Task ReadBodyAsync(HttpResponseMessage response, Stream destination, Action<double>? progress, CancellationToken cancellation)
    {
        var url = response.RequestMessage?.RequestUri;
        var total = response.Content.Headers.ContentLength;
        await using var body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var buffer = new byte[81920];
        long received = 0;
        var lastReported = -1.0;
        while (true)
        {
            idle.CancelAfter(IdleTimeout);
            int read;
            try
            {
                read = await body.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw TimedOut(url);
            }
            if (read == 0)
            {
                break;
            }
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
            received += read;
            if (progress != null && total > 0)
            {
                var fraction = Math.Min(1.0, received / (double)total);
                if (fraction - lastReported >= 0.01 || fraction >= 1)
                {
                    lastReported = fraction;
                    progress(fraction);
                }
            }
        }
    }

    public static async Task<byte[]> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        using var memory = new MemoryStream();
        await ReadBodyAsync(response, memory, null, cancellation).ConfigureAwait(false);
        return memory.ToArray();
    }

    public static async Task<byte[]> DataAsync(Uri url, CancellationToken cancellation)
    {
        using var response = await GetAsync(url, cancellation).ConfigureAwait(false);
        EnsureSuccess(response);
        return await ReadBodyAsync(response, cancellation).ConfigureAwait(false);
    }

    public static async Task<string> TextAsync(Uri url, CancellationToken cancellation) =>
        Encoding.UTF8.GetString(await DataAsync(url, cancellation).ConfigureAwait(false));

    /// <summary>
    /// Like <see cref="DataAsync"/>, retrying network hiccups and server errors a couple of times; a long
    /// playlist makes thousands of segment requests, and one dropped connection shouldn't fail a track.
    /// </summary>
    public static async Task<byte[]> DataWithRetryAsync(Uri url, CancellationToken cancellation, int attempts = 3)
    {
        var attempt = 1;
        while (true)
        {
            try
            {
                return await DataAsync(url, cancellation).ConfigureAwait(false);
            }
            catch (Exception error) when (attempt < attempts && IsTransient(error) && !cancellation.IsCancellationRequested)
            {
                attempt += 1;
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellation).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Downloads a single file with progress reporting.</summary>
    public static async Task DownloadAsync(Uri url, string destination, Action<double> progress, CancellationToken cancellation)
    {
        using var response = await GetAsync(url, cancellation).ConfigureAwait(false);
        EnsureSuccess(response);
        await using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        await ReadBodyAsync(response, file, progress, cancellation).ConfigureAwait(false);
    }

    public static void EnsureSuccess(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        if (status < 200 || status >= 300)
        {
            throw SCException.Http(status);
        }
    }

    public static bool IsTransient(Exception error) => error switch
    {
        SCException { Kind: SCErrorKind.Http } http => http.Status >= 500,
        HttpRequestException or TimeoutException or IOException => true,
        _ => false,
    };

    /// <summary>True for Stop: timeouts are reported as <see cref="TimeoutException"/>, never as cancellation.</summary>
    public static bool IsCancellation(Exception error) => error is OperationCanceledException;

    /// <summary>
    /// Appends query parameters, percent-encoding values strictly: "&amp;", "+" and "/" in a value would
    /// otherwise corrupt the <c>url</c> parameter of the resolve endpoint.
    /// </summary>
    public static Uri AppendingQuery(IEnumerable<(string Name, string Value)> items, Uri url)
    {
        var encoded = string.Join("&", items.Select(item => $"{StrictlyEncoded(item.Name)}={StrictlyEncoded(item.Value)}"));
        if (encoded.Length == 0)
        {
            return url;
        }
        var absolute = url.AbsoluteUri;
        var fragment = "";
        var hash = absolute.IndexOf('#');
        if (hash >= 0)
        {
            fragment = absolute[hash..];
            absolute = absolute[..hash];
        }
        var separator = url.Query.Length > 1 ? "&" : absolute.EndsWith('?') ? "" : "?";
        return new Uri(absolute + separator + encoded + fragment);
    }

    /// <summary>Percent-encodes every character except the unreserved ones (RFC 3986), as UTF-8.</summary>
    public static string StrictlyEncoded(string value)
    {
        var result = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '.' or '_' or '~')
            {
                result.Append(c);
            }
            else
            {
                result.Append('%').Append(b.ToString("X2"));
            }
        }
        return result.ToString();
    }

    static TimeoutException TimedOut(Uri? url) =>
        new($"{url?.Host ?? "The server"} didn't answer for {IdleTimeout.TotalSeconds:0} seconds. Check your internet connection and try again.");
}
