using System.Globalization;
using System.Text;

namespace Alexandria.CounterLoad;

/// <summary>The readable form of a <see cref="RunReport"/>. Everything in it is also in the JSON.</summary>
public static class TextReport
{
    public static string Render(RunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var text = new StringBuilder();
        var line = new Action<string>(s => text.Append(s).Append('\n'));
        line(string.Empty);
        line($"counter-load  mode={report.Mode}  mechanism={report.Mechanism}{(report.Label is null ? string.Empty : "  label=" + report.Label)}");
        line($"  started {report.StartedAt:u}, ran {(report.FinishedAt - report.StartedAt).TotalSeconds:0.#} s, in the {report.PlaceKind} {report.Place}");
        if (report.Machine is { } machine)
        {
            line($"  machine: {machine.OperatingSystem}, {machine.Architecture}, {machine.ProcessorCount} processors, {machine.Runtime}");
        }

        if (report.Server is { } server)
        {
            line($"  server: {server.Version}");
            var settings = ServerFacts.Names.Where(n => server.Settings.ContainsKey(n)).Select(n => $"{n}={server.Settings[n]}");
            line("  settings (as a writer's connection has them): " + string.Join(", ", settings));
        }

        line("  parameters: " + string.Join(", ", report.Parameters.Select(p => $"{p.Key}={p.Value}")));
        foreach (var note in report.Notes)
        {
            line("  ** " + note);
        }

        if (report.Rate is { } rate)
        {
            line(string.Empty);
            line($"Rate: offered {rate.OfferedPerSecond:0.##} a second, {rate.WarmupSeconds:0.#} s of warm-up, then {rate.DurationSeconds:0.#} s measured.");
            Window(line, rate.Window);
        }

        if (report.Max is { } max)
        {
            line(string.Empty);
            line("Max: a closed loop of each number of writers.");
            line("  writers  commits/s   wait p50   wait p99   whole p50  whole p99   errors");
            foreach (var level in max.Levels)
            {
                var w = level.Window;
                line($"  {level.Writers,7}  {w.CommitsPerSecond,9:0.0}  {Ms(w.Latency.WaitFromSchedule.P50),9}  {Ms(w.Latency.WaitFromSchedule.P99),9}  {Ms(w.Latency.Whole.P50),9}  {Ms(w.Latency.Whole.P99),9}  {w.Failed,7}");
            }

            line($"  Highest sustained rate: {max.BestCommitsPerSecond:0.0} commits a second, with {max.BestWriters} writers.");
        }

        if (report.Fault is { } fault)
        {
            Fault(line, fault);
        }

        if (report.Order is { } order)
        {
            line(string.Empty);
            var count = order.ChangesAfter - order.ChangesBefore;
            line(order.Ok
                ? $"Change log checked: {order.ChangesAfter} changes, sequences 1 to {order.ChangesAfter} with no gap and no repeat, HLCs never falling and rising between the run's writes; the run wrote {count} for {order.Committed} committed write(s)" +
                    (order.Exact ? "" : $" ({order.Failed} failed and {order.Unanswered} unanswered may or may not have committed)") +
                    $"; {order.WritesChecked} write(s) told committed or refused were looked for in it, each committed one present and each refused one absent."
                : "Change log checked: ORDER BROKEN. " + string.Join(' ', order.Problems));
        }

        line(string.Empty);
        if (report.Verdict is { } verdict)
        {
            line($"Verdict against the target: {verdict.Verdict}");
            foreach (var reason in verdict.Reasons)
            {
                line("  " + reason);
            }
        }
        else if (report.Mode == "fault")
        {
            line(report.Failed ? "Fault verdict: FAILED. " + report.FailureReason : "Fault verdict: writes resumed within the timeouts.");
        }
        else
        {
            line("No verdict: this mode does not judge the target.");
        }

        return text.ToString();
    }

    private static void Window(Action<string> line, WindowResult w)
    {
        line($"  commits achieved: {w.CommitsPerSecond:0.0} a second   ({w.Commits} committed of {w.Scheduled} scheduled in the window; {w.Refused} refused, {w.Failed} failed, {w.Unanswered} unanswered)");
        Table(line, w.Latency);
        foreach (var (kind, result) in w.ByKind)
        {
            line($"    {kind}: {result.Commits} commits; wait p50 {Ms(result.Latency.WaitFromSchedule.P50)} ms, p99 {Ms(result.Latency.WaitFromSchedule.P99)} ms; whole p50 {Ms(result.Latency.Whole.P50)} ms, p99 {Ms(result.Latency.Whole.P99)} ms");
        }

        if (w.Errors.Count != 0)
        {
            line("  errors by kind:");
            foreach (var (kind, count) in w.Errors)
            {
                line($"    {count,6}  {kind}");
            }

            line($"  a failed write took, from its scheduled time: p50 {Ms(w.FailedAfter.P50)} ms, p99 {Ms(w.FailedAfter.P99)} ms, max {Ms(w.FailedAfter.Max)} ms");
        }

        if (w.Refusals.Count != 0)
        {
            line("  refusals by kind: " + string.Join(", ", w.Refusals.Select(r => $"{r.Key} {r.Value}")));
        }
    }

    private static void Table(Action<string> line, LatencySet latency)
    {
        line("                                          count        p50        p99      p99.9        max   (ms)");
        Row(line, "wait for the counter (from schedule)", latency.WaitFromSchedule);
        Row(line, "wait for the counter (from handing over)", latency.WaitFromEntry);
        Row(line, "whole write (from schedule)", latency.Whole);
        Row(line, "part under the exclusion", latency.UnderExclusion);
        Row(line, "from its end to the answer", latency.AfterExclusion);
        Row(line, "tool: how late a write was issued", latency.IssueLateness);
        Row(line, "product: before the allocator", latency.BeforeAllocator);
    }

    private static void Row(Action<string> line, string name, Summary s) =>
        line($"  {name,-40}{s.Count,7}  {Ms(s.P50),9}  {Ms(s.P99),9}  {Ms(s.P999),9}  {Ms(s.Max),9}");

    private static void Fault(Action<string> line, FaultResult fault)
    {
        line(string.Empty);
        line($"Fault: holder '{fault.Holder}', writers at {fault.OfferedPerSecond:0.##} a second.");
        line("  " + fault.HolderDescription);
        line($"  The holder held the exclusion {fault.HolderHeldAtSeconds:0.0} s into the run (server backend {(fault.HolderBackendPid is { } pid ? pid.ToString(CultureInfo.InvariantCulture) : "not identified")}).");
        line(fault.SessionEndedAfterSeconds is { } ended
            ? $"  The server ended its session {ended:0.0} s later."
            : "  The server did not end its session within the run.");
        line($"  What the holder was told: {fault.HolderEnd ?? "nothing"}");
        line(fault.FirstCommitAfterSeconds is { } first
            ? $"  The first write offered during the fault committed {first:0.0} s after the holder took the exclusion; no write committed for {fault.NoCommitSeconds:0.0} s."
            : "  No write offered during the fault committed.");
        line($"  The timeouts allow {fault.BoundSeconds:0.#} s (idle-in-transaction timeout, plus lock timeout, plus a second): writes resumed within that: {(fault.ResumedWithinBound ? "yes" : "NO")}.");
        line("  The writes before the fault:");
        Window(line, fault.BeforeFault);
        line("  The writes in flight while the exclusion was held (offered before the first commit after the holder took it, and answered after it did):");
        Window(line, fault.DuringFault);
        if (fault.Resumed)
        {
            line("  The writes offered after writes resumed:");
            Window(line, fault.AfterFault);
        }
    }

    private static string Ms(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
