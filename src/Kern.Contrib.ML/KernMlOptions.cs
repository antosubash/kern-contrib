using System.Collections.ObjectModel;

namespace Kern.Contrib.ML;

public enum ModelLoadMode
{
    Eager,
    Background,
    Lazy,
}

public enum ModelLoadStatus
{
    Pending,
    Loading,
    Ready,
    Failed,
}

public sealed record ModelRegistration(
    string Name,
    ModelLoadMode LoadMode,
    Func<IServiceProvider, CancellationToken, Task<object>> Factory);

public sealed record ModelStatusSnapshot(
    string Name,
    ModelLoadMode LoadMode,
    ModelLoadStatus Status,
    int ActiveLeases,
    string? ErrorType);

public sealed class ModelOverloadedException : InvalidOperationException
{
    public ModelOverloadedException()
        : base("Inference pool is saturated. Retry later.")
    {
    }

    public ModelOverloadedException(string message)
        : base(message)
    {
    }

    public ModelOverloadedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class KernMlOptions
{
    public int MaxWorkers { get; set; } = Math.Max(1, Environment.ProcessorCount);

    public int MaxQueued { get; set; } = 128;

    public TimeSpan DefaultCallTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public long MaxArtifactBytes { get; set; } = 512L * 1024 * 1024;

    public Collection<ModelRegistration> Models { get; } = [];

    public KernMlOptions RegisterModel(
        string name,
        ModelLoadMode loadMode,
        Func<IServiceProvider, CancellationToken, Task<object>> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        Models.Add(new ModelRegistration(name, loadMode, factory));
        return this;
    }
}

public static class KernMlValidator
{
    public static IReadOnlyList<string> Validate(KernMlOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> problems = [];

        if (options.MaxWorkers is < 1 or > 256)
        {
            problems.Add("KernMlOptions.MaxWorkers must be between 1 and 256.");
        }

        if (options.MaxQueued is < 0 or > 100_000)
        {
            problems.Add("KernMlOptions.MaxQueued must be between 0 and 100000.");
        }

        if (options.DefaultCallTimeout < TimeSpan.FromMilliseconds(10) || options.DefaultCallTimeout > TimeSpan.FromMinutes(30))
        {
            problems.Add("KernMlOptions.DefaultCallTimeout must be between 10ms and 30 minutes.");
        }

        if (options.MaxArtifactBytes is < 1024 or > 10L * 1024 * 1024 * 1024)
        {
            problems.Add("KernMlOptions.MaxArtifactBytes must be between 1 KiB and 10 GiB.");
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (ModelRegistration model in options.Models)
        {
            if (string.IsNullOrWhiteSpace(model.Name) || model.Name.Length > 64 || model.Name.Any(char.IsControl))
            {
                problems.Add($"Model name '{model.Name}' is invalid.");
            }
            else if (!seen.Add(model.Name))
            {
                problems.Add($"Duplicate model registration '{model.Name}'.");
            }
        }

        return problems;
    }
}
