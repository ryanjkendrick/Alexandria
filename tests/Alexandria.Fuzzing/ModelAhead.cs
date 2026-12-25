using System.Text.Json;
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

    public static IReadOnlyList<ProductBehind> All { get; } = [StampedDefault, StampedDefaultWon, NothingGiven];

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

        /// <summary>One row of the model beside the product's, for its registers one after another.</summary>
        private sealed class Stamped(Lockstep run, EntityKind kind, EntityId product, EntityId modelled, ValueSet<string> unwritten)
        {
            private readonly List<string> _taken = [];

            public ValueSet<string> StillUnwritten => _taken.Count == 0 ? unwritten : new ValueSet<string>(unwritten.Except(_taken));

            /// <summary>The model's register, or the product's where that is the default a creation stamped that did not name it, under a higher HLC than the model's.</summary>
            public async Task<Register<T>> Of<T>(string register, Register<T> p, Register<T> m, T whenUnwritten)
            {
                var free = unwritten.Contains(register);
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
