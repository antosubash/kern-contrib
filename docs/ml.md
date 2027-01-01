# Model Serving Spine (`Kern.Contrib.ML`)

`Kern.Contrib.ML` is an official `kern-contrib` zero-ML-runtime-dependency model serving spine for Kern monoliths. Bring your own inference runtime (ONNX Runtime, ML.NET, TorchSharp, or custom predictors) while `Kern.Contrib.ML` provides bounded concurrency, backpressure, dynamic micro-batching, readiness health checks, ref-counted draining, and SHA-256 verified artifact staging from `Kern.Storage`.

## Installation & Wiring

```bash
dotnet add package Kern.Contrib.ML
```

```csharp
using Kern.Contrib.ML;

options.Packages.Add(new KernMlPackage(static ml =>
{
    ml.MaxWorkers = 4;
    ml.MaxQueued = 64;
    ml.RegisterModel("sentiment", ModelLoadMode.Background, async (sp, ct) =>
    {
        IKernArtifactStager stager = sp.GetRequiredService<IKernArtifactStager>();
        using StagedArtifact artifact = await stager.StageAsync("models/sentiment.onnx", expectedSha256, ct);
        return LoadOnnxSession(artifact.FilePath);
    });
}));
```

## Primitives

- **`IInferencePool` (`InferencePool`):** Bounded `MaxWorkers + MaxQueued` admission control throwing `ModelOverloadedException` (HTTP `503`) immediately on saturation, with per-call timeouts and `Kern.Contrib.ML` `ActivitySource` spans.
- **`MicroBatcher<TInput, TOutput>`:** Dynamic request coalescing with pre-dispatch cancellation eviction, post-dispatch shielding, per-item error isolation, and output count verification.
- **`IKernModelRegistry` (`KernModelRegistry` & `FakeModelRegistry`):** `Eager`, `Background`, and `Lazy` load modes, `ModelLease<TModel>` reference-counted draining on host shutdown, and `KernMlHealthCheck` (`kern_ml`).
- **`IKernArtifactStager` (`KernArtifactStager`):** Streaming artifact staging from `IKernStorage` with size caps and constant-time SHA-256 verification.
