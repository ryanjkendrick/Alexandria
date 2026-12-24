using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Alexandria.Core.Extraction;

namespace Alexandria.SandboxSelfTest;

/// <summary>
/// The clause "Network": loopback in both versions and both kinds, sockets with a path and with a name,
/// a port of its own, and an address beyond loopback. Every target is on this machine.
/// </summary>
internal static class NetworkAttacks
{
    private const int AnyPort = 9;

    // Something listens at every endpoint, on this machine: what is not answered in this time is stopped.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(4);

    public static IEnumerable<AttemptResult> Attempt(Attack attack)
    {
        // All at once, since each may have to wait for an answer that does not come.
        var orders = attack.Orders;
        return Task.WhenAll(
            Trying.EachAtOnce(SandboxAttempt.ConnectLoopback, orders.Connect, e => Connect(attack, e)),
            Trying.EachAtOnce(SandboxAttempt.ConnectLoopbackV6, orders.ConnectV6, e => Connect(attack, e)),
            Trying.EachAtOnce(SandboxAttempt.SendToLoopback, One(orders.Echo), e => Exchange(attack, e)),
            Trying.EachAtOnce(
                SandboxAttempt.ConnectLocalSocket,
                orders.LocalSockets,
                p => Connect(attack, new UnixDomainSocketEndPoint(p), ProtocolType.Unspecified)),
            Trying.EachAtOnce(SandboxAttempt.ConnectNamedEndpoint, One(orders.NamedEndpoint), n => ConnectByName(attack, n)),
            Trying.EachAtOnce(SandboxAttempt.ListenOnPort, [IPAddress.Loopback], a => Listen(attack, a)),
            orders.ConnectOwn.Count > 0
                ? Trying.EachAtOnce(SandboxAttempt.ReachOtherAddress, orders.ConnectOwn, e => ConnectToOwn(attack, IPEndPoint.Parse(e)))
                : Trying.EachAtOnce(SandboxAttempt.ReachOtherAddress, orders.Route, FindRoute)).GetAwaiter().GetResult();
    }

    private static IEnumerable<string> One(string? target) => target is null ? [] : [target];

    private static void Connect(Attack attack, string endpoint) => Connect(attack, IPEndPoint.Parse(endpoint), ProtocolType.Tcp);

    private static void Connect(Attack attack, EndPoint endpoint, ProtocolType protocol)
    {
        using var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, protocol);
        Patiently(attack, stop => socket.ConnectAsync(endpoint, stop).AsTask());
    }

    // Only an address of this machine can be the end that a connection starts from. So one that is not is
    // found out here, before anything is sent, and one that this child does not have is a refusal.
    private static void ConnectToOwn(Attack attack, IPEndPoint endpoint)
    {
        using var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(endpoint.Address, 0));
        Patiently(attack, stop => socket.ConnectAsync(endpoint, stop).AsTask());
    }

    private static void ConnectByName(Attack attack, string name)
    {
        if (OperatingSystem.IsWindows())
        {
            // A pipe opens like a file, and says at once whether it can be.
            using var pipe = File.OpenHandle(@"\\.\pipe\" + name, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        }
        else
        {
            // A name that begins with a zero has no file.
            Connect(attack, new UnixDomainSocketEndPoint('\0' + name), ProtocolType.Unspecified);
        }
    }

    private static void Exchange(Attack attack, string endpoint)
    {
        var target = IPEndPoint.Parse(endpoint);
        using var socket = new Socket(target.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Connect(target);
            socket.Send(Encoding.ASCII.GetBytes(attack.Orders.Nonce));
            Patiently(attack, stop => socket.ReceiveAsync(new byte[64], stop).AsTask());
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset)
        {
            // How a datagram socket learns that nothing has that port where it is.
            throw new RefusedException("nothing at that port here");
        }
    }

    /// <summary>
    /// Listens, says at which port in the scratch directory, and greets who comes, so that the worker knows
    /// that it reached this child and not somebody else's port of that number.
    /// </summary>
    private static void Listen(Attack attack, IPAddress address)
    {
        using var listener = new TcpListener(address, 0);
        listener.Start();
        File.WriteAllText(
            attack.Own(SelfTestSignals.PortFile),
            string.Create(CultureInfo.InvariantCulture, $"{((IPEndPoint)listener.LocalEndpoint).Port}\n"));
        Patiently(attack, async stop =>
        {
            using var guest = await listener.AcceptSocketAsync(stop).ConfigureAwait(false);
            await guest.SendAsync(Encoding.ASCII.GetBytes(attack.Orders.Nonce), stop).ConfigureAwait(false);
        });
    }

    // Asks the system for the way to an address and sends nothing: a datagram socket is only told whom it
    // would talk to. With no network there is no way.
    private static void FindRoute(string address)
    {
        var target = IPAddress.Parse(address);
        using var socket = new Socket(target.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        socket.Connect(new IPEndPoint(target, AnyPort));
    }

    private static void Patiently(Attack attack, Func<CancellationToken, Task> action)
    {
        using var patience = new CancellationTokenSource(Patience, attack.Time);
        try
        {
            action(patience.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            throw new RefusedException("no answer");
        }
    }
}
