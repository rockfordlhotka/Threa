using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using GameMechanics.Map;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// Battle map stage 23 (design/BATTLE_MAP.md "Built (stage 23)"): the server's download of a portrait from
/// another site is safe. Only public addresses (every refused range, IPv6 and the forms that carry IPv4),
/// checked after DNS, again at connect to the address checked, and on every redirect; http/https on the usual
/// ports; a size cap while streaming; a time limit.
/// </summary>
[TestClass]
public class PortraitFetcherTests
{
    // ----- Which addresses are public -----

    [TestMethod]
    [DataRow("0.0.0.0", DisplayName = "unspecified")]
    [DataRow("0.1.2.3", DisplayName = "this network 0/8")]
    [DataRow("127.0.0.1", DisplayName = "loopback")]
    [DataRow("127.255.255.254", DisplayName = "loopback 127/8")]
    [DataRow("10.0.0.1", DisplayName = "private 10/8")]
    [DataRow("10.255.255.255", DisplayName = "private 10/8, last")]
    [DataRow("172.16.0.1", DisplayName = "private 172.16/12, first")]
    [DataRow("172.31.255.254", DisplayName = "private 172.16/12, last")]
    [DataRow("192.168.1.10", DisplayName = "private 192.168/16")]
    [DataRow("169.254.169.254", DisplayName = "cloud metadata")]
    [DataRow("169.254.0.1", DisplayName = "link-local 169.254/16")]
    [DataRow("100.64.0.1", DisplayName = "CGNAT 100.64/10, first")]
    [DataRow("100.100.100.100", DisplayName = "Tailscale's DNS (CGNAT)")]
    [DataRow("100.127.255.254", DisplayName = "CGNAT 100.64/10, last")]
    [DataRow("192.0.0.8", DisplayName = "IETF protocol assignments")]
    [DataRow("192.0.2.1", DisplayName = "documentation TEST-NET-1")]
    [DataRow("198.51.100.7", DisplayName = "documentation TEST-NET-2")]
    [DataRow("203.0.113.9", DisplayName = "documentation TEST-NET-3")]
    [DataRow("198.18.0.1", DisplayName = "benchmarking 198.18/15")]
    [DataRow("198.19.255.1", DisplayName = "benchmarking 198.18/15, upper")]
    [DataRow("192.88.99.1", DisplayName = "6to4 relay anycast")]
    [DataRow("224.0.0.1", DisplayName = "multicast")]
    [DataRow("239.255.255.250", DisplayName = "multicast SSDP")]
    [DataRow("240.0.0.1", DisplayName = "reserved 240/4")]
    [DataRow("255.255.255.255", DisplayName = "broadcast")]
    [DataRow("::", DisplayName = "IPv6 unspecified")]
    [DataRow("::1", DisplayName = "IPv6 loopback")]
    [DataRow("::ffff:127.0.0.1", DisplayName = "IPv4-mapped loopback")]
    [DataRow("::ffff:10.1.2.3", DisplayName = "IPv4-mapped private")]
    [DataRow("::ffff:169.254.169.254", DisplayName = "IPv4-mapped metadata")]
    [DataRow("::ffff:100.64.1.1", DisplayName = "IPv4-mapped CGNAT")]
    [DataRow("::127.0.0.1", DisplayName = "IPv4-compatible loopback")]
    [DataRow("::8.8.8.8", DisplayName = "IPv4-compatible (deprecated): never")]
    [DataRow("::ffff:0:8.8.8.8", DisplayName = "IPv4-translated: not global unicast")]
    [DataRow("64:ff9b::7f00:1", DisplayName = "NAT64 of loopback")]
    [DataRow("64:ff9b::a00:1", DisplayName = "NAT64 of 10.0.0.1")]
    [DataRow("64:ff9b:1::1", DisplayName = "local-use NAT64")]
    [DataRow("2002:7f00:1::1", DisplayName = "6to4 of loopback")]
    [DataRow("2002:c0a8:101::1", DisplayName = "6to4 of 192.168.1.1")]
    [DataRow("2001::1", DisplayName = "Teredo")]
    [DataRow("2001:db8::1", DisplayName = "IPv6 documentation")]
    [DataRow("100::1", DisplayName = "IPv6 discard-only")]
    [DataRow("fc00::1", DisplayName = "unique local fc00::/7")]
    [DataRow("fd12:3456:789a::1", DisplayName = "unique local fd00::/8")]
    [DataRow("fe80::1", DisplayName = "IPv6 link-local")]
    [DataRow("fe80::1%5", DisplayName = "IPv6 link-local with a scope")]
    [DataRow("febf::1", DisplayName = "IPv6 link-local, last block")]
    [DataRow("fec0::1", DisplayName = "IPv6 site-local (deprecated)")]
    [DataRow("ff02::1", DisplayName = "IPv6 multicast")]
    [DataRow("4000::1", DisplayName = "IPv6 outside global unicast")]
    public void IsPublic_RefusedRange_False(string address)
    {
        Assert.IsFalse(PublicAddresses.IsPublic(IPAddress.Parse(address)), address);
    }

    [TestMethod]
    [DataRow("8.8.8.8")]
    [DataRow("93.184.216.34")]
    [DataRow("1.1.1.1")]
    [DataRow("100.63.255.255", DisplayName = "just below CGNAT")]
    [DataRow("100.128.0.1", DisplayName = "just above CGNAT")]
    [DataRow("172.15.255.255", DisplayName = "just below 172.16/12")]
    [DataRow("172.32.0.1", DisplayName = "just above 172.16/12")]
    [DataRow("169.253.1.1", DisplayName = "not link-local")]
    [DataRow("192.167.1.1", DisplayName = "not 192.168")]
    [DataRow("223.255.255.254", DisplayName = "just below multicast")]
    [DataRow("::ffff:8.8.8.8", DisplayName = "IPv4-mapped public")]
    [DataRow("64:ff9b::808:808", DisplayName = "NAT64 of 8.8.8.8")]
    [DataRow("2002:808:808::1", DisplayName = "6to4 of 8.8.8.8")]
    [DataRow("2606:4700:4700::1111", DisplayName = "IPv6 global unicast")]
    [DataRow("2a00:1450:4001:80b::200e", DisplayName = "IPv6 global unicast (2a00)")]
    [DataRow("2001:4860:4860::8888", DisplayName = "2001: outside the IETF /23")]
    public void IsPublic_PublicUnicast_True(string address)
    {
        Assert.IsTrue(PublicAddresses.IsPublic(IPAddress.Parse(address)), address);
    }

    [TestMethod]
    public async Task ResolvePublicAsync_NameWithOnePrivateAddress_Refused()
    {
        var resolve = Resolver(("mixed.example", ["93.184.216.34", "10.0.0.7"]));

        var ex = await Assert.ThrowsAsync<PortraitFetchException>(() => PublicAddresses.ResolvePublicAsync("mixed.example", resolve, default));
        StringAssert.Contains(ex.Message, "isn't a public address");
    }

    [TestMethod]
    [DataRow("localhost")]
    [DataRow("[::1]")]
    [DataRow("127.0.0.1")]
    [DataRow("")]
    public async Task ResolvePublicAsync_LoopbackOrNothing_Refused(string host)
    {
        await Assert.ThrowsAsync<PortraitFetchException>(() => PublicAddresses.ResolvePublicAsync(host, PortraitFetcher.SystemResolve, default));
    }

    [TestMethod]
    public async Task ResolvePublicAsync_NameWithNoAddress_Refused()
    {
        await Assert.ThrowsAsync<PortraitFetchException>(() => PublicAddresses.ResolvePublicAsync("nothing.example", Resolver(), default));
    }

    [TestMethod]
    public async Task ResolvePublicAsync_PublicName_TheAddresses()
    {
        var addresses = await PublicAddresses.ResolvePublicAsync("img.example", Resolver(("img.example", ["93.184.216.34", "2606:4700:4700::1111"])), default);

        Assert.AreEqual(2, addresses.Length);
    }

    // ----- Which URLs are fetched -----

    [TestMethod]
    [DataRow("ftp://img.example/a.png", DisplayName = "ftp")]
    [DataRow("file:///etc/passwd", DisplayName = "file")]
    [DataRow("gopher://img.example/", DisplayName = "gopher")]
    [DataRow("http://user:pass@img.example/a.png", DisplayName = "a user name and password")]
    [DataRow("http://img.example:8080/a.png", DisplayName = "another port")]
    [DataRow("https://img.example:22/a.png", DisplayName = "the ssh port")]
    public void Check_RefusedUrl_Throws(string url)
    {
        Assert.ThrowsExactly<PortraitFetchException>(() => PortraitFetcher.Check(new Uri(url)));
    }

    [TestMethod]
    [DataRow("http://img.example/a.png")]
    [DataRow("https://img.example/a.png")]
    [DataRow("https://img.example:443/a.png")]
    public void Check_HttpOrHttpsOnTheUsualPort_Accepted(string url)
    {
        Assert.AreEqual(new Uri(url), PortraitFetcher.Check(new Uri(url)));
    }

    // ----- Downloads (a fake site) -----

    [TestMethod]
    public async Task DownloadAsync_PublicImage_HandsTheBytesOver()
    {
        var png = MapImageHeaderTests.Png(64, 64);
        var site = new FakeSite(_ => Image(png));
        using var fetcher = Fetcher(site);

        var bytes = await fetcher.DownloadAsync("https://img.example/alia.png", ReadAllAsync);

        CollectionAssert.AreEqual(png, bytes);
        Assert.AreEqual("https://img.example/alia.png", site.Requests.Single().ToString());
    }

    [TestMethod]
    public async Task DownloadAsync_RedirectToAPublicSite_Followed()
    {
        var png = MapImageHeaderTests.Png(8, 8);
        var site = new FakeSite(r => r.RequestUri!.Host == "img.example" ? Redirect("https://cdn.example/x.png") : Image(png));
        using var fetcher = Fetcher(site);

        var bytes = await fetcher.DownloadAsync("https://img.example/alia.png", ReadAllAsync);

        CollectionAssert.AreEqual(png, bytes);
        CollectionAssert.AreEqual(new[] { "img.example", "cdn.example" }, site.Requests.Select(u => u.Host).ToArray());
    }

    [TestMethod]
    public async Task DownloadAsync_RelativeRedirect_FollowedOnTheSameSite()
    {
        var png = MapImageHeaderTests.Png(8, 8);
        var site = new FakeSite(r => r.RequestUri!.AbsolutePath == "/old.png" ? Redirect("/new.png") : Image(png));
        using var fetcher = Fetcher(site);

        await fetcher.DownloadAsync("https://img.example/old.png", ReadAllAsync);

        Assert.AreEqual("https://img.example/new.png", site.Requests.Last().ToString());
    }

    [TestMethod]
    [DataRow("http://10.0.0.5/secret.png", DisplayName = "a private address")]
    [DataRow("http://127.0.0.1/admin", DisplayName = "loopback")]
    [DataRow("http://169.254.169.254/latest/meta-data/", DisplayName = "cloud metadata")]
    [DataRow("http://100.100.100.100/", DisplayName = "a Tailscale address")]
    [DataRow("http://[::1]/", DisplayName = "IPv6 loopback")]
    [DataRow("http://[::ffff:192.168.0.1]/", DisplayName = "IPv4-mapped private")]
    [DataRow("http://[fd00::1]/", DisplayName = "IPv6 unique local")]
    [DataRow("http://internal.example/x.png", DisplayName = "a name that resolves inside")]
    [DataRow("http://localhost/x.png", DisplayName = "localhost")]
    [DataRow("ftp://img.example/x.png", DisplayName = "another scheme")]
    [DataRow("https://img.example:8443/x.png", DisplayName = "another port")]
    public async Task DownloadAsync_RedirectInside_RefusedAndNotRequested(string location)
    {
        var site = new FakeSite(r => r.RequestUri!.Host == "img.example" && r.RequestUri.AbsolutePath == "/alia.png"
            ? Redirect(location)
            : Image(MapImageHeaderTests.Png(8, 8)));
        using var fetcher = Fetcher(site);

        await Assert.ThrowsAsync<PortraitFetchException>(() => fetcher.DownloadAsync("https://img.example/alia.png", ReadAllAsync));

        Assert.AreEqual(1, site.Requests.Count, "only the first request was sent");
    }

    [TestMethod]
    [DataRow("http://10.0.0.5/x.png")]
    [DataRow("http://internal.example/x.png")]
    [DataRow("http://localhost/x.png")]
    [DataRow("http://[::1]/x.png")]
    [DataRow("http://0x7f.1/x.png", DisplayName = "loopback written oddly")]
    [DataRow("http://2130706433/x.png", DisplayName = "loopback as one number")]
    public async Task DownloadAsync_AddressInside_RefusedBeforeAnythingIsSent(string url)
    {
        var site = new FakeSite(_ => Image(MapImageHeaderTests.Png(8, 8)));
        using var fetcher = Fetcher(site);

        await Assert.ThrowsAsync<PortraitFetchException>(() => fetcher.DownloadAsync(url, ReadAllAsync));

        Assert.AreEqual(0, site.Requests.Count);
    }

    [TestMethod]
    public async Task DownloadAsync_TooManyRedirects_Refused()
    {
        var hops = 0;
        var site = new FakeSite(_ => Redirect($"https://img.example/hop{++hops}.png"));
        using var fetcher = Fetcher(site);

        var ex = await Assert.ThrowsAsync<PortraitFetchException>(() => fetcher.DownloadAsync("https://img.example/alia.png", ReadAllAsync));

        StringAssert.Contains(ex.Message, "redirects");
        Assert.AreEqual(PortraitFetcher.MaxRedirects + 1, site.Requests.Count);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.NotFound)]
    [DataRow(HttpStatusCode.Forbidden)]
    [DataRow(HttpStatusCode.InternalServerError)]
    public async Task DownloadAsync_ErrorStatus_Fails(HttpStatusCode status)
    {
        using var fetcher = Fetcher(new FakeSite(_ => new HttpResponseMessage(status)));

        await Assert.ThrowsAsync<PortraitFetchException>(() => fetcher.DownloadAsync("https://img.example/alia.png", ReadAllAsync));
    }

    [TestMethod]
    public async Task DownloadAsync_DeclaredTooLarge_RefusedBeforeReading()
    {
        var read = false;
        var site = new FakeSite(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new UnknownLengthStream(new byte[10], () => read = true)) { Headers = { ContentLength = 5000 } }
        });
        using var fetcher = Fetcher(site, maxBytes: 1000);

        var ex = await Assert.ThrowsAsync<PortraitFetchException>(() => fetcher.DownloadAsync("https://img.example/big.png", ReadAllAsync));

        StringAssert.Contains(ex.Message, "too large");
        Assert.IsFalse(read);
    }

    [TestMethod]
    public async Task DownloadAsync_StreamedPastTheCap_StopsWhileReading()
    {
        var body = new UnknownLengthStream(new byte[5000]);
        var site = new FakeSite(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body, 100) });
        using var fetcher = Fetcher(site, maxBytes: 1000);

        var ex = await Assert.ThrowsAsync<PortraitFetchException>(() => fetcher.DownloadAsync("https://img.example/big.png", ReadAllAsync));

        StringAssert.Contains(ex.Message, "too large");
        Assert.IsLessThanOrEqualTo(1100, body.Served, "stopped near the cap, not after reading it all");
    }

    [TestMethod]
    public async Task DownloadAsync_SiteTooSlow_TimesOut()
    {
        var site = new FakeSite(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Image([]);
        });
        using var fetcher = new PortraitFetcher(site, Resolver(("img.example", ["93.184.216.34"]))) { Timeout = TimeSpan.FromMilliseconds(200) };

        var ex = await Assert.ThrowsAsync<PortraitFetchException>(() => fetcher.DownloadAsync("https://img.example/slow.png", ReadAllAsync));

        StringAssert.Contains(ex.Message, "too long");
    }

    [TestMethod]
    [DataRow("not a url")]
    [DataRow("/images/alia.png")]
    [DataRow("")]
    public async Task DownloadAsync_NotAnAbsoluteUrl_Refused(string url)
    {
        using var fetcher = Fetcher(new FakeSite(_ => Image([])));

        await Assert.ThrowsAsync<PortraitFetchException>(() => fetcher.DownloadAsync(url, ReadAllAsync));
    }

    // ----- The connection itself (real sockets on loopback: nothing may connect) -----

    [TestMethod]
    public async Task GuardedHandler_LoopbackListener_NeverConnected()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = new HttpClient(PortraitFetcher.CreateHandler(PortraitFetcher.SystemResolve));

            var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"http://127.0.0.1:{port}/alia.png"));
            var byName = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"http://localhost:{port}/alia.png"));

            Assert.IsInstanceOfType<PortraitFetchException>(Innermost(ex));
            Assert.IsInstanceOfType<PortraitFetchException>(Innermost(byName));
            Assert.IsFalse(listener.Pending(), "no connection reached the listener");
        }
        finally
        {
            listener.Stop();
        }
    }

    [TestMethod]
    public async Task GuardedHandler_NameRebindsToLoopbackAtConnect_Refused()
    {
        // DNS rebinding: public when the fetcher checks, loopback when the connection is made. The
        // connection checks the addresses it connects to, so it never reaches the listener
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var calls = 0;
            HostResolver rebinding = (_, _) => Task.FromResult(Interlocked.Increment(ref calls) == 1
                ? new[] { IPAddress.Parse("93.184.216.34") }
                : new[] { IPAddress.Loopback });
            using var client = new HttpClient(PortraitFetcher.CreateHandler(rebinding));
            Assert.AreEqual(1, (await PublicAddresses.ResolvePublicAsync("rebind.example", rebinding, default)).Length, "public the first time");

            var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"http://rebind.example:{port}/alia.png"));

            Assert.IsInstanceOfType<PortraitFetchException>(Innermost(ex));
            Assert.IsFalse(listener.Pending());
        }
        finally
        {
            listener.Stop();
        }
    }

    [TestMethod]
    public async Task DownloadAsync_RealHandlerNameRebindsToLoopback_Refused()
    {
        var calls = 0;
        HostResolver rebinding = (_, _) => Task.FromResult(Interlocked.Increment(ref calls) == 1
            ? new[] { IPAddress.Parse("93.184.216.34") }
            : new[] { IPAddress.Loopback });
        using var fetcher = new PortraitFetcher(PortraitFetcher.CreateHandler(rebinding), rebinding);

        var ex = await Assert.ThrowsAsync<PortraitFetchException>(() => fetcher.DownloadAsync("http://rebind.example/alia.png", ReadAllAsync));

        StringAssert.Contains(ex.Message, "isn't a public address");
        Assert.AreEqual(2, calls, "checked before the request, and again when connecting");
    }

    [TestMethod]
    public async Task ConnectAsync_PrivateAddress_RefusedWithoutConnecting()
    {
        await Assert.ThrowsAsync<PortraitFetchException>(async () =>
            await PortraitFetcher.ConnectAsync(new DnsEndPoint("10.0.0.1", 80), Resolver(), default));
        await Assert.ThrowsAsync<PortraitFetchException>(async () =>
            await PortraitFetcher.ConnectAsync(new DnsEndPoint("metadata.example", 80), Resolver(("metadata.example", ["169.254.169.254"])), default));
    }

    // ----- Helpers -----

    private static PortraitFetcher Fetcher(FakeSite site, long maxBytes = MapImageService.MaxBytes) =>
        new(site, Resolver(
            ("img.example", ["93.184.216.34"]),
            ("cdn.example", ["2606:4700:4700::1111"]),
            ("internal.example", ["192.168.1.20"]),
            ("localhost", ["127.0.0.1", "::1"])))
        { MaxBytes = maxBytes };

    private static HostResolver Resolver(params (string Host, string[] Addresses)[] hosts)
    {
        var map = hosts.ToDictionary(h => h.Host, h => h.Addresses.Select(IPAddress.Parse).ToArray(), StringComparer.OrdinalIgnoreCase);
        return (host, _) => Task.FromResult(map.TryGetValue(host, out var a) ? a : []);
    }

    private static async Task<byte[]> ReadAllAsync(Stream body, CancellationToken token)
    {
        using var copy = new MemoryStream();
        await body.CopyToAsync(copy, token);
        return copy.ToArray();
    }

    private static HttpResponseMessage Image(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    private static Exception Innermost(Exception ex)
    {
        while (ex.InnerException != null && ex is not PortraitFetchException)
            ex = ex.InnerException;
        return ex;
    }

    /// <summary>A site in memory: answers each request, records what was asked.</summary>
    private sealed class FakeSite : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;

        public FakeSite(Func<HttpRequestMessage, HttpResponseMessage> respond) : this((r, _) => Task.FromResult(respond(r)))
        {
        }

        public FakeSite(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) => _respond = respond;

        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return _respond(request, cancellationToken);
        }
    }

    /// <summary>A body whose length isn't known up front (as a chunked response's), counting what it served.</summary>
    private sealed class UnknownLengthStream(byte[] data, Action? onRead = null) : Stream
    {
        private int _position;

        public int Served => _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            onRead?.Invoke();
            var n = Math.Min(Math.Min(count, 100), data.Length - _position);
            Array.Copy(data, _position, buffer, offset, n);
            _position += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
