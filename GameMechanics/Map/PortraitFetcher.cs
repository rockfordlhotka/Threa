using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace GameMechanics.Map;

/// <summary>Looks a host name up: the addresses it resolves to (the system's DNS in the app; a fake in tests).</summary>
public delegate Task<IPAddress[]> HostResolver(string host, CancellationToken cancellationToken);

/// <summary>Why a portrait download was refused or failed (for the log; the token shows initials).</summary>
public sealed class PortraitFetchException : Exception
{
    public PortraitFetchException(string message) : base(message)
    {
    }

    public PortraitFetchException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>
/// Which addresses the server may fetch a portrait from (design/BATTLE_MAP.md "Built (stage 23)"): public
/// unicast only. A URL a user typed must not reach the server's own network: loopback, private (RFC 1918,
/// fc00::/7), link-local (169.254/16 with the cloud metadata address, fe80::/10), carrier-grade NAT
/// 100.64/10 (Tailscale's addresses), multicast, unspecified, reserved and documentation ranges, and the
/// IPv6 forms that carry an IPv4 address (mapped, compatible, NAT64, 6to4) when that address isn't public.
/// </summary>
public static class PublicAddresses
{
    /// <summary>Whether <paramref name="address"/> is a public unicast address the server may connect to.</summary>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
            return IsPublicV4(address.MapToIPv4().GetAddressBytes());
        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsPublicV4(address.GetAddressBytes()),
            AddressFamily.InterNetworkV6 => IsPublicV6(address.GetAddressBytes()),
            _ => false
        };
    }

    private static bool IsPublicV4(byte[] b)
    {
        if (b.Length != 4)
            return false;
        return !(b[0] == 0                                   // 0.0.0.0/8: this network, unspecified
            || b[0] == 10                                    // 10/8: private
            || b[0] == 100 && (b[1] & 0xC0) == 64            // 100.64/10: carrier-grade NAT (Tailscale)
            || b[0] == 127                                   // 127/8: loopback
            || b[0] == 169 && b[1] == 254                    // 169.254/16: link-local, cloud metadata
            || b[0] == 172 && (b[1] & 0xF0) == 16            // 172.16/12: private
            || b[0] == 192 && b[1] == 0 && b[2] == 0         // 192.0.0/24: IETF protocol assignments
            || b[0] == 192 && b[1] == 0 && b[2] == 2         // 192.0.2/24: documentation
            || b[0] == 192 && b[1] == 88 && b[2] == 99       // 192.88.99/24: 6to4 relays
            || b[0] == 192 && b[1] == 168                    // 192.168/16: private
            || b[0] == 198 && (b[1] & 0xFE) == 18            // 198.18/15: benchmarking
            || b[0] == 198 && b[1] == 51 && b[2] == 100      // 198.51.100/24: documentation
            || b[0] == 203 && b[1] == 0 && b[2] == 113       // 203.0.113/24: documentation
            || b[0] >= 224);                                 // 224/4 multicast, 240/4 reserved, broadcast
    }

    private static bool IsPublicV6(byte[] b)
    {
        if (b.Length != 16)
            return false;
        // ::/96 (unspecified, loopback, the deprecated IPv4-compatible form): never
        if (b.Take(12).All(x => x == 0))
            return false;
        // 64:ff9b::/96, NAT64: as the IPv4 address it carries
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b.Skip(4).Take(8).All(x => x == 0))
            return IsPublicV4(b[12..16]);
        // 64:ff9b:1::/48, local-use NAT64
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b[4] == 0x00 && b[5] == 0x01)
            return false;
        // 100::/64, discard-only
        if (b[0] == 0x01 && b[1] == 0x00 && b.Skip(2).Take(6).All(x => x == 0))
            return false;
        // 2002::/16, 6to4: as the IPv4 address it carries
        if (b[0] == 0x20 && b[1] == 0x02)
            return IsPublicV4(b[2..6]);
        // 2001::/23 (Teredo 2001::/32 and the IETF's special ranges) and 2001:db8::/32 documentation
        if (b[0] == 0x20 && b[1] == 0x01 && (b[2] & 0xFE) == 0x00)
            return false;
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8)
            return false;
        // Global unicast is 2000::/3; everything else (fc00::/7 unique local, fe80::/10 link-local,
        // fec0::/10 site-local, ff00::/8 multicast, the reserved rest) is refused
        return (b[0] & 0xE0) == 0x20;
    }

    /// <summary>
    /// The addresses of <paramref name="host"/> (an IP literal as itself, a name through
    /// <paramref name="resolve"/>), all of them public; throws <see cref="PortraitFetchException"/> when it
    /// has none or any of them isn't public (a name that also points inside isn't fetched at all).
    /// </summary>
    public static async Task<IPAddress[]> ResolvePublicAsync(string host, HostResolver resolve, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        var name = (host ?? string.Empty).Trim();
        if (name.StartsWith('[') && name.EndsWith(']'))
            name = name[1..^1];
        if (name.Length == 0)
            throw new PortraitFetchException("The address has no host.");
        IPAddress[] addresses;
        if (IPAddress.TryParse(name, out var literal))
            addresses = [literal];
        else
        {
            try
            {
                addresses = await resolve(name, cancellationToken);
            }
            catch (SocketException ex)
            {
                throw new PortraitFetchException($"{name} couldn't be looked up.", ex);
            }
        }
        if (addresses == null || addresses.Length == 0)
            throw new PortraitFetchException($"{name} has no address.");
        if (addresses.Any(a => !IsPublic(a)))
            throw new PortraitFetchException($"{name} isn't a public address: refused.");
        return addresses;
    }
}

/// <summary>
/// Downloads a portrait from another site for the server (design/BATTLE_MAP.md "Built (stage 23)"), safely:
/// http or https on the usual ports only, no user name or password in the URL, every host's addresses
/// public (<see cref="PublicAddresses"/>), checked before each request and again when the connection is
/// made, to the very address checked (<see cref="ConnectAsync"/>: nothing is looked up again in between, so
/// a name that answers differently the second time still can't reach inside); redirects followed by hand,
/// at most <see cref="MaxRedirects"/>, each checked the same way; no proxy, cookies or decompression; at most
/// <see cref="MaxBytes"/> read, counted while streaming; the whole download within <see cref="Timeout"/>.
/// What the bytes are is the caller's to check (<see cref="MapImageService"/> sniffs them as an image).
/// </summary>
public sealed class PortraitFetcher : IDisposable
{
    /// <summary>How many redirects are followed.</summary>
    public const int MaxRedirects = 3;

    /// <summary>The ports a portrait may come from: http's and https's.</summary>
    public static readonly int[] AllowedPorts = [80, 443];

    /// <summary>The whole download's time limit.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _client;
    private readonly HostResolver _resolve;

    /// <summary>The app's: the system's DNS and a guarded socket handler (<see cref="CreateHandler"/>).</summary>
    public PortraitFetcher() : this(CreateHandler(SystemResolve), SystemResolve)
    {
    }

    /// <summary>A fetcher over <paramref name="handler"/> (tests: a fake site), checking hosts with <paramref name="resolve"/>.</summary>
    public PortraitFetcher(HttpMessageHandler handler, HostResolver resolve)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }

    /// <summary>The time the whole download (redirects and body) may take.</summary>
    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    /// <summary>The most bytes read from the body (the map image cap).</summary>
    public long MaxBytes { get; init; } = MapImageService.MaxBytes;

    /// <summary>The system's DNS.</summary>
    public static Task<IPAddress[]> SystemResolve(string host, CancellationToken cancellationToken) =>
        Dns.GetHostAddressesAsync(host, cancellationToken);

    /// <summary>
    /// A socket handler that connects only to public addresses (<see cref="ConnectAsync"/>), with no proxy,
    /// redirects, cookies or decompression of its own.
    /// </summary>
    public static SocketsHttpHandler CreateHandler(HostResolver resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            // A proxy would be what the socket connects to: the address check would check the proxy
            UseProxy = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            MaxResponseHeadersLength = 64,
            ConnectCallback = (context, cancellationToken) => ConnectAsync(context.DnsEndPoint, resolve, cancellationToken)
        };
    }

    /// <summary>
    /// Connects to <paramref name="endPoint"/>: looks its host up once, refuses it unless every address is
    /// public, and connects a socket to one of those very addresses (nothing is resolved again in between).
    /// </summary>
    public static async ValueTask<Stream> ConnectAsync(DnsEndPoint endPoint, HostResolver resolve, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endPoint);
        var addresses = await PublicAddresses.ResolvePublicAsync(endPoint.Host, resolve, cancellationToken);
        Exception? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, endPoint.Port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                last = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw new PortraitFetchException($"Couldn't connect to {endPoint.Host}.", last!);
    }

    /// <summary>
    /// The URL as one the server may fetch: absolute, http or https, on port 80 or 443, with a host and
    /// no user name or password. Throws <see cref="PortraitFetchException"/> otherwise.
    /// </summary>
    public static Uri Check(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            throw new PortraitFetchException("Only http and https addresses are fetched.");
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new PortraitFetchException("An address with a user name or password isn't fetched.");
        if (string.IsNullOrEmpty(uri.Host))
            throw new PortraitFetchException("The address has no host.");
        if (!AllowedPorts.Contains(uri.Port))
            throw new PortraitFetchException($"Port {uri.Port} isn't fetched (only 80 and 443).");
        return uri;
    }

    /// <summary>
    /// Downloads <paramref name="url"/> and hands its body to <paramref name="consume"/> as a stream (capped at
    /// <see cref="MaxBytes"/>; the token ends with the time limit). Throws <see cref="PortraitFetchException"/>
    /// when it is refused or fails: a refused address or redirect, an error status, too large, too slow.
    /// </summary>
    public async Task<T> DownloadAsync<T>(string url, Func<Stream, CancellationToken, Task<T>> consume, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(consume);
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var start))
            throw new PortraitFetchException("That isn't an address.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        var token = limit.Token;
        try
        {
            var uri = Check(start);
            for (var hop = 0; ; hop++)
            {
                // Checked here (a clear refusal before anything is sent) and again by the handler's connect,
                // which is what decides
                await PublicAddresses.ResolvePublicAsync(uri.Host, _resolve, token);
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.TryAddWithoutValidation("Accept", "image/png, image/jpeg, image/webp, image/*;q=0.8");
                request.Headers.TryAddWithoutValidation("User-Agent", "Threa-portrait/1.0");
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                var status = (int)response.StatusCode;
                if (status is >= 300 and < 400)
                {
                    if (response.Headers.Location is not { } location)
                        throw new PortraitFetchException($"The site answered {status} without saying where.");
                    if (hop >= MaxRedirects)
                        throw new PortraitFetchException("Too many redirects.");
                    uri = Check(location.IsAbsoluteUri ? location : new Uri(uri, location));
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    throw new PortraitFetchException($"The site answered {status}.");
                if (response.Content.Headers.ContentLength > MaxBytes)
                    throw new PortraitFetchException("The image is too large.");
                await using var body = await response.Content.ReadAsStreamAsync(token);
                await using var capped = new CappedStream(body, MaxBytes);
                return await consume(capped, token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PortraitFetchException("The download took too long.");
        }
        catch (HttpRequestException ex)
        {
            // A refused connection comes back wrapped
            for (var e = ex.InnerException; e != null; e = e.InnerException)
            {
                if (e is PortraitFetchException refused)
                    throw new PortraitFetchException(refused.Message, ex);
            }
            throw new PortraitFetchException("The download failed.", ex);
        }
    }

    public void Dispose() => _client.Dispose();

    /// <summary>A read-only stream that refuses to read past a number of bytes (counted as they're read).</summary>
    private sealed class CappedStream(Stream inner, long maxBytes) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        private int Count(int n)
        {
            _read += n;
            if (_read > maxBytes)
                throw new PortraitFetchException("The image is too large.");
            return n;
        }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken));

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Count(await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken));

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
