namespace Alexandria.Jobs.Tests.Extraction;

/// <summary>A clock that a test moves.</summary>
internal sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan time) => _now += time;
}

/// <summary>A network as a test describes it.</summary>
internal sealed class MadeUpNetwork : Alexandria.Jobs.Extraction.IMachineNetwork
{
    public HashSet<System.Net.IPAddress> Own { get; } = [System.Net.IPAddress.Parse("198.51.100.7")];

    public bool KnowsTheWay { get; set; } = true;

    public bool HasLoopbackV6 { get; set; } = true;

    public Exception? Failure { get; set; }

    public IReadOnlySet<System.Net.IPAddress> Addresses() => Failure is null ? Own.ToHashSet() : throw Failure;

    public bool HasRoute(System.Net.IPAddress address) => KnowsTheWay;
}
