using EzPocket.Models;
using EzPocket.Services;

namespace EzPocket;

public partial class FirmwarePage : ContentPage
{
    private readonly PocketSelectionService selection;
    private readonly FirmwareUpdateService firmware;
    private readonly PocketHealthService health;
    private readonly IAppDiagnostics diagnostics;
    private FirmwareUpdatePreview? preview;
    private bool isApplying;

    public FirmwarePage()
    {
        InitializeComponent();
        selection = IPlatformApplication.Current?.Services.GetService<PocketSelectionService>() ?? new PocketSelectionService();
        firmware = IPlatformApplication.Current?.Services.GetService<FirmwareUpdateService>() ?? new FirmwareUpdateService();
        health = IPlatformApplication.Current?.Services.GetService<PocketHealthService>() ?? new PocketHealthService();
        diagnostics = IPlatformApplication.Current?.Services.GetService<IAppDiagnostics>() ?? NullAppDiagnostics.Instance;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        PocketDrive? pocket = selection.SelectedPocket;
        TargetName.Text = pocket is null ? "No Pocket selected" : pocket.Name;
        TargetPath.Text = pocket?.RootPath ?? "Return to the dashboard and select a Pocket first.";
        PrepareButton.IsEnabled = pocket is not null;
    }

    protected override void OnDisappearing()
    {
        if (!isApplying && preview is not null) firmware.Cleanup(preview);
        base.OnDisappearing();
    }

    private async void OnPrepareClicked(object? sender, EventArgs e)
    {
        PocketDrive? pocket = selection.SelectedPocket;
        if (pocket is null) return;
        if (preview is not null) firmware.Cleanup(preview);
        preview = null;
        PrepareButton.IsEnabled = false;
        ApplyButton.IsVisible = false;
        PreviewCard.IsVisible = false;
        PreparingIndicator.IsVisible = true;
        PreparingIndicator.IsRunning = true;
        FirmwareStatus.Text = "Downloading and verifying the latest official Pocket firmware\u2026";
        try
        {
            preview = await Task.Run(() => firmware.PrepareAsync(pocket));
            ReleaseTitle.Text = $"Pocket firmware {preview.Release.Version}";
            ReleaseDetail.Text = $"{preview.FileName} \u00B7 {preview.SizeLabel} \u00B7 will be placed at the SD-card root";
            ChecksumDetail.Text = $"Verified against Analogue's MD5: {preview.Release.Md5}";
            ReplacementDetail.Text = preview.ExistingFirmwareFiles.Count switch
            {
                0 => "No existing Pocket firmware file will be replaced.",
                1 => $"{preview.ExistingFirmwareFiles[0]} will be backed up and replaced.",
                _ => $"{preview.ExistingFirmwareFiles.Count} existing Pocket firmware files will be backed up and replaced."
            };
            PreviewCard.IsVisible = true;
            ApplyButton.IsVisible = true;
            FirmwareStatus.Text = "Review the staged firmware, then choose to place it on the selected target.";
        }
        catch (InvalidOperationException exception)
        {
            FirmwareStatus.Text = exception.Message;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        {
            FirmwareStatus.Text = $"Could not prepare firmware: {exception.Message}";
        }
        finally
        {
            PreparingIndicator.IsRunning = false;
            PreparingIndicator.IsVisible = false;
            PrepareButton.IsEnabled = true;
        }
    }

    private async void OnApplyClicked(object? sender, EventArgs e)
    {
        if (isApplying || preview is null) return;
        PocketDrive? pocket = selection.SelectedPocket;
        if (pocket is null || !string.Equals(pocket.RootPath, preview.PocketPath, StringComparison.OrdinalIgnoreCase) || !health.Inspect(pocket).CanWrite)
        {
            FirmwareStatus.Text = "STAGING BLOCKED · The selected target changed or is unavailable. Scan it again and prepare firmware once more.";
            ApplyButton.IsVisible = false;
            return;
        }
        string replacementSummary = preview.ExistingFirmwareFiles.Count == 0
            ? "No existing firmware file will be replaced."
            : $"{preview.ExistingFirmwareFiles.Count} existing firmware file(s) will be backed up and replaced.";
        bool confirmed = await DisplayAlert("Stage Pocket firmware", $"Place firmware {preview.Release.Version} at the root of {preview.PocketPath}? {replacementSummary} This does not update your cores. To update a Pocket afterward, safely eject its storage, power the Pocket off, insert the storage, and power it on.", "Stage firmware", "Cancel");
        if (!confirmed) return;

        FirmwareUpdatePreview activePreview = preview;
        SetApplying(true);
        var progress = new Progress<FirmwareStagingProgress>(update => Dispatcher.Dispatch(() =>
        {
            if (!isApplying) return;
            StagingProgress.Progress = update.Fraction;
            FirmwareStatus.Text = $"{update.Stage} \u00B7 {update.Fraction:P0} \u00B7 Keep the card connected and the app open.";
        }));
        try
        {
            FirmwareUpdateResult result = await Task.Run(() => firmware.ApplyAsync(activePreview, progress: progress));
            FirmwareStatus.Text = result.Message;
            if (result.Succeeded)
            {
                SuccessToast.ShowSuccess(result.Message);
                ApplyButton.IsVisible = false;
                PreviewCard.IsVisible = false;
                preview = null;
            }
        }
        catch (Exception exception)
        {
            diagnostics.Error("FirmwareApplyPageFailed", exception);
            FirmwareStatus.Text = "Could not finish staging firmware. Scan the target and check firmware again before retrying. If this continues, export diagnostics.";
            ApplyButton.IsVisible = false;
        }
        finally
        {
            SetApplying(false);
        }
    }

    private void SetApplying(bool applying)
    {
        isApplying = applying;
        FirmwareNavigation.IsEnabled = !applying;
        PrepareButton.IsEnabled = !applying;
        ApplyButton.IsEnabled = !applying;
        ApplyButton.Text = applying ? "STAGING\u2026" : "STAGE FIRMWARE";
        PreparingIndicator.IsVisible = applying;
        PreparingIndicator.IsRunning = applying;
        StagingProgress.Progress = 0;
        StagingProgress.IsVisible = applying;
        if (applying) FirmwareStatus.Text = "Starting firmware staging\u2026 Keep the card connected and the app open.";
    }

    protected override bool OnBackButtonPressed() => isApplying || base.OnBackButtonPressed();

    private async void OnBackClicked(object? sender, EventArgs e) => await AppNavigation.GoToAsync("..");
}
