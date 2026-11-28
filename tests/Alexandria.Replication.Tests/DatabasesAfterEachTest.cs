using Alexandria.Simulation.Hosting;

// Whatever PostgreSQL databases a test was given and did not dispose are given back when it ends,
// however it ended, so that its connections and its admission are the run's again (engine.md,
// "Connections"). Engine/RunAdmissionTests checks that it is in force.
[assembly: ReleaseDatabasesLeftByTest]
