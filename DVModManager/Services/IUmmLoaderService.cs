using DVModManager.Models;

namespace DVModManager.Services;

public interface IUmmLoaderService
{
    UmmLoaderStatus GetStatus(string gamePath);
    
    /// <summary>Installs <paramref name="version"/> from <paramref name="source"/>, or its newest release when it is null.</summary>
    Task<bool> InstallAsync(string gamePath, string? version = null, UmmSource source = UmmSource.Official,
        IProgress<double>? progress = null, CancellationToken ct = default);

    Task<bool> InstallFromZipAsync(string zipPath, string gamePath, CancellationToken ct = default);

    /// <summary>Checks whether a zip holds a full UMM package, without installing it.</summary>
    UmmPackageCheck CheckPackage(string zipPath);

    Task<bool> UninstallAsync(string gamePath, CancellationToken ct = default);
}
