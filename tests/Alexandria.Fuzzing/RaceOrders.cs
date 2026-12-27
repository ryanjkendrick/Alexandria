using System.Globalization;

namespace Alexandria.Fuzzing;

/// <summary>
/// The orders of the model's points that a search has tried for a race (R1; round eighteen, part nine), of one repetition or of several run together. The points of each action are the most that a
/// schedule showed: a pull that finds its instance gone back ends after fewer than one that brings everything (decision 148's round). A seed whose order of those points, drawn as the cooperative
/// scheduler draws, is one already tried is passed over. Where the distinct orders are few (<see cref="OrdersCovered"/>), each is tried before giving up; otherwise up to
/// <see cref="Schedules"/> distinct ones. <paramref name="outOfTime"/> says whether the time for searching is spent: the search then ends once <see cref="Schedules"/> have been run, and says so.
/// </summary>
internal sealed class RaceOrders(Func<bool>? outOfTime = null)
{
    /// <summary>The most schedules tried for a race whose distinct orders are more than <see cref="OrdersCovered"/>; each is a distinct order since round eighteen, part nine.</summary>
    public const int Schedules = 24;

    /// <summary>
    /// Round eighteen, part nine (seed 1233): where the distinct orders are at most this many (126 for points four and five), each is tried once before giving up. 924 is six and six: it was 252, five
    /// and five, until a whole pull of the model took one turn more (decision 148's round).
    /// </summary>
    public const int OrdersCovered = 924;

    /// <summary>The most seeds read, without running them, in search of orders not yet tried (round eighteen, part nine).</summary>
    public const int SeedsRead = 200_000;

    private readonly List<ulong[]> _ran = [];
    private readonly HashSet<string> _tried = new(StringComparer.Ordinal);
    private (int First, int Second)[]? _points;
    private int _read;
    private int _lost;
    private long _total;
    private int _limit = Schedules;

    /// <summary>Whether the search is to go on: distinct orders are left within its limit, and time for them.</summary>
    public bool GoesOn => Left && !StoppedByTime;

    private bool Left => _tried.Count + _lost < _limit && _read < SeedsRead;

    private bool StoppedByTime => Left && _ran.Count + _lost >= Schedules && outOfTime?.Invoke() == true;

    /// <summary>Whether these seeds, one for each repetition, give an order not yet tried.</summary>
    public bool Wants(params ulong[] seeds)
    {
        _read++;
        return _points is null || !_tried.Contains(Order(seeds));
    }

    /// <summary>Notes a schedule run under these seeds, one text of turns for each repetition.</summary>
    public void Ran(ulong[] seeds, params string[] schedules)
    {
        _ran.Add(seeds);
        (int First, int Second)[] shown = [.. schedules.Select(s => (s.Count(turn => turn == 'F'), s.Count(turn => turn == 'S')))];
        if (_points is not null)
        {
            shown = [.. _points.Zip(shown, (a, b) => (Math.Max(a.First, b.First), Math.Max(a.Second, b.Second)))];
            if (shown.SequenceEqual(_points))
            {
                _tried.Add(Order(seeds));
                return;
            }
        }

        _points = shown;
        _total = shown.Aggregate(1L, (total, p) => Math.Min(total * Oracle.Orders(p.First, p.Second), Oracle.MostOrders));
        _limit = _total <= OrdersCovered ? (int)_total : Math.Max(_limit, Schedules);
        _tried.Clear();
        _tried.UnionWith(_ran.Select(Order));
    }

    /// <summary>Notes a try that gave no race to read (an action threw, say), so that a search of such tries ends too.</summary>
    public void Lost() => _lost++;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{_tried.Count} distinct order(s) of {_total}{(_total == Oracle.MostOrders ? " or more" : string.Empty)}{(_tried.Count >= _total ? ", all of them" : StoppedByTime ? ", stopped by its limit of time" : string.Empty)}");

    private string Order(ulong[] seeds) => string.Join('/', seeds.Zip(_points!, (seed, p) => Oracle.OrderOf(seed, p.First, p.Second)));
}
