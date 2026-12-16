using System.Net;
using Open.Nat;
using Reign;
using Xunit;

namespace SimpleFileServer.Tests;

public class RouterPortTests
{
    [Fact]
    public async Task LoopbackOnlyRejectsForwardingBeforeDiscovery()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RouterPort.OpenAsync(IPAddress.Loopback, 8080, CancellationToken.None));
    }

    [Fact]
    public async Task ForwardedHttpUsesTheRoutersAddressAndClosesTheAssignedTcpPort()
    {
        var router = new FakeRouter();
        await using (var server = await FileServer.StartAsync([], IPAddress.Loopback, 0))
        {
            var port = new Uri(server.Url).Port;
            server.Forwarding = new RouterPort(router.Opened(port, lease: 0));
            Assert.Equal("http://203.0.113.7:9000/", server.Forwarding.Url);

            using var client = new HttpClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, server.Url);
            request.Headers.Host = "203.0.113.7:9000";
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Null(router.Deleted);
        }
        Assert.NotNull(router.Deleted);
        Assert.Equal(Protocol.Tcp, router.Deleted.Protocol);
        Assert.Equal(9000, router.Deleted.PublicPort);
    }

    [Fact]
    public async Task RenewalTracksChangedPublicPortForShutdown()
    {
        var router = new FakeRouter();
        await using (var forwarding = new RouterPort(router.Opened(8080, lease: 1)))
        {
            var renewed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            forwarding.Changed += () => renewed.TrySetResult();
            await renewed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Null(forwarding.RenewalError);
            Assert.Equal("http://203.0.113.7:9001/", forwarding.Url);
        }
        Assert.Equal(9001, router.Deleted?.PublicPort);
        Assert.Equal(8080, router.Deleted?.PrivatePort);
    }

    private sealed class FakeRouter : NatDevice
    {
        public override IPEndPoint HostEndPoint => new(IPAddress.Parse("192.0.2.1"), 5351);
        public override IPAddress LocalAddress => IPAddress.Parse("192.0.2.2");
        public Mapping? Deleted { get; private set; }

        public OpenedNATDevice Opened(int port, int lease) =>
            new(this, LocalAddress, IPAddress.Parse("203.0.113.7"), HostEndPoint, true, false, port)
            {
                PublicTcpPort = 9000,
                TcpLeaseSeconds = lease
            };

        public override Task CreatePortMapAsync(Mapping mapping)
        {
            Assert.Equal(Protocol.Tcp, mapping.Protocol);
            Assert.Equal(9000, mapping.PublicPort);
            mapping.PublicPort = 9001;
            return Task.CompletedTask;
        }

        public override Task DeletePortMapAsync(Mapping mapping)
        {
            Deleted = mapping;
            return Task.CompletedTask;
        }

        public override Task<IPAddress> GetExternalIPAsync() => throw new NotSupportedException();
        public override Task<IEnumerable<Mapping>> GetAllMappingsAsync() => throw new NotSupportedException();
        public override Task<Mapping> GetSpecificMappingAsync(Protocol protocol, int port) => throw new NotSupportedException();
    }
}
