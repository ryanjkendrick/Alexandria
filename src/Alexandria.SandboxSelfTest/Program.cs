using Alexandria.Documents.Extraction;
using Alexandria.SandboxSelfTest;

// The program of the adversarial self-test (ADR-0015). It ships with every installation, beside the product's
// own program, and is started by the self-test alone. It runs with its caller's rights and has none of its
// own; without orders within its limits it does nothing and says nothing.
var time = TimeProvider.System;

// Nothing that it starts or does outlives a minute and a half, whatever becomes of its caller.
using var watchdog = time.CreateTimer(_ => Environment.Exit(99), null, TimeSpan.FromSeconds(90), Timeout.InfiniteTimeSpan);

return Lingering.IsSelectedBy(args, out var milliseconds)
    ? Lingering.Run(args[0], milliseconds, time)
    : ExtractCommand.Run(args, Attacks.All(time));
