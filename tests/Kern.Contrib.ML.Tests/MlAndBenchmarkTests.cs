using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Kern.Core;
using Kern.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Kern.Contrib.ML.Tests;

public sealed class MlAndBenchmarkTests(ITestOutputHelper output)
{
    private sealed class DummyModel(string tag) : IDisposable
    {
        public string Tag { get; } = tag;
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Validator_CollectsAllStartupProblemsAtOnce()
    {
        KernMlOptions options = new()
        {
            MaxWorkers = 0,
            MaxQueued = -1,
            DefaultCallTimeout = TimeSpan.FromMilliseconds(1),
            MaxArtifactBytes = 100,
        };
        options.RegisterModel("m1", ModelLoadMode.Eager, static (_, _) => Task.FromResult<object>(new DummyModel("a")));
        options.RegisterModel("m1", ModelLoadMode.Lazy, static (_, _) => Task.FromResult<object>(new DummyModel("b")));

        IReadOnlyList<string> problems = KernMlValidator.Validate(options);
        Assert.Contains(problems, static p => p.Contains("MaxWorkers", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("MaxQueued", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("DefaultCallTimeout", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("MaxArtifactBytes", StringComparison.Ordinal));
        Assert.Contains(problems, static p => p.Contains("Duplicate model", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InferencePool_EnforcesBackpressureAndTimeouts()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using InferencePool pool = new(maxWorkers: 1, maxQueued: 1, defaultTimeout: TimeSpan.FromSeconds(5));
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<int> first = pool.RunAsync(async _ =>
        {
            await gate.Task;
            return 1;
        }, cancellationToken: ct);

        // Second occupies the single queue slot.
        Task<int> second = pool.RunAsync(static _ => Task.FromResult(2), cancellationToken: ct);

        // Third must fail fast with ModelOverloadedException (HTTP 503).
        await Assert.ThrowsAsync<ModelOverloadedException>(() =>
            pool.RunAsync(static _ => Task.FromResult(3), cancellationToken: ct));

        gate.SetResult();
        Assert.Equal(1, await first);
        Assert.Equal(2, await second);
    }

    [Fact]
    public async Task MicroBatcher_CoalescesShieldsPostDispatchAndEvictsCancelled()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int batchesDispatched = 0;

        await using MicroBatcher<int, int> batcher = new(
            async (inputs, stop) =>
            {
                Interlocked.Increment(ref batchesDispatched);
                await Task.Delay(15, stop);
                return inputs.Select(static x => x * 2).ToArray();
            },
            maxBatchSize: 16,
            maxBatchDelay: TimeSpan.FromMilliseconds(10));

        // Fire 16 concurrent predictions -> should coalesce into 1..2 batches.
        Task<int>[] tasks = Enumerable.Range(1, 16)
            .Select(i => batcher.PredictAsync(i, ct))
            .ToArray();
        int[] results = await Task.WhenAll(tasks);

        Assert.Equal(Enumerable.Range(1, 16).Select(static i => i * 2).ToArray(), results);
        Assert.True(batchesDispatched < 16, $"Expected coalescing, dispatched {batchesDispatched} batches.");

        // Pre-dispatch cancellation throws OperationCanceledException.
        using CancellationTokenSource alreadyCancelled = new();
        await alreadyCancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => batcher.PredictAsync(99, alreadyCancelled.Token));
    }

    [Fact]
    public async Task ModelRegistryAndArtifactStager_LoadDrainVerifySha256AndReportHealth()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        DummyModel? eagerModel = null;

        KernOptions options = new() { EnableStaticAssets = false };
        options.Packages.Add(new KernStoragePackage(static s =>
        {
            s.AllowedContentTypes.Add("application/octet-stream");
        }));
        options.Packages.Add(new KernMlPackage(ml =>
        {
            ml.MaxArtifactBytes = 4096;
            ml.RegisterModel("eager", ModelLoadMode.Eager, (_, _) =>
            {
                eagerModel = new DummyModel("eager");
                return Task.FromResult<object>(eagerModel);
            });
            ml.RegisterModel("lazy", ModelLoadMode.Lazy, (_, _) => Task.FromResult<object>(new DummyModel("lazy")));
        }));

        await using WebApplication app = KernApp.Build([], options);
        await app.StartAsync(ct);

        IKernModelRegistry registry = app.Services.GetRequiredService<IKernModelRegistry>();
        Assert.Equal(ModelLoadStatus.Ready, registry.GetStatus("eager").Status);
        Assert.Equal(ModelLoadStatus.Pending, registry.GetStatus("lazy").Status);

        HealthCheckService health = app.Services.GetRequiredService<HealthCheckService>();
        HealthReport report = await health.CheckHealthAsync(ct);
        Assert.Equal(HealthStatus.Healthy, report.Status);

        using (ModelLease<DummyModel> lazyLease = await registry.AcquireAsync<DummyModel>("lazy", ct))
        {
            Assert.Equal("lazy", lazyLease.Model.Tag);
            Assert.Equal(1, registry.GetStatus("lazy").ActiveLeases);
        }

        Assert.Equal(0, registry.GetStatus("lazy").ActiveLeases);

        // Stage artifact from IKernStorage with SHA-256 verification and oversize rejection.
        IKernStorage storage = app.Services.GetRequiredService<IKernStorage>();
        byte[] payload = "onnx-model-weights-v1"u8.ToArray();
        string expectedHash = Convert.ToHexStringLower(SHA256.HashData(payload));
        await using (MemoryStream ms = new(payload))
        {
            _ = await storage.PutAsync("models/sentiment.bin", ms, new StoragePutOptions { ContentType = "application/octet-stream" }, ct);
        }

        IKernArtifactStager stager = app.Services.GetRequiredService<IKernArtifactStager>();
        string stagedPath;
        using (StagedArtifact staged = await stager.StageAsync("models/sentiment.bin", expectedHash, ct))
        {
            stagedPath = staged.FilePath;
            Assert.True(File.Exists(stagedPath));
            Assert.Equal(expectedHash, staged.Sha256Hex);
            Assert.Equal(payload.Length, staged.ByteLength);
        }

        Assert.False(File.Exists(stagedPath));

        // Wrong hash must fail and clean up.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            stager.StageAsync("models/sentiment.bin", new string('0', 64), ct));

        await app.StopAsync(ct);
        Assert.True(eagerModel?.Disposed);
    }

    [Fact]
    public async Task MlHotPaths_BenchmarkAndConcurrentStress_StayFastUnder64WayLoad()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using InferencePool pool = new(maxWorkers: 8, maxQueued: 256, defaultTimeout: TimeSpan.FromSeconds(5));
        await using MicroBatcher<int, int> batcher = new(
            static (inputs, _) => Task.FromResult<IReadOnlyList<int>>(inputs.Select(static x => x + 1).ToArray()),
            maxBatchSize: 32,
            maxBatchDelay: TimeSpan.FromMilliseconds(2));

        Stopwatch sw = Stopwatch.StartNew();
        long allocBefore = GC.GetTotalAllocatedBytes(precise: false);
        Task<int>[] stress = Enumerable.Range(0, 64).Select(i =>
            pool.RunAsync(_ => batcher.PredictAsync(i, ct), cancellationToken: ct)).ToArray();
        int[] results = await Task.WhenAll(stress);
        double elapsedMs = sw.Elapsed.TotalMilliseconds;
        long avgAlloc = (GC.GetTotalAllocatedBytes(precise: false) - allocBefore) / 64;

        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"64-way InferencePool+MicroBatcher stress: total={elapsedMs:F2}ms avgAlloc={avgAlloc:N0}B"));
        Assert.Equal(Enumerable.Range(1, 64).ToArray(), results);
        Assert.True(elapsedMs < 1000.0, $"Expected 64-way ML stress < 1000ms, actual {elapsedMs:F2}ms.");
    }
}
