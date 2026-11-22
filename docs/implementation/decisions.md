# Decision Log

Decisions taken while building: dependencies, mechanisms, rule changes, escalations, scope.
Design decisions of lasting weight are still recorded as decision records under
[architecture/decisions/](../architecture/decisions/README.md); this log is the running record.

| No. | Date | Decision | Why |
|-----|------|----------|-----|
| 1 | 2026-11-22 | The implementation plan is approved by the owner with its five recommended defaults: a standing approval for the named phase 0 downloads; the recorded adversarial review is the pull-request review; browser tests are automated; builds before the first release are disposable; an outside review at each gate. | Owner's decision |
| 2 | 2026-11-22 | Every case has an identifier and one or more phases. C-018, C-086, C-113 and C-114 cannot be shown before the blob collector exists, so rules D-6 and K-5 are implemented and tested in phase 1A. | A gate can only be held to what its phase builds |
| 3 | 2026-11-22 | The rule version stays at 1 until the first release, whatever changes the rules need meanwhile. | No site exists that computed anything under an earlier text |
| 4 | 2026-11-22 | The solution file is `Alexandria.slnx`. | It is the format the .NET 11 SDK creates by default |
| 5 | 2026-11-22 | Three projects are added to the layout: `Alexandria.Inference.Contracts` (named in the overview's text but not in its tree), and the test-side libraries `Alexandria.Simulation` and `Alexandria.Testing`. | The harness and the rule catalogue are used by more than one test project |
| 6 | 2026-11-22 | Tests use xUnit version 3 on the VSTest host (`xunit.v3`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`), and FsCheck for generated histories. Exact versions are fixed by P0-1 and listed here when it merges. | All are on the dependency list already; version 3 is the maintained line |
| 7 | 2026-11-22 | PostgreSQL tests read their connection string from the environment variable `ALEXANDRIA_TEST_POSTGRES` and are skipped, visibly, when it is absent. No test starts a database. | Hosted Windows runners cannot run Linux containers; one mechanism serves CI, WSL and the development machine |
| 9 | 2026-11-22 | Amends 6. Tests reference `xunit.v3.mtp-off`, not `xunit.v3`. Versions fixed by P0-1: `xunit.v3.mtp-off` 4.0.3, `xunit.runner.visualstudio` 4.0.1, `Microsoft.NET.Test.Sdk` 18.12.0, `FsCheck` 3.6.0, `Microsoft.EntityFrameworkCore.Sqlite` 11.0.0, `Npgsql.EntityFrameworkCore.PostgreSQL` 11.0.0. | `xunit.v3` 4.0.3 brings the newer test platform, which `dotnet test` on this SDK refuses to run on the VSTest host, and which brings a telemetry extension and its client library. The variant without it runs on VSTest as decision 6 intended and adds neither |
| 10 | 2026-11-22 | CI runs on the images `ubuntu-24.04` and `windows-2025`. PostgreSQL in tests is major version 19, the official image at digest `sha256:bb6e70add742cd868fb62cb3b2f67d1dd2bdd2b65a521e778420748753687c60`. Actions: `actions/checkout` 7.0.1, `actions/setup-dotnet` 6.1.0, `actions/upload-artifact` 7.0.2, each pinned by commit. | The newest stable release of each on the day; the hashes were read from GitHub twice, by the agent and by the lead |
| 8 | 2026-11-22 | The owner's rules for what may be written in this repository are given to each agent by the lead and checked by the lead before every merge, with a check kept outside the repository. | They are the owner's instructions to contributors, not part of the product |
