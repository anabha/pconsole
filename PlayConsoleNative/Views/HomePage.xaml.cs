using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using PlayConsoleNative.Services;
using Windows.UI;

namespace PlayConsoleNative.Views;

public sealed class TrackBadgeItem
{
    public TrackBadgeItem(string label, Brush background, Brush borderBrush, Brush foreground)
    {
        Label = label;
        Background = background;
        BorderBrush = borderBrush;
        Foreground = foreground;
    }

    public string Label { get; set; }
    public Brush Background { get; set; }
    public Brush BorderBrush { get; set; }
    public Brush Foreground { get; set; }
}

public sealed class HomeAppCardViewModel : INotifyPropertyChanged
{
    private ObservableCollection<TrackBadgeItem> _badges = [];
    private string _activeUsersText = "—";
    private string _latestVersionText = "Syncing release info...";
    private string _crashRateText = "—";
    private string _anrRateText = "—";

    public TrackedApp App { get; }
    public string DisplayName => App.DisplayName;
    public string PackageName => App.PackageName;
    public ImageSource? IconSource { get; }
    public Visibility ImageIconVisibility => IconSource is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FallbackIconVisibility => IconSource is null ? Visibility.Visible : Visibility.Collapsed;

    public ObservableCollection<TrackBadgeItem> Badges
    {
        get => _badges;
        set { _badges = value; OnPropertyChanged(); }
    }

    public string ActiveUsersText
    {
        get => _activeUsersText;
        set { _activeUsersText = value; OnPropertyChanged(); }
    }

    public string LatestVersionText
    {
        get => _latestVersionText;
        set { _latestVersionText = value; OnPropertyChanged(); }
    }

    public string CrashRateText
    {
        get => _crashRateText;
        set { _crashRateText = value; OnPropertyChanged(); }
    }

    public string AnrRateText
    {
        get => _anrRateText;
        set { _anrRateText = value; OnPropertyChanged(); }
    }

    public static HomeAppCardViewModel Empty { get; } = new(new TrackedApp());

    public event PropertyChangedEventHandler? PropertyChanged;

    public HomeAppCardViewModel(TrackedApp app)
    {
        App = app;
        if (!string.IsNullOrWhiteSpace(app.IconUrl) &&
            Uri.TryCreate(app.IconUrl, UriKind.Absolute, out Uri? uri))
        {
            IconSource = new BitmapImage(uri) { DecodePixelWidth = 96, DecodePixelHeight = 96 };
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class HomeAppRowViewModel
{
    public HomeAppRowViewModel(HomeAppCardViewModel left, HomeAppCardViewModel? right)
    {
        Left = left;
        HasRight = right is not null;
        Right = right ?? HomeAppCardViewModel.Empty;
    }

    public HomeAppCardViewModel Left { get; set; }
    public HomeAppCardViewModel Right { get; set; }
    public bool HasRight { get; set; }
    public Visibility RightAppVisibility => HasRight ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RightAddCardVisibility => HasRight ? Visibility.Collapsed : Visibility.Visible;
}

public sealed partial class HomePage : Page
{
    public ObservableCollection<HomeAppCardViewModel> AppCards { get; } = [];
    public ObservableCollection<HomeAppRowViewModel> AppRows { get; } = [];

    public HomePage()
    {
        InitializeComponent();
        AppsItemsControl.ItemsSource = AppRows;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await LoadDashboardAsync(queryApiOnEmpty: true);
    }

    public async Task LoadDashboardAsync(bool queryApiOnEmpty)
    {
        IShellHost? host = ShellContext.Current;
        if (host is null)
        {
            return;
        }

        bool hasKey = host.ConfigService.HasValidServiceAccountKey();
        SetupInfoBar.IsOpen = !hasKey;

        IReadOnlyList<TrackedApp> apps = host.CurrentApps;
        if (queryApiOnEmpty && hasKey && apps.Count == 0)
        {
            await RefreshFromApiAsync();
            return;
        }

        BindApps(apps, hasKey, host.ConfigService.GetServiceAccountEmail());
        _ = LoadCardTelemetryAsync(hasKey);
    }

    private async Task RefreshFromApiAsync()
    {
        IShellHost? host = ShellContext.Current;
        if (host is null)
        {
            return;
        }

        SetBusy(true);
        try
        {
            ApiDiscoverResult result = await host.SyncAppsAsync();
            bool hasKey = host.ConfigService.HasValidServiceAccountKey();
            BindApps(result.Apps, hasKey, host.ConfigService.GetServiceAccountEmail());

            if (!result.ApiSucceeded && !string.IsNullOrWhiteSpace(result.StatusMessage))
            {
                SetupInfoBar.Severity = InfoBarSeverity.Warning;
                SetupInfoBar.Title = "API Notice";
                SetupInfoBar.Message = result.StatusMessage;
                SetupInfoBar.IsOpen = true;
            }

            await LoadCardTelemetryAsync(hasKey);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void BindApps(IReadOnlyList<TrackedApp> apps, bool hasKey, string? clientEmail)
    {
        AppCards.Clear();
        AppRows.Clear();
        foreach (TrackedApp app in apps)
        {
            AppCards.Add(new HomeAppCardViewModel(app));
        }

        for (int i = 0; i < AppCards.Count; i += 2)
        {
            HomeAppCardViewModel left = AppCards[i];
            HomeAppCardViewModel? right = i + 1 < AppCards.Count ? AppCards[i + 1] : null;
            AppRows.Add(new HomeAppRowViewModel(left, right));
        }

        BottomAddCard.Visibility = AppCards.Count % 2 == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (hasKey)
        {
            string accountLabel = string.IsNullOrWhiteSpace(clientEmail)
                ? "service-account"
                : clientEmail.Split('@')[0];
            StatusBannerText.Text =
                $"Connected via Google Play Developer API  ·  Service account {accountLabel} active  ·  {apps.Count} app(s) synced";
            StatusBannerCard.Visibility = Visibility.Visible;
        }
        else
        {
            StatusBannerCard.Visibility = Visibility.Collapsed;
        }
    }

    private async Task LoadCardTelemetryAsync(bool hasKey)
    {
        IShellHost? host = ShellContext.Current;
        if (host is null || !hasKey)
        {
            return;
        }

        foreach (HomeAppCardViewModel card in AppCards.ToList())
        {
            _ = LoadSingleCardAsync(host, card);
        }

        await Task.CompletedTask;
    }

    private async Task LoadSingleCardAsync(IShellHost host, HomeAppCardViewModel card)
    {
        try
        {
            IReadOnlyList<TrackSummary> tracks = await host.ApiService.GetTracksAsync(card.PackageName);
            List<TrackBadgeItem> badges = [];

            foreach (TrackSummary t in tracks)
            {
                if (string.Equals(t.VersionCodesDisplay, "None", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                badges.Add(CreateTrackBadge(t));
                if (badges.Count == 2)
                {
                    break;
                }
            }

            card.Badges = new ObservableCollection<TrackBadgeItem>(badges);

            TrackSummary? primary = tracks.FirstOrDefault(t =>
                !string.Equals(t.VersionCodesDisplay, "None", StringComparison.OrdinalIgnoreCase));
            if (primary is not null)
            {
                string firstCode = primary.VersionCodesDisplay.Split(',')[0].Trim();
                string versionStr = !string.IsNullOrWhiteSpace(primary.ReleaseName)
                    ? (primary.ReleaseName.Contains(firstCode, StringComparison.Ordinal)
                        ? $"v{primary.ReleaseName}"
                        : $"v{primary.ReleaseName} ({firstCode})")
                    : $"Build {firstCode}";
                string statusText = primary.Status.ToLowerInvariant() switch
                {
                    "completed" => "Active",
                    "inprogress" => $"{primary.RolloutDisplay} rollout",
                    "draft" => "Draft",
                    _ => primary.Status
                };
                card.LatestVersionText = $"{versionStr}  ·  {primary.DisplayName}  ·  {statusText}";
            }
            else
            {
                card.LatestVersionText = "No active release";
            }
        }
        catch
        {
            card.LatestVersionText = "Release details unavailable";
        }

        try
        {
            VitalsSummary vitals = await host.ApiService.GetVitalsSummaryAsync(card.PackageName);
            if (vitals.HasData)
            {
                card.ActiveUsersText = vitals.ActiveUsersDisplay;
                card.CrashRateText = vitals.CrashRateDisplay;
                card.AnrRateText = vitals.AnrRateDisplay;
            }
        }
        catch
        {
            // Keep graceful placeholder if vitals unavailable.
        }
    }

    private static TrackBadgeItem CreateTrackBadge(TrackSummary track)
    {
        string status = track.Status.ToLowerInvariant();
        if (status == "draft")
        {
            return new TrackBadgeItem(
                $"{track.DisplayName} (Draft)",
                new SolidColorBrush(Color.FromArgb(0xD9, 0x6B, 0x43, 0x00)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0xD9, 0xA4, 0x3A)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xF2, 0xCF)));
        }

        if (track.TrackName.Equals("production", StringComparison.OrdinalIgnoreCase))
        {
            return new TrackBadgeItem(
                "Production",
                new SolidColorBrush(Color.FromArgb(0xD9, 0x1E, 0x70, 0x3A)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0x66, 0xD8, 0x8A)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0xF0, 0xFF, 0xF3)));
        }

        if (track.TrackName.Equals("alpha", StringComparison.OrdinalIgnoreCase) ||
            track.TrackName.Equals("beta", StringComparison.OrdinalIgnoreCase))
        {
            return new TrackBadgeItem(
                track.DisplayName,
                new SolidColorBrush(Color.FromArgb(0xD9, 0x16, 0x59, 0x9B)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0x76, 0xC1, 0xFF)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0xF2, 0xF8, 0xFF)));
        }

        return new TrackBadgeItem(
            track.DisplayName,
            new SolidColorBrush(Color.FromArgb(0xD9, 0x5E, 0x5B, 0x63)),
            new SolidColorBrush(Color.FromArgb(0xFF, 0xB7, 0xB2, 0xBE)),
            new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFB, 0xFF)));
    }

    private void SetBusy(bool busy)
    {
        SyncProgressRing.IsActive = busy;
        SyncProgressRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ManageReleaseButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is TrackedApp app)
        {
            ShellContext.Current?.NavigateToApp(app, "Releases");
        }
    }

    private void StoreListingButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is TrackedApp app)
        {
            ShellContext.Current?.NavigateToApp(app, "Listing");
        }
    }

    private void ReviewsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is TrackedApp app)
        {
            ShellContext.Current?.NavigateToApp(app, "Reviews");
        }
    }

    private async void AddAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (ShellContext.Current is not null)
        {
            await ShellContext.Current.ShowAddAppDialogAsync();
            await LoadDashboardAsync(queryApiOnEmpty: false);
        }
    }

    private void CreateAppButton_Click(object sender, RoutedEventArgs e)
    {
        ShellContext.Current?.OpenWebFallback("create-new-app");
    }

    private void ConfigureApiKeyButton_Click(object sender, RoutedEventArgs e)
    {
        ShellContext.Current?.NavigateToSettings();
    }
}
