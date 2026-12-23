namespace Alexandria.Core.Logging;

/// <summary>
/// The one way the product logs. A project takes this in its constructor and writes an event it
/// declares; the adapter to the framework's logging is the infrastructure's.
/// </summary>
public interface IProductLog
{
    void Write(ProductEvent what, params LogValue[] values);
}

public static class ProductLog
{
    /// <summary>The log of a composition that was given none: it keeps nothing.</summary>
    public static IProductLog None { get; } = new Silent();

    private sealed class Silent : IProductLog
    {
        public void Write(ProductEvent what, params LogValue[] values)
        {
        }
    }
}
