using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Open.Nat;
using Reign;

namespace SimpleFileServer;

internal sealed class RouterPort : IAsyncDisposable
{
    private const int LeaseSeconds = 3600;
    private const string Description = "Simple File Server";
    private readonly OpenedNATDevice _mapping;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _renewal;

    public IPAddress ExternalAddress => _mapping.externalAddress;
    public string Url => new UriBuilder("http", ExternalAddress.ToString(), _mapping.PublicTcpPort).Uri.AbsoluteUri;
    public string? RenewalError { get; private set; }
    public event Action? Changed;

    public static async Task<RouterPort> OpenAsync(IPAddress? address, int port, CancellationToken token)
    {
        if (address != null && IPAddress.IsLoopback(address))
            throw new InvalidOperationException("Router forwarding requires a network interface.");

        // Discovery includes synchronous device-description reads. Keep these off the UI thread.
        var mapping = await Task.Run(() => NATUtils.OpenPortAsync(
            openTCP: true, openUDP: false, port, LeaseSeconds, Description, token, localAddress: address), token);
        return new RouterPort(mapping);
    }

    internal RouterPort(OpenedNATDevice mapping)
    {
        _mapping = mapping;
        _renewal = RenewAsync(_stop.Token);
    }

    private async Task RenewAsync(CancellationToken token)
    {
        try
        {
            // NAT-PMP can grant a shorter lease or a different public port.
            // A zero lease means the router only supports permanent rules.
            while (_mapping.TcpLeaseSeconds > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(_mapping.TcpLeaseSeconds / 2.0), token);
                var next = new Mapping(Protocol.Tcp, _mapping.port, _mapping.PublicTcpPort, LeaseSeconds, Description);
                await _mapping.device.CreatePortMapAsync(next);
                _mapping.PublicTcpPort = next.PublicPort;
                _mapping.TcpLeaseSeconds = next.Lifetime;
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            RenewalError = ex.Message;
            Changed?.Invoke();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        // Finish any in-flight renewal before deleting the rule so it can't reopen after Stop.
        await _renewal;
        _stop.Dispose();
        await NATUtils.ClosePortAsync(_mapping);
    }
}
