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
    /// <summary>
    /// The log of a composition that was given none: it keeps nothing. It refuses what a real log
    /// refuses, so that a wrong number of values does not pass every test that gives no log.
    /// </summary>
    public static IProductLog None { get; } = new Silent();

    private sealed class Silent : IProductLog
    {
        public void Write(ProductEvent what, params LogValue[] values)
        {
            ArgumentNullException.ThrowIfNull(what);
            what.Render(values);
        }
    }
}
