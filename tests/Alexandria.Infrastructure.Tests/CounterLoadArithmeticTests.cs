using System.Diagnostics;
using Alexandria.Core;
using Alexandria.CounterLoad;

namespace Alexandria.Infrastructure.Tests;

// The arithmetic of the counter load tool (tools/counter-load), which needs no database: when
// arrivals are due, what a percentile is, how a duration is read, and when a run meets the target.
public sealed class CounterLoadArithmeticTests
{
    private const long Second = 10_000_000;

    [Fact]
    public void Arrivals_are_evenly_spaced_from_the_first_at_the_start()
    {
        Assert.Equal(0, ArrivalSchedule.OffsetTicks(0, 200, Second));
        Assert.Equal(50_000, ArrivalSchedule.OffsetTicks(1, 200, Second));
        Assert.Equal(Second, ArrivalSchedule.OffsetTicks(200, 200, Second));
        Assert.Equal(60 * Second, ArrivalSchedule.OffsetTicks(12_000, 200, Second));
    }

    [Fact]
    public void An_arrivals_offset_is_computed_from_its_index_so_that_rounding_never_accumulates()
    {
        // A third of a second is not a whole number of ticks; the thirty-millionth arrival must still be on time.
        Assert.Equal(10_000_000 * 1_000_000L, ArrivalSchedule.OffsetTicks(3_000_000, 3, Second));
        Assert.Equal(3_333_333, ArrivalSchedule.OffsetTicks(1, 3, Second));
        Assert.Equal(6_666_667, ArrivalSchedule.OffsetTicks(2, 3, Second));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    [InlineData(49_999, 1)]
    [InlineData(50_000, 2)]
    [InlineData(99_999, 2)]
    [InlineData(100_000, 3)]
    [InlineData(Second, 201)]
    public void The_arrivals_due_by_a_time_are_those_whose_offset_has_passed(long elapsed, long due)
    {
        Assert.Equal(due, ArrivalSchedule.DueBy(elapsed, 200, Second));
    }

    [Fact]
    public void The_arrivals_due_agree_with_the_offsets_at_awkward_rates()
    {
        foreach (var rate in new[] { 3.0, 7.5, 33.3, 199.9, 200.0 })
        {
            for (long index = 0; index < 500; index++)
            {
                var offset = ArrivalSchedule.OffsetTicks(index, rate, Second);
                Assert.True(ArrivalSchedule.DueBy(offset, rate, Second) >= index + 1, $"arrival {index} at rate {rate} is due at its offset");
                Assert.True(ArrivalSchedule.DueBy(offset - 1, rate, Second) <= index + 1, $"arrival {index} at rate {rate} is not due before its offset");
            }
        }
    }

    [Theory]
    [InlineData(60, 200, 12_000)]
    [InlineData(5, 20, 100)]
    [InlineData(1, 0.5, 1)]
    [InlineData(10, 0.5, 5)]
    [InlineData(0, 200, 0)]
    public void The_arrivals_of_a_stretch_are_those_scheduled_before_its_end(double seconds, double rate, long count)
    {
        Assert.Equal(count, ArrivalSchedule.CountIn(seconds, rate));
    }

    [Fact]
    public void A_rate_that_is_not_positive_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ArrivalSchedule.OffsetTicks(1, 0, Second));
        Assert.Throws<ArgumentOutOfRangeException>(() => ArrivalSchedule.DueBy(1, -1, Second));
    }

    [Fact]
    public void A_percentile_is_the_nearest_rank()
    {
        var hundred = Enumerable.Range(1, 100).Select(n => (double)n).ToList();

        Assert.Equal(50, Percentiles.NearestRank(hundred, 50));
        Assert.Equal(99, Percentiles.NearestRank(hundred, 99));
        Assert.Equal(100, Percentiles.NearestRank(hundred, 99.9m));
        Assert.Equal(100, Percentiles.NearestRank(hundred, 100));
        Assert.Equal(1, Percentiles.NearestRank(hundred, 0));
        Assert.Equal(1, Percentiles.NearestRank(hundred, 1));

        var thousand = Enumerable.Range(1, 1000).Select(n => (double)n).ToList();
        Assert.Equal(990, Percentiles.NearestRank(thousand, 99));
        Assert.Equal(999, Percentiles.NearestRank(thousand, 99.9m));
        Assert.Equal(500, Percentiles.NearestRank(thousand, 50));
    }

    [Fact]
    public void A_percentile_of_few_values_is_one_of_them_and_of_none_is_zero()
    {
        Assert.Equal(7, Percentiles.NearestRank([7], 99.9m));
        Assert.Equal(0, Percentiles.NearestRank([], 50));
        Assert.Equal(Summary.Empty, Percentiles.Summarise([]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Percentiles.NearestRank([1], 101));
    }

    [Fact]
    public void A_summary_sorts_its_values_and_reports_the_maximum_and_the_mean()
    {
        var summary = Percentiles.Summarise([9, 1, 5, 3, 7]);

        Assert.Equal(new Summary(5, 5, 9, 9, 9, 5), summary);
    }

    [Theory]
    [InlineData("500ms", 0.5)]
    [InlineData("5s", 5)]
    [InlineData("5", 5)]
    [InlineData("1.5s", 1.5)]
    [InlineData("2m", 120)]
    [InlineData("1h", 3600)]
    [InlineData(" 30S ", 30)]
    [InlineData("0", 0)]
    public void A_duration_is_a_number_with_a_unit_or_seconds(string text, double seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), Durations.Parse(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("fast")]
    [InlineData("-5s")]
    [InlineData("5x")]
    [InlineData("s")]
    public void Anything_else_is_not_a_duration(string text)
    {
        Assert.False(Durations.TryParse(text, out _));
        Assert.Throws<FormatException>(() => Durations.Parse(text));
    }

    private static VerdictResult Judge(
        double offered = 200, double achieved = 200, double waitP99 = 10, long commits = 12_000, long errors = 0, long unanswered = 0, string? sync = "on", string? fsync = "on") =>
        TargetVerdict.Evaluate(new TargetCriteria(), offered, achieved, waitP99, commits, errors, unanswered, sync, fsync);

    [Fact]
    public void A_run_that_left_a_write_unanswered_never_meets_the_target_however_good_the_rest()
    {
        var result = Judge(unanswered: 1);

        Assert.Equal(Verdict.TargetMissed, result.Verdict);
        Assert.Contains("no answer", Assert.Single(result.Reasons));
    }

    private static WriteRecord Record(long scheduled, WriteOutcome outcome, long reached = 0, long completed = 0) =>
        new() { Kind = WriteKind.Small, Scheduled = scheduled, Outcome = outcome, ExclusionStart = reached, ExclusionEnd = reached == 0 ? 0 : completed, Completed = completed };

    [Fact]
    public void The_wait_of_a_write_that_failed_or_was_never_answered_is_counted_at_the_time_it_had_waited()
    {
        var one = Stopwatch.Frequency / 1000;
        long runEnd = 10_000 * one;
        var committed = Record(0, WriteOutcome.Committed, reached: 5 * one, completed: 9 * one);
        var failed = Record(0, WriteOutcome.Failed, completed: 5_000 * one);
        var unanswered = Record(1_000 * one, WriteOutcome.Pending);

        var latency = LatencySet.Of([committed, failed, unanswered], runEnd);

        // The slowest of the three is the one nobody answered: 9 seconds from its schedule to the end of the run.
        Assert.Equal(3, latency.WaitFromSchedule.Count);
        Assert.Equal(9_000, latency.WaitFromSchedule.Max, 3);
        Assert.Equal(5_000, latency.WaitFromSchedule.P50, 3);
        Assert.Equal(9_000, latency.Whole.Max, 3);
    }

    [Fact]
    public void A_wait_in_which_the_slowest_writes_are_the_ones_left_out_cannot_be_reported()
    {
        // 98 writes answered fast, 2 of 100 never answered: the 99th percentile must be the long wait.
        var one = Stopwatch.Frequency / 1000;
        var records = Enumerable.Range(0, 98).Select(i => Record(i * one, WriteOutcome.Committed, reached: (i + 1) * one, completed: (i + 2) * one)).ToList();
        records.Add(Record(0, WriteOutcome.Pending));
        records.Add(Record(0, WriteOutcome.Pending));

        var latency = LatencySet.Of(records, 60_000 * one);

        Assert.Equal(60_000, latency.WaitFromSchedule.P99, 3);
    }

    [Fact]
    public void A_log_with_its_sequences_in_order_and_its_hlcs_rising_is_in_order_and_the_count_of_commits_is_what_it_gained()
    {
        var result = ChangeLogOrder.Check(Log(5), changesBefore: 2, committed: 3, failed: 0, unanswered: 0);

        Assert.True(result.Ok);
        Assert.True(result.Exact);
    }

    [Fact]
    public void Changes_of_one_write_may_share_its_hlc_before_the_run_but_two_writes_of_the_run_may_not()
    {
        var shared = Log(5).Select(c => c.Sequence is 3 or 4 ? (c.Sequence, Log(5)[2].Hlc) : c).ToList();

        // Changes 3 and 4 are the setup's (one write made both): a shared HLC is not a fault.
        Assert.True(ChangeLogOrder.Check(shared, changesBefore: 4, committed: 1, failed: 0, unanswered: 0).Ok);

        // From the run's first write on, each write makes one change, so a shared HLC is two writes stamped alike.
        var alike = ChangeLogOrder.Check(shared, changesBefore: 2, committed: 3, failed: 0, unanswered: 0);
        Assert.False(alike.Ok);
        Assert.Contains("stamped alike", Assert.Single(alike.Problems));
    }

    private static readonly EntityId One = new(new Guid(1, 0, 0x7000, [0x80, 0, 0, 0, 0, 0, 0, 1]));
    private static readonly EntityId Two = new(new Guid(2, 0, 0x7000, [0x80, 0, 0, 0, 0, 0, 0, 1]));

    [Fact]
    public void Each_write_told_committed_must_be_in_the_log_and_each_refused_one_must_not_whatever_the_count()
    {
        var entities = new HashSet<EntityId> { One };
        var markers = new HashSet<string>(["marker-a"]);

        Assert.Empty(WriteClaims.Check(entities, markers, [new WriteClaim(One, "marker-a", true), new WriteClaim(null, "marker-r", false)]).Problems);

        // A write told committed whose change is missing, with a change in the log that is not any write's: the count is right and the check is not.
        var missing = WriteClaims.Check(entities, markers, [new WriteClaim(Two, "marker-b", true)]);
        Assert.Contains("told committed are not in the log", Assert.Single(missing.Problems));

        // A write told committed with its entity present and its marker missing is missing too.
        Assert.Single(WriteClaims.Check(entities, markers, [new WriteClaim(One, "marker-b", true)]).Problems);

        // A refused write that has a change in the log.
        var refused = WriteClaims.Check(entities, markers, [new WriteClaim(null, "marker-a", false)]);
        Assert.Contains("refused have a change", Assert.Single(refused.Problems));
        Assert.Equal(1, refused.Checked);
    }

    [Fact]
    public void A_gap_a_repeat_or_a_falling_hlc_in_the_log_is_found()
    {
        var gap = Log(5).Where(c => c.Sequence != 3).ToList();
        var repeat = Log(5).Append(Log(5)[4]).ToList();
        var falling = Log(5).Select(c => c.Sequence == 4 ? (c.Sequence, new Hlc(1, 0, AllocatorKit.Site, AllocatorKit.Incarnation)) : c).ToList();

        foreach (var broken in new[] { gap, repeat, falling })
        {
            Assert.False(ChangeLogOrder.Check(broken, 0, broken.Count, 0, 0).Ok);
        }
    }

    [Fact]
    public void The_count_must_equal_the_commits_when_every_write_was_answered_and_is_bounded_when_some_were_not()
    {
        // Every write answered: one change short, or one over, is a failure.
        Assert.False(ChangeLogOrder.Check(Log(5), 0, committed: 6, failed: 0, unanswered: 0).Ok);
        Assert.False(ChangeLogOrder.Check(Log(5), 0, committed: 4, failed: 0, unanswered: 0).Ok);

        // A write that failed or is unanswered may have committed: the log may hold up to that many more, and no fewer than were told.
        Assert.True(ChangeLogOrder.Check(Log(5), 0, committed: 4, failed: 1, unanswered: 0).Ok);
        Assert.True(ChangeLogOrder.Check(Log(5), 0, committed: 4, failed: 0, unanswered: 1).Ok);
        Assert.True(ChangeLogOrder.Check(Log(5), 0, committed: 5, failed: 1, unanswered: 1).Ok);
        Assert.False(ChangeLogOrder.Check(Log(5), 0, committed: 3, failed: 1, unanswered: 0).Ok);
        Assert.False(ChangeLogOrder.Check(Log(5), 0, committed: 6, failed: 1, unanswered: 1).Ok);
    }

    private static List<(long Sequence, Hlc Hlc)> Log(int count) =>
        [.. Enumerable.Range(1, count).Select(n => ((long)n, new Hlc(1, (uint)n, AllocatorKit.Site, AllocatorKit.Incarnation)))];

    [Fact]
    public void The_shapes_of_writes_are_drawn_in_the_shares_asked_for_and_a_zero_refused_share_draws_none()
    {
        var random = new Random(7);
        var shape = new WorkloadShape(BulkyShare: 0.2, Chunks: 1, ChunkCharacters: 1, Sources: 1, Seed: 7, RefusedShare: 0.1);
        var kinds = Enumerable.Range(0, 20_000).Select(_ => shape.Pick(random)).ToList();

        Assert.InRange(kinds.Count(k => k == WriteKind.Refused) / 20_000.0, 0.09, 0.11);
        Assert.InRange(kinds.Count(k => k == WriteKind.Bulky) / 20_000.0, 0.19, 0.21);

        var none = new WorkloadShape(0.2, 1, 1, 1, 7);
        Assert.DoesNotContain(Enumerable.Range(0, 5_000).Select(_ => none.Pick(random)), k => k == WriteKind.Refused);
    }

    [Fact]
    public void Each_of_the_two_pools_is_bounded_so_that_both_and_the_tools_own_connections_fit_in_what_the_server_allows()
    {
        var limits = new ServerLimits(MaxConnections: 100, Reserved: 3);

        Assert.Equal(45, limits.LargestPool);
        Assert.Equal(45, limits.PoolFor(null, out var note));
        Assert.Contains("bounded at 45", note);
        Assert.Equal(20, limits.PoolFor(20, out _));
        Assert.Equal(64, new ServerLimits(500, 3).PoolFor(null, out _));
        Assert.Throws<UsageException>(() => limits.PoolFor(46, out _));
        Assert.Throws<UsageException>(() => new ServerLimits(10, 3).PoolFor(null, out _));
    }

    [Fact]
    public void A_run_that_sustains_the_rate_with_the_wait_under_the_limit_meets_the_target()
    {
        Assert.Equal(Verdict.TargetMet, Judge().Verdict);
        Assert.Equal(Verdict.TargetMet, Judge(achieved: 198, waitP99: 49.999).Verdict);
    }

    [Fact]
    public void A_run_that_falls_short_of_the_rate_misses_the_target()
    {
        var result = Judge(achieved: 197.9);

        Assert.Equal(Verdict.TargetMissed, result.Verdict);
        Assert.Contains("under the target", Assert.Single(result.Reasons));
    }

    [Fact]
    public void A_wait_at_the_limit_or_over_it_misses_the_target()
    {
        Assert.Equal(Verdict.TargetMissed, Judge(waitP99: 50).Verdict);
        Assert.Equal(Verdict.TargetMissed, Judge(waitP99: 120).Verdict);
    }

    [Fact]
    public void A_write_that_failed_misses_the_target_and_every_miss_is_reported()
    {
        var result = Judge(achieved: 100, waitP99: 80, errors: 3);

        Assert.Equal(Verdict.TargetMissed, result.Verdict);
        Assert.Equal(3, result.Reasons.Count);
    }

    [Theory]
    [InlineData("off", "on")]
    [InlineData("OFF", "on")]
    [InlineData("on", "off")]
    public void A_server_that_does_not_flush_at_commit_is_not_a_measurement_whatever_the_numbers(string sync, string fsync)
    {
        var result = Judge(sync: sync, fsync: fsync);

        Assert.Equal(Verdict.NotAMeasurement, result.Verdict);
        Assert.Contains("flush", Assert.Single(result.Reasons));
    }

    [Theory]
    [InlineData("on")]
    [InlineData("remote_write")]
    [InlineData("remote_apply")]
    [InlineData("local")]
    [InlineData(null)]
    public void Any_setting_that_waits_for_a_flush_leaves_the_numbers_to_decide(string? sync)
    {
        Assert.Equal(Verdict.TargetMet, Judge(sync: sync).Verdict);
    }

    [Fact]
    public void A_run_that_offered_less_than_the_target_is_not_a_measurement_of_it()
    {
        var result = Judge(offered: 20, achieved: 20);

        Assert.Equal(Verdict.NotAMeasurement, result.Verdict);
        Assert.Contains("less than the target", Assert.Single(result.Reasons));
    }

    [Fact]
    public void A_run_in_which_nothing_committed_has_no_verdict()
    {
        Assert.Equal(Verdict.NoData, Judge(achieved: 0, commits: 0, waitP99: 0).Verdict);
    }

    [Fact]
    public void Arguments_are_options_with_values_and_every_parameter_read_is_remembered_with_its_default()
    {
        var arguments = Arguments.Parse(["rate", "--rate", "150", "--duration=30s", "--mechanism", "committer"]);

        Assert.Equal("rate", arguments.Verb);
        Assert.Equal(150, arguments.Double("rate", 200));
        Assert.Equal(TimeSpan.FromSeconds(30), arguments.Duration("duration", TimeSpan.FromSeconds(60)));
        Assert.Equal("committer", arguments.String("mechanism", string.Empty));
        Assert.Equal(5, arguments.Int("warmup-seconds", 5));
        arguments.RequireAllRead();
        Assert.Equal("150", arguments.Effective["rate"]);
        Assert.Equal("5", arguments.Effective["warmup-seconds"]);
    }

    [Fact]
    public void An_option_nobody_reads_a_repeated_option_and_a_wrong_value_are_refused()
    {
        var unread = Arguments.Parse(["rate", "--typo", "1"]);
        Assert.Throws<UsageException>(unread.RequireAllRead);

        Assert.Throws<UsageException>(() => Arguments.Parse(["rate", "--rate", "1", "--rate", "2"]));
        Assert.Throws<UsageException>(() => Arguments.Parse(["rate", "200"]));
        Assert.Throws<UsageException>(() => Arguments.Parse(["rate", "--rate", "x"]).Double("rate", 1));
        Assert.Throws<UsageException>(() => Arguments.Parse(["rate", "--writers", "1,0"]).Ints("writers", [1]));
        Assert.Throws<UsageException>(() => Arguments.Parse(["rate", "--bulky-share", "2"]).Double("bulky-share", 0.1, 0, 1));
        Assert.Throws<UsageException>(() => Arguments.Parse([]));
    }

    [Fact]
    public void The_connection_string_and_the_password_in_it_are_removed_from_anything_that_is_printed()
    {
        Redaction.Register("Host=db.example;Username=app;Password=hunter2-xyz;Database=postgres");

        var scrubbed = Redaction.Scrub("failed for Host=db.example;Username=app;Password=hunter2-xyz;Database=postgres, and hunter2-xyz was rejected");

        Assert.DoesNotContain("hunter2-xyz", scrubbed);
        Assert.DoesNotContain("Password", scrubbed);
        Assert.Contains("***", scrubbed);
    }
}
