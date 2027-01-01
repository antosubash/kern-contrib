using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

namespace Kern.Contrib.ML;

public sealed class ModelLease<TModel> : IDisposable
{
    private Action? _release;

    internal ModelLease(TModel model, Action release)
    {
        Model = model;
        _release = release;
    }

    public TModel Model { get; }

    public void Dispose()
    {
        Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}

public interface IKernModelRegistry
{
    Task<ModelLease<TModel>> AcquireAsync<TModel>(string name, CancellationToken cancellationToken = default)
        where TModel : class;

    ModelStatusSnapshot GetStatus(string name);

    IReadOnlyList<ModelStatusSnapshot> GetAllStatuses();
}

public sealed class KernModelRegistry : IKernModelRegistry, IHostedService, IAsyncDisposable
{
    private readonly IServiceProvider _services;
    private readonly Dictionary<string, ModelEntry> _entries;
    private readonly List<Task> _backgroundTasks = [];

    public KernModelRegistry(IServiceProvider services, KernMlOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        _services = services;
        _entries = options.Models.ToDictionary(
            static m => m.Name,
            static m => new ModelEntry(m),
            StringComparer.Ordinal);
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (ModelEntry entry in _entries.Values)
        {
            if (entry.Registration.LoadMode == ModelLoadMode.Eager)
            {
                await EnsureLoadedAsync(entry, cancellationToken);
            }
            else if (entry.Registration.LoadMode == ModelLoadMode.Background)
            {
                _backgroundTasks.Add(Task.Run(() => WarmUpInBackgroundAsync(entry), cancellationToken));
            }
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Background model warmup records failure state on the model entry for health checks instead of crashing host startup.")]
    private async Task WarmUpInBackgroundAsync(ModelEntry entry)
    {
        try
        {
            await EnsureLoadedAsync(entry, CancellationToken.None);
        }
        catch (Exception)
        {
            // Status and ErrorType are already recorded on entry by EnsureLoadedAsync.
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await Task.WhenAll(_backgroundTasks);

        foreach (ModelEntry entry in _entries.Values)
        {
            await entry.DrainAndDisposeAsync(cancellationToken);
        }
    }

    public async Task<ModelLease<TModel>> AcquireAsync<TModel>(string name, CancellationToken cancellationToken = default)
        where TModel : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!_entries.TryGetValue(name, out ModelEntry? entry))
        {
            throw new KeyNotFoundException($"Model '{name}' is not registered.");
        }

        object instance = await EnsureLoadedAsync(entry, cancellationToken);
        if (instance is not TModel typed)
        {
            throw new InvalidCastException($"Model '{name}' is of type '{instance.GetType().Name}', not '{typeof(TModel).Name}'.");
        }

        entry.IncrementLease();
        return new ModelLease<TModel>(typed, entry.DecrementLease);
    }

    public ModelStatusSnapshot GetStatus(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!_entries.TryGetValue(name, out ModelEntry? entry))
        {
            throw new KeyNotFoundException($"Model '{name}' is not registered.");
        }

        return entry.ToSnapshot();
    }

    public IReadOnlyList<ModelStatusSnapshot> GetAllStatuses()
        => _entries.Values.Select(static e => e.ToSnapshot()).ToList();

    private async Task<object> EnsureLoadedAsync(ModelEntry entry, CancellationToken cancellationToken)
    {
        if (entry.Instance is { } ready)
        {
            return ready;
        }

        await entry.LoadGate.WaitAsync(cancellationToken);
        try
        {
            if (entry.Instance is { } existing)
            {
                return existing;
            }

            entry.Status = ModelLoadStatus.Loading;
            object loaded = await entry.Registration.Factory(_services, cancellationToken);
            entry.Instance = loaded;
            entry.ErrorType = null;
            entry.Status = ModelLoadStatus.Ready;
            return loaded;
        }
        catch (Exception ex)
        {
            entry.ErrorType = ex.GetType().Name;
            entry.Status = ModelLoadStatus.Failed;
            throw;
        }
        finally
        {
            entry.LoadGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (ModelEntry entry in _entries.Values)
        {
            await entry.DrainAndDisposeAsync(CancellationToken.None);
            entry.LoadGate.Dispose();
        }
    }

    private sealed class ModelEntry(ModelRegistration registration)
    {
        private int _activeLeases;
        private TaskCompletionSource? _drainTcs;

        public ModelRegistration Registration { get; } = registration;
        public SemaphoreSlim LoadGate { get; } = new(1, 1);
        public object? Instance { get; set; }
        public ModelLoadStatus Status { get; set; } = ModelLoadStatus.Pending;
        public string? ErrorType { get; set; }

        public void IncrementLease() => Interlocked.Increment(ref _activeLeases);

        public void DecrementLease()
        {
            if (Interlocked.Decrement(ref _activeLeases) == 0)
            {
                Volatile.Read(ref _drainTcs)?.TrySetResult();
            }
        }

        public async Task DrainAndDisposeAsync(CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _activeLeases) > 0)
            {
                TaskCompletionSource tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref _drainTcs, tcs);
                if (Volatile.Read(ref _activeLeases) > 0)
                {
                    await tcs.Task.WaitAsync(cancellationToken);
                }
            }

            object? inst = Instance;
            Instance = null;
            if (inst is IAsyncDisposable asyncDisp)
            {
                await asyncDisp.DisposeAsync();
            }
            else if (inst is IDisposable disp)
            {
                disp.Dispose();
            }
        }

        public ModelStatusSnapshot ToSnapshot() => new(
            Registration.Name,
            Registration.LoadMode,
            Status,
            Volatile.Read(ref _activeLeases),
            ErrorType);
    }
}

public sealed class KernMlHealthCheck(IKernModelRegistry registry) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ModelStatusSnapshot> statuses = registry.GetAllStatuses();
        if (statuses.Any(static s => s.Status == ModelLoadStatus.Failed))
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("One or more ML models failed to load."));
        }

        if (statuses.Any(static s => s.LoadMode != ModelLoadMode.Lazy && s.Status != ModelLoadStatus.Ready))
        {
            return Task.FromResult(HealthCheckResult.Degraded("One or more ML models are still loading."));
        }

        return Task.FromResult(HealthCheckResult.Healthy($"All {statuses.Count} registered ML model(s) ready."));
    }
}

public sealed class FakeModelRegistry : IKernModelRegistry
{
    private readonly Dictionary<string, object> _models = new(StringComparer.Ordinal);

    public FakeModelRegistry Register<TModel>(string name, TModel instance)
        where TModel : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(instance);
        _models[name] = instance;
        return this;
    }

    public Task<ModelLease<TModel>> AcquireAsync<TModel>(string name, CancellationToken cancellationToken = default)
        where TModel : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_models.TryGetValue(name, out object? inst))
        {
            throw new KeyNotFoundException($"Fake model '{name}' is not registered.");
        }

        return Task.FromResult(new ModelLease<TModel>((TModel)inst, static () => { }));
    }

    public ModelStatusSnapshot GetStatus(string name)
        => new(name, ModelLoadMode.Eager, _models.ContainsKey(name) ? ModelLoadStatus.Ready : ModelLoadStatus.Pending, 0, null);

    public IReadOnlyList<ModelStatusSnapshot> GetAllStatuses()
        => _models.Keys.Select(static k => new ModelStatusSnapshot(k, ModelLoadMode.Eager, ModelLoadStatus.Ready, 0, null)).ToList();
}
