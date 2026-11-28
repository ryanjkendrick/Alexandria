using System.Net;
using System.Net.Sockets;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Replication.Tests.Engine;

// The harness's own tests: how a run on PostgreSQL admits its tests to the server and judges that it can
// no longer make progress (RunAdmission), so that one stuck test cannot keep every later test waiting half
// an hour; and which address of the server's host it connects to (ServerAddress). No server is needed; the
// clock is the test's.
public class RunAdmissionTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(30);

    private DateTime _now = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    private RunAdmission NewAdmission() => new(Bound, Longest, () => _now);

    [Fact]
    public void Tests_are_admitted_up_to_the_capacity_and_a_test_that_holds_a_database_is_always_admitted_again()
    {
        var admission = NewAdmission();
        object first = new(), second = new(), third = new();

        Assert.Equal(AdmissionKind.Admitted, admission.TryAdmit(first, 2, _now).Kind);
        Assert.Equal(AdmissionKind.Admitted, admission.TryAdmit(second, 2, _now).Kind);
        Assert.Equal(AdmissionKind.Wait, admission.TryAdmit(third, 2, _now).Kind);
        Assert.Equal(AdmissionKind.Admitted, admission.TryAdmit(first, 0, _now).Kind);
        Assert.Equal(2, admission.Admitted);

        // The first holds two databases: it leaves with its last.
        admission.Leave(first);
        Assert.Equal(AdmissionKind.Wait, admission.TryAdmit(third, 2, _now).Kind);
        admission.Leave(first);
        Assert.Equal(AdmissionKind.Admitted, admission.TryAdmit(third, 2, _now).Kind);
    }

    // While the run's tests are admitted and released, a test waits, however long it has waited; past the
    // longest wait it gives up, and the run is not judged stalled.
    [Fact]
    public void A_test_waits_while_the_run_makes_progress_up_to_the_longest_wait()
    {
        var admission = NewAdmission();
        object holder = new(), waiting = new();
        admission.TryAdmit(holder, 1, _now);
        var since = _now;

        for (var minute = 1; minute < 30; minute++)
        {
            _now = since.AddMinutes(minute);
            admission.Leave(holder);
            Assert.Equal(AdmissionKind.Admitted, admission.TryAdmit(holder, 1, since).Kind);
            Assert.Equal(AdmissionKind.Wait, admission.TryAdmit(waiting, 1, since).Kind);
        }

        _now = since.AddMinutes(30);
        admission.Leave(holder);
        admission.TryAdmit(holder, 1, since);
        var verdict = admission.TryAdmit(waiting, 1, since);

        Assert.Equal(AdmissionKind.WaitedTooLong, verdict.Kind);
        Assert.Null(admission.Stalled);
    }

    // Nothing admitted or released for the bound while a test waits: the run is stalled. The waiting test is
    // told why, naming every test that holds databases, and those tests are the ones whose databases are taken
    // back. Every later test that is not yet admitted fails at once, without waiting; one already admitted
    // goes on.
    [Fact]
    public void A_run_with_no_progress_for_the_bound_while_a_test_waits_fails_that_wait_and_every_later_one_at_once()
    {
        var admission = NewAdmission();
        object stuck = new(), alsoStuck = new(), waiting = new(), later = new();
        admission.TryAdmit(stuck, 2, _now);
        admission.TryAdmit(alsoStuck, 2, _now);
        var since = _now.AddMinutes(1);

        _now = since.AddMinutes(4).AddSeconds(59);
        Assert.Equal(AdmissionKind.Wait, admission.TryAdmit(waiting, 2, since).Kind);

        _now = since.AddMinutes(5);
        var verdict = admission.TryAdmit(waiting, 2, since);

        Assert.Equal(AdmissionKind.Stalled, verdict.Kind);
        Assert.Equal([stuck, alsoStuck], verdict.TakeBack);
        Assert.Contains("for 300 s", verdict.Reason, StringComparison.Ordinal);
        Assert.Contains("2 of its tests hold databases", verdict.Reason, StringComparison.Ordinal);
        Assert.Contains("admitted 360 s ago", verdict.Reason, StringComparison.Ordinal);
        Assert.Equal(verdict.Reason, admission.Stalled);

        var next = admission.TryAdmit(later, 10, _now);
        Assert.Equal(AdmissionKind.Stalled, next.Kind);
        Assert.Equal(verdict.Reason, next.Reason);
        Assert.Empty(next.TakeBack);
        Assert.Equal(AdmissionKind.Admitted, admission.TryAdmit(stuck, 0, _now).Kind);
    }

    // The bound runs from the later of the last progress and the start of this test's wait: a run that was
    // quiet before the test came to wait is not stalled by that.
    [Fact]
    public void The_bound_runs_from_when_the_test_began_to_wait_if_that_is_later_than_the_last_progress()
    {
        var admission = NewAdmission();
        object holder = new(), waiting = new();
        admission.TryAdmit(holder, 1, _now);
        _now = _now.AddHours(1);
        var since = _now;

        _now = since.AddMinutes(4);
        Assert.Equal(AdmissionKind.Wait, admission.TryAdmit(waiting, 1, since).Kind);
        _now = since.AddMinutes(5);
        Assert.Equal(AdmissionKind.Stalled, admission.TryAdmit(waiting, 1, since).Kind);
    }

    // A release is progress: a wait that saw one within the bound goes on waiting.
    [Fact]
    public void A_release_within_the_bound_keeps_the_run_from_being_judged_stalled()
    {
        var admission = NewAdmission();
        object first = new(), second = new(), waiting = new();
        admission.TryAdmit(first, 2, _now);
        admission.TryAdmit(second, 2, _now);
        admission.TryAdmit(first, 2, _now);
        var since = _now;

        _now = since.AddMinutes(4);
        admission.Leave(first);
        _now = since.AddMinutes(8);
        Assert.Equal(AdmissionKind.Wait, admission.TryAdmit(waiting, 2, since).Kind);
        _now = since.AddMinutes(9);
        Assert.Equal(AdmissionKind.Stalled, admission.TryAdmit(waiting, 2, since).Kind);
    }

    // With no test of its own holding a database, a run whose share of the server is nothing is stalled
    // after the bound too, and says the server's room is held by others.
    [Fact]
    public void A_run_whose_share_is_held_by_others_for_the_bound_is_stalled_and_says_so()
    {
        var admission = NewAdmission();
        var since = _now;
        _now = since.Add(Bound);

        var verdict = admission.TryAdmit(new object(), 0, since);

        Assert.Equal(AdmissionKind.Stalled, verdict.Kind);
        Assert.Empty(verdict.TakeBack);
        Assert.Contains("none of its tests holds a database", verdict.Reason, StringComparison.Ordinal);
    }

    // What a test leaves is given back after it, in every test of this assembly (DatabasesAfterEachTest.cs).
    [Fact]
    public void Every_test_of_this_assembly_gives_back_the_databases_it_leaves()
    {
        Assert.True(ReleaseDatabasesLeftByTestAttribute.Began(TestContext.Current.Test!), "the attribute that releases what a test leaves did not run before this test");
    }

    [Fact]
    public async Task The_address_chosen_is_the_first_that_answers_and_only_when_it_is_not_the_first()
    {
        IPAddress v6 = IPAddress.IPv6Loopback, v4 = IPAddress.Loopback;
        IPAddress[] both = [v6, v4];

        Assert.Equal(v4, await ServerAddress.Choose(both, a => Task.FromResult(a.Equals(v4))));
        Assert.Null(await ServerAddress.Choose(both, _ => Task.FromResult(true)));
        Assert.Null(await ServerAddress.Choose(both, _ => Task.FromResult(false)));
        Assert.Null(await ServerAddress.Choose([v6], _ => Task.FromResult(false)));
        Assert.Null(await ServerAddress.Choose([], _ => Task.FromResult(true)));
    }

    [Fact]
    public async Task An_address_answers_when_something_accepts_there_and_not_when_nothing_does()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            Assert.True(await ServerAddress.Answers(IPAddress.Loopback, port, TimeSpan.FromSeconds(3)));
        }
        finally
        {
            listener.Stop();
        }

        Assert.False(await ServerAddress.Answers(IPAddress.Loopback, port, TimeSpan.FromSeconds(3)));
    }

    // A host that is an address, several hosts, or a socket directory are left as they are.
    [Theory]
    [InlineData("Host=127.0.0.1;Port=5432;Database=postgres")]
    [InlineData("Host=::1;Port=5432;Database=postgres")]
    [InlineData("Host=one,two;Port=5432;Database=postgres")]
    [InlineData("Host=/var/run/postgresql;Database=postgres")]
    public async Task A_connection_string_without_a_name_to_resolve_is_left_as_it_came(string connectionString)
    {
        Assert.Equal(connectionString, await ServerAddress.Answering(connectionString));
    }
}
