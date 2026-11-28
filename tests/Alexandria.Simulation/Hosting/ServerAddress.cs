using System.Net;
using System.Net.Sockets;
using Npgsql;

namespace Alexandria.Simulation.Hosting;

/// <summary>
/// Which address of the server's host name the harness connects to. A name can resolve to several
/// addresses, and the driver tries them in the order the resolver gives, waiting for each in turn until
/// the operating system gives up on it. Where the first address does not answer at all (a server bound
/// to 127.0.0.1 only, reached as <c>localhost</c>, which resolves to ::1 first: Windows waits about
/// twenty-one seconds before it falls back), every new connection would wait that long, and every test
/// would crawl. So at a run's first contact each address is tried once, briefly, in the resolver's order,
/// and when the first that answers is not the first address, the run connects to it by its address.
/// </summary>
public static class ServerAddress
{
    /// <summary>How long one address is given to accept a connection when the run first looks.</summary>
    public static readonly TimeSpan Probe = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The connection string with its host replaced by the first of its addresses that answers, when that
    /// is not the first address the name resolves to; otherwise the connection string as it came: a host
    /// that is an address, several hosts, a socket directory, a name with one address, or a name none of
    /// whose addresses answers (the driver then reports the failure in its own terms).
    /// </summary>
    public static async Task<string> Answering(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (builder.Host is not { Length: > 0 } host || host.Contains(',', StringComparison.Ordinal) || host.StartsWith('/') || IPAddress.TryParse(host, out _))
        {
            return connectionString;
        }

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(host);
        }
        catch (SocketException)
        {
            return connectionString;
        }

        var port = builder.Port;
        var chosen = await Choose(addresses, address => Answers(address, port, Probe));
        if (chosen is null)
        {
            return connectionString;
        }

        builder.Host = chosen.ToString();
        return builder.ConnectionString;
    }

    /// <summary>
    /// The address to connect to instead of the name: the first of <paramref name="addresses"/> that
    /// answers, if it is not the first; null when the first answers, when there is only one, or when none
    /// does.
    /// </summary>
    public static async Task<IPAddress?> Choose(IReadOnlyList<IPAddress> addresses, Func<IPAddress, Task<bool>> answers)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        ArgumentNullException.ThrowIfNull(answers);
        if (addresses.Count < 2)
        {
            return null;
        }

        for (var i = 0; i < addresses.Count; i++)
        {
            if (await answers(addresses[i]))
            {
                return i == 0 ? null : addresses[i];
            }
        }

        return null;
    }

    /// <summary>Whether a TCP connection to the address and port is accepted within <paramref name="within"/>.</summary>
    public static async Task<bool> Answers(IPAddress address, int port, TimeSpan within)
    {
        ArgumentNullException.ThrowIfNull(address);
        using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        using var cancel = new CancellationTokenSource(within);
        try
        {
            await socket.ConnectAsync(address, port, cancel.Token);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            return false;
        }
    }
}
