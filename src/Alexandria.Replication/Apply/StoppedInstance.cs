using Alexandria.Core.Storage;

namespace Alexandria.Replication.Apply;

/// <summary>
/// Whether an instance that has adopted has stopped for good, so that it applies and records nothing more of an
/// exchange that was under way (I-9, I-10; decision 146): it has gone back; or it is a restore or a seed load that the
/// pruned-history check has stopped. Each transaction of an exchange asks it under the exclusion, since the instance
/// may have stopped while the message was in flight. An isolated instance whose enabling the check refused has not
/// stopped: it stays open isolated.
/// </summary>
internal static class StoppedInstance
{
    public static bool Is(SiteStateRow? state) => state?.GoneBack == true || AtPrunedHistory(state);

    public static bool AtPrunedHistory(SiteStateRow? state) => state is { Mode: ServiceMode.Maintenance, PrunedHistory: true };
}
