namespace Alexandria.Jobs.Extraction;

/// <summary>
/// Lets many hold it at once, or one alone. Who wants it alone waits for those who share it, and nobody new
/// comes in meanwhile.
/// </summary>
internal sealed class SharedExclusiveLock : IDisposable
{
    private readonly SemaphoreSlim _entry = new(1, 1);
    private readonly SemaphoreSlim _empty = new(1, 1);
    private readonly Lock _counting = new();
    private int _sharing;

    public async Task<IDisposable> ShareAsync(CancellationToken cancellationToken)
    {
        await _entry.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool first;
            lock (_counting)
            {
                first = ++_sharing == 1;
            }

            if (first)
            {
                // Free, or about to be: only the last of the others can hold it now, on its way out.
                await _empty.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            _entry.Release();
        }

        return new Hold(Leave);
    }

    public async Task<IDisposable> TakeAloneAsync(CancellationToken cancellationToken)
    {
        await _entry.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _empty.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _entry.Release();
            throw;
        }

        return new Hold(() =>
        {
            _empty.Release();
            _entry.Release();
        });
    }

    public void Dispose()
    {
        _entry.Dispose();
        _empty.Dispose();
    }

    private void Leave()
    {
        bool last;
        lock (_counting)
        {
            last = --_sharing == 0;
        }

        if (last)
        {
            _empty.Release();
        }
    }

    private sealed class Hold(Action release) : IDisposable
    {
        private Action? _release = release;

        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
