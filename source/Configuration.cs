using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Shoko.Abstractions.Config;

namespace Shoko.Plugin.AnilistSync;

/// <summary>Settings of the AniList Sync plugin.</summary>
[Display(Name = "AniList Sync")]
public class PluginSettings : IPluginConfiguration
{
    [Display(Name = "AniList client ID", Description = "From anilist.co, Settings, Developer.")]
    public string ClientId { get; set; } = string.Empty;

    [PasswordPropertyText]
    [Display(Name = "AniList client secret")]
    public string ClientSecret { get; set; } = string.Empty;

    [Display(Name = "Dry run", Description = "Only log what would be sent. Nothing changes on AniList.")]
    [DefaultValue(true)]
    public bool DryRun { get; set; } = true;

    [Display(Name = "Live sync", Description = "Send new watches as they happen.")]
    [DefaultValue(true)]
    public bool LiveSync { get; set; } = true;

    [Display(Name = "Sync every hour", Description = "Run the history sync every hour, without a preview.")]
    [DefaultValue(false)]
    public bool AutoSync { get; set; }

    [Display(Name = "Add unstarted as planning", Description = "The history sync adds anime in your library that you have not started.")]
    [DefaultValue(true)]
    public bool PlanUnstarted { get; set; } = true;

    [Display(Name = "Send scores", Description = "Send your Shoko ratings. The Shoko rating wins over the AniList score.")]
    [DefaultValue(true)]
    public bool SendScores { get; set; } = true;
}

/// <summary>The AniList account connected on the plugin's page. Written by the plugin.</summary>
[Display(Name = "AniList Sync connection")]
public class ConnectionSettings : IConfiguration
{
    [PasswordPropertyText]
    public string AccessToken { get; set; } = string.Empty;

    public DateTime? ExpiresAt { get; set; }

    public string AniListUserName { get; set; } = string.Empty;

    /// <summary>The Shoko user whose watches are sent: the one who connected.</summary>
    public int ShokoUserId { get; set; }

    internal bool IsConnected => AccessToken.Length > 0 && (ExpiresAt is null || ExpiresAt > DateTime.UtcNow);
}
