using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Alexandria.Jobs.Extraction;

/// <summary>What the worker sees of the machine's network. The set of its addresses is part of what was tested.</summary>
public interface IMachineNetwork
{
    /// <summary>
    /// The machine's own addresses beyond loopback, of every interface that is up. Those that hold only on one
    /// link of version 6 are left out: they mean nothing without the link, and no attempt is made on them.
    /// </summary>
    IReadOnlySet<IPAddress> Addresses();

    /// <summary>True when the system knows a way to an address. Nothing is sent.</summary>
    bool HasRoute(IPAddress address);

    /// <summary>True when the machine has loopback over version 6.</summary>
    bool HasLoopbackV6 { get; }
}

/// <summary>The network as the operating system gives it.</summary>
public sealed class SystemMachineNetwork : IMachineNetwork
{
    private const int AnyPort = 9;

    public bool HasLoopbackV6
    {
        get
        {
            try
            {
                using var socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
                socket.Bind(new IPEndPoint(IPAddress.IPv6Loopback, 0));
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }
    }

    public IReadOnlySet<IPAddress> Addresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(i => i.OperationalStatus == OperationalStatus.Up)
            .SelectMany(i => i.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6
                && !IPAddress.IsLoopback(a) && !a.IsIPv6LinkLocal)
            .ToHashSet();

    // Giving a datagram socket an address to talk to looks up the route and sends nothing.
    public bool HasRoute(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        try
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPEndPoint(address, AnyPort));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
