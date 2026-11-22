namespace Alexandria.Testing;

/// <summary>Raised when the rules document, the pending list or the gate file cannot be read.</summary>
public sealed class CatalogueException(string message) : Exception(message);
