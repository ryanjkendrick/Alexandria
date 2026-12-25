using System.Data.Common;

namespace Alexandria.Simulation.Hosting;

/// <summary>
/// The failure of a transaction that a test puts in an instance's way (<see cref="Interruption.Failure"/>), thrown by
/// <see cref="IInterleaving.Yield"/>. A host lets the product meet it as a failure of its store at that place, whatever
/// the product does there: end the exchange, or answer what it had committed.
/// </summary>
public sealed class StoreFailedException(SiteRef site) : DbException($"The store of {site} fails here: a test put the failure in its way.");

/// <summary>
/// The instance is to stop (<see cref="Interruption.Stop"/>): thrown by <see cref="IInterleaving.Yield"/>, and by
/// every later one until the action has ended. The engine discards whatever the action still returns, and then stops the
/// host in the ordinary way (<see cref="ISiteHost.Stop"/>), whose own transaction may begin: it stores the running-time
/// counter.
/// </summary>
public sealed class InstanceStoppedException(SiteRef site) : Exception($"{site} has stopped between two transactions: a test stopped it.");
