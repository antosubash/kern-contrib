# Kern.Contrib.ML

Official `kern-contrib` zero-runtime-dependency ML model serving spine for Kern monoliths. Bring your own inference runtime (ONNX Runtime, ML.NET, TorchSharp, or custom C# predictors) while `Kern.Contrib.ML` handles bounded concurrency, backpressure, dynamic micro-batching, lifecycle/readiness health checks, ref-counted draining, and SHA-256 verified artifact staging from `Kern.Storage`.

## Quick Start

```csharp
using Kern.Contrib.ML;

options.Packages.Add(new KernMlPackage(static ml =>
{
    ml.MaxWorkers = 4;
    ml.MaxQueued = 64;
    ml.RegisterModel("sentiment", ModelLoadMode.Background, async (sp, ct) => await LoadMyModelAsync(ct));
}));
```

See [docs/ml.md](https://github.com/antosubash/kern-contrib/blob/main/docs/ml.md) for full documentation.
