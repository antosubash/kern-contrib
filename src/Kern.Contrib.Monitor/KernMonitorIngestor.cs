using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;

namespace Kern.Contrib.Monitor;

public interface IKernMonitorIngestor
{
    long DroppedCount { get; }

    void Enqueue(MonitorEntry entry);

    Task FlushAsync(CancellationToken cancellationToken = default);
}

public sealed class KernMonitorIngestor : BackgroundService, IKernMonitorIngestor
{
    private readonly IMonitorStore _store;
    private readonly KernMonitorOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Channel<MonitorEntry> _channel;
    private ActivityListener? _activityListener;
    private long _droppedCount;

    public KernMonitorIngestor(IMonitorStore store, KernMonitorOptions options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _store = store;
        _options = options;
        _timeProvider = timeProvider;

        _channel = Channel.CreateBounded<MonitorEntry>(new BoundedChannelOptions(options.BufferCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        }, _ => Interlocked.Increment(ref _droppedCount));
    }

    public long DroppedCount => Interlocked.Read(ref _droppedCount);

    public void Enqueue(MonitorEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _ = _channel.Writer.TryWrite(entry);
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        List<MonitorEntry> batch = [];
        while (_channel.Reader.TryRead(out MonitorEntry? item))
        {
            batch.Add(item);
            if (batch.Count >= 256)
            {
                await _store.WriteBatchAsync(batch, cancellationToken);
                batch.Clear();
            }
        }

        if (batch.Count > 0)
        {
            await _store.WriteBatchAsync(batch, cancellationToken);
        }
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (_options.CaptureActivities)
        {
            _activityListener = new ActivityListener
            {
                ShouldListenTo = static source => source.Name.StartsWith("Kern.", StringComparison.Ordinal),
                Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStopped = OnActivityStopped,
            };
            ActivitySource.AddActivityListener(_activityListener);
        }

        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(_options.FlushInterval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await FlushAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown.
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _activityListener?.Dispose();
        _activityListener = null;
        await base.StopAsync(cancellationToken);
        await FlushAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _activityListener?.Dispose();
        _activityListener = null;
        base.Dispose();
    }

    private void OnActivityStopped(Activity activity)
    {
        string traceId = activity.TraceId == default ? "none" : activity.TraceId.ToString();
        string outcome = activity.Status == ActivityStatusCode.Error ? "error" : "ok";
        Enqueue(new MonitorEntry(
            Guid.CreateVersion7(),
            traceId,
            activity.Source.Name,
            activity.DisplayName,
            outcome,
            null,
            activity.Duration.TotalMilliseconds,
            activity.Status == ActivityStatusCode.Error ? "ActivityError" : null,
            _timeProvider.GetUtcNow()));
    }
}
