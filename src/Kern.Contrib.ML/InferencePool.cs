using System.Diagnostics;

namespace Kern.Contrib.ML;

public interface IInferencePool
{
    int ActiveWorkers { get; }

    int QueuedCount { get; }

    Task<TResult> RunAsync<TResult>(
        Func<CancellationToken, Task<TResult>> work,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Bounded concurrency inference pool with unified admission backpressure (<c>MaxWorkers + MaxQueued</c>),
/// throwing <see cref="ModelOverloadedException"/> immediately when saturated.
/// </summary>
public sealed class InferencePool : IInferencePool, IDisposable
{
    private static readonly ActivitySource _activitySource = new("Kern.Contrib.ML");
    private readonly SemaphoreSlim _workerSlots;
    private readonly int _maxAdmission;
    private readonly TimeSpan _defaultTimeout;
    private int _admitted;
    private int _active;

    public InferencePool(int maxWorkers, int maxQueued, TimeSpan defaultTimeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxWorkers, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(maxQueued);
        _workerSlots = new SemaphoreSlim(maxWorkers, maxWorkers);
        _maxAdmission = maxWorkers + maxQueued;
        _defaultTimeout = defaultTimeout;
    }

    public int ActiveWorkers => Volatile.Read(ref _active);

    public int QueuedCount => Math.Max(0, Volatile.Read(ref _admitted) - Volatile.Read(ref _active));

    public async Task<TResult> RunAsync<TResult>(
        Func<CancellationToken, Task<TResult>> work,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        cancellationToken.ThrowIfCancellationRequested();

        int current = Interlocked.Increment(ref _admitted);
        if (current > _maxAdmission)
        {
            Interlocked.Decrement(ref _admitted);
            throw new ModelOverloadedException();
        }

        using Activity? activity = _activitySource.StartActivity("ml.inference");
        TimeSpan effectiveTimeout = timeout ?? _defaultTimeout;
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(effectiveTimeout);

        bool acquired = false;
        try
        {
            await _workerSlots.WaitAsync(timeoutCts.Token);
            acquired = true;
            Interlocked.Increment(ref _active);
            return await work(timeoutCts.Token);
        }
        finally
        {
            if (acquired)
            {
                Interlocked.Decrement(ref _active);
                _workerSlots.Release();
            }

            Interlocked.Decrement(ref _admitted);
        }
    }

    public void Dispose()
    {
        _workerSlots.Dispose();
    }
}
