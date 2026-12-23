# Logging

What the product records, and how a package adds to it. The rule is security.md's "Logs carry
identifiers, not content"; this is how the code holds to it.

## How a package logs

1. Declare the event as a static field of the project's one `...Events` class (the infrastructure's
   is `InfrastructureEvents`): an identifier, a name, a severity and a fixed template with
   `{Name}` parameters. Take the next identifier of the project's range and never reuse one.
   Ranges are a thousand each: infrastructure 2000; a project that begins to log takes the next
   free thousand and adds it here.
2. Take an `IProductLog` in the constructor and call `Write` with the event and one `LogValue` for
   each parameter: an identifier, an enumerated value, a count, a duration, a recorded path or the
   types of a failure. There is no way to make one from a string. If a kind of value is missing,
   add a factory that cannot carry content.
3. Never pass an exception, its message or its stack on. No exception type is declared safe yet.

The composition root gives `LoggerProductLog` (infrastructure), the one place that calls the
framework's logging. No project calls `ILogger`, the console, `Trace`, an `EventSource`, an
`ActivitySource` or a `Meter` itself; an architecture test refuses it. A package that needs traces,
metrics or console output of its own adds it to the one way, or changes the test, in a pull
request of its own, to allow that use and say why.

## A path with a capability

Record `RecordedPath.Of(route, capability)`, with the route declared as a `RecordedRoute` beside
the events: the route's template with the capability replaced by a short identifier. A request
that matched no route is `RecordedPath.Unrouted`. Never record the path as requested.

## The marker test

`tests/Alexandria.Replication.Tests/Product/MarkerTests.cs`. A new content field or entry point is
one line in `Writes`, taking `d.Mark()` for each field. A project that begins to log is named in
`Covered`, after a line in `Writes` drives it.

## What the hosts still owe

The framework's own logs are not written through the one way. The web and inference hosts have no
routes yet; the package that adds them (the content host above all, P1A-11) must keep the
framework's request, HTTP and error logging from recording a path, a query or an exception's
message, and add the host to the marker test. The same holds for giving the database layer a
logger factory, which the store does not do today. The inference host does not reference
`Alexandria.Core`, so it has no way to log until a package decides how it gets one.
