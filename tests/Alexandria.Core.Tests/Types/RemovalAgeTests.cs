using Alexandria.Core.Retention;
using static Alexandria.Core.Tests.Types.TestValues;

namespace Alexandria.Core.Tests.Types;

// K-2, the one predicate of every removal's age (P0-16): pure, tested directly. An age has passed only
// when it has passed on both clocks, the wall clock measured from the latest of the record's
// readings; so neither clock alone, nor a wrong timestamp on the record, can hasten a removal.
public class RemovalAgeTests
{
    private static readonly TimeSpan Age = TimeSpan.FromDays(90);
    private static readonly DateTimeOffset Stored = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly RunningTime StoredRun = new(TimeSpan.FromDays(10));

    private static RecordTimes Record(DateTimeOffset? createdAt = null, DateTimeOffset? hlcAt = null) =>
        new(Stored, StoredRun)
        {
            CreatedAt = createdAt ?? Stored,
            Hlc = Hlc((hlcAt ?? Stored).ToUnixTimeMilliseconds()),
        };

    private static RunningTime After(TimeSpan running) => new(StoredRun.Elapsed + running);

    [Fact]
    public void The_age_passes_when_it_has_passed_on_both_clocks_the_bound_included()
    {
        Assert.True(RemovalAge.HasPassed(Age, Record(), Stored + Age, After(Age)));
        Assert.False(RemovalAge.HasPassed(Age, Record(), Stored + Age - TimeSpan.FromTicks(1), After(Age)));
        Assert.False(RemovalAge.HasPassed(Age, Record(), Stored + Age, After(Age - TimeSpan.FromTicks(1))));
    }

    [Fact]
    public void A_wall_clock_set_far_ahead_alone_does_not_hasten_a_removal()
    {
        Assert.False(RemovalAge.HasPassed(Age, Record(), Stored + TimeSpan.FromDays(1000), After(TimeSpan.FromDays(1))));
    }

    [Fact]
    public void Time_spent_switched_off_is_not_counted_so_running_time_alone_decides_last()
    {
        // Sixty days switched off: the wall clock moved, the running-time counter did not.
        Assert.False(RemovalAge.HasPassed(Age, Record(), Stored + TimeSpan.FromDays(91), After(TimeSpan.FromDays(31))));
        Assert.True(RemovalAge.HasPassed(Age, Record(), Stored + TimeSpan.FromDays(151), After(TimeSpan.FromDays(91))));
    }

    [Fact]
    public void A_wrong_timestamp_on_the_record_can_only_delay_a_removal()
    {
        var future = Stored + TimeSpan.FromDays(30);
        var past = Stored - TimeSpan.FromDays(100);
        foreach (var record in new[] { Record(createdAt: future), Record(hlcAt: future) })
        {
            Assert.Equal(future, record.LatestWallClock);
            Assert.False(RemovalAge.HasPassed(Age, record, Stored + Age + TimeSpan.FromHours(1), After(Age + TimeSpan.FromHours(1))));
            Assert.True(RemovalAge.HasPassed(Age, record, future + Age, After(Age + TimeSpan.FromDays(30))));
        }

        // A creation time in the past is outweighed by this site's own storing of the record.
        Assert.Equal(Stored, Record(createdAt: past).LatestWallClock);
        Assert.False(RemovalAge.HasPassed(Age, Record(createdAt: past), Stored + TimeSpan.FromHours(1), After(Age)));
    }

    [Fact]
    public void A_site_local_event_starts_both_clocks_at_the_sites_own_record_of_it()
    {
        var local = RecordTimes.LocalEvent(Stored, StoredRun);
        Assert.Null(local.CreatedAt);
        Assert.Null(local.Hlc);
        Assert.Equal(Stored, local.LatestWallClock);
        Assert.True(RemovalAge.HasPassed(Age, local, Stored + Age, After(Age)));
        Assert.False(RemovalAge.HasPassed(Age, local, Stored + Age, After(Age - TimeSpan.FromSeconds(1))));
    }

    [Fact]
    public void An_hlc_beyond_the_calendar_bounds_the_wall_clock_at_its_end_and_nothing_passes()
    {
        var record = new RecordTimes(Stored, StoredRun) { Hlc = Hlc(Hlc.MaxPhysicalMilliseconds) };
        Assert.Equal(DateTimeOffset.MaxValue, record.LatestWallClock);
        Assert.False(RemovalAge.HasPassed(Age, record, DateTimeOffset.MaxValue - Age - TimeSpan.FromDays(1), After(TimeSpan.FromDays(10_000))));
    }
}
