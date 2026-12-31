using System.Globalization;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;

namespace Alexandria.Fuzzing;

/// <summary>
/// The weight of each family of steps for one run, and the length of a history. A family of
/// weight zero is never drawn. A long run may set them from the environment (see
/// <see cref="FromEnvironment"/>).
/// </summary>
public sealed record Weights
{
    public int Content { get; init; } = 30;

    public int Access { get; init; } = 8;

    public int Derived { get; init; } = 10;

    public int Conversations { get; init; } = 8;

    public int Purge { get; init; } = 7;

    public int Retention { get; init; } = 6;

    public int Clocks { get; init; } = 6;

    public int Builds { get; init; } = 4;

    public int Restore { get; init; } = 8;

    public int Exchange { get; init; } = 24;

    public int Races { get; init; } = 2;

    /// <summary>The macros of round eight (<see cref="Generator"/>, "Shapes"): one of eleven short shapes per draw.</summary>
    public int Shapes { get; init; } = 6;

    /// <summary>
    /// The macros of round nine (<see cref="Generator"/>, "More shapes"). The fixed seeds draw none
    /// (<see cref="FixedSeedRuns.Weights"/>) until they are chosen again, so that their histories stay as chosen.
    /// </summary>
    public int MoreShapes { get; init; } = 4;

    /// <summary>
    /// The chance, in hundredths, that a history starts from a world whose first site registers no peer (round
    /// ten). The fixed seeds draw none, so that their worlds stay as chosen.
    /// </summary>
    public int Unregistered { get; init; } = 10;

    /// <summary>
    /// P1A-0: put backs in place (I-10) and registrations again (K-4), one of a few shapes per draw. Drawn only for seeds from
    /// <see cref="Generator.FirstSeedThatGoesBack"/> up, whatever this weight.
    /// </summary>
    public int GoneBack { get; init; } = 10;

    /// <summary>
    /// P1A-1: shapes of the fields it brought, and those fields given to the steps of the other families (none at weight 0). Only
    /// for seeds from <see cref="Generator.FirstSeedThatNamesFields"/> up, whatever this weight.
    /// </summary>
    public int SliceFields { get; init; } = 10;

    /// <summary>
    /// Decision 122, part A: a peer deregistered and registered again past what was pruned meanwhile. Drawn only for seeds from
    /// <see cref="Generator.FirstSeedThatPrunesAndRegisters"/> up, whatever this weight.
    /// </summary>
    public int PrunedPeers { get; init; } = 6;

    /// <summary>How many steps a history has before its final convergence.</summary>
    public int Steps { get; init; } = 60;

    /// <summary>A convergence point, with the comparison of site against site, every so many steps.</summary>
    public int ConvergeEvery { get; init; } = 25;

    public int Of(Family family) => family switch
    {
        Family.Content => Content,
        Family.Access => Access,
        Family.Derived => Derived,
        Family.Conversations => Conversations,
        Family.Purge => Purge,
        Family.Retention => Retention,
        Family.Clocks => Clocks,
        Family.Builds => Builds,
        Family.Restore => Restore,
        Family.Exchange => Exchange,
        Family.Races => Races,
        Family.Shapes => Shapes,
        Family.MoreShapes => MoreShapes,
        Family.GoneBack => GoneBack,
        Family.SliceFields => SliceFields,
        Family.PrunedPeers => PrunedPeers,
        _ => 0,
    };

    /// <summary>
    /// Weights from <c>ALEXANDRIA_FUZZ_WEIGHTS</c>, as <c>Family=n,Family=n,Steps=n</c>; the rest
    /// keep their defaults.
    /// </summary>
    public static Weights FromEnvironment(Weights defaults)
    {
        var text = EntryPoints.Text("ALEXANDRIA_FUZZ_WEIGHTS");
        if (string.IsNullOrWhiteSpace(text))
        {
            return defaults;
        }

        var weights = defaults;
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var kv = part.Split('=');
            var n = int.Parse(kv[1], CultureInfo.InvariantCulture);
            weights = kv[0] switch
            {
                "Content" => weights with { Content = n },
                "Access" => weights with { Access = n },
                "Derived" => weights with { Derived = n },
                "Conversations" => weights with { Conversations = n },
                "Purge" => weights with { Purge = n },
                "Retention" => weights with { Retention = n },
                "Clocks" => weights with { Clocks = n },
                "Builds" => weights with { Builds = n },
                "Restore" => weights with { Restore = n },
                "Exchange" => weights with { Exchange = n },
                "Races" => weights with { Races = n },
                "Shapes" => weights with { Shapes = n },
                "MoreShapes" => weights with { MoreShapes = n },
                "Unregistered" => weights with { Unregistered = n },
                "GoneBack" => weights with { GoneBack = n },
                "SliceFields" => weights with { SliceFields = n },
                "PrunedPeers" => weights with { PrunedPeers = n },
                "Steps" => weights with { Steps = n },
                "ConvergeEvery" => weights with { ConvergeEvery = n },
                _ => throw new ArgumentException($"ALEXANDRIA_FUZZ_WEIGHTS names no family {kv[0]}."),
            };
        }

        return weights;
    }
}

/// <summary>
/// Draws a history from a seed. It is designed from the rules and the contract, not from either
/// implementation: it keeps its own book of what it has asked to create (which may have been
/// refused; a later step that names it is then skipped as unresolved, the same in every world) and
/// draws every action of the contract over it. It never reads a world, so a history is a pure
/// function of its seed and weights.
/// </summary>
public sealed class Generator
{
    private static readonly string[] Keys = ["ops", "dev", "OPS", "ops-2", "web", "docs"];
    private static readonly string[] AuditKinds = ["Unknown:Page.Update", "Unknown:PageRevision.AddRevision", "Unknown:Message.Create", "Unknown:Page.Purge", "Unknown:EmbeddingSet.PublishEmbeddings", "Removal:Page:2", "Removal:Conversation:2", "Rules:2:1", "Rules:2:2"];

    private readonly SeededRandom _random;
    private readonly Weights _weights;
    private readonly List<Step> _steps = [];
    private int _next = 1;

    // The book: what has been asked for, by kind.
    private readonly List<string> _projects = [];
    private readonly List<(string Page, string Project)> _pages = [];
    private readonly List<(string Document, string Project)> _documents = [];
    private readonly Dictionary<string, List<string>> _revisions = [];
    private readonly List<(string Attachment, string Page)> _attachments = [];
    private readonly List<string> _labels = [];
    private readonly List<string> _users = [];
    private readonly List<string> _groups = [];
    private readonly List<string> _localGroups = [];
    private readonly List<(string Profile, string? Space)> _profiles = [];
    private readonly List<string> _spaces = [];
    private readonly List<string> _configurations = [];
    private readonly List<(string Generation, string Source, string Root, string Publisher)> _generations = [];
    private bool _derivedSetUp;
    private string? _activeConfiguration;
    private readonly List<(string Conversation, string? Owner)> _conversations = [];
    private readonly List<string> _messages = [];
    private readonly List<int> _conversationRequests = [];
    private readonly List<string> _backups = [];
    private readonly List<string> _seeds = [];
    private readonly List<string> _writes = [];
    private readonly int[] _instances = [1, 1];
    private readonly Dictionary<string, List<string>> _backupsOf = new(StringComparer.Ordinal);

    /// <summary>
    /// The first seed that draws the steps of P1A-0 (<see cref="Family.GoneBack"/>). Every seed below draws exactly what it drew
    /// before they existed, so the fixed seeds, their floors and every range judged so far stay known (the lead's ruling for
    /// P1A-0, part D). The family's weight counts as zero below it, and nothing else the generator draws reads it.
    /// </summary>
    public const ulong FirstSeedThatGoesBack = 100_001;

    /// <summary>
    /// The first seed that gives the fields of P1A-1 (<see cref="Family.SliceFields"/>). As above: every seed below draws exactly
    /// what it drew before, the fixed seeds and the seeds of the known findings (104,362, 105,131 and 105,422) among them.
    /// </summary>
    public const ulong FirstSeedThatNamesFields = 106_001;

    /// <summary>
    /// The first seed that draws the shape of decision 122's part A (<see cref="Family.PrunedPeers"/>). As above: every seed below draws exactly what it drew before, the hosted range from
    /// 107,801 up among them.
    /// </summary>
    public const ulong FirstSeedThatPrunesAndRegisters = 110_001;

    public Generator(ulong seed, Weights weights)
    {
        _random = new SeededRandom(SeededRandom.Derive(seed, "fuzz history"));
        _weights = weights;
        Seed = seed;
    }

    public ulong Seed { get; }

    /// <summary>Draws a whole history.</summary>
    public static History Draw(ulong seed, Weights weights)
    {
        var generator = new Generator(seed, weights);
        return generator.Draw();
    }

    public History Draw()
    {
        // Time passes first, so that nothing in the history is stamped in the millisecond the world
        // was built (exclusion E2); then a few things every history starts from.
        Add(new ClockChangeStep(_next, null, "Elapse", 1, false, 0));
        Add(new CreateProjectStep(_next, "A", Sym("p"), "ops"));
        _projects.Add(Last<CreateProjectStep>().Sym);
        Add(new SettleStep(_next, 20));
        var count = _weights.Steps;
        for (var i = 0; i < count; i++)
        {
            if (_weights.ConvergeEvery > 0 && i > 0 && i % _weights.ConvergeEvery == 0)
            {
                Add(new ConvergeStep(_next));
            }

            var family = PickFamily();
            var step = family is { } f ? Draw(f) : null;
            if (step is not null)
            {
                Add(step);
            }
        }

        Add(new ConvergeStep(_next));
        var lowerSiteIsA = _random.Next(2) == 0;

        // Drawn after everything else, and only with a weight, so that the histories drawn without it stay as they were.
        var unregistered = _weights.Unregistered > 0 && _random.Next(100) < _weights.Unregistered;
        return new History(Seed, LowerSiteIsA: lowerSiteIsA, WeightOf(Family.SliceFields) > 0 ? WithFields(_steps) : _steps) { Unregistered = unregistered };
    }

    private T Last<T>() where T : Step => (T)_steps[^1];

    private void Add(Step step)
    {
        _steps.Add(step);
        _next = step.Id + 1;
    }

    private Family? PickFamily()
    {
        var families = Enum.GetValues<Family>().Where(f => WeightOf(f) > 0).ToList();
        var total = families.Sum(WeightOf);
        if (total == 0)
        {
            return null;
        }

        var draw = _random.Next(total);
        foreach (var family in families)
        {
            draw -= WeightOf(family);
            if (draw < 0)
            {
                return family;
            }
        }

        return families[^1];
    }

    private int WeightOf(Family family) => family switch
    {
        Family.GoneBack when Seed < FirstSeedThatGoesBack => 0,
        Family.SliceFields when Seed < FirstSeedThatNamesFields => 0,
        Family.PrunedPeers when Seed < FirstSeedThatPrunesAndRegisters => 0,
        _ => _weights.Of(family),
    };

    private string Sym(string prefix) => prefix + _next.ToString(CultureInfo.InvariantCulture);

    private int N(int count) => _random.Next(count);

    private bool Chance(int inN) => _random.Next(inN) == 0;

    private T Pick<T>(IReadOnlyList<T> items) => items[_random.Next(items.Count)];

    private string Site() => Chance(2) ? "A" : "B";

    private string Other(string site) => site.StartsWith('A') ? "B" : "A";

    /// <summary>A site, now and then an explicit older instance of it (a stale instance, I-8).</summary>
    private string AnyInstance()
    {
        var site = Site();
        var index = site == "A" ? 0 : 1;
        return _instances[index] > 1 && Chance(4) ? $"{site}#{1 + N(_instances[index])}" : site;
    }

    private Step? Draw(Family family) => family switch
    {
        Family.Content => DrawContent(),
        Family.Access => DrawAccess(),
        Family.Derived => DrawDerived(),
        Family.Conversations => DrawConversation(),
        Family.Purge => DrawPurge(),
        Family.Retention => DrawRetention(),
        Family.Clocks => DrawClock(),
        Family.Builds => DrawBuild(),
        Family.Restore => DrawRestore(),
        Family.Exchange => DrawExchange(),
        Family.Races => DrawRace(),
        Family.Shapes => DrawShape(),
        Family.MoreShapes => DrawMoreShape(),
        Family.GoneBack => DrawGoneBack(),
        Family.SliceFields => DrawSliceFields(),
        Family.PrunedPeers => DrawPrunedPeers(),
        _ => null,
    };

    // ---- Content --------------------------------------------------------------------------------

    private string AnyContent() =>
        _documents.Count > 0 && Chance(3) ? Pick(_documents).Document : _pages.Count > 0 ? Pick(_pages).Page : Pick(_projects);

    private Step? DrawContent()
    {
        var site = AnyInstance();
        var id = _next;
        switch (N(14))
        {
            case 0 when _projects.Count < 6 || Chance(4):
                var project = new CreateProjectStep(id, site, Sym("p"), Pick(Keys));
                _projects.Add(project.Sym);
                return project;
            case 1 when _projects.Count > 0:
                var archived = Chance(6) ? true : (bool?)null;
                return new UpdateProjectStep(id, site, Pick(_projects), Chance(2) ? Pick(Keys) : null, Chance(3) ? "Renamed" : null,
                    Chance(4) ? ProjectVisibility.Internal : null, archived);
            case 2 or 3 when _projects.Count > 0:
                var inProject = Pick(_projects);
                var parents = _pages.Where(p => p.Project == inProject).ToList();
                var page = new CreatePageStep(id, site, Sym("g"), Sym("r"), inProject,
                    parents.Count > 0 && Chance(2) ? Pick(parents).Page : null, "text " + id.ToString(CultureInfo.InvariantCulture));
                _pages.Add((page.Sym, inProject));
                _revisions[page.Sym] = [page.RevisionSym];
                return page;
            case 4 when _projects.Count > 0:
                var document = new CreateDocumentStep(id, site, Sym("d"), Sym("v"), Pick(_projects), "bytes " + id.ToString(CultureInfo.InvariantCulture));
                _documents.Add((document.Sym, document.Project));
                _revisions[document.Sym] = [document.VersionSym];
                return document;
            case 5 or 6 when _revisions.Count > 0:
                var target = Pick(_revisions.Keys.Order(StringComparer.Ordinal).ToList());
                var history = _revisions[target];
                var parent = Chance(4) ? Pick(history) : history[^1];
                var merged = history.Count > 1 && Chance(5) ? new[] { Pick(history.Where(h => h != parent).ToList()) } : [];
                var revision = new AddRevisionStep(id, site, Sym("r"), target, parent, merged, !Chance(3), "edit " + id.ToString(CultureInfo.InvariantCulture));
                history.Add(revision.Sym);
                return revision;
            case 7 when _pages.Count > 0:
                var updated = Pick(_pages);
                var siblings = _pages.Where(p => p.Project == updated.Project && p.Page != updated.Page).ToList();
                return new UpdatePageStep(id, site, updated.Page, Chance(2) ? "Title " + id.ToString(CultureInfo.InvariantCulture) : null,
                    Chance(3) ? "pos" + N(5).ToString(CultureInfo.InvariantCulture) : null,
                    Chance(2) ? (siblings.Count > 0 && !Chance(4) ? Pick(siblings).Page : string.Empty) : null);
            case 8 when _documents.Count > 0:
                return new UpdateDocumentStep(id, site, Pick(_documents).Document, "Doc " + id.ToString(CultureInfo.InvariantCulture), Chance(2) ? "/folder" : null);
            case 9 when _projects.Count > 1 && (_pages.Count > 0 || _documents.Count > 0):
                var moved = AnyContent();
                var into = Pick(_projects);
                if (_pages.FindIndex(p => p.Page == moved) is var pi and >= 0)
                {
                    _pages[pi] = (moved, into);
                }
                else if (_documents.FindIndex(d => d.Document == moved) is var di and >= 0)
                {
                    _documents[di] = (moved, into);
                }

                return new MoveStep(id, site, moved, into, null, !Chance(4));
            case 10 when _pages.Count > 0:
                var attachment = new AddAttachmentStep(id, site, Sym("t"), Pick(_pages).Page, "file " + id.ToString(CultureInfo.InvariantCulture));
                _attachments.Add((attachment.Sym, attachment.Page));
                return attachment;
            case 11:
                var deletable = _pages.Select(p => p.Page).Concat(_documents.Select(d => d.Document)).Concat(_attachments.Select(a => a.Attachment))
                    .Concat(Chance(3) ? _projects : []).ToList();
                return deletable.Count > 0 ? new DeleteStep(id, site, Pick(deletable)) : null;
            case 12:
                var restorable = _pages.Select(p => p.Page).Concat(_documents.Select(d => d.Document)).Concat(_attachments.Select(a => a.Attachment))
                    .Concat(_projects).ToList();
                return restorable.Count > 0 ? new RestoreEntityStep(id, site, Pick(restorable)) : null;
            case 13:
                var label = new CreateLabelStep(id, site, Sym("l"), Chance(2) ? "urgent" : "Urgent ");
                _labels.Add(label.Sym);
                return label;
            default:
                return null;
        }
    }

    // ---- Access ---------------------------------------------------------------------------------

    private Step? DrawAccess()
    {
        var site = AnyInstance();
        var id = _next;
        switch (N(11))
        {
            case 0 or 1:
                var kind = Pick(new[] { "LocalUser", "LocalGroup", "DirectoryUser", "DirectoryGroup" });
                var principal = new CreatePrincipalStep(id, site, Sym("u"), kind, Chance(2) ? "Pat" : "Sam", kind.StartsWith("Directory", StringComparison.Ordinal) ? "ext" + N(3).ToString(CultureInfo.InvariantCulture) : null);
                (kind.EndsWith("Group", StringComparison.Ordinal) ? _groups : _users).Add(principal.Sym);
                if (kind == "LocalGroup")
                {
                    _localGroups.Add(principal.Sym);
                }

                return principal;
            case 2 when _users.Count > 0:
                return new UpdatePrincipalStep(id, site, Pick(_users), Chance(2) ? "Renamed" : null, Chance(2) ? Chance(2) : null);
            case 3 when _users.Count > 0:
                return new SetCredentialStep(id, site, Pick(_users), Chance(2) ? "pw" + id.ToString(CultureInfo.InvariantCulture) : null,
                    Chance(3) ? Chance(2) : null, Chance(4) ? Chance(2) : null, Chance(4) ? true : null);
            case 4 or 5:
                return DrawMember(site, id);
            case 6:
                var profile = DrawProfile(site, id);
                return profile;
            case 7 when _profiles.Count > 0:
                return new UpdateModelProfileStep(id, site, Pick(_profiles).Profile, Chance(3) ? Chance(2) : null, Chance(2) ? Chance(2) : null);
            case 8 when _projects.Count > 0:
                return new SetProjectPolicyStep(id, site, Pick(_projects), Chance(2) ? Chance(2) : null,
                    _profiles.Count > 0 && Chance(2) ? (Chance(4) ? string.Empty : Pick(_profiles).Profile) : null);
            case 9 when _profiles.Count > 0:
                return new SetProfileAccessStep(id, site, Pick(_profiles).Profile, Chance(2));
            case 10:
                var target = _pages.Count > 0 && Chance(2) ? Pick(_pages).Page : null;
                return new WriteAuditEventStep(id, site, Sym("a"), Chance(2) ? AuditClass.Activity : AuditClass.Administrative, "Viewed", target);
            default:
                return null;
        }
    }

    private Step? DrawMember(string site, int id)
    {
        var principals = _users.Concat(_groups).ToList();
        switch (N(6))
        {
            case 0 when _projects.Count > 0 && principals.Count > 0:
                return new SetMemberStep(id, site, Sym("m"), "ProjectMembership", Pick(_projects), Pick(principals), (ProjectRole)N(5), false, null);
            case 1 when _localGroups.Count > 0 && principals.Count > 0:
                var groups = Chance(4) ? _groups : _localGroups;
                return new SetMemberStep(id, site, Sym("m"), "LocalGroupMembership", Pick(groups), Pick(principals), null, Chance(3) ? false : true, null);
            case 2 when _labels.Count > 0 && (_pages.Count > 0 || _documents.Count > 0):
                // Round fifteen: a document where no page is held (seeds 1215 and 2405 picked from no page and threw); the
                // draw is the same as before wherever it did not throw.
                return new SetMemberStep(id, site, Sym("m"), "LabelAssignment", Pick(_labels), _documents.Count > 0 && (Chance(3) || _pages.Count == 0) ? Pick(_documents).Document : Pick(_pages).Page, null, !Chance(3), null);
            case 3 when principals.Count > 0:
                return new SetMemberStep(id, site, Sym("m"), "RoleAssignment", Pick(principals), null, null, Chance(3), Chance(2) ? SystemRole.SystemAdministrator : SystemRole.ProjectCreator);
            case 4 when _projects.Count > 0 && _profiles.Count > 0:
                return new SetMemberStep(id, site, Sym("m"), "ProjectModelPolicyEntry", Pick(_projects), Pick(_profiles).Profile, null, !Chance(3), null);
            case 5 when _profiles.Count > 0 && _users.Count > 0:
                return new SetMemberStep(id, site, Sym("m"), "ModelProfileAccessEntry", Pick(_profiles).Profile, Pick(_users), null, !Chance(3), null);
            default:
                return null;
        }
    }

    private Step DrawProfile(string site, int id)
    {
        var embedding = _spaces.Count > 0 && !Chance(3);
        var space = embedding ? Pick(_spaces) : null;
        var backend = Chance(4) ? ModelBackend.External : ModelBackend.Builtin;
        var profile = new CreateModelProfileStep(id, site, Sym("f"), "profile " + id.ToString(CultureInfo.InvariantCulture),
            embedding ? ModelRole.Embedding : ModelRole.Chat, backend, backend == ModelBackend.Builtin ? "model-1" : "https://endpoint", space);
        _profiles.Add((profile.Sym, space));
        return profile;
    }

    // ---- Derived data ---------------------------------------------------------------------------

    private (string Source, string Root)? AnySource()
    {
        var sources = _revisions.SelectMany(r => r.Value.Select(v => (Source: v, Root: r.Key)))
            .Concat(_attachments.Select(a => (Source: a.Attachment, Root: a.Page))).ToList();
        return sources.Count == 0 ? null : Pick(sources);
    }

    /// <summary>
    /// The first draw of the family sets up what an embedding set needs to be applied anywhere (D-4
    /// step 6): an active chunking configuration, a built-in space with an embedding profile, the space
    /// active at both sites, and the profile allowed by the first project's policy. Random draws alone
    /// almost never line all of these up, and the counters showed it.
    /// </summary>
    private void SetUpDerived()
    {
        _derivedSetUp = true;
        var configuration = new CreateChunkingConfigurationStep(_next, "A", Sym("k"), 0);
        Add(configuration);
        _configurations.Add(configuration.Sym);
        _activeConfiguration = configuration.Sym;
        Add(new SetActiveConfigurationStep(_next, "A", configuration.Sym));
        var space = new CreateEmbeddingSpaceStep(_next, "A", Sym("s"), ModelBackend.Builtin, "model-0", 8);
        Add(space);
        _spaces.Add(space.Sym);
        var profile = new CreateModelProfileStep(_next, "A", Sym("f"), "embedder", ModelRole.Embedding, ModelBackend.Builtin, "model-0", space.Sym);
        Add(profile);
        _profiles.Add((profile.Sym, space.Sym));
        Add(new SetMemberStep(_next, "A", Sym("m"), "ProjectModelPolicyEntry", _projects[0], profile.Sym, null, true, null));
        Add(new SetEmbeddingRoleStep(_next, "A", space.Sym, profile.Sym, EmbeddingSpaceRole.Active));
        Add(new SettleStep(_next, 20));
        Add(new SetEmbeddingRoleStep(_next, "B", space.Sym, profile.Sym, EmbeddingSpaceRole.Active));
    }

    private Step? DrawDerived()
    {
        if (!_derivedSetUp)
        {
            SetUpDerived();
            return null;
        }

        if (Chance(4))
        {
            CompetingGenerations();
            return null;
        }

        var site = AnyInstance();
        var id = _next;
        switch (N(12))
        {
            case 10 or 11 when _generations.Count > 0 && _spaces.Count > 0:
                // An embedding set of a generation in the space set up, by the site that published it.
                var (generation, source, root, publisher) = _generations[_generations.Count - 1 - N(Math.Min(3, _generations.Count))];
                return new PublishEmbeddingsStep(id, Chance(4) ? Other(publisher) : publisher, source, root, generation, _spaces[0], Chance(8), N(4));
            case 0 when _configurations.Count < 3:
                var configuration = new CreateChunkingConfigurationStep(id, site, Sym("k"), N(3));
                _configurations.Add(configuration.Sym);
                return configuration;
            case 1 when _spaces.Count < 3:
                var space = new CreateEmbeddingSpaceStep(id, site, Sym("s"), Chance(4) ? ModelBackend.External : ModelBackend.Builtin, "model-" + N(2).ToString(CultureInfo.InvariantCulture), 8);
                _spaces.Add(space.Sym);
                return space;
            case 2 when _spaces.Count > 0 && !_profiles.Any(p => p.Space is not null):
                return DrawProfile(site, id);
            case 3 when _configurations.Count > 0:
                return new SetActiveConfigurationStep(id, site, Pick(_configurations));
            case 4 when _profiles.Any(p => p.Space is not null):
                var served = Pick(_profiles.Where(p => p.Space is not null).ToList());
                return new SetEmbeddingRoleStep(id, site, served.Space!, served.Profile, Chance(4) ? EmbeddingSpaceRole.Retired : Chance(2) ? EmbeddingSpaceRole.Warming : EmbeddingSpaceRole.Active);
            case 5 or 6 when _configurations.Count > 0 && AnySource() is { } chosen:
                var chunks = N(4) switch
                {
                    0 => Array.Empty<string>(),
                    1 => ["chunk one", "chunk two"],
                    2 => ["chunk one", "other two"],
                    _ => ["chunk " + id.ToString(CultureInfo.InvariantCulture)],
                };
                var published = new PublishGenerationStep(id, site, Sym("n"), chosen.Source, chosen.Root, 1 + N(2), 1 + N(2),
                    _activeConfiguration is { } active && !Chance(4) ? active : Pick(_configurations), chunks.Length == 0 && !Chance(3) ? ["chunk " + id.ToString(CultureInfo.InvariantCulture)] : chunks);
                _generations.Add((published.Sym, chosen.Source, chosen.Root, site.Split('#')[0]));
                return published;
            case 7 or 8 when _generations.Count > 0 && _spaces.Count > 0:
                var embedded = Pick(_generations);
                return new PublishEmbeddingsStep(id, site, embedded.Source, embedded.Root, embedded.Generation, Pick(_spaces), Chance(5), N(4));
            case 9:
                return new RunJobStep(id, site, Chance(2) ? SiteJob.EmbeddingReconciler : SiteJob.ChunkCollection);
            default:
                return null;
        }
    }

    // ---- Conversations --------------------------------------------------------------------------

    private Step? DrawConversation()
    {
        var site = AnyInstance();
        var id = _next;
        switch (N(5))
        {
            case 0 or 1 when _conversations.Count < 5 || Chance(3):
                var owner = _users.Count > 0 && Chance(3) ? Pick(_users) : null;
                var conversation = new CreateConversationStep(id, site, Sym("c"), Chance(2) ? ConversationKind.Documents : ConversationKind.General, owner);
                _conversations.Add((conversation.Sym, owner));
                return conversation;
            case 0 or 1 or 2 or 3 when _conversations.Count > 0:
                var (sym, ownerOf) = Pick(_conversations);
                var sources = new List<string>();
                var citations = new List<string>();
                if (AnySource() is { } source && !Chance(3))
                {
                    sources.Add(source.Source + "|" + source.Root);
                }

                if (_generations.Count > 0 && Chance(2))
                {
                    var cited = Pick(_generations);
                    citations.Add(string.Create(CultureInfo.InvariantCulture, $"{cited.Source}|{cited.Root}|{cited.Generation}|{N(2)}"));
                }

                var message = new AddMessageStep(id, site, Sym("x"), sym, Chance(3) ? MessageRole.Assistant : MessageRole.User,
                    "message " + id.ToString(CultureInfo.InvariantCulture), [.. sources], [.. citations],
                    _messages.Count > 0 && Chance(3) ? Pick(_messages) : null, ownerOf);
                _messages.Add(message.Sym);
                return message;
            case 4 when _conversations.Count > 0:
                var deleted = Pick(_conversations);
                return new DeleteConversationStep(id, site, deleted.Conversation, deleted.Owner);
            default:
                return null;
        }
    }

    // ---- Purge ----------------------------------------------------------------------------------

    private Step? DrawPurge()
    {
        if (Chance(4) && _projects.Count > 0)
        {
            PurgeThatReplicates();
            return null;
        }

        var site = AnyInstance();
        var id = _next;
        switch (N(6))
        {
            case 0 or 1:
                var targets = new List<string>();
                var all = _pages.Select(p => p.Page).Concat(_documents.Select(d => d.Document))
                    .Concat(_revisions.Values.SelectMany(v => v)).Concat(_attachments.Select(a => a.Attachment)).ToList();
                if (all.Count > 0)
                {
                    targets.Add(Pick(all));
                }

                if (all.Count > 1 && Chance(4))
                {
                    targets.Add(Pick(all));
                }

                return targets.Count > 0 ? new ExpungeStep(id, site, [.. targets.Distinct()]) : null;
            case 2 when _projects.Count > 1:
                return new ExpungeStep(id, site, [Pick(_projects)]);
            case 3 when _conversations.Count > 0:
                return new ExpungeStep(id, site, [Pick(_conversations).Conversation]);
            case 4:
                var principal = _users.Count > 0 && Chance(2) ? Pick(_users) : null;
                if (principal is null)
                {
                    return null;
                }

                _conversationRequests.Add(id);
                // R3 of the review: the period's first day is drawn across the range a history spans, so that a
                // period can begin after some of the principal's messages.
                int? from = Chance(3) ? null : N(400);
                return new ExpungeConversationsOfStep(id, site, principal, Chance(3) ? ConversationKind.General : null,
                    from, Chance(3) ? (from ?? 0) + 1 + N(400) : null);
            case 5 when _conversationRequests.Count > 0 && _conversations.Count > 0:
                return new DismissFlagStep(id, site, Pick(_conversations).Conversation, Pick(_conversationRequests));
            default:
                return null;
        }
    }

    // ---- Retention, peers -----------------------------------------------------------------------

    /// <summary>
    /// The minimum age passes; the sites settle so that each is current with the other; then both run
    /// retention and prune, in an order drawn (as RetentionHistoryTests does). Without it the counters
    /// showed no retention purge and no pruning over the fixed seeds.
    /// </summary>
    private void AgeAndRunJobs()
    {
        Add(new ClockChangeStep(_next, null, "Elapse", 91 * 86400, false, 0));
        Add(new SettleStep(_next, 20));
        var (first, second) = Chance(2) ? ("A", "B") : ("B", "A");
        Add(new RunJobStep(_next, first, SiteJob.Retention));
        Add(new RunJobStep(_next, second, SiteJob.Retention));
        Add(new RunJobStep(_next, first, SiteJob.ChangeLogPruning));
        Add(new RunJobStep(_next, second, SiteJob.ChangeLogPruning));
    }

    private Step? DrawRetention()
    {
        if (Chance(3))
        {
            AgeAndRunJobs();
            return null;
        }

        var site = AnyInstance();
        var id = _next;
        switch (N(8))
        {
            case 0 or 1:
                return new RunJobStep(id, site, SiteJob.Retention);
            case 2 or 3:
                return new RunJobStep(id, site, SiteJob.ChangeLogPruning);
            case 4:
                // Idle time past the minimum age, now and then, every site running.
                return new ClockChangeStep(id, null, "Elapse", Chance(2) ? 91 * 86400 : (1 + N(40)) * 86400, false, 0);
            case 5:
                return new ConfigurePeerStep(id, site, Other(site), Chance(3) ? PeerAction.Deregister : Chance(2) ? PeerAction.Register : PeerAction.Disable);
            case 6:
                return new ConfigurePeerStep(id, site, Other(site), PeerAction.Enable);
            default:
                return new ClockChangeStep(id, null, "Elapse", 25 * 3600, false, 0);
        }
    }

    // ---- Clocks ---------------------------------------------------------------------------------

    private Step? DrawClock()
    {
        var id = _next;
        var site = Chance(5) ? null : AnyInstance();
        switch (N(10))
        {
            case 0 or 1:
                return new ClockChangeStep(id, site, "Elapse", Pick(new long[] { 1, 30, 61, 300, 3600, 3 * 3600 }), false, 0);
            case 2 when site is not null:
                return new ClockChangeStep(id, site, "Jump", Pick(new long[] { 30, 61, 90, 3600, -3600, 30 * 86400, -30 * 86400 }), false, 0);
            case 3 when site is not null:
                return new ClockChangeStep(id, site, "Suspend", Pick(new long[] { 60, 3600, 86400 * 3 }), false, 0);
            case 4 when site is not null:
                return new ClockChangeStep(id, site, "Restart", Pick(new long[] { 0, 60, 7200 }), false, 0);
            case 5 when site is not null:
                return new ClockChangeStep(id, site, "Reboot", Pick(new long[] { 0, 30, 3600 }), Chance(2), Pick(new long[] { 0, 30, 90, -90, 3600 }));
            case 6 when site is not null:
                return new ClockChangeStep(id, site, "OsFlag", 0, Chance(2), 0);
            case 7 when site is not null:
                return new AcceptSkewStep(id, site, Chance(4) ? site.Split('#')[0] : Other(site));
            case 8 when site is not null:
                return new ClockChangeStep(id, site, "Set", 86400 * (1 + N(3)), false, 0);
            default:
                return new ClockChangeStep(id, site, "Elapse", 10, false, 0);
        }
    }

    // ---- Builds ---------------------------------------------------------------------------------

    private Step DrawBuild() => new SetBuildStep(_next, AnyInstance(), Chance(2) ? "Current" : Pick(AuditKinds));

    // ---- Restore, seed, instances ---------------------------------------------------------------

    private Step? DrawRestore()
    {
        if (Chance(3) && _projects.Count > 0)
        {
            if (Chance(2))
            {
                RestoreBesideTheOldInstance();
            }
            else
            {
                RestoreThenRetention();
            }

            return null;
        }

        var id = _next;
        var site = Site();
        var index = site == "A" ? 0 : 1;
        switch (N(9))
        {
            case 0 or 1:
                var backup = new TakeBackupStep(id, AnyInstance(), Sym("b"));
                _backups.Add(backup.Sym);
                return backup;
            case 2 or 3 when _backups.Count > 0:
                var replace = !Chance(3);
                var restore = new RestoreBackupStep(id, Pick(_backups), Rejoin: !Chance(4), Stop: Chance(3), replace, Degraded: Chance(2),
                    OffsetSeconds: Chance(4) ? Pick(new long[] { 30, 120, -120, 86400 }) : null);

                // The restored site is the backup's; the book does not know which, so both counters move by at most one.
                _instances[index]++;
                _instances[1 - index]++;
                return restore;
            case 4:
                var seed = new ExportSeedStep(id, AnyInstance(), Sym("e"));
                _seeds.Add(seed.Sym);
                return seed;
            case 5 when _seeds.Count > 0:
                _instances[0]++;
                _instances[1]++;
                return new SeedSiteStep(id, Pick(_seeds), site, Chance(3), Chance(5) ? 120 : null);
            case 6:
                return Chance(2) ? new CompleteRestoreStep(id, AnyInstance()) : new EnableReplicationStep(id, AnyInstance(), Chance(3));
            case 7:
                return new StopInstanceStep(id, AnyInstance());
            default:
                return new StartInstanceStep(id, AnyInstance());
        }
    }

    // ---- Macros for the histories the reviews asked for (round two) -------------------------------

    /// <summary>
    /// A change that arrives before its dependency (D-1, D-5): a backup of A, then a project at A and
    /// a page in it at B; A restored from the backup, stopped before its replay, pulls B's page first
    /// and A's own project after, in one exchange, and completes.
    /// </summary>
    private void DependencyFirst()
    {
        var backup = Sym("b");
        Add(new TakeBackupStep(_next, "A", backup));
        _backups.Add(backup);
        var project = new CreateProjectStep(_next, "A", Sym("p"), Pick(Keys));
        Add(project);
        _projects.Add(project.Sym);
        Add(new SettleStep(_next, 20));
        var page = new CreatePageStep(_next, "B", Sym("g"), Sym("r"), project.Sym, null, "late " + _next.ToString(CultureInfo.InvariantCulture));
        Add(page);
        _pages.Add((page.Sym, project.Sym));
        _revisions[page.Sym] = [page.RevisionSym];
        Add(new SettleStep(_next, 20));
        Add(new RestoreBackupStep(_next, backup, Rejoin: true, Stop: true, Replace: true, Degraded: false, OffsetSeconds: null));
        _instances[0]++;
        Add(new PullStep(_next, "A", "B", "InOrder",
            [string.Create(CultureInfo.InvariantCulture, $"c{page.Id}.0"), string.Create(CultureInfo.InvariantCulture, $"c{project.Id}.0")], 0, 0, Chance(2) ? 1 : null, false, null));
        Add(new CompleteRestoreStep(_next, "A"));
    }

    /// <summary>The expunge of an attachment and of a single revision at one site, replicated to the other (X-5, X-6).</summary>
    private void PurgeThatReplicates()
    {
        var site = Site();
        var project = Pick(_projects);
        var page = new CreatePageStep(_next, site, Sym("g"), Sym("r"), project, null, "purged " + _next.ToString(CultureInfo.InvariantCulture));
        Add(page);
        _pages.Add((page.Sym, project));
        _revisions[page.Sym] = [page.RevisionSym];
        var attachment = new AddAttachmentStep(_next, site, Sym("t"), page.Sym, "file");
        Add(attachment);
        _attachments.Add((attachment.Sym, page.Sym));
        var revision = new AddRevisionStep(_next, site, Sym("r"), page.Sym, page.RevisionSym, [], true, "second");
        Add(revision);
        _revisions[page.Sym].Add(revision.Sym);
        Add(new SettleStep(_next, 20));
        var by = Chance(2) ? site : Other(site);
        Add(new ExpungeStep(_next, by, [attachment.Sym]));
        Add(new ExpungeStep(_next, by, [Chance(2) ? revision.Sym : page.RevisionSym]));
        Add(new SettleStep(_next, 20));
    }

    /// <summary>
    /// Two sites publishing generations of one source (G-3, P-8): the same generation with the same or
    /// another text at each, and one of a higher extractor version at one of them; then an embedding
    /// set, and the sites settle.
    /// </summary>
    private void CompetingGenerations()
    {
        var project = _projects[0];
        var site = Site();
        var page = new CreatePageStep(_next, site, Sym("g"), Sym("r"), project, null, "derived " + _next.ToString(CultureInfo.InvariantCulture));
        Add(page);
        _pages.Add((page.Sym, project));
        _revisions[page.Sym] = [page.RevisionSym];
        Add(new SettleStep(_next, 20));
        var configuration = _activeConfiguration ?? Pick(_configurations);
        var first = new PublishGenerationStep(_next, site, Sym("n"), page.RevisionSym, page.Sym, 1, 1, configuration, ["chunk one", "chunk two"]);
        Add(first);
        _generations.Add((first.Sym, page.RevisionSym, page.Sym, site));
        var second = new PublishGenerationStep(_next, Other(site), Sym("n"), page.RevisionSym, page.Sym, 1, 1, configuration, Chance(2) ? ["chunk one", "chunk two"] : ["chunk one", "other two"]);
        Add(second);
        var higher = new PublishGenerationStep(_next, Chance(2) ? site : Other(site), Sym("n"), page.RevisionSym, page.Sym, 2, 1, configuration, ["chunk one", "chunk three"]);
        Add(higher);
        _generations.Add((higher.Sym, page.RevisionSym, page.Sym, higher.Site));
        Add(new SettleStep(_next, 20));
        if (_spaces.Count > 0)
        {
            Add(new PublishEmbeddingsStep(_next, site, page.RevisionSym, page.Sym, first.Sym, _spaces[0], false, 1));
            Add(new SettleStep(_next, 20));
        }
    }

    /// <summary>
    /// A peer restored while its old instance runs on (I-8): a backup of B, writes at B, B restored
    /// without replacing the instance; the old instance writes again before it learns it is retired;
    /// the sites settle, and the old instance fences itself.
    /// </summary>
    private void RestoreBesideTheOldInstance()
    {
        var backup = Sym("b");
        Add(new TakeBackupStep(_next, "B", backup));
        _backups.Add(backup);
        var project = Pick(_projects);
        var page = new CreatePageStep(_next, "B", Sym("g"), Sym("r"), project, null, "before " + _next.ToString(CultureInfo.InvariantCulture));
        Add(page);
        _pages.Add((page.Sym, project));
        _revisions[page.Sym] = [page.RevisionSym];
        Add(new RestoreBackupStep(_next, backup, Rejoin: !Chance(4), Stop: Chance(3), Replace: false, Degraded: true, OffsetSeconds: null));
        _instances[1]++;
        var stale = "B#" + (_instances[1] - 1).ToString(CultureInfo.InvariantCulture);
        var revision = new AddRevisionStep(_next, stale, Sym("r"), page.Sym, page.RevisionSym, [], true, "stale " + _next.ToString(CultureInfo.InvariantCulture));
        Add(revision);
        _revisions[page.Sym].Add(revision.Sym);
        Add(new PullStep(_next, "A", stale, "Everything", [], 0, 0, null, false, null));
        Add(new CompleteRestoreStep(_next, "B"));
        Add(new SettleStep(_next, 20));
    }

    /// <summary>
    /// A backup, then time and writes; a restore in a mode drawn (replacing or not, rejoining or isolated,
    /// stopped and completed later or not); or a seed exported now and loaded later; then the minimum age
    /// passes and both sites run retention and prune.
    /// </summary>
    private void RestoreThenRetention()
    {
        var site = Site();
        var backup = Sym("b");
        Add(new TakeBackupStep(_next, site, backup));
        _backups.Add(backup);
        Add(new ClockChangeStep(_next, null, "Elapse", Pick(new long[] { 60, 3600, 10 * 86400 }), false, 0));
        var project = Pick(_projects);
        var page = new CreatePageStep(_next, site, Sym("g"), Sym("r"), project, null, "after the backup " + _next.ToString(CultureInfo.InvariantCulture));
        Add(page);
        _pages.Add((page.Sym, project));
        _revisions[page.Sym] = [page.RevisionSym];
        Add(new SettleStep(_next, 20));
        var index = site == "A" ? 0 : 1;
        if (Chance(3))
        {
            var seed = Sym("e");
            Add(new ExportSeedStep(_next, Other(site), seed));
            _seeds.Add(seed);
            Add(new SeedSiteStep(_next, seed, site, Chance(2), null));
        }
        else
        {
            var rejoin = !Chance(3);
            var stop = Chance(2);
            Add(new RestoreBackupStep(_next, backup, rejoin, stop, Replace: !Chance(4), Degraded: Chance(2), OffsetSeconds: null));
            if (!rejoin)
            {
                Add(new EnableReplicationStep(_next, site, Chance(2)));
            }
        }

        _instances[index]++;
        Add(new PullStep(_next, site, Other(site), "Everything", [], 0, 0, null, false, null));
        Add(new CompleteRestoreStep(_next, site));
        AgeAndRunJobs();
    }
    // ---- Shapes: the macros of round eight --------------------------------------------------------
    //
    // Each is a short shape of the review lists that the families above do not reach, built from the same
    // steps as everything else, drawn with the family's weight and, among the shapes, with equal weight.

    private Step? DrawShape()
    {
        if (!_derivedSetUp)
        {
            SetUpDerived();
            return null;
        }

        switch (N(11))
        {
            case 0:
                GenerationsUnderTwoConfigurations();
                break;
            case 1:
                CitedSourcePurged();
                break;
            case 2:
                SetForASourceNotEmbeddableAtTheReceiver();
                break;
            case 3:
                SetBelowAHigherGenerationEmbedded();
                break;
            case 4:
                SetOfAnotherText();
                break;
            case 5:
                SetWithoutItsChunks();
                break;
            case 6:
                SetBeforeItsGeneration();
                break;
            case 7:
                ExpungeStoppedPartWay();
                break;
            case 8:
                RefusedExchanges();
                break;
            case 9:
                PurgeUnknownToTheReceiver();
                break;
            default:
                StubWithoutItsPurge();
                break;
        }

        return null;
    }

    private CreatePageStep ShapePage(string site, string? project = null)
    {
        project ??= _projects[0];
        var page = new CreatePageStep(_next, site, Sym("g"), Sym("r"), project, null, "shape " + _next.ToString(CultureInfo.InvariantCulture));
        Add(page);
        _pages.Add((page.Sym, project));
        _revisions[page.Sym] = [page.RevisionSym];
        return page;
    }

    private string ShapeProject(string site)
    {
        var project = new CreateProjectStep(_next, site, Sym("p"), Pick(Keys));
        Add(project);
        _projects.Add(project.Sym);
        return project.Sym;
    }

    private PublishGenerationStep ShapeGeneration(string site, CreatePageStep page, int extractor, string configuration, string[] chunks)
    {
        var generation = new PublishGenerationStep(_next, site, Sym("n"), page.RevisionSym, page.Sym, extractor, 1, configuration, chunks);
        Add(generation);
        _generations.Add((generation.Sym, page.RevisionSym, page.Sym, site));
        return generation;
    }

    private PublishEmbeddingsStep ShapeEmbeddings(string site, CreatePageStep page, PublishGenerationStep generation)
    {
        var set = new PublishEmbeddingsStep(_next, site, page.RevisionSym, page.Sym, generation.Sym, _spaces[0], false, N(4));
        Add(set);
        return set;
    }

    private string ActiveConfiguration() => _activeConfiguration ?? _configurations[0];

    private void Settle() => Add(new SettleStep(_next, 20));

    private void Link(bool up) => Add(new LinkStep(_next, "A", "B", up));

    private static string ChangeOf(Step step) => string.Create(CultureInfo.InvariantCulture, $"c{step.Id}.0");

    /// <summary>
    /// One source's generations under two chunking configurations, with the active one changed between
    /// them (P-8, G-2; the original fault G2).
    /// </summary>
    private void GenerationsUnderTwoConfigurations()
    {
        var site = Site();
        var page = ShapePage(site);
        Settle();
        var before = ActiveConfiguration();
        var first = ShapeGeneration(site, page, 1, before, ["chunk one", "chunk two"]);
        var other = new CreateChunkingConfigurationStep(_next, "A", Sym("k"), 1 + N(2));
        Add(other);
        _configurations.Add(other.Sym);
        Settle();
        ShapeGeneration(Chance(2) ? site : Other(site), page, 1, other.Sym, ["chunk one", "chunk four"]);
        Add(new SetActiveConfigurationStep(_next, Site(), other.Sym));
        _activeConfiguration = other.Sym;
        Settle();
        if (Chance(2))
        {
            ShapeEmbeddings(site, page, first);
            Add(new SetActiveConfigurationStep(_next, Site(), before));
            _activeConfiguration = before;
            Settle();
        }
    }

    /// <summary>
    /// A message citing a source whose page is purged afterwards (X-5; the original fault X2): by expunge,
    /// by retention after a delete, or by an expunge the citing site has not received when it writes.
    /// </summary>
    private void CitedSourcePurged()
    {
        var site = Site();
        var page = ShapePage(site);
        Settle();
        var generation = ShapeGeneration(site, page, 1, ActiveConfiguration(), ["chunk one", "chunk two"]);
        var writer = Chance(2) ? site : Other(site);
        var conversation = new CreateConversationStep(_next, writer, Sym("c"), ConversationKind.General, null);
        Add(conversation);
        _conversations.Add((conversation.Sym, null));
        Settle();
        var citation = string.Create(CultureInfo.InvariantCulture, $"{page.RevisionSym}|{page.Sym}|{generation.Sym}|0");
        AddMessageStep Message() => new(_next, writer, Sym("x"), conversation.Sym, MessageRole.Assistant, "cites " + _next.ToString(CultureInfo.InvariantCulture), [], [citation], null, null);
        switch (N(3))
        {
            case 0:
                Add(Message());
                Settle();
                Add(new ExpungeStep(_next, Site(), [page.Sym]));
                break;
            case 1:
                Add(Message());
                Settle();
                Add(new DeleteStep(_next, Site(), page.Sym));
                Settle();
                AgeAndRunJobs();
                break;
            default:
                Link(false);
                Add(new ExpungeStep(_next, Other(writer), [page.Sym]));
                Add(Message());
                Link(true);
                break;
        }

        Settle();
    }

    /// <summary>
    /// D-4 step 4: an embedding set arrives for a source the receiver no longer counts embeddable: not
    /// current (a newer revision), not live (deleted), orphaned (its project deleted), or forbidden by its
    /// project's policy.
    /// </summary>
    private void SetForASourceNotEmbeddableAtTheReceiver()
    {
        var origin = Site();
        var receiver = Other(origin);
        var way = N(4);
        var project = way is 2 or 3 ? ShapeProject(origin) : _projects[0];
        var page = ShapePage(origin, project);
        Settle();
        Link(false);
        var generation = ShapeGeneration(origin, page, 1, ActiveConfiguration(), ["chunk one", "chunk two"]);
        ShapeEmbeddings(origin, page, generation);
        switch (way)
        {
            case 0:
                var revision = new AddRevisionStep(_next, receiver, Sym("r"), page.Sym, page.RevisionSym, [], true, "newer " + _next.ToString(CultureInfo.InvariantCulture));
                Add(revision);
                _revisions[page.Sym].Add(revision.Sym);
                break;
            case 1:
                Add(new DeleteStep(_next, receiver, page.Sym));
                break;
            case 2:
                Add(new DeleteStep(_next, receiver, project));
                break;
            default:
                Add(new SetProjectPolicyStep(_next, receiver, project, true, null));
                break;
        }

        Link(true);
        Settle();
    }

    /// <summary>D-4 step 5: a set arrives for a generation below one the receiver has already embedded fully.</summary>
    private void SetBelowAHigherGenerationEmbedded()
    {
        var origin = Site();
        var page = ShapePage(origin);
        Settle();
        Link(false);
        var lower = ShapeGeneration(origin, page, 1, ActiveConfiguration(), ["chunk one", "chunk two"]);
        ShapeEmbeddings(origin, page, lower);
        var higher = ShapeGeneration(Other(origin), page, 2, ActiveConfiguration(), ["chunk one", "chunk three"]);
        ShapeEmbeddings(Other(origin), page, higher);
        Link(true);
        Settle();
    }

    /// <summary>
    /// D-4 step 7: a set computed over another text than the one the generation row records from the
    /// origin: the site that is not the origin publishes the generation with another text and embeds it,
    /// apart from the origin, which publishes its own.
    /// </summary>
    private void SetOfAnotherText()
    {
        var origin = Site();
        var page = ShapePage(origin);
        Settle();
        Link(false);
        var own = ShapeGeneration(origin, page, 1, ActiveConfiguration(), ["chunk one", "chunk two"]);
        var theirs = ShapeGeneration(Other(origin), page, 1, ActiveConfiguration(), ["chunk one", "other two"]);
        ShapeEmbeddings(Other(origin), page, theirs);
        if (Chance(2))
        {
            ShapeEmbeddings(origin, page, own);
        }

        Link(true);
        Settle();
    }

    /// <summary>
    /// D-4 step 8: a set for a generation that is not the lexically active one, at a receiver that no
    /// longer holds its chunks (collected after the minimum age).
    /// </summary>
    private void SetWithoutItsChunks()
    {
        var origin = Site();
        var page = ShapePage(origin);
        Settle();
        var lower = ShapeGeneration(origin, page, 1, ActiveConfiguration(), ["chunk one", "chunk two"]);
        ShapeGeneration(origin, page, 2, ActiveConfiguration(), ["chunk one", "chunk three"]);
        Settle();
        Add(new ClockChangeStep(_next, null, "Elapse", 91 * 86400, false, 0));
        Add(new RunJobStep(_next, Other(origin), SiteJob.ChunkCollection));
        ShapeEmbeddings(origin, page, lower);
        Settle();
    }

    /// <summary>
    /// D-4 step 9: a set that arrives before its generation waits for it; the wait ends when the
    /// generation arrives, or when the source is purged first.
    /// </summary>
    private void SetBeforeItsGeneration()
    {
        var origin = Site();
        var receiver = Other(origin);
        var page = ShapePage(origin);
        Settle();
        var generation = ShapeGeneration(origin, page, 1, ActiveConfiguration(), ["chunk one", "chunk two"]);
        var set = ShapeEmbeddings(origin, page, generation);
        if (Chance(2))
        {
            Add(new PullStep(_next, receiver, origin, "InOrder", [ChangeOf(set), ChangeOf(generation)], 0, 0, null, false, null));
        }
        else
        {
            Add(new PullStep(_next, receiver, origin, "InOrder", [ChangeOf(set)], 0, 0, null, false, null));
            Add(new ExpungeStep(_next, receiver, [page.Sym]));
        }

        Settle();
    }

    /// <summary>
    /// X-7: an expunge of a project raced against a write in it, so that it may stop part-way, and then
    /// issued again.
    /// </summary>
    private void ExpungeStoppedPartWay()
    {
        var site = Site();
        var project = ShapeProject(site);
        var first = ShapePage(site, project);
        ShapePage(site, project);
        Settle();
        var id = _next;
        var write = new AddRevisionStep(id, Other(site), Sym("r"), first.Sym, first.RevisionSym, [], true, "raced " + id.ToString(CultureInfo.InvariantCulture));
        var expunge = new ExpungeStep(id + 1, site, [project]);
        Add(new RaceStep(id + 2, write, expunge, 1 + N(2), N(1000)));
        Add(new ExpungeStep(_next, site, [project]));
        Settle();
    }

    /// <summary>An exchange refused as deregistered, both ways, and the peer registered again (K-4).</summary>
    private void RefusedExchanges()
    {
        var site = Site();
        Add(new ConfigurePeerStep(_next, site, Other(site), PeerAction.Deregister));
        Add(new PullStep(_next, Other(site), site, "Everything", [], 0, 0, null, false, null));
        Add(new PullStep(_next, site, Other(site), "Everything", [], 0, 0, null, false, null));
        Add(new ConfigurePeerStep(_next, site, Other(site), PeerAction.Register));
        Settle();
    }

    /// <summary>A purge the receiver's build cannot read waits as unknown (D-9; the alert WaitingForUnknownPurge).</summary>
    private void PurgeUnknownToTheReceiver()
    {
        var receiver = Site();
        var page = ShapePage(Other(receiver));
        Settle();
        Add(new SetBuildStep(_next, receiver, "Unknown:Page.Purge"));
        Add(new ExpungeStep(_next, Other(receiver), [page.Sym]));
        Settle();
        Add(new SetBuildStep(_next, receiver, "Current"));
        Settle();
    }

    /// <summary>
    /// A change received as a stub while its purge is not, past the bound (D-10; the alert
    /// StubWithoutPurge), then the purge.
    /// </summary>
    private void StubWithoutItsPurge()
    {
        var origin = Site();
        var page = ShapePage(origin);
        var revision = new AddRevisionStep(_next, origin, Sym("r"), page.Sym, page.RevisionSym, [], true, "stubbed " + _next.ToString(CultureInfo.InvariantCulture));
        Add(revision);
        _revisions[page.Sym].Add(revision.Sym);
        Add(new PullStep(_next, Other(origin), origin, "Through", [ChangeOf(page)], 0, 0, null, false, null));
        Add(new ExpungeStep(_next, origin, [revision.Sym]));
        Add(new PullStep(_next, Other(origin), origin, "InOrder", [ChangeOf(revision)], 0, 0, null, false, null));
        Add(new ClockChangeStep(_next, null, "Elapse", 31 * 86400, false, 0));
        Settle();
    }

    // ---- More shapes: the macros of round nine ------------------------------------------------------

    /// <summary>
    /// R3 of the review, T-4: one site's wall clock jumps ahead by about the skew bound or twice it (59, 60, 61,
    /// 119 or 120 seconds with the default bound of 60), it writes, and the other site pulls the write, so that
    /// the receipt is judged on either side of the bound; then the clock is set back.
    /// </summary>
    private void SkewNearTheBoundReachingAReceipt()
    {
        var site = Site();
        var seconds = Pick(new long[] { 59, 60, 61, 119, 120 });
        Settle();
        Add(new ClockChangeStep(_next, site, "Jump", seconds, false, 0));
        var label = new CreateLabelStep(_next, site, Sym("l"), "skew " + _next.ToString(CultureInfo.InvariantCulture));
        Add(label);
        Add(new PullStep(_next, Other(site), site, "Everything", [], 0, 0L, null, false, null));
        Add(new ClockChangeStep(_next, site, "Jump", -seconds, false, 0));
        Settle();
    }

    /// <summary>
    /// R3 of the review, X-3: retention runs once the minimum age has passed for one deleted page, while a second
    /// page is delete-conflicted (deleted at one site while the other wrote a revision) and a third was deleted
    /// just before the run, so is young.
    /// </summary>
    private void RetentionMeetingYoungAndConflictedDeletes()
    {
        var site = Site();
        var aged = ShapePage(site);
        var conflicted = ShapePage(site);
        var young = ShapePage(site);
        Settle();
        Add(new DeleteStep(_next, site, aged.Sym));
        Link(false);
        Add(new DeleteStep(_next, site, conflicted.Sym));
        var revision = new AddRevisionStep(_next, Other(site), Sym("r"), conflicted.Sym, conflicted.RevisionSym, [], false, "kept " + _next.ToString(CultureInfo.InvariantCulture));
        Add(revision);
        _revisions[conflicted.Sym].Add(revision.Sym);
        Link(true);
        Settle();
        Add(new ClockChangeStep(_next, null, "Elapse", 91 * 86400, false, 0));
        Settle();
        Add(new DeleteStep(_next, Chance(2) ? site : Other(site), young.Sym));
        Settle();
        Add(new RunJobStep(_next, site, SiteJob.Retention));
        Add(new RunJobStep(_next, Other(site), SiteJob.Retention));
        Settle();
    }

    /// <summary>
    /// R3 of the review, X-8: a user's conversations with messages a month apart, and the user's conversations
    /// expunged for a period whose first day is drawn across the range a history spans.
    /// </summary>
    private void ConversationsExpungedByPeriod()
    {
        var site = Site();
        if (_users.Count == 0)
        {
            var created = new CreatePrincipalStep(_next, site, Sym("u"), "LocalUser", "Pat", null);
            Add(created);
            _users.Add(created.Sym);
        }

        var user = Pick(_users);
        for (var i = 0; i < 2; i++)
        {
            var conversation = new CreateConversationStep(_next, site, Sym("c"), ConversationKind.General, user);
            Add(conversation);
            _conversations.Add((conversation.Sym, user));
            var message = new AddMessageStep(_next, site, Sym("x"), conversation.Sym, MessageRole.User, "dated " + _next.ToString(CultureInfo.InvariantCulture), [], [], null, user);
            Add(message);
            _messages.Add(message.Sym);
            if (i == 0)
            {
                Add(new ClockChangeStep(_next, null, "Elapse", 30 * 86400, false, 0));
            }
        }

        Settle();
        var request = new ExpungeConversationsOfStep(_next, Other(site), user, null, N(400), null);
        Add(request);
        _conversationRequests.Add(request.Id);
        Settle();
    }

    private Step? DrawMoreShape()
    {
        if (!_derivedSetUp)
        {
            SetUpDerived();
            return null;
        }

        switch (N(12))
        {
            case 11:
                SkewNearTheBoundReachingAReceipt();
                break;
            case 10:
                RetentionMeetingYoungAndConflictedDeletes();
                break;
            case 9:
                ConversationsExpungedByPeriod();
                break;
            case 8:
                CounterAtItsLargest();
                break;
            case 7:
                RevisionWaitingOnAnUnknownPurge();
                break;
            case 0:
                SetBeforeItsGenerationAtARestore();
                break;
            case 1:
                SetOfTheWinningTextAtARestore();
                break;
            case 2:
                SetForChunksNoSiteCanSupply(keptWaiting: false);
                break;
            case 3:
                SetForChunksNoSiteCanSupply(keptWaiting: true);
                break;
            case 4:
                ChangeWaitingOnAnUnknownPurge();
                break;
            case 5:
                RedactionArrivingBeforeItsExpunge();
                break;
            default:
                ExpungeStoppedByAFence();
                break;
        }

        return null;
    }

    /// <summary>
    /// D-9, D-10 (the alert WaitingForUnknownPurge): a message drawing on a page arrives before the page, and
    /// the page's purge arrives at a build that cannot read it, so the message waits for an entity a purge
    /// buffered as unknown names; then the build is brought back and the sites settle. (Round eight's shape
    /// for this alert sent the purge alone, with no change waiting on it, so it raised none.)
    /// </summary>
    private void ChangeWaitingOnAnUnknownPurge()
    {
        var origin = Site();
        var receiver = Other(origin);
        Add(new SetBuildStep(_next, receiver, "Unknown:Page.Purge"));
        var page = ShapePage(origin);
        var conversation = new CreateConversationStep(_next, origin, Sym("c"), ConversationKind.General, null);
        Add(conversation);
        _conversations.Add((conversation.Sym, null));
        var message = new AddMessageStep(_next, origin, Sym("x"), conversation.Sym, MessageRole.User, "draws " + _next.ToString(CultureInfo.InvariantCulture),
            [page.RevisionSym + "|" + page.Sym], [], null, null);
        Add(message);
        var expunge = new ExpungeStep(_next, origin, [page.Sym]);
        Add(expunge);
        Add(new PullStep(_next, receiver, origin, "InOrder", [ChangeOf(conversation), ChangeOf(message), ChangeOf(expunge)], 0, 0, null, false, null));
        Add(new SetBuildStep(_next, receiver, "Current"));
        Settle();
    }

    /// <summary>
    /// T-3, T-5 (the alert LogicalCounterExhausted, round eleven): a peer forges a copy of a page's creation
    /// whose HLC carries the largest logical counter (the receiver holds the original: the fuzzer forges only
    /// such changes); the receiver writes in the same millisecond, then once the millisecond has passed.
    /// </summary>
    private void CounterAtItsLargest()
    {
        var origin = Site();
        var receiver = Other(origin);
        var page = ShapePage(origin);
        Add(new PullStep(_next, receiver, origin, "Through", [ChangeOf(page)], 0, 0, null, false, null));
        Add(new ForgeStep(_next, receiver, ChangeOf(page), "MaximalCounter"));
        ShapePage(receiver);
        Add(new ClockChangeStep(_next, null, "Elapse", 1, false, 0));
        ShapePage(receiver);
        Settle();
    }

    /// <summary>
    /// D-9, D-10 (the alert WaitingForUnknownPurge, round ten): a revision of a page waits at the receiver for
    /// the page, which the receiver does not hold, and the page's purge arrives at a build that cannot read it;
    /// the bound passes. A pull delivers a change with all of its stream before it, so the revision is written
    /// in another stream than the page: the origin is restored (a new incarnation) between the two. A message
    /// will not do: what it draws on or cites is not among its dependencies, so it waits on nothing (round
    /// nine's shape, and round ten's first, which cited a generation).
    /// </summary>
    private void RevisionWaitingOnAnUnknownPurge()
    {
        var origin = Site();
        var receiver = Other(origin);
        Add(new SetBuildStep(_next, receiver, "Unknown:Page.Purge"));
        var page = ShapePage(origin);
        var backup = Sym("b");
        Add(new TakeBackupStep(_next, origin, backup));
        _backups.Add(backup);
        Add(new RestoreBackupStep(_next, backup, true, false, true, false, null));
        var revision = new AddRevisionStep(_next, origin, Sym("r"), page.Sym, page.RevisionSym, [], true, "after the restore " + _next.ToString(CultureInfo.InvariantCulture));
        Add(revision);
        _revisions[page.Sym].Add(revision.Sym);
        Add(new PullStep(_next, receiver, origin, "InOrder", [ChangeOf(revision)], 0, 0, null, false, null));
        var expunge = new ExpungeStep(_next, origin, [page.Sym]);
        Add(expunge);
        Add(new PullStep(_next, receiver, origin, "InOrder", [ChangeOf(expunge)], 0, 0, null, false, null));
        Add(new ClockChangeStep(_next, null, "Elapse", 31 * 86400, false, 0));
        Add(new SetBuildStep(_next, receiver, "Current"));
        Settle();
    }

    /// <summary>
    /// D-10, X-7 (the alert RedactionWithoutExpunge): a message redacted at its origin by the expunge of the
    /// page it drew on reaches the other site, redacted, before the expunge does, and the bound passes.
    /// </summary>
    private void RedactionArrivingBeforeItsExpunge()
    {
        var origin = Site();
        var receiver = Other(origin);
        var page = ShapePage(origin);
        var conversation = new CreateConversationStep(_next, origin, Sym("c"), ConversationKind.General, null);
        Add(conversation);
        _conversations.Add((conversation.Sym, null));
        Settle();
        var message = new AddMessageStep(_next, origin, Sym("x"), conversation.Sym, MessageRole.User, "draws " + _next.ToString(CultureInfo.InvariantCulture),
            [page.RevisionSym + "|" + page.Sym], [], null, null);
        Add(message);
        Add(new ExpungeStep(_next, origin, [page.Sym]));
        Add(new PullStep(_next, receiver, origin, "InOrder", [ChangeOf(message)], 0, 0, null, false, null));
        Add(new ClockChangeStep(_next, null, "Elapse", 31 * 86400, false, 0));
        Settle();
    }

    /// <summary>
    /// D-4 step 9, then 6 (the frozen case C-035): a restored site replays its peer's set of a generation
    /// before its own generation, which its backup predates; the set waits for the generation and is
    /// applied when it arrives.
    /// </summary>
    private void SetBeforeItsGenerationAtARestore()
    {
        var site = Site();
        var page = ShapePage(site);
        Settle();
        var backup = Sym("b");
        Add(new TakeBackupStep(_next, site, backup));
        _backups.Add(backup);
        var generation = ShapeGeneration(site, page, 1, ActiveConfiguration(), ["chunk one", "chunk two"]);
        Settle();
        var set = ShapeEmbeddings(Other(site), page, generation);
        Settle();
        Add(new RestoreBackupStep(_next, backup, Rejoin: true, Stop: true, Replace: true, Degraded: false, OffsetSeconds: null));
        _instances[site == "A" ? 0 : 1]++;
        Add(new PullStep(_next, site, Other(site), "InOrder", [ChangeOf(set), ChangeOf(generation)], 0, 0, null, false, null));
        Add(new CompleteRestoreStep(_next, site));
        Settle();
    }

    /// <summary>
    /// D-4 step 9, not 7 (C-035): the generation published at both sites with differing text while cut
    /// off; the origin's text wins, the other site embeds it; the origin, restored, replays the other
    /// site's stream: its row of the other text comes first, and the set of the origin's text waits until
    /// the origin's own generation replaces that row.
    /// </summary>
    private void SetOfTheWinningTextAtARestore()
    {
        var origin = Site();
        var other = Other(origin);
        var page = ShapePage(origin);
        Settle();
        var backup = Sym("b");
        Add(new TakeBackupStep(_next, origin, backup));
        _backups.Add(backup);
        Link(false);
        ShapeGeneration(other, page, 1, ActiveConfiguration(), ["chunk why"]);
        Add(new ClockChangeStep(_next, null, "Elapse", 1, false, 0));
        var own = ShapeGeneration(origin, page, 1, ActiveConfiguration(), ["chunk ex"]);
        Link(true);
        Settle();
        var set = ShapeEmbeddings(other, page, own);
        Settle();
        Add(new RestoreBackupStep(_next, backup, Rejoin: true, Stop: true, Replace: true, Degraded: false, OffsetSeconds: null));
        _instances[origin == "A" ? 0 : 1]++;
        Add(new PullStep(_next, origin, other, "InOrder", [ChangeOf(set), ChangeOf(own)], 0, 0, null, false, null));
        Add(new CompleteRestoreStep(_next, origin));
        Settle();
    }

    /// <summary>
    /// D-4 step 9, then 8 (C-106): a set for a generation whose chunks no site can supply waits; both sites
    /// derive another text (the alert NoChunksWithRecordedHash); a newer generation replaces it, and the set
    /// is discarded at step 8.
    /// </summary>
    /// <remarks>
    /// With <paramref name="keptWaiting"/>, the set is left waiting past the minimum age, acknowledged, and the
    /// sites prune (K-1, D-4: the alert RowKeptForEmbeddingSet), before the newer generation ends the wait.
    /// </remarks>
    private void SetForChunksNoSiteCanSupply(bool keptWaiting)
    {
        var origin = Site();
        var other = Other(origin);
        var page = ShapePage(origin);
        Settle();
        var generation = ShapeGeneration(origin, page, 1, ActiveConfiguration(), ["chunk ex"]);
        Settle();
        var set = ShapeEmbeddings(other, page, generation);
        Link(false);
        var atOrigin = new AddRevisionStep(_next, origin, Sym("r"), page.Sym, page.RevisionSym, [], true, "at the origin " + _next.ToString(CultureInfo.InvariantCulture));
        Add(atOrigin);
        var atOther = new AddRevisionStep(_next, other, Sym("r"), page.Sym, page.RevisionSym, [], true, "at the other " + _next.ToString(CultureInfo.InvariantCulture));
        Add(atOther);
        Add(new RunJobStep(_next, other, SiteJob.EmbeddingReconciler));
        Add(new ClockChangeStep(_next, null, "Elapse", 91 * 86400, false, 0));
        Add(new RunJobStep(_next, origin, SiteJob.ChunkCollection));
        Add(new RunJobStep(_next, other, SiteJob.ChunkCollection));
        Add(new ExpungeStep(_next, origin, [atOrigin.Sym]));
        Add(new ExpungeStep(_next, other, [atOther.Sym]));
        Link(true);
        Add(new PullStep(_next, origin, other, "Through", [ChangeOf(set)], 0, 0, null, false, null));
        Settle();
        if (keptWaiting)
        {
            Add(new ClockChangeStep(_next, null, "Elapse", 91 * 86400, false, 0));
            Settle();
            Add(new RunJobStep(_next, origin, SiteJob.ChangeLogPruning));
            Add(new RunJobStep(_next, other, SiteJob.ChangeLogPruning));
        }

        ShapeGeneration(origin, page, 1, ActiveConfiguration(), ["chunk zed"]);
        ShapeGeneration(other, page, 1, ActiveConfiguration(), ["chunk double"]);
        Settle();
        ShapeGeneration(origin, page, 2, ActiveConfiguration(), ["chunk three"]);
        Settle();
    }

    /// <summary>
    /// X-7: an expunge of a project at a stale instance, raced against the exchange that tells it it is
    /// retired (I-8), so that it fences itself between two purges; then the expunge issued again at the
    /// site's current instance.
    /// </summary>
    private void ExpungeStoppedByAFence()
    {
        var site = Site();
        var project = ShapeProject(site);
        ShapePage(site, project);
        ShapePage(site, project);
        ShapePage(site, project);
        Settle();
        var backup = Sym("b");
        Add(new TakeBackupStep(_next, site, backup));
        _backups.Add(backup);
        Add(new RestoreBackupStep(_next, backup, Rejoin: true, Stop: false, Replace: false, Degraded: true, OffsetSeconds: null));
        var index = site == "A" ? 0 : 1;
        _instances[index]++;
        var stale = site + "#" + (_instances[index] - 1).ToString(CultureInfo.InvariantCulture);
        Add(new PullStep(_next, Other(site), site, "Everything", [], 0, 0, null, false, null));
        var id = _next;
        var pull = new PullStep(id, stale, Other(site), "Everything", [], 0, 0, null, false, null);
        var expunge = new ExpungeStep(id + 1, stale, [project]);
        Add(new RaceStep(id + 2, pull, expunge, 1 + N(2), N(1000)));
        Add(new ExpungeStep(_next, site, [project]));
        Settle();
    }

    // ---- Gone back and registered again (P1A-0) ---------------------------------------------------
    //
    // Drawn only for seeds from FirstSeedThatGoesBack up. Each shape is built from the same steps as everything else; what
    // happens to the instance put back (whether it loses something its peer received, whether it is found, by whom) is the
    // worlds' to decide, the generator only makes it likely.

    private Step? DrawGoneBack()
    {
        if (_projects.Count == 0)
        {
            return null;
        }

        switch (N(10))
        {
            case 0 or 1 or 2:
                PutBackAfterThePeerReceived();
                break;
            case 3:
                PutBackLosingNothing();
                break;
            case 4:
                SeededThenPutBack();
                break;
            case 5 or 6:
                RegisteredAgainAfterPurges();
                break;
            case 7:
                // A backup now, for a put back later: the state between is what it loses, whatever it is.
                BackupOf(AnyInstance());
                break;
            default:
                // A put back of any backup drawn so far: an older one, one of an instance since restored, replaced or
                // isolated, one taken before a jump, a reboot or a pruning.
                if (_backups.Count == 0)
                {
                    return null;
                }

                return new PutBackStep(_next, Pick(_backups));
        }

        return null;
    }

    private string BackupOf(string site)
    {
        var backup = Sym("b");
        Add(new TakeBackupStep(_next, site, backup));
        _backups.Add(backup);
        var name = site.Split('#')[0];
        (_backupsOf.TryGetValue(name, out var list) ? list : _backupsOf[name] = []).Add(backup);
        return backup;
    }

    private void GoneBackWrite(string site)
    {
        if (Chance(3))
        {
            var label = new CreateLabelStep(_next, site, Sym("l"), "after " + _next.ToString(CultureInfo.InvariantCulture));
            Add(label);
            _labels.Add(label.Sym);
            return;
        }

        var project = Pick(_projects);
        var page = new CreatePageStep(_next, site, Sym("g"), Sym("r"), project, null, "put back " + _next.ToString(CultureInfo.InvariantCulture));
        Add(page);
        _pages.Add((page.Sym, project));
        _revisions[page.Sym] = [page.RevisionSym];
    }

    /// <summary>The exchange after a put back, in a direction drawn: the instance as puller, as responder, or both in a settle.</summary>
    private void ExchangeAfterPutBack(string site)
    {
        switch (N(4))
        {
            case 0:
                Add(new PullStep(_next, site, Other(site), "Everything", [], 0, 0, null, false, null));
                break;
            case 1:
                Add(new PullStep(_next, Other(site), site, "Everything", [], 0, 0, null, false, null));
                break;
            case 2:
                Add(new PullStep(_next, Chance(2) ? site : Other(site), Chance(2) ? Other(site) : site, "Handshake", [], 0, 0, null, false, null));
                break;
            default:
                Settle();
                break;
        }
    }

    /// <summary>
    /// The site that has gone back replaced as an operator would: a restore of one of its backups (an older one, maybe from
    /// before the put back), rejoining and replacing, or a seed exported at its peer.
    /// </summary>
    private void ReplaceAfterGoingBack(string site)
    {
        var name = site.Split('#')[0];
        var index = name == "A" ? 0 : 1;
        if (Chance(2) && _backupsOf.TryGetValue(name, out var backups))
        {
            Add(new RestoreBackupStep(_next, Pick(backups), Rejoin: !Chance(4), Stop: Chance(3), Replace: true, Degraded: Chance(2), OffsetSeconds: null));
        }
        else
        {
            var seed = Sym("e");
            Add(new ExportSeedStep(_next, Other(name), seed));
            _seeds.Add(seed);
            Add(new SeedSiteStep(_next, seed, name, Chance(3), null));
        }

        _instances[index]++;
        Add(new PullStep(_next, name, Other(name), "Everything", [], 0, 0, null, false, null));
        Add(new CompleteRestoreStep(_next, name));
    }

    /// <summary>
    /// A backup, writes its peer receives, then the instance put back to the backup, so that it gives again sequences its
    /// peer holds other changes at; now and then it writes again before the next exchange, a clock jumps or the machine
    /// reboots first; the exchange is drawn; and now and then the site is replaced afterwards.
    /// </summary>
    private void PutBackAfterThePeerReceived()
    {
        var site = Chance(5) && _instances[0] + _instances[1] > 2 ? AnyInstance() : Site();
        var backup = BackupOf(site);
        GoneBackWrite(site);
        if (Chance(2))
        {
            GoneBackWrite(site);
        }

        if (Chance(3))
        {
            Add(new PullStep(_next, Other(site), site, "Everything", [], 0, 0, null, false, null));
        }
        else
        {
            Settle();
        }

        if (Chance(4))
        {
            Add(Chance(2)
                ? new ClockChangeStep(_next, site, "Jump", Pick(new long[] { 90, 3600, -3600 }), false, 0)
                : new ClockChangeStep(_next, site, "Reboot", 0, Chance(2), Pick(new long[] { 0, 90 })));
        }

        Add(new PutBackStep(_next, backup));
        if (Chance(2))
        {
            GoneBackWrite(site);
            if (Chance(2))
            {
                GoneBackWrite(site);
            }
        }

        ExchangeAfterPutBack(site);
        if (Chance(2))
        {
            ReplaceAfterGoingBack(site);
        }
    }

    /// <summary>
    /// A put back that loses nothing its peer holds of its own stream: to a backup with nothing written since, or with only
    /// changes received from the peer since, which it receives again.
    /// </summary>
    private void PutBackLosingNothing()
    {
        var site = Site();
        var backup = BackupOf(site);
        if (Chance(2))
        {
            GoneBackWrite(Other(site));
            Settle();
        }

        Add(new PutBackStep(_next, backup));
        ExchangeAfterPutBack(site);
    }

    /// <summary>
    /// A seed exported at an instance and loaded at its peer, so that the peer's starting cursors name the changes the
    /// exporter holds (I-10, decision 96); then the exporter is put back to a backup from before, and writes past the seed.
    /// </summary>
    private void SeededThenPutBack()
    {
        var site = Site();
        var backup = BackupOf(site);
        GoneBackWrite(site);
        var seed = Sym("e");
        Add(new ExportSeedStep(_next, site, seed));
        _seeds.Add(seed);
        var stop = Chance(3);
        Add(new SeedSiteStep(_next, seed, Other(site), stop, null));
        _instances[Other(site) == "A" ? 0 : 1]++;
        if (stop)
        {
            Add(new PullStep(_next, Other(site), site, "Everything", [], 0, 0, null, false, null));
            Add(new CompleteRestoreStep(_next, Other(site)));
        }

        Add(new PutBackStep(_next, backup));
        GoneBackWrite(site);
        GoneBackWrite(site);
        ExchangeAfterPutBack(site);
    }

    /// <summary>
    /// K-4: a peer deregistered; an entity deleted, the minimum age passed, and retention run, so that it purges with no
    /// peer to wait for; now and then an expunge besides, which counts for nothing; then the peer registered again with no
    /// number, with one drawn (the exact one, one above or one below), and with the exact one, or now and then left to the
    /// convergence point.
    /// </summary>
    private void RegisteredAgainAfterPurges()
    {
        var site = Site();
        var peer = Other(site);
        Add(new ConfigurePeerStep(_next, site, peer, PeerAction.Deregister));
        var project = Pick(_projects);
        var page = new CreatePageStep(_next, site, Sym("g"), Sym("r"), project, null, "purged by retention " + _next.ToString(CultureInfo.InvariantCulture));
        Add(page);
        _pages.Add((page.Sym, project));
        _revisions[page.Sym] = [page.RevisionSym];
        Add(new DeleteStep(_next, site, page.Sym));
        if (Chance(3) && _pages.Count > 1)
        {
            Add(new ExpungeStep(_next, site, [Pick(_pages).Page]));
        }

        Add(new ClockChangeStep(_next, null, "Elapse", 91 * 86400, false, 0));
        Add(new RunJobStep(_next, site, SiteJob.Retention));
        if (Chance(3))
        {
            Add(new RunJobStep(_next, site, SiteJob.ChangeLogPruning));
        }

        Add(new RegisterPeerStep(_next, site, peer, "None"));
        Add(new RegisterPeerStep(_next, site, peer, Pick(new[] { "Exact", "High", "Low" })));
        if (Chance(3))
        {
            // Now and then left deregistered, for the convergence point to register as an operator would, with the number.
            return;
        }

        Add(new RegisterPeerStep(_next, site, peer, "Exact"));
        if (Chance(2))
        {
            Settle();
        }
    }

    // ---- Registered again past what was pruned (decision 122, part A) ------------------------------
    //
    // Drawn only for seeds from FirstSeedThatPrunesAndRegisters up.

    /// <summary>
    /// K-1, K-4, I-10: a site deregisters its peer and prunes what the peer may lack, and registers it again with the number, now and then with one beside it first. In half of them the site was
    /// put back before, with a change its peer has received given up, so that its log start alone may tell of it; what it writes before and after the deregistration moves its log start past the
    /// sequence the peer has received, or leaves it there. Now and then a restore comes between, whose loaded rows hold the pruned stream as a retired one.
    /// </summary>
    private Step? DrawPrunedPeers()
    {
        if (_projects.Count == 0)
        {
            return null;
        }

        var site = Site();
        var peer = Other(site);
        if (Chance(2))
        {
            Settle();
            var backup = BackupOf(site);
            GoneBackWrite(site);
            if (Chance(2))
            {
                GoneBackWrite(site);
            }

            Add(new PullStep(_next, peer, site, "Everything", [], 0, 0, null, false, null));
            Add(new PutBackStep(_next, backup));
        }

        if (Chance(4))
        {
            GoneBackWrite(site);
        }

        Add(new ConfigurePeerStep(_next, site, peer, PeerAction.Deregister));
        if (Chance(3))
        {
            GoneBackWrite(site);
        }

        Add(new ClockChangeStep(_next, null, "Elapse", 91 * 86400, false, 0));
        if (Chance(4))
        {
            Add(new RunJobStep(_next, site, SiteJob.Retention));
        }

        Add(new RunJobStep(_next, site, SiteJob.ChangeLogPruning));
        if (Chance(4))
        {
            var pruned = BackupOf(site);
            Add(new RestoreBackupStep(_next, pruned, Rejoin: true, Stop: false, Replace: true, Degraded: Chance(2), OffsetSeconds: null));
            _instances[site == "A" ? 0 : 1]++;
        }

        if (Chance(2))
        {
            Add(new RegisterPeerStep(_next, site, peer, "None") { PrunedOff = Pick(new long[] { -1, 1, 7 }) });
        }

        if (Chance(4))
        {
            // Now and then left deregistered, for the convergence point to register as an operator would, with the number.
            return null;
        }

        Add(new RegisterPeerStep(_next, site, peer, "None"));
        Add(new RegisterPeerStep(_next, site, peer, "Exact"));
        ExchangeAfterPutBack(site);
        if (Chance(3))
        {
            ReplaceAfterGoingBack(site);
        }

        return null;
    }

    // ---- The fields of P1A-1 --------------------------------------------------------------------
    //
    // Two ways: shapes of their own, drawn as a family, and the same fields given to the steps every other family
    // draws, from a stream of its own once the history is drawn, so that they move nothing else in it.

    /// <summary>Names of P-10, few, so that they meet, and in both cases of their letters, which are one name.</summary>
    private static readonly string[] Names = ["pat", "Pat", "sam.k", "SAM.K", "a_b-1"];

    /// <summary>What a person writes about a version or a revision: something, or a blank, which is nothing (decision 123).</summary>
    private static readonly string[] Lines = ["what changed", "", "  ", "\t\n", "\u00a0", " kept as given ", "two\r\nlines", "caf\u00e9 \ud834\udd1e"];

    /// <summary>Media types as a client gives them, which are kept as given (decision 115). None is blank until the model follows decision 134 (a blank one is not given).</summary>
    private static readonly string[] MediaTypes = ["text/plain", "Text/Plain; charset=utf-8", "application/pdf", "application/octet-stream"];

    private static string FileContent(int kind, int id) => kind switch
    {
        0 => string.Empty,
        1 => "the same bytes",
        2 => "caf\u00e9 \ud834\udd1e " + id.ToString(CultureInfo.InvariantCulture),
        _ => new string('x', 3000 + id),
    };

    private string? AnyLine() => Chance(2) ? null : Pick(Lines);

    private Step? DrawSliceFields()
    {
        if (_projects.Count == 0)
        {
            return null;
        }

        switch (N(6))
        {
            case 0 or 1:
                OneNameAtTwoSites();
                break;
            case 2:
                OneCredentialNamedAtTwoSites();
                break;
            case 3:
                NameHeldHere();
                break;
            case 4:
                FilesDescribed();
                break;
            default:
                TextsOfChunks();
                break;
        }

        return null;
    }

    private string NamedUser(string site)
    {
        var user = new CreatePrincipalStep(_next, site, Sym("u"), "LocalUser", Chance(2) ? "Pat" : "Sam", null);
        Add(user);
        _users.Add(user.Sym);
        return user.Sym;
    }

    private void Name(string site, string user, string name, bool alone = true) =>
        Add(new SetCredentialStep(_next, site, user, alone ? null : "pw" + _next.ToString(CultureInfo.InvariantCulture), null, null, null) { SignInName = name });

    /// <summary>
    /// P-10: one name given to two people at two sites apart, which stands on both credentials once they exchange; then what a
    /// site writes of it: the name of its own again, a third person given it, one of the two cleared, and the cleared one given it back.
    /// </summary>
    private void OneNameAtTwoSites()
    {
        var site = Site();
        var first = NamedUser(site);
        var second = NamedUser(Chance(2) ? site : Other(site));
        Settle();
        var name = Pick(Names);
        Name(site, first, name, Chance(2));
        if (Chance(3))
        {
            Add(new ClockChangeStep(_next, null, "Elapse", 60, false, 0));
        }

        Name(Other(site), second, Chance(2) ? name : name.ToUpperInvariant(), Chance(2));
        Settle();
        var at = Site();
        var one = Chance(2) ? first : second;
        for (var i = 1 + N(3); i > 0; i--)
        {
            switch (N(5))
            {
                case 0:
                    Name(at, one, name);
                    break;
                case 1:
                    Name(at, NamedUser(at), name);
                    break;
                case 2:
                    Add(new SetCredentialStep(_next, at, one, null, false, null, null));
                    break;
                default:
                    Name(at, one, string.Empty);
                    Name(Chance(2) ? at : Other(at), one, name);
                    break;
            }
        }

        if (Chance(2))
        {
            Settle();
        }
    }

    /// <summary>R-2, decision 123: one credential's name written at two sites apart, a clearing over no name among the writes, which must not take the other's away.</summary>
    private void OneCredentialNamedAtTwoSites()
    {
        var site = Site();
        var user = NamedUser(site);
        if (Chance(2))
        {
            Name(site, user, Pick(Names));
        }

        Settle();
        Name(site, user, Chance(2) ? string.Empty : Pick(Names));
        if (Chance(2))
        {
            Name(site, user, Pick(Names));
        }

        Name(Other(site), user, Chance(2) ? string.Empty : Pick(Names), Chance(2));
        Settle();
    }

    /// <summary>P-10: a name another credential here holds, in either case, refused with whatever is written beside it; a text that is no name, refused; then the holder cleared or disabled and the name given again.</summary>
    private void NameHeldHere()
    {
        var site = Site();
        var holder = NamedUser(site);
        var other = NamedUser(site);
        var name = Pick(Names);
        Name(site, holder, name);
        Name(site, other, name.ToUpperInvariant(), Chance(2));
        if (Chance(3))
        {
            Name(site, other, Pick(new[] { "not a name", "0f8fad5b-d9cb-469f-a165-70867728950e", new string('n', 65), "caf\u00e9" }));
        }

        if (Chance(2))
        {
            Name(site, holder, string.Empty);
        }
        else
        {
            Add(new SetCredentialStep(_next, site, holder, null, false, null, null));
        }

        Name(site, other, name);
    }

    /// <summary>
    /// Decisions 115 and 123: a document and a page whose first and later versions are described and typed or not, at both sites,
    /// two files of the same bytes and one of none; and now and then a version or the page expunged, which takes its line away.
    /// </summary>
    private void FilesDescribed()
    {
        var site = Site();
        var document = new CreateDocumentStep(_next, site, Sym("d"), Sym("v"), Pick(_projects), FileContent(N(4), _next)) { Line = AnyLine(), MediaType = Chance(2) ? Pick(MediaTypes) : null };
        Add(document);
        _documents.Add((document.Sym, document.Project));
        _revisions[document.Sym] = [document.VersionSym];
        var page = ShapePage(site, document.Project);
        Add(new AddAttachmentStep(_next, site, Sym("t"), page.Sym, FileContent(N(4), _next)) { MediaType = Chance(2) ? Pick(MediaTypes) : null });
        _attachments.Add((Last<AddAttachmentStep>().Sym, page.Sym));
        Settle();
        foreach (var at in new[] { site, Other(site) })
        {
            Add(new AddRevisionStep(_next, at, Sym("r"), document.Sym, document.VersionSym, [], true, FileContent(N(4), _next)) { Line = AnyLine(), MediaType = Chance(2) ? Pick(MediaTypes) : null });
            _revisions[document.Sym].Add(Last<AddRevisionStep>().Sym);
            Add(new AddRevisionStep(_next, at, Sym("r"), page.Sym, page.RevisionSym, [], true, "edit " + _next.ToString(CultureInfo.InvariantCulture)) { Line = AnyLine() });
            _revisions[page.Sym].Add(Last<AddRevisionStep>().Sym);
        }

        if (Chance(2))
        {
            Settle();
        }

        if (Chance(3))
        {
            Add(new ExpungeStep(_next, Site(), [Chance(3) ? page.Sym : _revisions[Chance(2) ? document.Sym : page.Sym][^1]]));
        }
    }

    /// <summary>
    /// G-3, decision 109: one generation derived at two sites from texts that look alike and are not the same (another line end,
    /// another form of one letter, an empty chunk more), or that are the same; the hash tells them apart by their bytes and lengths.
    /// </summary>
    private void TextsOfChunks()
    {
        if (!_derivedSetUp)
        {
            SetUpDerived();
        }

        var site = Site();
        var page = ShapePage(site);
        Settle();
        string[][] texts = [["caf\u00e9\nnext"], ["cafe\u0301\nnext"], ["caf\u00e9\r\nnext"], ["caf\u00e9\nnext", ""], ["caf\u00e9", "\nnext"]];
        var chosen = Pick(texts);
        ShapeGeneration(site, page, 1, ActiveConfiguration(), chosen);
        ShapeGeneration(Other(site), page, 1, ActiveConfiguration(), Chance(3) ? chosen : Pick(texts));
        Settle();
    }

    /// <summary>
    /// The history with the fields given to its steps where they name none: a line, a media type, other bytes, a name, and the
    /// texts of chunks, where one text becomes one other text throughout, so that what the history publishes twice stays the same.
    /// </summary>
    private List<Step> WithFields(List<Step> steps)
    {
        var random = new SeededRandom(SeededRandom.Derive(Seed, "fuzz slice fields"));
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        string? Of(string[] values, int inN) => random.Next(inN) == 0 ? values[random.Next(values.Length)] : null;
        string Bytes(string content, int id) => random.Next(3) == 0 ? FileContent(random.Next(4), id) : content;
        string TextOf(string text)
        {
            if (!texts.TryGetValue(text, out var given))
            {
                given = random.Next(6) switch
                {
                    0 => text + "\r\nand a line",
                    1 => text + " caf\u00e9 \ud834\udd1e",
                    2 => new string(' ', 900) + text,
                    _ => text,
                };
                texts.Add(text, given);
            }

            return given;
        }

        Step With(Step step) => step switch
        {
            CreateDocumentStep { Line: null, MediaType: null } s => s with { Line = Of(Lines, 2), MediaType = Of(MediaTypes, 2), Content = Bytes(s.Content, s.Id) },
            AddRevisionStep { Line: null, MediaType: null } s when s.Target.StartsWith('d') => s with { Line = Of(Lines, 2), MediaType = Of(MediaTypes, 2), Content = Bytes(s.Content, s.Id) },
            AddRevisionStep { Line: null, MediaType: null } s => s with { Line = Of(Lines, 2) },
            AddAttachmentStep { MediaType: null } s => s with { MediaType = Of(MediaTypes, 2), Content = Bytes(s.Content, s.Id) },
            SetCredentialStep { SignInName: null } s => s with { SignInName = random.Next(5) == 0 ? string.Empty : Of(Names, 2) },
            PublishGenerationStep s => s with { Chunks = [.. s.Chunks.Select(TextOf)] },
            RaceStep s => s with { First = With(s.First), Second = With(s.Second) },
            _ => step,
        };

        return [.. steps.Select(With)];
    }

    // ---- Exchange -------------------------------------------------------------------------------

    /// <summary>A change of a row of user history (R-5): a revision, a version, a message, an audit event.</summary>
    private string? HistoryChange()
    {
        var writers = _steps.Where(s => s is AddRevisionStep or AddMessageStep or WriteAuditEventStep).ToList();
        return writers.Count == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"c{Pick(writers).Id}.0");
    }

    private string AnyChange()
    {
        var writers = _steps.Where(s => s is not (PullStep or SettleStep or ClockChangeStep or LinkStep or ConvergeStep or RaceStep or TakeBackupStep
            or RestoreBackupStep or ExportSeedStep or SeedSiteStep or StopInstanceStep or StartInstanceStep or RunJobStep or SetBuildStep
            or CompleteRestoreStep or EnableReplicationStep or ForgeStep or PutBackStep)).ToList();
        return writers.Count == 0 ? "c1.0" : string.Create(CultureInfo.InvariantCulture, $"c{Pick(writers).Id}.{(Chance(3) ? 1 : 0)}");
    }

    private Step? DrawExchange()
    {
        if (Chance(10) && _projects.Count > 0)
        {
            DependencyFirst();
            return null;
        }

        var id = _next;
        var puller = AnyInstance();
        var responder = Chance(4) ? Other(puller) + (_instances[puller.StartsWith('A') ? 1 : 0] > 1 && Chance(2) ? "#1" : string.Empty) : Other(puller);
        switch (N(15))
        {
            case 0 or 1 or 2:
                return new PullStep(id, puller, responder, "Everything", [], 0, 0, null, false, null);
            case 4:
                return new PullStep(id, puller, responder, "Everything", [], 0, 0, 1 + N(3), Chance(3), Chance(6) ? 1 + N(2) : null);
            case 5:
                return new PullStep(id, puller, responder, "Handshake", [], 0, 0, null, false, null);
            case 6:
                return new PullStep(id, puller, responder, "Through", [AnyChange()], 0, 0, null, false, null);
            case 7:
                return new PullStep(id, puller, responder, "InOrder", [AnyChange(), AnyChange()], 0, 0, null, false, null);
            case 8:
                return new PullStep(id, puller, responder, "Batch", [AnyChange()], 1 + N(3), 0, null, false, null);
            case 9:
                return new PullStep(id, puller, responder, "RandomOrder", [], 0, N(1000), 1 + N(3), false, null);
            case 10 or 11:
                return new SettleStep(id, 20);
            case 12:
                return new LinkStep(id, puller, responder, Chance(2));
            case 13:
                // A late change first: another stream's change in front of whatever it may depend on (D-1, D-5).
                return new PullStep(id, puller, responder, "InOrder", [AnyChange(), AnyChange(), AnyChange()], 0, 0, null, false, null);
            default:
                var forgery = Pick(new[] { "Reused", "Other", "Second", "Extra" });
                return (forgery == "Second" ? HistoryChange() : AnyChange()) is { } original ? new ForgeStep(id, puller, original, forgery) : null;
        }
    }

    // ---- Races ----------------------------------------------------------------------------------

    private Step? DrawRace()
    {
        var id = _next;
        Step? first = N(3) switch
        {
            0 => DrawContent(),
            1 => DrawConversation(),
            _ => DrawExchange() is PullStep pull ? pull : null,
        };
        if (first is null)
        {
            return null;
        }

        _next = id + 1;
        var second = DrawPurge();
        if (second is null)
        {
            _next = id;
            return null;
        }

        _next = id + 2;
        return new RaceStep(id + 2, first, second, 1 + N(2), N(1000));
    }
}
