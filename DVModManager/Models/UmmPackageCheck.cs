namespace DVModManager.Models;

public enum UmmPackageProblem
{
    None,
    /// <summary>The file is missing or is not a readable zip.</summary>
    Unreadable,
    /// <summary>No <c>UnityModManager.dll</c>, or one that is not UMM's assembly.</summary>
    NoLoaderAssembly,
    /// <summary>Files UMM installs are missing next to the loader assembly.</summary>
    MissingFiles,
    /// <summary>The loader is older than the minimum Derail Valley needs.</summary>
    TooOld
}

/// <summary>Result of checking a UMM package zip before it is installed.</summary>
/// <param name="Version">Loader version read from <c>UnityModManager.dll</c>, when found.</param>
/// <param name="MissingFiles">Required files not found next to the loader assembly.</param>
public record UmmPackageCheck(UmmPackageProblem Problem, string? Version, IReadOnlyList<string> MissingFiles)
{
    public bool IsValid => Problem == UmmPackageProblem.None;
}
