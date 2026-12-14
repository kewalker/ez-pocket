using EzPocket.Models;
using EzPocket.Services;

namespace EzPocket;

public partial class CoreReviewPage : ContentPage
{
    private readonly CoreSelectionService coreSelection;
    private readonly PocketSelectionService pocketSelection;
    private readonly PocketScanner scanner;
    private readonly CoreSyncService coreSync;
    private readonly PocketHealthService health;
    private readonly IAppDiagnostics diagnostics;
    private const string DefaultApplyHint = "Reviewed changes are applied only after this confirmation.";
    private CoreSyncPreview? preview;
    private CancellationTokenSource? prepareCancellation;
    private bool hasPrepared;
    private bool returnsToDashboard;
    private bool isApplying;

    public CoreReviewPage()
    {
        InitializeComponent();
        coreSelection = IPlatformApplication.Current?.Services.GetService<CoreSelectionService>() ?? new CoreSelectionService();
        pocketSelection = IPlatformApplication.Current?.Services.GetService<PocketSelectionService>() ?? new PocketSelectionService();
        scanner = IPlatformApplication.Current?.Services.GetService<PocketScanner>() ?? new PocketScanner();
        coreSync = IPlatformApplication.Current?.Services.GetService<CoreSyncService>() ?? new CoreSyncService();
        health = IPlatformApplication.Current?.Services.GetService<PocketHealthService>() ?? new PocketHealthService();
        diagnostics = IPlatformApplication.Current?.Services.GetService<IAppDiagnostics>() ?? NullAppDiagnostics.Instance;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        string? featuredSetMessage = coreSelection.ConsumeFeaturedSetSelectionMessage();
        returnsToDashboard = featuredSetMessage is not null;
        FeaturedSetSummary.IsVisible = featuredSetMessage is not null;
        if (featuredSetMessage is not null) FeaturedSetSummaryText.Text = featuredSetMessage;
        if (!hasPrepared)
        {
            hasPrepared = true;
            await PrepareAsync();
        }
    }

    protected override void OnDisappearing()
    {
        prepareCancellation?.Cancel();
        if (!isApplying && preview is { } stagedPreview)
            _ = Task.Run(() =>
            {
                try { coreSync.Cleanup(stagedPreview); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            });
        base.OnDisappearing();
    }

    private async void OnPrepareClicked(object? sender, EventArgs e)
    {
        await PrepareAsync();
    }

    private async Task PrepareAsync()
    {
        if (isApplying || prepareCancellation is not null) return;
        var pocket = pocketSelection.SelectedPocket;
        if (pocket is null)
        {
            SyncStatus.Text = "Select a Pocket before preparing a sync.";
            return;
        }
        using var cancellation = new CancellationTokenSource();
        prepareCancellation = cancellation;
        CoreSyncPreview? oldPreview = preview;
        preview = null;
        PrepareButton.IsEnabled = false;
        PrepareButton.IsVisible = false;
        PreparingIndicator.IsVisible = true;
        PreparingIndicator.IsRunning = true;
        PrepareProgress.Progress = 0;
        PrepareProgress.IsVisible = true;
        CancelButton.IsEnabled = true;
        CancelButton.IsVisible = true;
        SyncButton.IsVisible = false;
        SyncButton.IsEnabled = true;
        ChangeList.IsVisible = false;
        ChangeDetails.IsVisible = false;
        OverrideSummary.IsVisible = false;
        SkippedPanel.IsVisible = false;
        ApplyHint.Text = "Nothing is written to the card while changes are prepared.";
        SyncStatus.Text = "Checking which selected cores need a download\u2026";
        var progress = new Progress<CoreSyncPrepareProgress>(update => Dispatcher.Dispatch(() =>
        {
            if (!ReferenceEquals(prepareCancellation, cancellation) || cancellation.IsCancellationRequested) return;
            PrepareProgress.Progress = (double)update.Completed / Math.Max(1, update.Total);
            SyncStatus.Text = update.Completed < update.Total
                ? $"Downloading and checking cores \u00B7 {update.Completed} of {update.Total} done"
                : "Comparing core files with your Pocket\u2026";
        }));
        try
        {
            IReadOnlyList<CoreComparison> selectedCores = coreSelection.SelectedCores;
            IReadOnlyList<CoreComparison> coresToRemove = coreSelection.Cores
                .Where(core => core.IsInstalled && core.IsAvailable && !core.IsSelected)
                .ToArray();
            CoreSyncPreview preparedPreview = await Task.Run(async () =>
            {
                if (oldPreview is not null) coreSync.Cleanup(oldPreview);
                return await coreSync.PrepareAsync(pocket, selectedCores, coresToRemove, cancellation.Token, progress);
            });
            await Dispatcher.DispatchAsync(() => ShowPreview(preparedPreview));
        }
        catch (OperationCanceledException)
        {
            await Dispatcher.DispatchAsync(() =>
            {
                SyncStatus.Text = "Preparing was cancelled. Nothing was changed, and your core selections are kept.";
                PrepareButton.IsVisible = true;
            });
        }
        catch (Exception exception)
        {
            diagnostics.Error("CoreSyncPreparePageFailed", exception);
            await Dispatcher.DispatchAsync(() =>
            {
                SyncStatus.Text = "Could not prepare the sync. Check the target and try again. If this continues, export diagnostics.";
                PrepareButton.IsVisible = true;
            });
        }
        finally
        {
            await Dispatcher.DispatchAsync(() =>
            {
                prepareCancellation = null;
                PrepareButton.IsEnabled = true;
                PreparingIndicator.IsRunning = false;
                PreparingIndicator.IsVisible = false;
                PrepareProgress.IsVisible = false;
                CancelButton.IsVisible = false;
                ApplyHint.Text = DefaultApplyHint;
            });
        }
    }

    private void ShowPreview(CoreSyncPreview prepared)
    {
        preview = prepared;
        SelectedCoreList.ItemsSource = prepared.Cores;
        SelectedCoreSummary.Text = prepared.UpToDateCores.Count == 0
            ? FormatCoreCount(prepared.Cores.Count)
            : $"{FormatCoreCount(prepared.Cores.Count)} \u00B7 {prepared.UpToDateCores.Count} already up to date";
        ChangeList.ItemsSource = prepared.Changes;
        RemovalList.ItemsSource = prepared.Removals;
        OverrideSummaryText.Text = prepared.Overrides.Count == 1
            ? $"1 shared-file override: {prepared.Overrides[0].RelativePath}. {prepared.Overrides[0].Summary}"
            : $"{prepared.Overrides.Count} shared-file overrides will use the first package's version in this plan.";
        OverrideSummary.IsVisible = prepared.Overrides.Count > 0;
        AddSummary.Text = $"{prepared.Cores.Count} core(s) \u00B7 {prepared.AddOrReplaceFileCount} file(s) to add or replace";
        RemoveSummary.Text = $"{prepared.Removals.Count} core(s) \u00B7 {prepared.RemoveFileCount} file(s) to remove";
        ChangeList.IsVisible = prepared.Changes.Count > 0;
        RemovalList.IsVisible = prepared.Removals.Count > 0;
        ChangeDetails.IsVisible = prepared.CanSync;
        SkippedTitle.Text = $"SKIPPED \u00B7 {FormatCoreCount(prepared.Skipped.Count).ToUpperInvariant()} \u00B7 NOTHING ON THE CARD CHANGES FOR THESE";
        SkippedText.Text = string.Join(Environment.NewLine, prepared.Skipped.Select(core => $"{core.FriendlyName} ({core.Identifier}) \u00B7 {core.Reason}"));
        SkippedPanel.IsVisible = prepared.Skipped.Count > 0;
        PrepareButton.IsVisible = prepared.Skipped.Count > 0;
        SyncButton.IsEnabled = prepared.CanSync;
        SyncButton.IsVisible = prepared.CanSync;
        SyncStatus.Text = (prepared.CanSync, prepared.Skipped.Count) switch
        {
            (true, 0) => "Review the planned additions and removals, then apply them.",
            (true, _) => "Some cores were skipped. Everything else is ready to review and apply.",
            (false, 0) => "No changes are planned. Select cores to keep, install, or update; unselect an installed core to remove it.",
            _ => "There is nothing to apply because the remaining cores were skipped."
        };
    }

    private void OnCancelClicked(object? sender, EventArgs e)
    {
        if (prepareCancellation is not { } cancellation) return;
        CancelButton.IsEnabled = false;
        SyncStatus.Text = "Cancelling\u2026";
        cancellation.Cancel();
    }

    private async void OnSyncClicked(object? sender, EventArgs e)
    {
        if (isApplying) return;
        if (preview is not { CanSync: true }) return;
        PocketDrive? pocket = pocketSelection.SelectedPocket;
        if (pocket is null || !string.Equals(pocket.RootPath, preview.PocketPath, StringComparison.OrdinalIgnoreCase) || !health.Inspect(pocket).CanWrite)
        {
            SyncStatus.Text = "SYNC BLOCKED · The selected target changed or is unavailable. Scan it again, then review a new plan.";
            return;
        }
        int coresToAdd = preview.Cores.Count(core => !core.IsInstalled);
        string skippedSummary = preview.Skipped.Count == 0 ? string.Empty : $" {FormatCoreCount(preview.Skipped.Count)} will be skipped.";
        string summary = $"Apply changes on {preview.PocketPath}? {FormatCoreCount(coresToAdd)} will be added and {FormatCoreCount(preview.Removals.Count)} will be removed.{skippedSummary} Existing files affected by updates will be backed up first.";
        bool confirmed = await DisplayAlert("Apply core changes", summary, "Apply", "Cancel");
        if (!confirmed) return;

        SyncButton.IsEnabled = false;
        SyncButton.Text = "APPLYING…";
        isApplying = true;
        PrepareButton.IsEnabled = false;
        ReviewNavigation.IsEnabled = false;
        PreparingIndicator.IsVisible = true;
        PreparingIndicator.IsRunning = true;
        ApplyHint.Text = "Applying changes · Keep the card connected and the app open.";
        SyncStatus.Text = "Starting core changes…";
        CoreSyncPreview activePreview = preview;
        var progress = new Progress<string>(message =>
        {
            if (isApplying) SyncStatus.Text = message;
        });
        try
        {
            CoreSyncResult result = await Task.Run(() => coreSync.ApplyAsync(activePreview, progress: progress));
            if (result.Succeeded)
            {
                SyncStatus.Text = "Changes applied · Refreshing the core inventory…";
                PocketDrive? refreshedPocket = await Task.Run(() => scanner.ScanFolder(activePreview.PocketPath));
                await Dispatcher.DispatchAsync(() =>
                {
                    if (refreshedPocket is not null) pocketSelection.Select(refreshedPocket);
                    if (returnsToDashboard) coreSelection.ReportDashboardSuccess(result.Message);
                    else coreSelection.ReportSuccessfulSync(result.Message);
                });
                await Dispatcher.DispatchAsync(() => AppNavigation.GoToAsync(".."));
                return;
            }
            await Dispatcher.DispatchAsync(() =>
            {
                SyncStatus.Text = result.Message;
                SyncButton.IsEnabled = true;
            });
        }
        catch (Exception exception)
        {
            diagnostics.Error("CoreSyncApplyPageFailed", exception);
            SyncStatus.Text = "Could not finish applying changes. Scan the target and prepare a new review before trying again. If this continues, export diagnostics.";
            SyncButton.IsVisible = false;
            PrepareButton.IsVisible = true;
        }
        finally
        {
            isApplying = false;
            ReviewNavigation.IsEnabled = true;
            PreparingIndicator.IsRunning = false;
            PreparingIndicator.IsVisible = false;
            SyncButton.Text = "APPLY CHANGES";
            PrepareButton.IsEnabled = true;
            ApplyHint.Text = DefaultApplyHint;
        }
    }

    protected override bool OnBackButtonPressed() => isApplying || base.OnBackButtonPressed();

    private async void OnBackClicked(object? sender, EventArgs e)
    {
        await AppNavigation.GoToAsync("..");
    }

    private async void OnManageCoresClicked(object? sender, EventArgs e)
    {
        // A new inventory page starts a fresh selection, so return to the existing one when there is one.
        await AppNavigation.GoToAsync(returnsToDashboard ? "CorePage" : "..");
    }

    private async void OnHomeClicked(object? sender, EventArgs e)
    {
        await AppNavigation.GoToAsync("//MainPage");
    }

    private static string FormatCoreCount(int count) => count == 1 ? "1 core" : $"{count} cores";
}
