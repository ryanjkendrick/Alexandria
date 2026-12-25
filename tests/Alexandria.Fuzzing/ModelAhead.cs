using System.Text.Json;
using System.Text.RegularExpressions;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// One decision that the reference model has built and the product has not (the follow-up to P1A-1, decisions 126 to 141): the product is
/// at fault by it, and what differs for it is expected until the product follows.
/// </summary>
/// <param name="Key">The counter it is counted under, in <see cref="Floors.All"/>, so that the fixed set fails once nothing meets it any more.</param>
/// <param name="Covers">What is taken for this difference and no other, and what that lets through.</param>
public sealed record ProductBehind(int Decision, string Key, string Covers);

/// <summary>
/// The one list of what the fuzzer allows for because the model is ahead of the product (docs/implementation/fuzzer.md, "The model
/// ahead of the product"). **The product's pull request takes all of it out**: deleting this file leaves the build failing at each place
/// that uses it, and nothing else knows of it but the entries of <see cref="KnownFindingTests"/> that name a decision.
/// </summary>
public static partial class ModelAhead
{
    /// <summary>
    /// A register the creation of its row gave no value for. The model leaves it unwritten; the product writes its default under the
    /// creation's HLC. Taken for that: the product shows the register's default under the HLC of a change of the row whose counterpart
    /// in the model's log does not name the register, while the model shows it unwritten.
    /// </summary>
    public static ProductBehind StampedDefault { get; } = new(130, "Awaits the product, decision 130: a default stamped by a creation that gave no value",
        "the product's default under the HLC of a creation that did not name the register, where the model has it unwritten");

    /// <summary>
    /// The same default where it beat a value: the model shows what was written, under an HLC below that creation's.
    /// </summary>
    public static ProductBehind StampedDefaultWon { get; } = new(130, "Awaits the product, decision 130: a default stamped by a creation over a value written before it",
        "the same, where the model has a value with a lower HLC");

    /// <summary>A creation that gives no value at all: the model writes nothing and the product a row, so neither world performs it.</summary>
    public static ProductBehind NothingGiven { get; } = new(130, "Awaits the product, decision 130: a creation that gives no value, not performed",
        "a write that would create a credential or a project's model policy and gives no value");

    /// <summary>The override's answer says how many changes are still deferred. The product says nothing where the model says that none is.</summary>
    public static ProductBehind StillDeferredNotSaid { get; } = new(139, "Awaits the product, decision 139: the override does not say that no change is still deferred",
        "an answer of null where the model answers 0; any other number is compared");

    /// <summary>
    /// A purge released from the buffer has a transaction of its own, so what passes the skew check before it and is released after it leaves the buffer in a later
    /// transaction than the one it moved the clock in, and says so. The product judges the buffer in one transaction. Taken only in an outcome in which a purge left the buffer.
    /// </summary>
    public static ProductBehind JudgedInOneTransaction { get; } = new(139, "Awaits the product, decision 139: a change released in the transaction in which it moved the clock, beside a released purge",
        "MovedClock of a change released from the buffer, true in the product and false in the model, everything else of the entry being equal");

    /// <summary>The view of a held generation shows its chunks, field by field. The product's shows none yet; that chunks are held, and their hash, is compared.</summary>
    public static ProductBehind ChunksNotShown { get; } = new(129, "Awaits the product, the contract's words for decision 129: the chunks of a held generation not shown",
        "the fields of the chunks held, which the product's adapter does not show; the hash of them is compared");

    /// <summary>
    /// A site below its caller's minimum answers it as any other caller, and the caller refuses the answer (P-9). The product refuses the request and
    /// keeps nothing of it. Taken at a site that was asked in an exchange refused for a rule version, until the two agree again: a corroboration by the
    /// readings it had then, and what the caller acknowledged in the request, which the model shows and the product does not.
    /// </summary>
    public static ProductBehind BelowTheCallersMinimum { get; } = new(140, "Awaits the product, decision 140: a request below its caller's minimum corroborates and acknowledges",
        "at the site that was asked, the last corroboration where the model's is that of the refused exchange, a watermark the caller acknowledged where the model's is what the caller had applied then, and how long that peer has held a change back, where the product says longer");

    public static IReadOnlyList<ProductBehind> All { get; } =
        [StampedDefault, StampedDefaultWon, NothingGiven, StillDeferredNotSaid, JudgedInOneTransaction, ChunksNotShown, BelowTheCallersMinimum];

    /// <summary>Those that are taken line by line (<see cref="KnownDisagreement"/>); <see cref="KnownDisagreements.All"/> is this list and nothing else.</summary>
    public static IReadOnlyList<KnownDisagreement> Lines { get; } =
    [
        new(StillDeferredNotSaid.Key,
            line => line.EndsWith("outcome.StillDeferred = null", StringComparison.Ordinal) ? line[..^4] + "none" : null,
            line => line.EndsWith("outcome.StillDeferred = 0", StringComparison.Ordinal) ? line[..^1] + "none" : null),
        new(JudgedInOneTransaction.Key,
            line => Released().IsMatch(line) && line.Contains(", MovedClock=true, ", StringComparison.Ordinal) ? line : null,
            line => Released().IsMatch(line) ? line.Replace(", MovedClock=false, ", ", MovedClock=true, ", StringComparison.Ordinal) : null),
        new(ChunksNotShown.Key,
            line => HeldChunks().IsMatch(line) && line.Contains("= HeldGeneration{Chunks=null, ChunksHash=", StringComparison.Ordinal) ? line : null,
            line => HeldChunks().IsMatch(line) ? HeldChunks().Replace(line, "$1null$2") : null),
    ];

    /// <summary>The line excuses that hold for an outcome of these lines: that of <see cref="JudgedInOneTransaction"/> only where a purge left the buffer.</summary>
    public static IReadOnlyList<KnownDisagreement> Applying(IReadOnlyList<KnownDisagreement> excuses, IReadOnlyList<string> outcome) =>
        outcome.Any(l => Released().IsMatch(l) && l.Contains(".Purge}", StringComparison.Ordinal)) ? excuses : [.. excuses.Where(e => e.Name != JudgedInOneTransaction.Key)];

    /// <summary>A change that left the buffer with a disposition, in an exchange's outcome, also in one of a race.</summary>
    [GeneratedRegex(@"^(first |second )?released DeliveredChange\{Buffered=null, ")]
    private static partial Regex Released();

    [GeneratedRegex(@"^(Derived\.Generations\[[^\]]*\] = HeldGeneration\{Chunks=).*(, ChunksHash=[^,]*, ChunksPresent=true, FullTextIndexed=\w+, Generation=[^,]*\})$", RegexOptions.Singleline)]
    private static partial Regex HeldChunks();

    /// <summary>Why a write is performed in neither world, or null.</summary>
    public static async Task<string?> Skips(WorldRun world, SimulationAction action) => action switch
    {
        SetCredential { Password.IsSet: false, IsEnabled.IsSet: false, IsBreakGlass.IsSet: false, MustChangePassword.IsSet: false } set
            when set.SignInName is not { IsSet: true, Value: not null } && await Creates(world, set.Site, r => r.Credentials.ContainsKey(set.Principal.Id)) => NothingGiven.Key,
        SetPolicy { Policy: Policy.ProjectModelPolicy { IsRestricted.IsSet: false, DefaultProfile.IsSet: false } policy } set
            when await Creates(world, set.Site, r => r.ProjectModelPolicies.ContainsKey(policy.Project.Id)) => NothingGiven.Key,
        _ => null,
    };

    private static async Task<bool> Creates(WorldRun world, SiteRef site, Func<RegisterState, bool> held) =>
        await world.IsRunning(site) && !held((await world.Observe.State(site)).Registers);
}

public static partial class Oracle
{
    private sealed partial class Lockstep
    {
        /// <summary>Decision 130: the registers, by row and HLC as both worlds name them, that a creation did not name in the model, with that creation's HLC there.</summary>
        private readonly Dictionary<string, Hlc> _notGiven = new(StringComparer.Ordinal);

        /// <summary>
        /// The model's state as the product shows it for want of decision 130: each register that is a stamped default in the product, by
        /// <see cref="ModelAhead.StampedDefault"/> or <see cref="ModelAhead.StampedDefaultWon"/>, is shown as the product shows it. Everything else stands.
        /// </summary>
        private async Task<ReplicatedState> WithStampedDefaults(ReplicatedState model, ReplicatedState product)
        {
            var registers = model.Registers;
            var others = product.Registers;
            return model with
            {
                Registers = registers with
                {
                    Principals = await Rows(registers.Principals, others.Principals, async (m, p) =>
                    {
                        var row = new Stamped(this, EntityKind.Principal, p.Principal.Id, m.Principal.Id, m.Unwritten);
                        return m with { IsDisabled = await row.Of(UnwrittenRegisters.IsDisabled, p.IsDisabled, m.IsDisabled, false), Unwritten = row.StillUnwritten };
                    }),
                    Credentials = await Rows(registers.Credentials, others.Credentials, async (m, p) =>
                    {
                        var row = new Stamped(this, EntityKind.LocalCredential, p.Principal.Id, m.Principal.Id, m.Unwritten);
                        return m with
                        {
                            PasswordHash = await row.Of(UnwrittenRegisters.PasswordHash, p.PasswordHash, m.PasswordHash, string.Empty),
                            IsEnabled = await row.Of(UnwrittenRegisters.IsEnabled, p.IsEnabled, m.IsEnabled, true),
                            IsBreakGlass = await row.Of(UnwrittenRegisters.IsBreakGlass, p.IsBreakGlass, m.IsBreakGlass, false),
                            MustChangePassword = await row.Of(UnwrittenRegisters.MustChangePassword, p.MustChangePassword, m.MustChangePassword, false),
                            SignInName = p.SignInName is { } name && m.SignInName is { } named ? await row.Of(UnwrittenRegisters.SignInName, name, named, null) : m.SignInName,
                            Unwritten = row.StillUnwritten,
                        };
                    }),
                    ProjectModelPolicies = await Rows(registers.ProjectModelPolicies, others.ProjectModelPolicies, async (m, p) =>
                    {
                        var row = new Stamped(this, EntityKind.ProjectModelPolicy, p.Project.Id, m.Project.Id, m.Unwritten);
                        return m with
                        {
                            IsRestricted = await row.Of(UnwrittenRegisters.IsRestricted, p.IsRestricted, m.IsRestricted, false),
                            DefaultProfile = await row.Of(UnwrittenRegisters.DefaultProfileId, p.DefaultProfile, m.DefaultProfile, null),
                            Unwritten = row.StillUnwritten,
                        };
                    }),
                },
            };

            async Task<ValueMap<EntityId, T>> Rows<T>(ValueMap<EntityId, T> rows, ValueMap<EntityId, T> shown, Func<T, T, Task<T>> align)
            {
                var named = new Dictionary<string, T>(StringComparer.Ordinal);
                foreach (var (id, row) in shown)
                {
                    if (_pairing.Product.TryGet(id.Value, out var name))
                    {
                        named[name] = row;
                    }
                }

                var aligned = new List<KeyValuePair<EntityId, T>>();
                foreach (var (id, row) in rows)
                {
                    aligned.Add(KeyValuePair.Create(id, _pairing.Model.TryGet(id.Value, out var name) && named.TryGetValue(name, out var other) ? await align(row, other) : row));
                }

                return new ValueMap<EntityId, T>(aligned);
            }
        }

        /// <summary>
        /// Decision 140: per site that was asked in an exchange refused for a rule version, its wall clock and time since boot at that step's end, and per
        /// site that asked, how far that had applied each stream, by the stream's name.
        /// </summary>
        private readonly Dictionary<SiteRef, Asked> _asked = [];

        /// <summary>The peers of each site whose acknowledgements the product now shows lower for want of decision 140.</summary>
        private readonly Dictionary<SiteRef, HashSet<SiteId>> _acknowledgedLess = [];

        /// <summary>
        /// The model's report as the product shows it for want of the same acknowledgements: the age of the oldest change such a peer has not acknowledged (K-4) is the
        /// product's figure where the model's is none or less.
        /// </summary>
        private SiteReport WithoutAcknowledged(SiteRef site, SiteReport shown, SiteReport modelled)
        {
            if (!_acknowledgedLess.TryGetValue(site, out var peers))
            {
                return modelled;
            }

            var figures = modelled.OldestHeldBackByPeer.ToDictionary(f => f.Key, f => f.Value);
            foreach (var peer in peers)
            {
                if (shown.OldestHeldBackByPeer.TryGetValue(peer, out var longer) && (!figures.TryGetValue(peer, out var figure) || figure < longer))
                {
                    figures[peer] = longer;
                }
            }

            return modelled with { OldestHeldBackByPeer = new(figures) };
        }

        private sealed record Asked(DateTimeOffset? Wall, TimeSpan? SinceBoot, Dictionary<SiteId, Dictionary<string, Sequence>> Applied);

        /// <summary>The model's replication state as the product shows it for want of decision 140 (<see cref="ModelAhead.BelowTheCallersMinimum"/>). Everything else stands.</summary>
        private async Task<ReplicationState> WithoutAnsweringBelowMinimum(SiteRef site, object? outcome, ReplicationState shown, ReplicationState modelled)
        {
            _acknowledgedLess.Remove(site);
            string Of(OriginStream stream, bool ofTheModel) => Canon.Render(stream, ofTheModel ? _pairing.Model : _pairing.Product);
            var clocks = modelled.Clocks;
            foreach (var exchange in Inner(outcome).Prepend(outcome).SelectMany(o => o switch
            {
                DeliveryReport one => [one],
                ValueList<DeliveryReport> several => several,
                _ => Enumerable.Empty<DeliveryReport>(),
            }).Where(e => e.Responder == site && e.Result == ExchangeResult.RefusedRuleVersion))
            {
                var caller = await model!.Observe.Replication(exchange.Puller);
                var applied = _asked.TryGetValue(site, out var before) ? before.Applied : [];
                applied[caller.Site] = caller.Cursors.ToDictionary(c => Of(c.Key, true), c => c.Value.Applied, StringComparer.Ordinal);
                _asked[site] = new(clocks.WallClock, clocks.SinceBootIncludingSuspend, applied);
            }

            if (!_asked.TryGetValue(site, out var asked))
            {
                return modelled;
            }

            var taken = false;
            if ((shown.Clocks.LastCorroboratedWallClock, shown.Clocks.LastCorroboratedSinceBoot) != (clocks.LastCorroboratedWallClock, clocks.LastCorroboratedSinceBoot)
                && (clocks.LastCorroboratedWallClock, clocks.LastCorroboratedSinceBoot) == (asked.Wall, asked.SinceBoot))
            {
                taken = true;
                clocks = clocks with { LastCorroboratedWallClock = shown.Clocks.LastCorroboratedWallClock, LastCorroboratedSinceBoot = shown.Clocks.LastCorroboratedSinceBoot };
            }

            // K-1: what the caller acknowledged in the request, stream by stream: the model's figure is what the caller had applied, the product's a lower one or none.
            var peers = modelled.Peers.Select(peer =>
            {
                if (!asked.Applied.TryGetValue(peer.Peer, out var applied) || shown.Peers.FirstOrDefault(p => p.Peer == peer.Peer) is not { } other)
                {
                    return peer;
                }

                var held = other.AcknowledgedWatermarks.ToDictionary(a => Of(a.Key, false), a => a.Value, StringComparer.Ordinal);
                var acknowledged = new List<KeyValuePair<OriginStream, Sequence>>();
                foreach (var (stream, through) in peer.AcknowledgedWatermarks)
                {
                    var name = Of(stream, true);
                    var has = held.TryGetValue(name, out var lower);
                    if ((has && lower >= through) || !applied.TryGetValue(name, out var reported) || reported != through)
                    {
                        acknowledged.Add(KeyValuePair.Create(stream, through));
                        continue;
                    }

                    taken = true;
                    (_acknowledgedLess.TryGetValue(site, out var less) ? less : _acknowledgedLess[site] = []).Add(peer.Peer);
                    if (has)
                    {
                        acknowledged.Add(KeyValuePair.Create(stream, lower));
                    }
                }

                return peer with { AcknowledgedWatermarks = new(acknowledged) };
            }).ToList();
            if (!taken)
            {
                return modelled;
            }

            report.Coverage.Count(ModelAhead.BelowTheCallersMinimum.Key);
            return modelled with { Clocks = clocks, Peers = new(peers) };
        }

        /// <summary>One row of the model beside the product's, for its registers one after another.</summary>
        private sealed class Stamped(Lockstep run, EntityKind kind, EntityId product, EntityId modelled, ValueSet<string> unwritten)
        {
            private readonly List<string> _taken = [];

            public ValueSet<string> StillUnwritten => _taken.Count == 0 ? unwritten : new ValueSet<string>(unwritten.Except(_taken));

            /// <summary>The model's register, or the product's where that is the default a creation stamped that did not name it, under a higher HLC than the model's.</summary>
            public async Task<Register<T>> Of<T>(string register, Register<T> p, Register<T> m, T whenUnwritten)
            {
                var free = unwritten.Contains(register);
                if (free && (m.Hlc != default || !EqualityComparer<T>.Default.Equals(m.Value, whenUnwritten)))
                {
                    return m; // named as unwritten and shown as written: no view the contract allows, so it is compared as it is.
                }

                if (p.Hlc == default || !EqualityComparer<T>.Default.Equals(p.Value, whenUnwritten)
                    || (!free && Canon.Render(p.Hlc, run._pairing.Product) == Canon.Render(m.Hlc, run._pairing.Model))
                    || (!free && (p.Hlc.PhysicalMilliseconds, p.Hlc.Logical).CompareTo((m.Hlc.PhysicalMilliseconds, m.Hlc.Logical)) < 0)
                    || await run.NotGiven(kind, product, modelled, register, p.Hlc, free ? ModelAhead.StampedDefault : ModelAhead.StampedDefaultWon) is not { } stamp)
                {
                    return m;
                }

                if (free)
                {
                    _taken.Add(register);
                }

                return new Register<T>(whenUnwritten, stamp);
            }
        }

        /// <summary>
        /// The model's HLC of the change that the product stamped <paramref name="at"/>, where the model's names no such register; otherwise null.
        /// Once read from the two logs it is remembered, since retention removes the changes.
        /// </summary>
        private async Task<Hlc?> NotGiven(EntityKind kind, EntityId entity, EntityId modelled, string register, Hlc at, ProductBehind met)
        {
            var stamp = Canon.Render(at, _pairing.Product);
            var key = $"{kind} {_pairing.Product.Of(entity.Value)} {register} {stamp}";
            if (!_notGiven.TryGetValue(key, out var modelStamp))
            {
                var change = await Find(product, c => c.Envelope.EntityType == kind && c.Envelope.EntityId == entity && c.Envelope.Hlc == at);
                var counterpart = change is null ? null
                    : await Find(model!, c => c.Envelope.EntityType == kind && c.Envelope.EntityId == modelled && Canon.Render(c.Envelope.Hlc, _pairing.Model) == stamp);
                if (counterpart is null || Names(counterpart, register))
                {
                    return null;
                }

                _notGiven[key] = modelStamp = counterpart.Envelope.Hlc;
            }

            if (_countedStamps.Add(met.Key + key))
            {
                report.Coverage.Count(met.Key);
            }

            return modelStamp;

            static bool Names(StoredChange change, string register)
            {
                using var body = JsonDocument.Parse(change.Envelope.Payload!);
                return body.RootElement.TryGetProperty(register == UnwrittenRegisters.DefaultProfileId ? "DefaultProfile" : register, out _);
            }

            static async Task<StoredChange?> Find(WorldRun world, Func<StoredChange, bool> wanted)
            {
                foreach (var site in world.Sim.Sites)
                {
                    if ((await world.Observe.Log(site)).Changes.FirstOrDefault(c => c.Envelope.Payload is not null && wanted(c)) is { } found)
                    {
                        return found;
                    }
                }

                return null;
            }
        }

        private readonly HashSet<string> _countedStamps = new(StringComparer.Ordinal);
    }
}
