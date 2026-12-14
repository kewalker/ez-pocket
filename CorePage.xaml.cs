using EzPocket.Models;
using EzPocket.Services;
using System.Text.Json;

namespace EzPocket;

public partial class CorePage : ContentPage
{
    private readonly PocketSelectionService selection;
    private readonly CoreInventoryService inventory;
    private readonly CoreSelectionService coreSelection;
    private readonly FeaturedCoreSetService featuredCoreSets;
    private IReadOnlyList<CoreComparison> allCores = [];
    private IReadOnlyList<CoreComparison> visibleCores = [];
    private CancellationTokenSource? refreshCancellation;
    private bool refreshInProgress;
    private string? sortColumn;
    private bool sortAscending = true;
    private bool updatingVisibleSelection;

    internal bool HasPopulatedInventory => !refreshInProgress && visibleCores.Count > 0 && !LoadingState.IsVisible;

    public CorePage()
    {
        InitializeComponent();
#if LINUX
        CoreColumnHeader.IsVisible = false;
        CoreList.ItemTemplate = new DataTemplate(CreateLinuxCoreRow);
#endif
        selection = IPlatformApplication.Current?.Services.GetService<PocketSelectionService>() ?? new PocketSelectionService();
        inventory = IPlatformApplication.Current?.Services.GetService<CoreInventoryService>() ?? new CoreInventoryService();
        coreSelection = IPlatformApplication.Current?.Services.GetService<CoreSelectionService>() ?? new CoreSelectionService();
        coreSelection.BeginManageSession();
        featuredCoreSets = IPlatformApplication.Current?.Services.GetService<FeaturedCoreSetService>() ?? new FeaturedCoreSetService();
    }

#if LINUX
    private View CreateLinuxCoreRow()
    {
        var row = new HorizontalStackLayout
        {
            BackgroundColor = Colors.White,
            Padding = new Thickness(8, 6),
            Margin = new Thickness(0, 0, 0, 1),
            Spacing = 8
        };

        var checkBox = new CheckBox { Color = Color.FromArgb("#151515"), VerticalOptions = LayoutOptions.Center };
        checkBox.SetBinding(CheckBox.IsCheckedProperty, nameof(CoreComparison.IsSelected), BindingMode.TwoWay);
        checkBox.SetBinding(VisualElement.IsEnabledProperty, nameof(CoreComparison.CanSelect));
        checkBox.CheckedChanged += OnCoreSelectionChanged;
        row.Add(checkBox);

        var details = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        var name = new Label { FontSize = 14, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#151515"), LineBreakMode = LineBreakMode.TailTruncation };
        name.SetBinding(Label.TextProperty, nameof(CoreComparison.FriendlyName));
        details.Add(name);
        var identifier = new Label { FontSize = 11, TextColor = Color.FromArgb("#60605C"), LineBreakMode = LineBreakMode.TailTruncation };
        identifier.SetBinding(Label.TextProperty, nameof(CoreComparison.Identifier));
        details.Add(identifier);
        var metadata = new Label { FontSize = 11, TextColor = Color.FromArgb("#60605C"), LineBreakMode = LineBreakMode.TailTruncation };
        metadata.SetBinding(Label.TextProperty, nameof(CoreComparison.CatalogSummary));
        details.Add(metadata);
        var status = new Label { FontSize = 11, TextColor = Color.FromArgb("#151515"), LineBreakMode = LineBreakMode.TailTruncation };
        status.SetBinding(Label.TextProperty, nameof(CoreComparison.StatusLabel));
        details.Add(status);
        var selectionArea = new Grid();
        selectionArea.Add(details);
        var selectionButton = new Button
        {
            Text = string.Empty,
            BackgroundColor = Colors.Transparent,
            BorderWidth = 0,
            Opacity = 0.01,
            Padding = 0,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
            ZIndex = 1
        };
        SemanticProperties.SetDescription(selectionButton, "Toggle core selection");
        selectionButton.Clicked += OnCoreRowClicked;
        selectionArea.Add(selectionButton);
        var detailsButton = new Button
        {
            Text = "DETAILS",
            FontSize = 11,
            Padding = new Thickness(8, 4),
            BackgroundColor = Color.FromArgb("#F4F4F0"),
            TextColor = Color.FromArgb("#151515"),
            HorizontalOptions = LayoutOptions.Start,
            CornerRadius = 2
        };
        detailsButton.Clicked += OnDetailsClicked;
        row.Add(selectionArea);
        row.Add(detailsButton);
        return row;
    }
#endif

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        string? syncMessage = coreSelection.ConsumeSuccessfulSyncMessage();
        if (syncMessage is not null) ShowSuccessToast(syncMessage);
        await RefreshAsync();
    }

    protected override void OnDisappearing()
    {
        refreshCancellation?.Cancel();
        SuccessToast.Hide();
        base.OnDisappearing();
    }

    private void ShowSuccessToast(string message)
    {
        SuccessToast.ShowSuccess(message);
    }

    private async void OnRefreshClicked(object? sender, EventArgs e) => await RefreshAsync();

    private async void OnBackClicked(object? sender, EventArgs e)
    {
        await AppNavigation.GoToAsync("..");
    }

    private void OnCoreRowTapped(object? sender, TappedEventArgs e)
        => ToggleCoreSelection(sender);

    private void OnCoreRowClicked(object? sender, EventArgs e)
        => ToggleCoreSelection(sender);

    private void ToggleCoreSelection(object? sender)
    {
        if (sender is BindableObject { BindingContext: CoreComparison core })
        {
            coreSelection.SetSelected(core, !core.IsSelected);
            UpdateSelectionBar();
        }
    }

    private async void OnDetailsClicked(object? sender, EventArgs e)
    {
        if (sender is BindableObject { BindingContext: CoreComparison core })
        {
            coreSelection.Select(core);
            await AppNavigation.GoToAsync("CoreDetailsPage");
        }
    }

    private void OnCoreSelectionChanged(object? sender, CheckedChangedEventArgs e)
    {
        // Bulk changes refresh the bar once; row echoes would flip the header checkbox and restart the bulk change.
        if (updatingVisibleSelection) return;
        if (sender is CheckBox { BindingContext: CoreComparison core })
        {
            coreSelection.SetSelected(core, e.Value);
            UpdateSelectionBar();
        }
    }

    private async void OnReviewClicked(object? sender, EventArgs e)
    {
        await AppNavigation.GoToAsync("CoreReviewPage");
    }

    private void OnSelectVisibleChanged(object? sender, CheckedChangedEventArgs e)
    {
        if (updatingVisibleSelection) return;
        updatingVisibleSelection = true;
        try
        {
            foreach (CoreComparison core in visibleCores)
                coreSelection.SetSelected(core, e.Value);
        }
        finally
        {
            updatingVisibleSelection = false;
        }
        UpdateSelectionBar();
    }

    private void UpdateSelectionBar()
    {
        int count = coreSelection.SelectedCores.Count;
        SelectionBar.IsVisible = true;
        int removals = coreSelection.Cores.Count(core => core.IsInstalled && core.IsAvailable && !core.IsSelected);
        string selectedSummary = count switch
        {
            0 => "No cores selected",
            1 => "1 core selected",
            _ => $"{count} cores selected"
        };
        SelectionSummary.Text = removals switch
        {
            0 => $"{selectedSummary}. Installed cores will be kept.",
            1 => $"{selectedSummary}. 1 unselected installed core will be removed after review.",
            _ => $"{selectedSummary}. {removals} unselected installed cores will be removed after review."
        };
        if (SelectVisibleCheckBox is null) return;
        bool hasVisibleCores = visibleCores.Any(core => core.CanSelect);
        bool allVisibleSelected = hasVisibleCores && visibleCores.Where(core => core.CanSelect).All(core => core.IsSelected);
        updatingVisibleSelection = true;
        SelectVisibleCheckBox.IsEnabled = hasVisibleCores;
        SelectVisibleCheckBox.IsChecked = allVisibleSelected;
        updatingVisibleSelection = false;
        SemanticProperties.SetDescription(SelectVisibleCheckBox, allVisibleSelected ? "Clear all visible core selections" : "Select all visible cores");
    }

    private void OnBreadcrumbPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Label label) label.TextColor = Color.FromArgb("#60605C");
    }

    private void OnBreadcrumbPointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is Label label) label.TextColor = Color.FromArgb("#151515");
    }

    private void OnFilterChanged(object? sender, EventArgs e)
    {
        string query = Search.Text?.Trim() ?? string.Empty;
        string filter = StatusFilter.SelectedItem?.ToString() ?? "All cores";
        string category = CategoryFilter.SelectedItem?.ToString() ?? "All categories";
        IEnumerable<CoreComparison> filtered = allCores;

        if (!string.IsNullOrWhiteSpace(query))
            filtered = filtered.Where(core => core.FriendlyName.Contains(query, StringComparison.OrdinalIgnoreCase) || core.Identifier.Contains(query, StringComparison.OrdinalIgnoreCase));
        if (filter == "Updates") filtered = filtered.Where(core => core.Status == "Update");
        if (filter == "Installed") filtered = filtered.Where(core => core.IsInstalled);
        if (filter == "Available") filtered = filtered.Where(core => core.Status == "Available");
        if (category != "All categories") filtered = filtered.Where(core => string.Equals(core.Category, category, StringComparison.OrdinalIgnoreCase));
        visibleCores = Sort(filtered).ToArray();
        CoreList.ItemsSource = visibleCores;
        UpdateSelectionBar();
    }

    private void OnCoreSortClicked(object? sender, EventArgs e) => SetSort("Core");
    private void OnCategorySortClicked(object? sender, EventArgs e) => SetSort("Category");
    private void OnInstalledSortClicked(object? sender, EventArgs e) => SetSort("Installed");
    private void OnLatestSortClicked(object? sender, EventArgs e) => SetSort("Latest");
    private void OnStatusSortClicked(object? sender, EventArgs e) => SetSort("Status");

    private void SetSort(string column)
    {
        sortAscending = sortColumn == column ? !sortAscending : true;
        sortColumn = column;
        UpdateSortHeaders();
        OnFilterChanged(this, EventArgs.Empty);
    }

    private IEnumerable<CoreComparison> Sort(IEnumerable<CoreComparison> cores) => sortColumn switch
    {
        "Core" => sortAscending ? cores.OrderBy(core => core.FriendlyName, StringComparer.OrdinalIgnoreCase).ThenBy(core => core.Identifier, StringComparer.OrdinalIgnoreCase) : cores.OrderByDescending(core => core.FriendlyName, StringComparer.OrdinalIgnoreCase).ThenByDescending(core => core.Identifier, StringComparer.OrdinalIgnoreCase),
        "Category" => sortAscending ? cores.OrderBy(core => core.Category, StringComparer.OrdinalIgnoreCase).ThenBy(core => core.FriendlyName, StringComparer.OrdinalIgnoreCase) : cores.OrderByDescending(core => core.Category, StringComparer.OrdinalIgnoreCase).ThenByDescending(core => core.FriendlyName, StringComparer.OrdinalIgnoreCase),
        "Installed" => sortAscending ? cores.OrderBy(core => core.InstalledVersion, VersionComparer).ThenBy(core => core.FriendlyName, StringComparer.OrdinalIgnoreCase) : cores.OrderByDescending(core => core.InstalledVersion, VersionComparer).ThenByDescending(core => core.FriendlyName, StringComparer.OrdinalIgnoreCase),
        "Latest" => sortAscending ? cores.OrderBy(core => core.AvailableVersion, VersionComparer).ThenBy(core => core.FriendlyName, StringComparer.OrdinalIgnoreCase) : cores.OrderByDescending(core => core.AvailableVersion, VersionComparer).ThenByDescending(core => core.FriendlyName, StringComparer.OrdinalIgnoreCase),
        "Status" => sortAscending ? cores.OrderBy(core => core.StatusLabel, StringComparer.OrdinalIgnoreCase).ThenBy(core => core.FriendlyName, StringComparer.OrdinalIgnoreCase) : cores.OrderByDescending(core => core.StatusLabel, StringComparer.OrdinalIgnoreCase).ThenByDescending(core => core.FriendlyName, StringComparer.OrdinalIgnoreCase),
        _ => cores
    };

    private static readonly IComparer<string> VersionComparer = Comparer<string>.Create((left, right) =>
    {
        bool leftIsVersion = Version.TryParse(left?.Trim().TrimStart('v', 'V'), out Version? leftVersion);
        bool rightIsVersion = Version.TryParse(right?.Trim().TrimStart('v', 'V'), out Version? rightVersion);
        if (leftIsVersion && rightIsVersion) return leftVersion!.CompareTo(rightVersion);
        if (leftIsVersion) return -1;
        if (rightIsVersion) return 1;
        return StringComparer.OrdinalIgnoreCase.Compare(left, right);
    });

    private void UpdateSortHeaders()
    {
        SetSortHeader(CoreSortButton, "Core", "CORE");
        SetSortHeader(CategorySortButton, "Category", "CATEGORY");
        SetSortHeader(InstalledSortButton, "Installed", "INSTALLED");
        SetSortHeader(LatestSortButton, "Latest", "LATEST");
        SetSortHeader(StatusSortButton, "Status", "STATUS");
    }

    private void SetSortHeader(Controls.EzButton button, string column, string label)
    {
        bool isActive = sortColumn == column;
        button.Text = isActive ? $"{label} {(sortAscending ? "\u25B2" : "\u25BC")}" : label;
        button.ButtonTextColor = isActive ? Color.FromArgb("#151515") : Color.FromArgb("#60605C");
        SemanticProperties.SetDescription(button, $"Sort {label.ToLowerInvariant()} {(isActive && sortAscending ? "descending" : "ascending")}");
    }

    private void PopulateCategoryFilter()
    {
        string previous = CategoryFilter.SelectedItem?.ToString() ?? "All categories";
        CategoryFilter.Items.Clear();
        CategoryFilter.Items.Add("All categories");
        foreach (string category in allCores.Select(core => core.Category).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(category => category))
            CategoryFilter.Items.Add(category);
        CategoryFilter.SelectedItem = CategoryFilter.Items.Contains(previous) ? previous : "All categories";
    }

    private async Task RefreshAsync()
    {
        if (refreshInProgress) return;

        var pocket = selection.SelectedPocket;
        if (pocket is null)
        {
            Summary.Text = "No Pocket selected";
            CoreList.ItemsSource = null;
            InventoryState.Text = string.Empty;
            OfflineState.IsVisible = false;
            return;
        }

        refreshInProgress = true;
        refreshCancellation?.Cancel();
        refreshCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        refreshCancellation = cancellation;
        RefreshButton.IsEnabled = false;
        LoadingState.IsVisible = true;
        OfflineState.IsVisible = false;
        InventoryState.Text = "Checking live inventory\u2026";

        try
        {
            PocketDrive? refreshed = await Task.Run(() => new PocketScanner().ScanFolder(pocket.RootPath), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(refreshCancellation, cancellation)) return;
            if (refreshed is null)
            {
                Summary.Text = "Target unavailable · reconnect it and refresh.";
                CoreList.ItemsSource = null;
                InventoryState.Text = string.Empty;
                return;
            }
            pocket = refreshed;
            selection.Select(pocket);
            var available = await inventory.GetAvailableAsync(cancellation.Token);
            var comparison = await Task.Run(() => CoreInventoryService.Compare(pocket, available), cancellation.Token);
            await Dispatcher.DispatchAsync(() =>
            {
                if (!ReferenceEquals(refreshCancellation, cancellation)) return;
                allCores = comparison;
                coreSelection.InitializeForPocket(pocket, comparison);
                FeaturedCoreSetSelection? featuredSelection = featuredCoreSets.ApplyPendingSelection(coreSelection, comparison);
                FeaturedSetNotice.IsVisible = featuredSelection is not null;
                if (featuredSelection is not null) FeaturedSetNoticeText.Text = featuredSelection.Summary;
                UpdateSelectionBar();
                PopulateCategoryFilter();
                StatusFilter.SelectedIndex = 0;
                StatusFilter.SelectedItem = StatusFilter.Items[0];
                InventoryState.Text = "Live inventory updated";
                Summary.Text = $"{pocket.CoreCount} installed \u00B7 {available.Count} available";
                OnFilterChanged(this, EventArgs.Empty);
            });
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            await Dispatcher.DispatchAsync(() => ShowOfflineInventory(pocket, cancellation));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }
        catch (OperationCanceledException)
        {
            await Dispatcher.DispatchAsync(() => ShowOfflineInventory(pocket, cancellation));
        }
        finally
        {
            await Dispatcher.DispatchAsync(() =>
            {
                if (!ReferenceEquals(refreshCancellation, cancellation)) return;
                LoadingState.IsVisible = false;
                RefreshButton.IsEnabled = true;
                refreshInProgress = false;
                refreshCancellation = null;
            });
        }
    }

    private void ShowOfflineInventory(PocketDrive pocket, CancellationTokenSource cancellation)
    {
        if (!ReferenceEquals(refreshCancellation, cancellation)) return;
        Summary.Text = $"{pocket.CoreCount} installed";
        InventoryState.Text = "Offline";
        OfflineState.IsVisible = true;
        allCores = pocket.InstalledCoreNames.Select(identifier => new CoreComparison(identifier, identifier, "Unknown", "Unknown", "-", true, false, "Unknown")).ToArray();
        coreSelection.InitializeForPocket(pocket, allCores);
        UpdateSelectionBar();
        PopulateCategoryFilter();
        OnFilterChanged(this, EventArgs.Empty);
    }
}
