using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;

namespace Kern.Contrib.Analytics;

public interface IKernAnalytics
{
    long DroppedCount { get; }

    void TrackEvent(string eventName, string path, string? visitorSeed = null, string? referrerHost = null, int statusCode = 200);

    Task FlushAsync(CancellationToken cancellationToken = default);
}

public sealed class KernAnalyticsIngestor : BackgroundService, IKernAnalytics
{
    private readonly IAnalyticsStore _store;
    private readonly KernAnalyticsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Channel<AnalyticsEvent> _channel;
    private readonly byte[] _ephemeralSalt = RandomNumberGenerator.GetBytes(32);
    private long _droppedCount;

    public KernAnalyticsIngestor(IAnalyticsStore store, KernAnalyticsOptions options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _store = store;
        _options = options;
        _timeProvider = timeProvider;

        _channel = Channel.CreateBounded<AnalyticsEvent>(new BoundedChannelOptions(options.BufferCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        }, _ => Interlocked.Increment(ref _droppedCount));
    }

    public long DroppedCount => Interlocked.Read(ref _droppedCount);

    public void TrackEvent(
        string eventName,
        string path,
        string? visitorSeed = null,
        string? referrerHost = null,
        int statusCode = 200)
    {
        if (string.IsNullOrWhiteSpace(eventName) || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        string cleanPath = StripQueryAndFragment(path);
        string visitorHash = ComputeDailyVisitorHash(visitorSeed ?? "anon", now);

        _ = _channel.Writer.TryWrite(new AnalyticsEvent(
            Guid.CreateVersion7(),
            eventName.Trim(),
            cleanPath,
            referrerHost,
            visitorHash,
            statusCode,
            now));
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        List<AnalyticsEvent> batch = [];
        while (_channel.Reader.TryRead(out AnalyticsEvent? item))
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
        await base.StopAsync(cancellationToken);
        await FlushAsync(cancellationToken);
    }

    private string ComputeDailyVisitorHash(string seed, DateTimeOffset now)
    {
        string dayBucket = now.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        byte[] payload = Encoding.UTF8.GetBytes($"{dayBucket}:{seed}");
        byte[] hash = HMACSHA256.HashData(_ephemeralSalt, payload);
        return Convert.ToHexStringLower(hash)[..24];
    }

    private static string StripQueryAndFragment(string path)
    {
        int cut = path.IndexOfAny(['?', '#']);
        string trimmed = cut >= 0 ? path[..cut] : path;
        return trimmed.Length > 256 ? trimmed[..256] : trimmed;
    }
}
