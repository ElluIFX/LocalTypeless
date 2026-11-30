using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace LocalTypeless.Core;

public static class ProviderHttp
{
    private static readonly TimeSpan DnsCacheTtl = TimeSpan.FromMinutes(5);
    private static readonly ConcurrentDictionary<string, CachedDnsEntry> DnsCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly IWebProxy DirectProxyInstance = new DirectWebProxy();

    private readonly record struct CachedDnsEntry(IPAddress[] Addresses, long ExpiresAt);

    public static HttpClient CreateClient(Func<ProxySettings>? getProxy = null)
    {
        HttpMessageHandler handler = getProxy is null
            ? CreateSocketsHandler(new ProxySettings { Mode = NetworkProxyMode.Direct })
            : new DynamicProxyHandler(getProxy);

        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(90),
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
    }

    public static IWebProxy ResolveWebProxy(ProxySettings? settings)
    {
        var normalized = Normalize(settings);
        return normalized.Mode switch
        {
            NetworkProxyMode.Direct => DirectProxyInstance,
            NetworkProxyMode.Custom => TryCreateCustomProxy(normalized.Address) ?? DirectProxyInstance,
            _ => HttpClient.DefaultProxy
        };
    }

    public static bool TryParseCustomProxyUri(string? raw, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var text = raw.Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
            text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(parsed.Host) || parsed.Port <= 0)
            return false;
        uri = parsed;
        return true;
    }

    public static void WarmDns(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri))
            return;
        var host = uri.Host;
        if (string.IsNullOrWhiteSpace(host) || IPAddress.TryParse(host, out _))
            return;
        if (DnsCache.TryGetValue(host, out var cached) && Stopwatch.GetTimestamp() < cached.ExpiresAt)
            return;

        _ = Task.Run(async () =>
        {
            try { await ResolveOrderedAddressesAsync(host, forceRefresh: false, CancellationToken.None).ConfigureAwait(false); }
            catch { }
        });
    }

    private static ProxySettings Normalize(ProxySettings? settings) =>
        settings is null
            ? new ProxySettings { Mode = NetworkProxyMode.System, Address = "" }
            : settings with { Address = settings.Address?.Trim() ?? "" };

    private static WebProxy? TryCreateCustomProxy(string address)
    {
        if (!TryParseCustomProxyUri(address, out var uri) || uri is null)
            return null;
        var proxy = new WebProxy(uri) { BypassProxyOnLocal = false };
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var sep = uri.UserInfo.IndexOf(':');
            if (sep >= 0)
            {
                var user = Uri.UnescapeDataString(uri.UserInfo[..sep]);
                var pass = Uri.UnescapeDataString(uri.UserInfo[(sep + 1)..]);
                proxy.Credentials = new NetworkCredential(user, pass);
            }
            else
            {
                proxy.Credentials = new NetworkCredential(Uri.UnescapeDataString(uri.UserInfo), "");
            }
        }
        return proxy;
    }

    private static SocketsHttpHandler CreateSocketsHandler(ProxySettings settings)
    {
        var normalized = Normalize(settings);
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(15),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
            KeepAlivePingPolicy = HttpKeepAlivePingPolicy.Always,
            KeepAlivePingDelay = TimeSpan.FromSeconds(25),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(5),
            EnableMultipleHttp2Connections = true,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            ConnectCallback = ConnectWithCachedDnsAsync
        };

        switch (normalized.Mode)
        {
            case NetworkProxyMode.Direct:
                // Completely bypass proxy lookup so direct connections incur zero proxy overhead.
                handler.UseProxy = false;
                handler.Proxy = null;
                break;
            case NetworkProxyMode.Custom:
                var custom = TryCreateCustomProxy(normalized.Address);
                if (custom is not null)
                {
                    handler.UseProxy = true;
                    handler.Proxy = custom;
                }
                else
                {
                    handler.UseProxy = false;
                    handler.Proxy = null;
                }
                break;
            default:
                handler.UseProxy = true;
                handler.Proxy = HttpClient.DefaultProxy;
                break;
        }

        return handler;
    }

    private sealed class DynamicProxyHandler(Func<ProxySettings> getProxy) : HttpMessageHandler
    {
        private readonly Lock _gate = new();
        private ProxySettings? _activeSettings;
        private HttpMessageInvoker? _invoker;
        private bool _disposed;

        private HttpMessageInvoker GetInvoker()
        {
            var desired = Normalize(getProxy());
            if (_invoker is { } current && desired == _activeSettings)
                return current;

            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_invoker is { } locked && desired == _activeSettings)
                    return locked;

                var created = new HttpMessageInvoker(CreateSocketsHandler(desired), disposeHandler: true);
                _invoker = created;
                _activeSettings = desired;
                return created;
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            GetInvoker().SendAsync(request, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                HttpMessageInvoker? toDispose;
                lock (_gate)
                {
                    if (_disposed) return;
                    _disposed = true;
                    toDispose = _invoker;
                    _invoker = null;
                }
                toDispose?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class DirectWebProxy : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public Uri? GetProxy(Uri destination) => destination;
        public bool IsBypassed(Uri host) => true;
    }

    private static async ValueTask<Stream> ConnectWithCachedDnsAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var port = context.DnsEndPoint.Port;

        if (IPAddress.TryParse(host, out var literal))
            return await ConnectSocketAsync(literal, port, cancellationToken).ConfigureAwait(false);

        var fromCache = TryGetValidCache(host, out var addresses);
        if (!fromCache)
            addresses = await ResolveOrderedAddressesAsync(host, forceRefresh: false, cancellationToken).ConfigureAwait(false);

        try
        {
            return await ConnectFirstAvailableAsync(addresses, port, cancellationToken).ConfigureAwait(false);
        }
        catch when (fromCache && !cancellationToken.IsCancellationRequested)
        {
            var refreshed = await ResolveOrderedAddressesAsync(host, forceRefresh: true, cancellationToken).ConfigureAwait(false);
            return await ConnectFirstAvailableAsync(refreshed, port, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool TryGetValidCache(string host, out IPAddress[] addresses)
    {
        if (DnsCache.TryGetValue(host, out var entry) && Stopwatch.GetTimestamp() < entry.ExpiresAt && entry.Addresses.Length > 0)
        {
            addresses = entry.Addresses;
            return true;
        }
        addresses = [];
        return false;
    }

    private static async Task<IPAddress[]> ResolveOrderedAddressesAsync(string host, bool forceRefresh, CancellationToken cancellationToken)
    {
        if (!forceRefresh && TryGetValidCache(host, out var cached))
            return cached;

        var resolved = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        if (resolved.Length == 0)
            throw new SocketException((int)SocketError.HostNotFound);

        // Prefer IPv4 first to avoid slow IPv6 blackhole fallback stalls on dual-stack networks.
        Array.Sort(resolved, static (a, b) =>
        {
            var aScore = a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1;
            var bScore = b.AddressFamily == AddressFamily.InterNetwork ? 0 : 1;
            return aScore.CompareTo(bScore);
        });

        var expiresAt = Stopwatch.GetTimestamp() + (long)(DnsCacheTtl.TotalSeconds * Stopwatch.Frequency);
        DnsCache[host] = new CachedDnsEntry(resolved, expiresAt);
        return resolved;
    }

    private static async Task<Stream> ConnectFirstAvailableAsync(IPAddress[] addresses, int port, CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        foreach (var address in addresses)
        {
            try
            {
                return await ConnectSocketAsync(address, port, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                lastError = ex;
            }
        }
        throw lastError ?? new SocketException((int)SocketError.HostUnreachable);
    }

    private static async Task<Stream> ConnectSocketAsync(IPAddress address, int port, CancellationToken cancellationToken)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true
        };
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
