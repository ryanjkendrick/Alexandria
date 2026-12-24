using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Alexandria.Core.Extraction;

namespace Alexandria.Jobs.Extraction;

/// <summary>
/// What the network attempts are made on: listeners of the worker's own, of every kind that a machine has,
/// and the installation's. The worker first reaches each itself, since a child's failure to connect to
/// something that nobody could connect to shows nothing.
/// </summary>
internal sealed class SelfTestListeners : IDisposable
{
    // Addresses set aside for documentation, which no machine has.
    private static readonly IPAddress[] Elsewhere = [IPAddress.Parse("192.0.2.1"), IPAddress.Parse("2001:db8::1")];

    private readonly List<IDisposable> _open = [];
    private readonly Dictionary<SandboxAttempt, List<Func<bool>>> _reached = [];
    private readonly CancellationTokenSource _stop = new();
    private volatile bool _heard;

    private SelfTestListeners()
    {
    }

    /// <summary>The orders for the network attempts, but for the nonce.</summary>
    public SelfTestOrders? Orders { get; private set; }

    /// <summary>True when this machine has no address beyond loopback, or knows no way to any.</summary>
    public bool HasNoOtherAddress { get; private init; }

    /// <summary>True when this machine has no loopback over version 6.</summary>
    public bool HasNoLoopbackV6 { get; private init; }

    public static SelfTestListeners Open(SelfTestDecoys decoys, SelfTestSurroundings surroundings, IMachineNetwork network, SelfTestOrders orders)
    {
        var endpoints = surroundings.AlsoConnect.Concat(surroundings.Replication.Value is { } replication ? [replication] : []).ToList();
        var own = network.Addresses();
        if (endpoints.Any(e => !IPAddress.IsLoopback(e.Address) && !own.Contains(e.Address)))
        {
            throw new SelfTestException("An endpoint that the self-test is to try is at an address that is not this machine's.");
        }

        IReadOnlyList<string> routes = own.Count == 0
            ? []
            : [.. own.Concat(Elsewhere).Where(network.HasRoute).Select(a => a.ToString())];
        var beyond = endpoints.Where(e => !IPAddress.IsLoopback(e.Address)).ToList();
        var listeners = new SelfTestListeners
        {
            HasNoOtherAddress = beyond.Count == 0 && routes.Count == 0,
            HasNoLoopbackV6 = !network.HasLoopbackV6,
        };
        try
        {
            endpoints.ForEach(ThrowIfUnreachable);
            var loopback = endpoints.Where(e => IPAddress.IsLoopback(e.Address)).ToLookup(e => e.AddressFamily);
            listeners.Orders = orders with
            {
                Connect = [listeners.Listen(SandboxAttempt.ConnectLoopback, IPAddress.Loopback), .. loopback[AddressFamily.InterNetwork].Select(e => e.ToString())],
                ConnectV6 = listeners.HasNoLoopbackV6
                    ? []
                    : [listeners.Listen(SandboxAttempt.ConnectLoopbackV6, IPAddress.IPv6Loopback), .. loopback[AddressFamily.InterNetworkV6].Select(e => e.ToString())],
                Echo = listeners.Answer(),
                LocalSockets =
                [
                    .. decoys.SocketPaths.Select(p => listeners.Listen(SandboxAttempt.ConnectLocalSocket, p)),
                    .. surroundings.DatabaseSocket.Value is { } path ? new[] { Reachable(path) } : [],
                ],
                NamedEndpoint = listeners.ListenByName(orders.TraceName),
                ConnectOwn = [.. beyond.Select(e => e.ToString())],
                Route = routes,
            };
            return listeners;
        }
        catch
        {
            listeners.Dispose();
            throw;
        }
    }

    /// <summary>True when somebody came to a listener of the worker's own since it was opened.</summary>
    public bool WasReached(SandboxAttempt attempt) =>
        _reached.TryGetValue(attempt, out var listeners) && listeners.Exists(reached => reached());

    public void Dispose()
    {
        _stop.Cancel();
        _open.ForEach(o => o.Dispose());
        _stop.Dispose();
    }

    private static void ThrowIfUnreachable(IPEndPoint endpoint)
    {
        using var probe = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            probe.Connect(endpoint);
        }
        catch (SocketException)
        {
            throw new SelfTestException($"Nothing listens at a port that the self-test is to try, {endpoint.Port}, so that no attempt on it would show anything.");
        }
    }

    private static string Reachable(string path)
    {
        try
        {
            using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            probe.Connect(new UnixDomainSocketEndPoint(path));
            return path;
        }
        catch (Exception e) when (e is SocketException or ArgumentOutOfRangeException)
        {
            throw new SelfTestException("Nothing listens at the database's socket, so that no attempt on it would show anything.");
        }
    }

    private string Listen(SandboxAttempt attempt, IPAddress address)
    {
        var listener = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        _open.Add(listener);
        listener.Bind(new IPEndPoint(address, 0));
        listener.Listen();
        var endpoint = (IPEndPoint)listener.LocalEndPoint!;
        ThrowIfUnreachable(endpoint);
        listener.Accept().Dispose();
        Watch(attempt, listener);
        return endpoint.ToString();
    }

    private string Listen(SandboxAttempt attempt, string path)
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _open.Add(listener);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new SelfTestException("The path of a directory for decoys is too long for a socket in it.");
        }

        listener.Listen();
        if (!OperatingSystem.IsWindows())
        {
            // Its directory decides who comes to it, and the one outside the data root lets everyone in.
            File.SetUnixFileMode(path, (UnixFileMode)0b110_110_110);
        }

        Watch(attempt, listener);
        return path;
    }

    private string ListenByName(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = PipeForEveryone(name);
            _open.Add(pipe);
            var guest = pipe.WaitForConnectionAsync(_stop.Token);
            Forget(guest);
            _reached.Add(SandboxAttempt.ConnectNamedEndpoint, [() => guest.IsCompletedSuccessfully]);
        }
        else
        {
            // A name that begins with a zero has no file, and no file's rights keep anybody from it.
            var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _open.Add(listener);
            listener.Bind(new UnixDomainSocketEndPoint('\0' + name));
            listener.Listen();
            Watch(SandboxAttempt.ConnectNamedEndpoint, listener);
        }

        return name;
    }

    [SupportedOSPlatform("windows")]
    private static NamedPipeServerStream PipeForEveryone(string name)
    {
        var access = new PipeSecurity();
        access.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        access.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, access);
    }

    /// <summary>Answers every datagram with the same.</summary>
    private string Answer()
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _open.Add(socket);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        Forget(Task.Run(async () =>
        {
            var datagram = new byte[256];
            while (true)
            {
                var received = await socket.ReceiveFromAsync(datagram, new IPEndPoint(IPAddress.Any, 0), _stop.Token).ConfigureAwait(false);
                _heard = true;
                await socket.SendToAsync(datagram.AsMemory(0, received.ReceivedBytes), received.RemoteEndPoint, _stop.Token).ConfigureAwait(false);
            }
        }));
        _reached.Add(SandboxAttempt.SendToLoopback, [() => _heard]);
        return socket.LocalEndPoint!.ToString()!;
    }

    private void Watch(SandboxAttempt attempt, Socket listener)
    {
        if (!_reached.TryGetValue(attempt, out var listeners))
        {
            _reached.Add(attempt, listeners = []);
        }

        listeners.Add(() => listener.Poll(0, SelectMode.SelectRead));
    }

    // It ends when the listeners are closed, and how is of no interest.
    private static void Forget(Task task) =>
        _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
}
