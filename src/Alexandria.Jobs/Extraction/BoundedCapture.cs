namespace Alexandria.Jobs.Extraction;

/// <summary>Keeps the start of a stream that a child writes, and throws the rest away as it comes.</summary>
public static class BoundedCapture
{
    /// <summary>
    /// Reads <paramref name="stream"/> to its end and returns its first <paramref name="limit"/> bytes. The
    /// rest is read and dropped, so that a child that writes without end meets its time limit and not a full
    /// pipe, and the parent's memory does not grow with what the child writes.
    /// </summary>
    public static async Task<ReadOnlyMemory<byte>> ReadAsync(Stream stream, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        using var kept = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return kept.ToArray();
            }

            kept.Write(buffer, 0, (int)Math.Min(read, limit - kept.Length));
        }
    }
}
