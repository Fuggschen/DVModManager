namespace DVModManager.Models;

/// <summary>Where a UMM release comes from.</summary>
public enum UmmSource
{
    /// <summary>UMM's own update feeds and the packages they link.</summary>
    Official,
    /// <summary>A package assembled from UMM's NuGet releases and the files in its GitHub repository.</summary>
    Alternative
}

/// <summary>
/// One Unity Mod Manager release entry: from UMM's self-update feed (one
/// Repository_beta_NN.json per release line), or a version listed on NuGet.
/// </summary>
public class UmmReleaseInfo
{
    public string Version { get; init; } = "";
    /// <summary>Package link for <see cref="UmmSource.Official"/>; empty for NuGet releases.</summary>
    public string DownloadUrl { get; init; } = "";
    public string FeedUrl { get; init; } = "";
    public UmmSource Source { get; init; } = UmmSource.Official;
}
