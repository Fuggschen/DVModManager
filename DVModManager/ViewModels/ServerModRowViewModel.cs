using DVModManager.Models;
using DVModManager.Services;

namespace DVModManager.ViewModels;

/// <summary>One required mod of the selected server, with what preparing the join does to it.</summary>
public class ServerModRowViewModel
{
    public ServerModStatus Status { get; }

    public string ModId => Status.ModId;
    public string DisplayName => Status.DisplayName;
    public ServerModState State => Status.State;
    public string Version { get; }
    public string StateText { get; }

    public bool IsReady => State == ServerModState.Ready;
    public bool IsChange => State is ServerModState.OtherVersion or ServerModState.Download;
    public bool IsMissing => State == ServerModState.NoAutoDownload;

    public ServerModRowViewModel(ServerModStatus status, ILocalizationService loc)
    {
        Status = status;
        Version = status.RequiredVersion ?? loc.GetString("server.mod.any_version");
        StateText = status.State switch
        {
            ServerModState.Ready => loc.GetString("server.mod.ready"),
            ServerModState.OtherVersion => loc.GetString("server.mod.other_version", status.InstalledVersion),
            ServerModState.Download => loc.GetString("server.mod.download"),
            _ => loc.GetString("server.mod.no_auto_download")
        };
    }
}
