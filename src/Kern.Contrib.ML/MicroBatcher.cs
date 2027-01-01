using System.Threading.Channels;

namespace Kern.Contrib.ML;

/// <summary>
/// Dynamic request-coalescing micro-batcher with pre-dispatch cancellation eviction,
/// post-dispatch shielding (one caller's cancellation never aborts a shared batch),
/// per-item exception isolation, and output length verification.
/// </summary>
public sealed class MicroBatcher<TInput, TOutput> : IAsyncDisposable
{
    private readonly Func<IReadOnlyList<TInput>, CancellationToken, Task<IReadOnlyList<TOutput>>> _batchPredictor;
    private readonly int _maxBatchSize;
    private readonly TimeSpan _maxBatchDelay;
    private readonly Channel<BatchItem> _queue;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _loopTask;

    public MicroBatcher(
        Func<IReadOnlyList<TInput>, CancellationToken, Task<IReadOnlyList<TOutput>>> batchPredictor,
        int maxBatchSize = 32,
        TimeSpan? maxBatchDelay = null,
        int maxPending = 2048)
    {
        ArgumentNullException.ThrowIfNull(batchPredictor);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBatchSize, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPending, 1);

        _batchPredictor = batchPredictor;
        _maxBatchSize = maxBatchSize;
        _maxBatchDelay = maxBatchDelay ?? TimeSpan.FromMilliseconds(5);
        _queue = Channel.CreateBounded<BatchItem>(new BoundedChannelOptions(maxPending)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
        _loopTask = Task.Run(ProcessLoopAsync);
    }

    public async Task<TOutput> PredictAsync(TInput input, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TaskCompletionSource<TOutput> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        BatchItem item = new(input, tcs, cancellationToken);

        if (!_queue.Writer.TryWrite(item))
        {
            throw new ModelOverloadedException("MicroBatcher queue is saturated.");
        }

        using CancellationTokenRegistration reg = cancellationToken.Register(
            static state =>
            {
                var (completion, token) = ((TaskCompletionSource<TOutput>, CancellationToken))state!;
                completion.TrySetCanceled(token);
            },
            (tcs, cancellationToken));

        return await tcs.Task;
    }

    private async Task ProcessLoopAsync()
    {
        CancellationToken stop = _shutdown.Token;
        List<BatchItem> batch = new(_maxBatchSize);

        try
        {
            while (await _queue.Reader.WaitToReadAsync(stop))
            {
                batch.Clear();
                while (batch.Count < _maxBatchSize && _queue.Reader.TryRead(out BatchItem? first))
                {
                    if (!first.CallerToken.IsCancellationRequested && !first.Completion.Task.IsCompleted)
                    {
                        batch.Add(first);
                    }
                }

                if (batch.Count == 0)
                {
                    continue;
                }

                if (batch.Count < _maxBatchSize && _maxBatchDelay > TimeSpan.Zero)
                {
                    using CancellationTokenSource delayCts = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    delayCts.CancelAfter(_maxBatchDelay);
                    try
                    {
                        while (batch.Count < _maxBatchSize && await _queue.Reader.WaitToReadAsync(delayCts.Token))
                        {
                            while (batch.Count < _maxBatchSize && _queue.Reader.TryRead(out BatchItem? next))
                            {
                                if (!next.CallerToken.IsCancellationRequested && !next.Completion.Task.IsCompleted)
                                {
                                    batch.Add(next);
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                    {
                        // Batch delay window elapsed; dispatch collected batch.
                    }
                }

                // Pre-dispatch eviction of any callers cancelled while waiting in batch window.
                List<BatchItem> active = batch.Where(static i => !i.CallerToken.IsCancellationRequested && !i.Completion.Task.IsCompleted).ToList();
                if (active.Count == 0)
                {
                    continue;
                }

                await DispatchBatchAsync(active, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Graceful shutdown.
        }
    }

    private async Task DispatchBatchAsync(List<BatchItem> active, CancellationToken hostStop)
    {
        // Post-dispatch shielding: pass hostStop (never an individual caller's CancellationToken).
        TInput[] inputs = active.Select(static i => i.Input).ToArray();
        try
        {
            IReadOnlyList<TOutput> outputs = await _batchPredictor(inputs, hostStop);
            if (outputs.Count != active.Count)
            {
                InvalidOperationException mismatch = new(
                    $"Batch predictor returned {outputs.Count} outputs for {active.Count} inputs.");
                foreach (BatchItem item in active)
                {
                    item.Completion.TrySetException(mismatch);
                }

                return;
            }

            for (int i = 0; i < active.Count; i++)
            {
                active[i].Completion.TrySetResult(outputs[i]);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !hostStop.IsCancellationRequested)
        {
            foreach (BatchItem item in active)
            {
                item.Completion.TrySetException(ex);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        await _shutdown.CancelAsync();
        try
        {
            await _loopTask;
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }

        _shutdown.Dispose();
    }

    private sealed record BatchItem(TInput Input, TaskCompletionSource<TOutput> Completion, CancellationToken CallerToken);
}
