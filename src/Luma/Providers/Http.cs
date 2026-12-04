using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Luma.Core;

namespace Luma.Providers;

/// <summary>One warm HTTP client for all providers plus SSE parsing and error mapping.</summary>
public static class Http
{
    public static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan, // per-request cancellation owns timing
    };

    public static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta) return delta;
        if (header?.Date is { } date) return date - DateTimeOffset.UtcNow;
        return null;
    }

    /// <summary>Sends and throws a mapped ProviderException for non-success statuses.</summary>
    public static async Task<HttpResponseMessage> SendAsync(ProviderId provider, HttpRequestMessage request, CancellationToken token, bool stream)
    {
        HttpResponseMessage response;
        try
        {
            response = await Client.SendAsync(request, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new ProviderException(ProviderFailure.Network, $"Could not reach {ProviderNames.Display(provider)}. Check the internet connection.");
        }

        if (response.IsSuccessStatusCode) return response;
        string body = "";
        try { body = await response.Content.ReadAsStringAsync(token); } catch { }
        var retry = RetryAfter(response);
        var status = response.StatusCode;
        response.Dispose();
        throw ProviderException.FromStatus(provider, status, body, retry);
    }

    /// <summary>Reads server-sent events: yields (eventName, data) per dispatched event.</summary>
    public static async IAsyncEnumerable<(string Event, string Data)> ReadSse(HttpResponseMessage response,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string evt = null;
        var data = new StringBuilder();
        while (true)
        {
            string line;
            try
            {
                line = await reader.ReadLineAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (IOException)
            {
                throw new ProviderException(ProviderFailure.Network, "The response stream was interrupted.");
            }
            if (line == null) break;
            if (line.Length == 0)
            {
                if (data.Length > 0)
                {
                    yield return (evt, data.ToString());
                    data.Clear();
                }
                evt = null;
                continue;
            }
            if (line.StartsWith(':')) continue;
            if (line.StartsWith("event:", StringComparison.Ordinal)) evt = line[6..].Trim();
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0) data.Append('\n');
                data.Append(line.Length > 5 && line[5] == ' ' ? line[6..] : line[5..]);
            }
        }
        if (data.Length > 0) yield return (evt, data.ToString());
    }

    public static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    public sealed class Timing
    {
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        public TimeSpan? FirstToken { get; private set; }
        public void Mark() => FirstToken ??= _watch.Elapsed;
        public TimeSpan Elapsed => _watch.Elapsed;
    }

    public static AuthenticationHeaderValue Bearer(string secret) => new("Bearer", secret);
}
