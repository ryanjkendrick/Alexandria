# Logging

What the product records, and how a package adds to it. The rule is security.md's "Logs carry
identifiers, not content"; this is how the code holds to it.

No host composes the product's log yet: `LoggerProductLog` (infrastructure) is made by tests only,
and `ProductLog.None`, the default, discards every event. The host package that first runs the
store gives it one, and gives the same to the site's service.

## How a package logs

1. Declare the event as a static field of the project's one `...Events` class (the infrastructure's
   is `InfrastructureEvents`, the replication's `ReplicationEvents`): an identifier, a name, a
   severity and a fixed template. A parameter is `{Name}`, a letter followed by letters or digits;
   each name once; no format or alignment. Take the next identifier of the project's range and
   never reuse one. Ranges are a thousand each: infrastructure 2000, replication 3000; a project
   that begins to log takes the next free thousand and adds it here. Construct it in the field's
   initialiser, not in a method or property.
2. Get an `IProductLog` as the project's composition gives it (the store takes it from
   `SiteDatabaseSettings.Log`, a site's service from `SiteEnvironment.Log`) and call `Write` with
   the event and one `LogValue` for each parameter: an identifier, an enumerated value, a count, a
   duration, a recorded path or the types of a failure. A value cannot be made from a string. A template is a string, so that it holds no
   content rests on the architecture test, which refuses a construction outside that initialiser,
   and on review. If a kind of value is missing, add a factory that cannot carry content.
3. Never pass an exception, its message or its stack on. No exception type is declared safe yet.

`LoggerProductLog` is the one place that calls the framework's logging. No project calls `ILogger`,
the console, `Trace`, an `EventSource`, an `ActivitySource` or a `Meter` itself; an architecture
test refuses it. A package that needs traces, metrics or console output of its own adds it to the
one way, or changes the test, in a pull request of its own, to allow that use and say why.

## A path with a capability

Record `RecordedPath.Of(route, capability)`, with the route declared as a `RecordedRoute` beside
the events: the route's template with the capability replaced by a short identifier. A request
that matched no route is `RecordedPath.Unrouted`. Never record the path as requested. The
identifier is safe only for a capability that cannot be guessed, such as a signed token.

## The marker test

`tests/Alexandria.Replication.Tests/Product/MarkerTests.cs`.

- A new content field or entry point is one line in `Writes`, taking `d.Mark()` for each field.
- A project that begins to log moves from `Exempt` to `Covered`, after a line in `Writes` drives
  it. Every event it declares must be raised there, or be listed in `Unraised` with why it cannot.
- A new project under `src` is added to one of the two lists.
- A content field in the data model with no write yet: the package that adds the write adds the
  line. Until then, add the field to the list below.

## Owed to the marker test

Entry points not driven: `Initialise` beyond what making the pair does, `RegisterPeer`,
`DeregisterPeer`, `EnablePeer`, `DismissConversationFlag`, `SetEmbeddingRole`,
`PublishEmbeddings`, `ReceiveOutOfStream`, `OpenPull` and `PullChanges` on their own,
`PullChunkSets` on its own, `EnableReplication`, and the single committer in place of the row lock.

Fields that exist in code and are not marked: a project's `Description` (no write sets it), a
chunk's `Heading` and `Location` (the test publishes bare texts, which have neither), and what only a
peer or a seed can bring rather than a write here.

Fields of the data model with no code yet: a citation's `Location`; a page's `Slug`; ingestion
state's `Error`; an embedding space's `ModelName`; a model profile's `Parameters` and
`EndpointIdentity`; an inference host's `Name` and `Address`; a personal access token's `Name`; a
site's `PublicAddress`; a replication peer's `ReplicationUrl` and `LastError`; and the directory's
user profile fields.

## What the web hosts and the content host owe

The framework's own logging does not go through the one way. The web and inference hosts have no
routes yet. The package that adds the first route (the content host above all, P1A-11), and every
web host, must:

- strip request scopes, or turn the hosting diagnostics category off. ASP.NET opens a scope for
  each request that carries its raw path, and a sink that writes scopes (the Windows Event Log
  provider does, by default on Windows) puts it beside the product's own clean line. The host's
  tests show this with a sink that takes external scopes;
- keep the framework's request, HTTP and error logging and its metric tags and traces from
  recording a path, a query or an exception's message;
- add itself to the marker test.

The same holds for giving the database layer a logger factory, which the store does not do today.
The inference host does not reference `Alexandria.Core`, so it has no way to log until a package
decides how it gets one.
