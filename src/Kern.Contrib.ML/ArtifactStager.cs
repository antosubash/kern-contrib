using System.Security.Cryptography;
using Kern.Storage;

namespace Kern.Contrib.ML;

public sealed class StagedArtifact : IDisposable
{
    private int _disposed;

    internal StagedArtifact(string filePath, string sha256Hex, long byteLength)
    {
        FilePath = filePath;
        Sha256Hex = sha256Hex;
        ByteLength = byteLength;
    }

    public string FilePath { get; }

    public string Sha256Hex { get; }

    public long ByteLength { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0 && File.Exists(FilePath))
        {
            try
            {
                File.Delete(FilePath);
            }
            catch (IOException)
            {
                // Best-effort cleanup of temp artifact.
            }
        }
    }
}

public interface IKernArtifactStager
{
    Task<StagedArtifact> StageAsync(
        string storageKey,
        string? expectedSha256Hex = null,
        CancellationToken cancellationToken = default);
}

public sealed class KernArtifactStager(IKernStorage storage, KernMlOptions options) : IKernArtifactStager
{
    public async Task<StagedArtifact> StageAsync(
        string storageKey,
        string? expectedSha256Hex = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageKey);

        await using StorageObject? obj = await storage.GetAsync(storageKey, cancellationToken);
        if (obj is null)
        {
            throw new FileNotFoundException($"Model artifact '{storageKey}' was not found in storage.");
        }

        string tempPath = Path.Combine(Path.GetTempPath(), $"kern-ml-{Guid.CreateVersion7():N}.bin");
        try
        {
            using IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long totalBytes = 0;

            await using (FileStream fs = new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await obj.Content.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    totalBytes += read;
                    if (totalBytes > options.MaxArtifactBytes)
                    {
                        throw new InvalidOperationException(
                            $"Model artifact '{storageKey}' exceeds MaxArtifactBytes ({options.MaxArtifactBytes}).");
                    }

                    sha.AppendData(buffer, 0, read);
                    await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }

            byte[] actualBytes = sha.GetHashAndReset();
            string actualHex = Convert.ToHexStringLower(actualBytes);
            if (!string.IsNullOrWhiteSpace(expectedSha256Hex))
            {
                byte[] expectedBytes;
                try
                {
                    expectedBytes = Convert.FromHexString(expectedSha256Hex.Trim());
                }
                catch (FormatException ex)
                {
                    throw new InvalidOperationException($"Model artifact '{storageKey}' failed SHA-256 verification.", ex);
                }

                if (expectedBytes.Length != actualBytes.Length ||
                    !CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes))
                {
                    throw new InvalidOperationException($"Model artifact '{storageKey}' failed SHA-256 verification.");
                }
            }

            return new StagedArtifact(tempPath, actualHex, totalBytes);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            throw;
        }
    }
}
