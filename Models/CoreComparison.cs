using System.ComponentModel;

namespace EzPocket.Models;

public sealed record CoreComparison(
    string Identifier,
    string FriendlyName,
    string Category,
    string InstalledVersion,
    string AvailableVersion,
    bool IsInstalled,
    bool IsAvailable,
    string Status,
    string? DownloadUrl = null,
    bool RequiresLicense = false) : INotifyPropertyChanged
{
    private bool isSelected;

    public bool IsSelected
    {
        get => isSelected;
        set
        {
            if (isSelected == value) return;
            isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool HasDownload => Uri.TryCreate(DownloadUrl, UriKind.Absolute, out Uri? url) && url.Scheme == Uri.UriSchemeHttps;

    /// <summary>Explains why this inventory core cannot be downloaded, or null when it can be.</summary>
    public string? DownloadProblem => !IsAvailable ? null
        : RequiresLicense ? "It requires a license file, so ez-pocket cannot install it."
        : !HasDownload ? "The inventory has no download for it."
        : null;

    /// <summary>Installed cores can always be kept; others must be downloadable to be added.</summary>
    public bool CanSelect => IsInstalled || DownloadProblem is null;

    public string StatusLabel => Status switch
    {
        "Update" or "Available" when IsAvailable && RequiresLicense => "License file required",
        "Update" or "Available" when IsAvailable && !HasDownload => "No download available",
        "Update" => "Update available",
        "Installed" => "Installed",
        "Available" => "Available to install",
        _ => "Not in inventory"
    };

    public string VersionLabel => IsInstalled && IsAvailable
        ? $"Installed {InstalledVersion} \u00B7 Latest {AvailableVersion}"
        : AvailableVersion;

    public string CatalogSummary => $"{Category} \u00B7 {VersionLabel}";
}
