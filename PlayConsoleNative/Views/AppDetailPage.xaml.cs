using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Google.Apis.AndroidPublisher.v3;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using PlayConsoleNative.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace PlayConsoleNative.Views;

public sealed class TrackCardViewModel
{
    public string TrackName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string StatusLabel { get; set; } = string.Empty;
    public string DetailsLine { get; set; } = string.Empty;
    public string NotesPreview { get; set; } = string.Empty;
    public Visibility NotesVisibility { get; set; } = Visibility.Collapsed;
    public Visibility UploadActionVisibility { get; set; } = Visibility.Visible;
    public double CardOpacity { get; set; } = 1.0;
    public Brush? BadgeBackground { get; set; }
    public Brush? BadgeBorder { get; set; }
    public Brush? BadgeForeground { get; set; }
}

public sealed class ReleaseHistoryRow
{
    public string VersionDisplay { get; set; } = string.Empty;
    public string TrackDisplay { get; set; } = string.Empty;
    public string StatusDisplay { get; set; } = string.Empty;
}

public sealed class LanguageOption
{
    public string Code { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
}

public sealed class ListingScreenshotViewModel
{
    public string Id { get; set; } = string.Empty;
    public ImageSource? ImageSource { get; set; }
}

public sealed class TrackTestersRowViewModel
{
    public string TrackName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool SupportsTestersApi { get; set; }
    public string StatusNote { get; set; } = string.Empty;
    public string ActiveReleaseSummary { get; set; } = string.Empty;
    public List<string> GoogleGroups { get; set; } = [];
}

public sealed class AssignedTesterGroupViewModel
{
    public string GroupEmail { get; set; } = string.Empty;
    public string FriendlyLabel { get; set; } = string.Empty;
    public Visibility FriendlyLabelVisibility =>
        string.IsNullOrWhiteSpace(FriendlyLabel) ? Visibility.Collapsed : Visibility.Visible;
}

public sealed class SavedTesterGroupViewModel
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string GoogleGroupEmail { get; set; } = string.Empty;
}

public sealed class UploadedBundleOption
{
    public int VersionCode { get; set; }
    public string TrackBadgesDisplay { get; set; } = string.Empty;
    public string ReleaseNameDisplay { get; set; } = string.Empty;
    public string ExistingReleaseNotes { get; set; } = string.Empty;
    public string DisplayLabel { get; set; } = string.Empty;
}

public sealed class ReviewRowViewModel : INotifyPropertyChanged
{
    private string? _developerReply;
    private string _replyDraft = string.Empty;

    public string ReviewId { get; }
    public string AuthorName { get; }
    public double StarRating { get; }
    public string CommentText { get; }
    public string MetaLine { get; }

    public string? DeveloperReply
    {
        get => _developerReply;
        set
        {
            _developerReply = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExistingReplyVisibility));
        }
    }

    public string ReplyDraft
    {
        get => _replyDraft;
        set
        {
            _replyDraft = value;
            OnPropertyChanged();
        }
    }

    public Visibility ExistingReplyVisibility =>
        string.IsNullOrWhiteSpace(_developerReply) ? Visibility.Collapsed : Visibility.Visible;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ReviewRowViewModel(ReviewItem item)
    {
        ReviewId = item.ReviewId;
        AuthorName = item.AuthorName;
        StarRating = item.StarRating;
        CommentText = item.CommentText;
        MetaLine = string.IsNullOrWhiteSpace(item.LastModifiedDisplay)
            ? item.AppVersionDisplay
            : $"{item.AppVersionDisplay} • {item.LastModifiedDisplay}";
        _developerReply = item.DeveloperReply;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed partial class AppDetailPage : Page
{
    private TrackedApp? _app;
    private string? _selectedAabPath;
    private int? _selectedExistingVersionCode;
    private string _lastAutoPopulatedNotes = string.Empty;
    private List<UploadedBundleOption> _allUploadedBundles = [];
    private IReadOnlyList<ListingInfo> _listings = [];
    private bool _isLoadingListings;
    private bool _isLoadingTesters;
    private bool _isSuppressingBundleSelection;
    private bool _isSuppressingTabChange;
    private bool _isWideReleaseLayout;

    public ObservableCollection<ReviewRowViewModel> Reviews { get; } = [];
    public ObservableCollection<ListingScreenshotViewModel> PhoneScreenshots { get; } = [];
    public ObservableCollection<TrackTestersRowViewModel> TesterTracks { get; } = [];
    public ObservableCollection<AssignedTesterGroupViewModel> AssignedTesterGroups { get; } = [];
    public ObservableCollection<SavedTesterGroupViewModel> SavedTesterGroups { get; } = [];
    public ObservableCollection<UploadedBundleOption> FilteredUploadedBundles { get; } = [];

    public AppDetailPage()
    {
        InitializeComponent();
        ReviewsListView.ItemsSource = Reviews;
        PhoneScreenshotsItemsControl.ItemsSource = PhoneScreenshots;
        TesterTrackComboBox.ItemsSource = TesterTracks;
        TrackAssignedGroupsItemsControl.ItemsSource = AssignedTesterGroups;
        UploadedBundleComboBox.ItemsSource = FilteredUploadedBundles;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        string initialTab = "Releases";
        if (e.Parameter is AppDetailNavigationArgs navArgs)
        {
            _app = navArgs.App;
            initialTab = navArgs.InitialTab;
        }
        else if (e.Parameter is TrackedApp app)
        {
            _app = app;
        }

        if (_app is not null)
        {
            AppTitleText.Text = _app.DisplayName;
            PackageNameText.Text = _app.PackageName;
            ApplyAppIcons(_app.IconUrl);

            SelectTabByTag(initialTab);
            await LoadActiveTabAsync();
        }
    }

    private void ApplyAppIcons(string? iconUrl)
    {
        if (!string.IsNullOrWhiteSpace(iconUrl) &&
            Uri.TryCreate(iconUrl, UriKind.Absolute, out Uri? uri))
        {
            BitmapImage bmp = new(uri) { DecodePixelWidth = 96, DecodePixelHeight = 96 };
            AppHeaderImage.Source = bmp;
            AppHeaderImage.Visibility = Visibility.Visible;
            AppFallbackIcon.Visibility = Visibility.Collapsed;

            ListingIconPreview.Source = bmp;
            ListingIconPreview.Visibility = Visibility.Visible;
            ListingFallbackIcon.Visibility = Visibility.Collapsed;
        }
        else
        {
            AppHeaderImage.Visibility = Visibility.Collapsed;
            AppFallbackIcon.Visibility = Visibility.Visible;
            ListingIconPreview.Visibility = Visibility.Collapsed;
            ListingFallbackIcon.Visibility = Visibility.Visible;
        }
    }

    private void SelectTabByTag(string tag)
    {
        SelectorBarItem target = tag switch
        {
            "Testers" => TestersTabItem,
            "Listing" => ListingTabItem,
            "Reviews" => ReviewsTabItem,
            "Vitals" => VitalsTabItem,
            _ => ReleasesTabItem
        };
        _isSuppressingTabChange = true;
        try
        {
            SectionSelectorBar.SelectedItem = target;
            UpdateVisiblePanel(tag);
        }
        finally
        {
            _isSuppressingTabChange = false;
        }
    }

    private void ReleaseWorkspaceGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool wide = e.NewSize.Width >= 780;
        if (_isWideReleaseLayout == wide)
        {
            return;
        }

        _isWideReleaseLayout = wide;
        ReleaseWorkspaceGrid.ColumnDefinitions.Clear();
        ReleaseWorkspaceGrid.RowDefinitions.Clear();

        if (wide)
        {
            ReleaseWorkspaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ReleaseWorkspaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ReleaseWorkspaceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            ReleaseWorkspaceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(ReleaseTracksColumn, 1);
            Grid.SetColumn(ReleaseTracksColumn, 0);
            Grid.SetRow(NewReleaseCard, 1);
            Grid.SetColumn(NewReleaseCard, 1);
        }
        else
        {
            ReleaseWorkspaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ReleaseWorkspaceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            ReleaseWorkspaceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            ReleaseWorkspaceGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(ReleaseTracksColumn, 1);
            Grid.SetColumn(ReleaseTracksColumn, 0);
            Grid.SetRow(NewReleaseCard, 2);
            Grid.SetColumn(NewReleaseCard, 0);
        }
    }

    private async void SectionSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_isSuppressingTabChange || ReleasesPanel is null || TestersPanel is null || ListingPanel is null || ReviewsPanel is null || VitalsPanel is null)
        {
            return;
        }

        string tag = (sender.SelectedItem?.Tag as string) ?? "Releases";
        UpdateVisiblePanel(tag);
        if (_app is not null)
        {
            ShellContext.Current?.SyncSidebarAppTab(_app, tag);
        }
        await LoadActiveTabAsync();
    }

    private void UpdateVisiblePanel(string tag)
    {
        ReleasesPanel.Visibility = tag == "Releases" ? Visibility.Visible : Visibility.Collapsed;
        TestersPanel.Visibility = tag == "Testers" ? Visibility.Visible : Visibility.Collapsed;
        ListingPanel.Visibility = tag == "Listing" ? Visibility.Visible : Visibility.Collapsed;
        ReviewsPanel.Visibility = tag == "Reviews" ? Visibility.Visible : Visibility.Collapsed;
        VitalsPanel.Visibility = tag == "Vitals" ? Visibility.Visible : Visibility.Collapsed;
    }

    public Task RefreshAsync() => LoadActiveTabAsync();

    private async Task LoadActiveTabAsync()
    {
        if (_app is null || ShellContext.Current is null)
        {
            return;
        }

        string tag = (SectionSelectorBar.SelectedItem?.Tag as string) ?? "Releases";
        switch (tag)
        {
            case "Releases":
                await LoadReleasesAsync();
                break;
            case "Testers":
                await LoadTestersAsync();
                break;
            case "Listing":
                await LoadListingsAsync();
                break;
            case "Reviews":
                await LoadReviewsAsync();
                break;
            case "Vitals":
                await LoadVitalsAsync();
                break;
        }
    }

    private async Task LoadReleasesAsync()
    {
        if (_app is null || ShellContext.Current is null)
        {
            return;
        }

        SetBusy(true);
        ReleasesInfoBar.IsOpen = false;
        try
        {
            ReleasesWorkspaceData workspace = await ShellContext.Current.ApiService.GetReleasesWorkspaceDataAsync(_app.PackageName);
            IReadOnlyList<TrackSummary> tracks = workspace.Tracks;
            ConfigureReleaseTrackAvailability(tracks);

            List<TrackCardViewModel> cards = [];
            List<ReleaseHistoryRow> history = [];

            foreach (TrackSummary track in tracks)
            {
                bool hasRelease = !string.Equals(track.VersionCodesDisplay, "None", StringComparison.OrdinalIgnoreCase);
                bool isUnavailableEnrollment = IsEnrollmentRequiredTrack(track.TrackName) && !hasRelease;
                string statusLabel = FormatTrackStatusLabel(track.Status, hasRelease);
                (Brush bg, Brush border, Brush fg) = GetBadgeColors(statusLabel, track.TrackName);

                string details = hasRelease
                    ? $"Version code(s): {track.VersionCodesDisplay}  •  {track.RolloutDisplay} rollout"
                    : "No active release on this track";

                if (isUnavailableEnrollment)
                {
                    statusLabel = "Unavailable";
                    details = $"No version has been released to {FormatFullTrackName(track.TrackName)}. Set it up in Play Console before submitting here.";
                    (bg, border, fg) = GetBadgeColors(statusLabel, track.TrackName);
                }

                cards.Add(new TrackCardViewModel
                {
                    TrackName = track.TrackName,
                    DisplayName = FormatFullTrackName(track.TrackName),
                    StatusLabel = statusLabel,
                    DetailsLine = details,
                    NotesPreview = track.ReleaseNotes,
                    NotesVisibility = string.IsNullOrWhiteSpace(track.ReleaseNotes) ? Visibility.Collapsed : Visibility.Visible,
                    UploadActionVisibility = isUnavailableEnrollment ? Visibility.Collapsed : Visibility.Visible,
                    CardOpacity = isUnavailableEnrollment ? 0.50 : 1.0,
                    BadgeBackground = bg,
                    BadgeBorder = border,
                    BadgeForeground = fg
                });

                if (hasRelease)
                {
                    history.Add(new ReleaseHistoryRow
                    {
                        VersionDisplay = $"v{track.VersionCodesDisplay}",
                        TrackDisplay = track.DisplayName,
                        StatusDisplay = statusLabel
                    });
                }
            }

            AddUnavailableTrackCardIfMissing(cards, tracks, "production", "Production enrollment has not been started for this app.");
            AddUnavailableTrackCardIfMissing(cards, tracks, "beta", "Open testing enrollment has not been started for this app.");
            cards = cards.OrderBy(card => GetTrackDisplayOrder(card.TrackName)).ToList();

            TracksItemsControl.ItemsSource = cards;
            ReleaseHistoryItemsControl.ItemsSource = history;

            _allUploadedBundles = workspace.UploadedBundles
                .Select(b => new UploadedBundleOption
                {
                    VersionCode = b.VersionCode,
                    TrackBadgesDisplay = b.TrackBadgesDisplay,
                    ReleaseNameDisplay = b.ReleaseNameDisplay,
                    ExistingReleaseNotes = b.ExistingReleaseNotes,
                    DisplayLabel = b.DisplayLabel
                })
                .ToList();
            PopulateUploadedBundles();

            TrackSummary? prod = tracks.FirstOrDefault(t =>
                t.TrackName.Equals("production", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(t.VersionCodesDisplay, "None", StringComparison.OrdinalIgnoreCase));
            AppStatusSummaryText.Text = prod is not null
                ? "•  Production active"
                : "•  In testing / setup";
        }
        catch (Exception ex)
        {
            ShowInfo(ReleasesInfoBar, InfoBarSeverity.Error, "Failed to load tracks", PlayApiService.DescribeError(ex));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static string FormatFullTrackName(string trackName) => trackName.ToLowerInvariant() switch
    {
        "production" => "Production",
        "beta" => "Open testing (Beta)",
        "alpha" => "Closed testing (Alpha)",
        "internal" => "Internal testing",
        _ => trackName
    };

    private void ConfigureReleaseTrackAvailability(IReadOnlyList<TrackSummary> tracks)
    {
        HashSet<string> availableTracks = tracks
            .Where(track => !IsEnrollmentRequiredTrack(track.TrackName) ||
                            !string.Equals(track.VersionCodesDisplay, "None", StringComparison.OrdinalIgnoreCase))
            .Select(track => track.TrackName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (ComboBoxItem item in ReleaseTrackComboBox.Items.OfType<ComboBoxItem>())
        {
            string? trackName = item.Tag as string;
            bool requiresEnrollment = IsEnrollmentRequiredTrack(trackName);
            item.IsEnabled = !requiresEnrollment || availableTracks.Contains(trackName ?? string.Empty);
            ToolTipService.SetToolTip(item, item.IsEnabled
                ? null
                : "This app has not enrolled in this track yet.");
        }

        if (ReleaseTrackComboBox.SelectedItem is not ComboBoxItem selected || !selected.IsEnabled)
        {
            ReleaseTrackComboBox.SelectedItem = ReleaseTrackComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.IsEnabled);
        }
    }

    private static void AddUnavailableTrackCardIfMissing(
        ICollection<TrackCardViewModel> cards,
        IReadOnlyList<TrackSummary> tracks,
        string trackName,
        string message)
    {
        if (tracks.Any(track => string.Equals(track.TrackName, trackName, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        cards.Add(new TrackCardViewModel
        {
            TrackName = trackName,
            DisplayName = FormatFullTrackName(trackName),
            StatusLabel = "Unavailable",
            DetailsLine = message,
            UploadActionVisibility = Visibility.Collapsed,
            CardOpacity = 0.50,
            BadgeBackground = new SolidColorBrush(Color.FromArgb(0xD9, 0x5E, 0x5B, 0x63)),
            BadgeBorder = new SolidColorBrush(Color.FromArgb(0xFF, 0xB7, 0xB2, 0xBE)),
            BadgeForeground = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFB, 0xFF))
        });
    }

    private static int GetTrackDisplayOrder(string trackName) => trackName.ToLowerInvariant() switch
    {
        "production" => 0,
        "beta" => 1,
        "alpha" => 2,
        "internal" => 3,
        _ => 4
    };

    private static bool IsEnrollmentRequiredTrack(string? trackName) =>
        string.Equals(trackName, "production", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(trackName, "beta", StringComparison.OrdinalIgnoreCase);

    private static string FormatTrackStatusLabel(string rawStatus, bool hasRelease)
    {
        if (!hasRelease)
        {
            return "Inactive";
        }

        return rawStatus.ToLowerInvariant() switch
        {
            "completed" => "Active",
            "inprogress" => "Rollout",
            "draft" => "Draft",
            "halted" => "Halted",
            _ => rawStatus
        };
    }

    private static (Brush Bg, Brush Border, Brush Fg) GetBadgeColors(string statusLabel, string trackName)
    {
        if (statusLabel == "Draft")
        {
            return (
                new SolidColorBrush(Color.FromArgb(0xD9, 0x6B, 0x43, 0x00)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0xD9, 0xA4, 0x3A)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xF2, 0xCF)));
        }

        if (statusLabel == "Active" && trackName.Equals("production", StringComparison.OrdinalIgnoreCase))
        {
            return (
                new SolidColorBrush(Color.FromArgb(0xD9, 0x1E, 0x70, 0x3A)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0x66, 0xD8, 0x8A)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0xF0, 0xFF, 0xF3)));
        }

        if (statusLabel is "Active" or "Rollout")
        {
            return (
                new SolidColorBrush(Color.FromArgb(0xD9, 0x16, 0x59, 0x9B)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0x76, 0xC1, 0xFF)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0xF2, 0xF8, 0xFF)));
        }

        return (
            new SolidColorBrush(Color.FromArgb(0xD9, 0x5E, 0x5B, 0x63)),
            new SolidColorBrush(Color.FromArgb(0xFF, 0xB7, 0xB2, 0xBE)),
            new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFB, 0xFF)));
    }

    private void SelectTrackForUpload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is HyperlinkButton btn && btn.Tag is string trackName)
        {
            for (int i = 0; i < ReleaseTrackComboBox.Items.Count; i++)
            {
                if (ReleaseTrackComboBox.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag as string, trackName, StringComparison.OrdinalIgnoreCase) &&
                    item.IsEnabled)
                {
                    ReleaseTrackComboBox.SelectedIndex = i;
                    break;
                }
            }
        }
    }

    private async Task LoadTestersAsync()
    {
        if (_app is null || ShellContext.Current is null)
        {
            return;
        }

        SetBusy(true);
        TestersInfoBar.IsOpen = false;
        _isLoadingTesters = true;
        string? previousTrack = (TesterTrackComboBox.SelectedItem as TrackTestersRowViewModel)?.TrackName;
        try
        {
            RefreshSavedTesterGroups();

            TestersWorkspaceData data =
                await ShellContext.Current.ApiService.GetTestersWorkspaceDataAsync(_app.PackageName);

            WebInvitationUrlBox.Text = $"https://play.google.com/apps/testing/{_app.PackageName}";
            AndroidStoreUrlBox.Text = $"https://play.google.com/store/apps/details?id={_app.PackageName}";
            FeedbackContactBox.Text = !string.IsNullOrWhiteSpace(data.ContactWebsite)
                ? data.ContactWebsite
                : !string.IsNullOrWhiteSpace(data.ContactEmail)
                    ? data.ContactEmail
                    : "Not set in Store settings";

            TesterTracks.Clear();
            foreach (TrackTestersInfo track in data.Tracks)
            {
                TesterTracks.Add(new TrackTestersRowViewModel
                {
                    TrackName = track.TrackName,
                    DisplayName = track.DisplayName,
                    SupportsTestersApi = track.SupportsTestersApi,
                    StatusNote = track.StatusNote,
                    ActiveReleaseSummary = track.ActiveReleaseSummary,
                    GoogleGroups = track.GoogleGroups.ToList()
                });
            }

            int targetIndex = previousTrack is not null
                ? TesterTracks.ToList().FindIndex(t => string.Equals(t.TrackName, previousTrack, StringComparison.OrdinalIgnoreCase))
                : -1;
            if (targetIndex < 0)
            {
                targetIndex = TesterTracks.ToList().FindIndex(t => t.TrackName.Equals("alpha", StringComparison.OrdinalIgnoreCase));
            }
            if (targetIndex < 0)
            {
                targetIndex = TesterTracks.ToList().FindIndex(t => t.SupportsTestersApi);
            }
            if (targetIndex < 0 && TesterTracks.Count > 0)
            {
                targetIndex = 0;
            }

            TesterTrackComboBox.SelectedIndex = targetIndex;
            PopulateSelectedTrackTesters();
        }
        catch (Exception ex)
        {
            ShowInfo(TestersInfoBar, InfoBarSeverity.Error, "Failed to load track testers", PlayApiService.DescribeError(ex));
        }
        finally
        {
            _isLoadingTesters = false;
            SetBusy(false);
        }
    }

    private void RefreshSavedTesterGroups()
    {
        if (ShellContext.Current is null)
        {
            return;
        }

        List<SavedTesterGroup> saved = ShellContext.Current.ConfigService.LoadTesterGroups();
        SavedTesterGroups.Clear();
        foreach (SavedTesterGroup grp in saved)
        {
            SavedTesterGroups.Add(new SavedTesterGroupViewModel
            {
                Id = grp.Id,
                Name = grp.Name,
                GoogleGroupEmail = grp.GoogleGroupEmail
            });
        }
    }

    private void PopulateSelectedTrackTesters()
    {
        AssignedTesterGroups.Clear();
        if (TesterTrackComboBox.SelectedItem is not TrackTestersRowViewModel track)
        {
            SelectedTesterTrackStatusText.Text = string.Empty;
            TesterLimitBox.Text = string.Empty;
            NoAssignedGroupsText.Visibility = Visibility.Visible;
            SetTrackTesterControlsEnabled(false);
            return;
        }

        foreach (string email in track.GoogleGroups)
        {
            AddAssignedGroupViewModel(email);
        }

        TestersSectionHeaderText.Text = track.SupportsTestersApi
            ? "Track & Google Groups Management - API Enabled"
            : "Track & Google Groups Management - Open Testing (Web)";

        TesterLimitBox.Text = track.TrackName.ToLowerInvariant() switch
        {
            "internal" => "Up to 100 testers (Internal testing)",
            "beta" => "Unlimited (Open testing)",
            _ => "Google Groups / Closed lists"
        };

        UpdateSelectedTrackStatusBanner(track);
        SetTrackTesterControlsEnabled(track.SupportsTestersApi);
        UpdateAssignedEmptyState();
    }

    private void UpdateSelectedTrackStatusBanner(TrackTestersRowViewModel track)
    {
        SelectedTesterTrackStatusText.Text = track.SupportsTestersApi
            ? $"Track: {track.DisplayName}  •  {track.ActiveReleaseSummary}  •  {AssignedTesterGroups.Count} active group(s)"
            : $"Track: {track.DisplayName}  •  {track.ActiveReleaseSummary}  •  Uses Web Console (Open testing)";
    }

    private void SetTrackTesterControlsEnabled(bool enabled)
    {
        OpenAddGroupDialogButton.IsEnabled = enabled;
        SaveTrackTestersButton.IsEnabled = enabled;
        DiscardTrackTestersButton.IsEnabled = enabled;
    }

    private void AddAssignedGroupViewModel(string email)
    {
        if (AssignedTesterGroups.Any(g => string.Equals(g.GroupEmail, email, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        string friendly = SavedTesterGroups
            .FirstOrDefault(s => string.Equals(s.GoogleGroupEmail, email, StringComparison.OrdinalIgnoreCase))
            ?.Name ?? string.Empty;

        AssignedTesterGroups.Add(new AssignedTesterGroupViewModel
        {
            GroupEmail = email,
            FriendlyLabel = friendly
        });
    }

    private void UpdateAssignedEmptyState()
    {
        NoAssignedGroupsText.Visibility = AssignedTesterGroups.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (TesterTrackComboBox.SelectedItem is TrackTestersRowViewModel track)
        {
            UpdateSelectedTrackStatusBanner(track);
        }
    }

    private void TesterTrackComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingTesters)
        {
            return;
        }

        PopulateSelectedTrackTesters();
    }

    private static bool IsValidGroupEmail(string email) =>
        !string.IsNullOrWhiteSpace(email) &&
        email.Contains('@') &&
        email.IndexOf('@') > 0 &&
        email.IndexOf('.', email.IndexOf('@')) > email.IndexOf('@');

    private async void OpenAddGroupDialogButton_Click(object sender, RoutedEventArgs e)
    {
        if (ShellContext.Current is null || XamlRoot is null)
        {
            return;
        }

        if (TesterTrackComboBox.SelectedItem is not TrackTestersRowViewModel track || !track.SupportsTestersApi)
        {
            ShowInfo(TestersInfoBar, InfoBarSeverity.Warning, "Select a testing track",
                "Choose an Internal or Closed testing track before adding Google Groups.");
            return;
        }

        RefreshSavedTesterGroups();

        ComboBox savedCombo = new()
        {
            Header = "Select saved Google Group (optional)",
            PlaceholderText = SavedTesterGroups.Count == 0 ? "No saved groups yet" : "Choose a saved group...",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = SavedTesterGroups.Select(g => $"{g.Name} ({g.GoogleGroupEmail})").ToList()
        };

        TextBox emailBox = new()
        {
            Header = "Google Group email",
            PlaceholderText = "qa-testers@googlegroups.com"
        };

        TextBox labelBox = new()
        {
            Header = "Group label (optional)",
            PlaceholderText = "e.g. Internal QA Team"
        };

        CheckBox savePresetBox = new()
        {
            Content = "Save to reusable Google Groups presets",
            IsChecked = true
        };

        savedCombo.SelectionChanged += (_, _) =>
        {
            int idx = savedCombo.SelectedIndex;
            if (idx >= 0 && idx < SavedTesterGroups.Count)
            {
                SavedTesterGroupViewModel chosen = SavedTesterGroups[idx];
                emailBox.Text = chosen.GoogleGroupEmail;
                labelBox.Text = chosen.Name;
            }
        };

        StackPanel panel = new() { Spacing = 10 };
        if (SavedTesterGroups.Count > 0)
        {
            panel.Children.Add(savedCombo);
        }
        panel.Children.Add(emailBox);
        panel.Children.Add(labelBox);
        panel.Children.Add(savePresetBox);

        ContentDialog dialog = new()
        {
            Title = $"Add Google Group to {track.DisplayName}",
            Content = panel,
            PrimaryButtonText = "Add Group",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        string email = emailBox.Text.Trim();
        if (!IsValidGroupEmail(email))
        {
            ShowInfo(TestersInfoBar, InfoBarSeverity.Warning, "Valid Google Group email required",
                "Enter a Google Group address such as qa-testers@googlegroups.com.");
            return;
        }

        if (savePresetBox.IsChecked == true)
        {
            SavedTesterGroup saved = new()
            {
                Name = string.IsNullOrWhiteSpace(labelBox.Text) ? email : labelBox.Text.Trim(),
                GoogleGroupEmail = email
            };
            ShellContext.Current.ConfigService.AddOrUpdateTesterGroup(saved);
            RefreshSavedTesterGroups();
        }

        AddAssignedGroupViewModel(email);
        UpdateAssignedEmptyState();
    }

    private void RemoveAssignedGroupButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is AssignedTesterGroupViewModel item)
        {
            AssignedTesterGroups.Remove(item);
            UpdateAssignedEmptyState();
        }
    }

    private void DiscardTrackTestersButton_Click(object sender, RoutedEventArgs e)
    {
        PopulateSelectedTrackTesters();
    }

    private async void SaveTrackTestersButton_Click(object sender, RoutedEventArgs e)
    {
        if (_app is null || ShellContext.Current is null ||
            TesterTrackComboBox.SelectedItem is not TrackTestersRowViewModel track)
        {
            return;
        }

        SaveTrackTestersButton.IsEnabled = false;
        SetBusy(true);
        try
        {
            List<string> emails = AssignedTesterGroups.Select(g => g.GroupEmail).ToList();
            await ShellContext.Current.ApiService.UpdateTrackTestersAsync(_app.PackageName, track.TrackName, emails);
            ShowInfo(TestersInfoBar, InfoBarSeverity.Success, "Google Groups Synced",
                $"Saved {emails.Count} Google Group(s) on {track.DisplayName} for {_app.DisplayName}.");
            await LoadTestersAsync();
        }
        catch (Exception ex)
        {
            ShowInfo(TestersInfoBar, InfoBarSeverity.Error, "Failed to sync track testers", PlayApiService.DescribeError(ex));
        }
        finally
        {
            SetBusy(false);
            SaveTrackTestersButton.IsEnabled = track.SupportsTestersApi;
        }
    }

    private void CopyOptInUrlButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string kind)
        {
            return;
        }

        string textToCopy = kind == "store" ? AndroidStoreUrlBox.Text : WebInvitationUrlBox.Text;
        if (string.IsNullOrWhiteSpace(textToCopy))
        {
            return;
        }

        DataPackage package = new();
        package.SetText(textToCopy);
        Clipboard.SetContent(package);

        ShowInfo(TestersInfoBar, InfoBarSeverity.Success, "Copied link",
            $"Copied {textToCopy} to clipboard.");
    }

    private void OpenTrackTestersWebButton_Click(object sender, RoutedEventArgs e)
    {
        if (_app is null || ShellContext.Current is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_app.WebAppUrl))
        {
            string appBase = _app.WebAppUrl.TrimEnd('/');
            if (appBase.EndsWith("/app-dashboard", StringComparison.OrdinalIgnoreCase))
            {
                appBase = appBase[..^"/app-dashboard".Length];
            }

            string trackSlug = (TesterTrackComboBox.SelectedItem as TrackTestersRowViewModel)?.TrackName.ToLowerInvariant() switch
            {
                "internal" => "tracks/internal-testing",
                "beta" => "tracks/open-testing",
                _ => "tracks/closed-testing"
            };
            ShellContext.Current.OpenWebFallback($"{appBase}/{trackSlug}");
        }
        else
        {
            ShellContext.Current.OpenWebFallback("app-list");
        }
    }

    private void RolloutPercentSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (RolloutPercentLabel is not null)
        {
            RolloutPercentLabel.Text = $"{(int)Math.Round(e.NewValue)}%";
        }
    }

    private async Task LoadListingsAsync()
    {
        if (_app is null || ShellContext.Current is null)
        {
            return;
        }

        SetBusy(true);
        ListingInfoBar.IsOpen = false;
        _isLoadingListings = true;
        try
        {
            (IReadOnlyList<ListingInfo> listings, string activeLang, ListingImagesSummary images) =
                await ShellContext.Current.ApiService.GetListingsWithImagesAsync(_app.PackageName);
            _listings = listings;

            List<string> rawCodes = _listings.Select(l => l.Language).ToList();
            if (rawCodes.Count == 0)
            {
                rawCodes.Add("en-US");
            }

            List<LanguageOption> options = rawCodes
                .Select(code => new LanguageOption
                {
                    Code = code,
                    DisplayName = FormatLanguageDisplayName(code)
                })
                .ToList();

            LanguageComboBox.ItemsSource = options;
            int activeIndex = options.FindIndex(l => string.Equals(l.Code, activeLang, StringComparison.OrdinalIgnoreCase));
            LanguageComboBox.SelectedIndex = activeIndex >= 0 ? activeIndex : 0;

            PopulateListingFields(GetSelectedLanguageCode());
            ApplyListingImages(images);
        }
        catch (Exception ex)
        {
            ShowInfo(ListingInfoBar, InfoBarSeverity.Error, "Failed to load store listings", PlayApiService.DescribeError(ex));
        }
        finally
        {
            _isLoadingListings = false;
            SetBusy(false);
        }
    }

    private string GetSelectedLanguageCode() =>
        (LanguageComboBox.SelectedItem as LanguageOption)?.Code ?? "en-US";

    private static string FormatLanguageDisplayName(string code)
    {
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(code);
            return $"{culture.EnglishName} - {code}";
        }
        catch
        {
            return code;
        }
    }

    private async Task LoadListingImagesAsync(string language)
    {
        if (_app is null || ShellContext.Current is null)
        {
            return;
        }

        try
        {
            ListingImagesSummary images = await ShellContext.Current.ApiService.GetListingImagesAsync(_app.PackageName, language);
            ApplyListingImages(images);
        }
        catch
        {
            // Keep graceful fallback icons if image API metadata is unavailable.
        }
    }

    private void ApplyListingImages(ListingImagesSummary images)
    {
        if (images.Icon is not null && Uri.TryCreate(images.Icon.Url, UriKind.Absolute, out Uri? iconUri))
        {
            BitmapImage iconBmp = new(iconUri) { DecodePixelWidth = 96, DecodePixelHeight = 96 };
            ListingIconPreview.Source = iconBmp;
            ListingIconPreview.Visibility = Visibility.Visible;
            ListingFallbackIcon.Visibility = Visibility.Collapsed;
        }

        if (images.FeatureGraphic is not null && Uri.TryCreate(images.FeatureGraphic.Url, UriKind.Absolute, out Uri? fgUri))
        {
            BitmapImage fgBmp = new(fgUri) { DecodePixelWidth = 256, DecodePixelHeight = 128 };
            FeatureGraphicPreview.Source = fgBmp;
            FeatureGraphicPreview.Visibility = Visibility.Visible;
            FeatureGraphicFallbackIcon.Visibility = Visibility.Collapsed;
        }
        else
        {
            FeatureGraphicPreview.Visibility = Visibility.Collapsed;
            FeatureGraphicFallbackIcon.Visibility = Visibility.Visible;
        }

        PhoneScreenshots.Clear();
        foreach (ListingImageAsset shot in images.PhoneScreenshots)
        {
            if (Uri.TryCreate(shot.Url, UriKind.Absolute, out Uri? shotUri))
            {
                PhoneScreenshots.Add(new ListingScreenshotViewModel
                {
                    Id = shot.Id,
                    ImageSource = new BitmapImage(shotUri) { DecodePixelWidth = 140, DecodePixelHeight = 240 }
                });
            }
        }
    }

    private async void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingListings || LanguageComboBox.SelectedItem is not LanguageOption lang)
        {
            return;
        }

        PopulateListingFields(lang.Code);
        await LoadListingImagesAsync(lang.Code);
    }

    private void PopulateListingFields(string language)
    {
        ListingInfo? match = _listings.FirstOrDefault(l =>
            string.Equals(l.Language, language, StringComparison.OrdinalIgnoreCase));

        ListingTitleBox.Text = match?.Title ?? string.Empty;
        ListingShortDescBox.Text = match?.ShortDescription ?? string.Empty;
        ListingFullDescBox.Text = match?.FullDescription ?? string.Empty;
        UpdateListingCounters();
    }

    private void DiscardListingChanges_Click(object sender, RoutedEventArgs e)
    {
        PopulateListingFields(GetSelectedLanguageCode());
    }

    private void ListingTitleBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateListingCounters();
    private void ListingShortDescBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateListingCounters();
    private void ListingFullDescBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateListingCounters();

    private void UpdateListingCounters()
    {
        TitleCounterText.Text = $"{ListingTitleBox.Text.Length} / 30";
        ShortDescCounterText.Text = $"{ListingShortDescBox.Text.Length} / 80";
        FullDescCounterText.Text = $"{ListingFullDescBox.Text.Length} / 4000";
    }

    private async Task LoadReviewsAsync()
    {
        if (_app is null || ShellContext.Current is null)
        {
            return;
        }

        SetBusy(true);
        ReviewsInfoBar.IsOpen = false;
        try
        {
            IReadOnlyList<ReviewItem> items = await ShellContext.Current.ApiService.GetReviewsAsync(_app.PackageName);
            Reviews.Clear();
            foreach (ReviewItem item in items)
            {
                Reviews.Add(new ReviewRowViewModel(item));
            }

            if (Reviews.Count == 0)
            {
                ShowInfo(ReviewsInfoBar, InfoBarSeverity.Informational, "No recent reviews",
                    "Google Play Reviews API returns reviews posted or updated within the last 7 days.");
            }
        }
        catch (Exception ex)
        {
            ShowInfo(ReviewsInfoBar, InfoBarSeverity.Error, "Failed to load reviews", PlayApiService.DescribeError(ex));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task LoadVitalsAsync()
    {
        if (_app is null || ShellContext.Current is null)
        {
            return;
        }

        SetBusy(true);
        VitalsInfoBar.IsOpen = false;
        try
        {
            VitalsSummary summary = await ShellContext.Current.ApiService.GetVitalsSummaryAsync(_app.PackageName);
            CrashRateValueText.Text = summary.CrashRateDisplay;
            PerceivedCrashText.Text = $"User-perceived: {summary.UserPerceivedCrashRateDisplay}";
            AnrRateValueText.Text = summary.AnrRateDisplay;
            PerceivedAnrText.Text = $"User-perceived: {summary.UserPerceivedAnrRateDisplay}";
            DistinctUsersText.Text = summary.ActiveUsersDisplay;

            ShowInfo(
                VitalsInfoBar,
                summary.HasData ? InfoBarSeverity.Informational : InfoBarSeverity.Warning,
                summary.HasData ? "Play Developer Reporting" : "Vitals Notice",
                summary.StatusMessage);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void PickAabButton_Click(object sender, RoutedEventArgs e)
    {
        if (ShellContext.Current is null)
        {
            return;
        }

        FileOpenPicker picker = new();
        InitializeWithWindow.Initialize(picker, ShellContext.Current.WindowHandle);
        picker.FileTypeFilter.Add(".aab");
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;

        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            SetSelectedLocalAab(file.Path, file.Name);
        }
    }

    private void AabDropZone_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Drop .aab bundle";
            e.DragUIOverride.IsCaptionVisible = true;
            AabDropZone.BorderBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
            AabDropZone.BorderThickness = new Thickness(1.5);
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }

    private void AabDropZone_DragLeave(object sender, DragEventArgs e)
    {
        RestoreDropZoneBorder();
    }

    private async void AabDropZone_Drop(object sender, DragEventArgs e)
    {
        RestoreDropZoneBorder();
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
        StorageFile? aabFile = items
            .OfType<StorageFile>()
            .FirstOrDefault(f => string.Equals(Path.GetExtension(f.Path), ".aab", StringComparison.OrdinalIgnoreCase));

        if (aabFile is null)
        {
            ShowInfo(ReleasesInfoBar, InfoBarSeverity.Warning, "Invalid file dropped",
                "Please drop an Android App Bundle (.aab) file.");
            return;
        }

        ReleasesInfoBar.IsOpen = false;
        SetSelectedLocalAab(aabFile.Path, aabFile.Name);
    }

    private void RestoreDropZoneBorder()
    {
        AabDropZone.BorderBrush = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"];
        AabDropZone.BorderThickness = new Thickness(1);
    }

    private void SetSelectedLocalAab(string filePath, string fileName)
    {
        _selectedAabPath = filePath;
        _selectedExistingVersionCode = null;
        ClearLibraryDropdownSelection();

        long sizeBytes = new FileInfo(filePath).Length;
        double mb = sizeBytes / (1024.0 * 1024.0);
        SelectedAabText.Text = $"Local file: {fileName} ({mb:0.1} MB)";
        AabDropSelectedFileText.Text = fileName;
        AabDropSelectedFileText.Visibility = Visibility.Visible;
        UploadSubmitButton.Content = "Upload & Submit Release";
        ClearBundleSelectionButton.Visibility = Visibility.Visible;
    }

    private void PopulateUploadedBundles()
    {
        int? activeCode = _selectedExistingVersionCode;

        _isSuppressingBundleSelection = true;
        try
        {
            FilteredUploadedBundles.Clear();
            foreach (UploadedBundleOption item in _allUploadedBundles)
            {
                FilteredUploadedBundles.Add(item);
            }

            if (activeCode is int code)
            {
                int idx = FilteredUploadedBundles.ToList().FindIndex(b => b.VersionCode == code);
                UploadedBundleComboBox.SelectedIndex = idx;
            }
            else
            {
                UploadedBundleComboBox.SelectedIndex = -1;
            }

            UploadedBundleComboBox.PlaceholderText = _allUploadedBundles.Count == 0
                ? "No uploaded bundles found"
                : $"Select uploaded version ({_allUploadedBundles.Count})...";
        }
        finally
        {
            _isSuppressingBundleSelection = false;
        }
    }

    private void UploadedBundleComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSuppressingBundleSelection || UploadedBundleComboBox.SelectedItem is not UploadedBundleOption option)
        {
            return;
        }

        _selectedAabPath = null;
        _selectedExistingVersionCode = option.VersionCode;
        AabDropSelectedFileText.Text = string.Empty;
        AabDropSelectedFileText.Visibility = Visibility.Collapsed;

        SelectedAabText.Text = $"From library: {option.DisplayLabel}";
        UploadSubmitButton.Content = "Submit Release";
        ClearBundleSelectionButton.Visibility = Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(option.ExistingReleaseNotes) &&
            (string.IsNullOrWhiteSpace(ReleaseNotesBox.Text) ||
             string.Equals(ReleaseNotesBox.Text.Trim(), _lastAutoPopulatedNotes.Trim(), StringComparison.Ordinal)))
        {
            ReleaseNotesBox.Text = option.ExistingReleaseNotes;
            _lastAutoPopulatedNotes = option.ExistingReleaseNotes;
        }
    }

    private void ClearLibraryDropdownSelection()
    {
        _isSuppressingBundleSelection = true;
        try
        {
            UploadedBundleComboBox.SelectedIndex = -1;
        }
        finally
        {
            _isSuppressingBundleSelection = false;
        }
    }

    private void ClearBundleSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        ResetReleaseForm();
    }

    private void ResetReleaseForm()
    {
        _selectedAabPath = null;
        _selectedExistingVersionCode = null;
        ClearLibraryDropdownSelection();
        AabDropSelectedFileText.Text = string.Empty;
        AabDropSelectedFileText.Visibility = Visibility.Collapsed;
        SelectedAabText.Text = "No bundle selected (browse, drop .aab, or choose from library)";
        UploadSubmitButton.Content = "Upload & Submit Release";
        ClearBundleSelectionButton.Visibility = Visibility.Collapsed;
        ReleaseNotesBox.Text = string.Empty;
        _lastAutoPopulatedNotes = string.Empty;
        ReleaseTrackComboBox.SelectedItem = ReleaseTrackComboBox.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => item.IsEnabled);
        RolloutPercentSlider.Value = 100;
        DraftToggle.IsOn = false;
    }

    private async void UploadSubmitButton_Click(object sender, RoutedEventArgs e)
    {
        if (_app is null || ShellContext.Current is null)
        {
            return;
        }

        if (_selectedExistingVersionCode is null && string.IsNullOrWhiteSpace(_selectedAabPath))
        {
            ShowInfo(ReleasesInfoBar, InfoBarSeverity.Warning, "Select a bundle",
                "Browse or drop an .aab file, or select an already-uploaded version from the library dropdown.");
            return;
        }

        string trackName = (ReleaseTrackComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "production";
        double fraction = Math.Clamp(RolloutPercentSlider.Value / 100.0, 0.01, 1.0);
        bool isDraft = DraftToggle.IsOn;

        UploadSubmitButton.IsEnabled = false;
        UploadProgressBar.Visibility = Visibility.Visible;
        ReleasesInfoBar.IsOpen = false;

        Progress<string> progress = new(msg => UploadStatusText.Text = msg);

        try
        {
            UploadReleaseResult result = _selectedExistingVersionCode is int existingVersionCode
                ? await ShellContext.Current.ApiService.PromoteExistingBundleAsync(
                    _app.PackageName,
                    existingVersionCode,
                    trackName,
                    ReleaseNotesBox.Text,
                    fraction,
                    isDraft,
                    progress)
                : await ShellContext.Current.ApiService.UploadReleaseAsync(
                    _app.PackageName,
                    _selectedAabPath!,
                    trackName,
                    ReleaseNotesBox.Text,
                    fraction,
                    isDraft,
                    progress);

            ShowInfo(
                ReleasesInfoBar,
                result.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error,
                result.Success ? "Release Submitted" : "Release Submission Failed",
                result.Message);

            if (result.Success)
            {
                ResetReleaseForm();
                await LoadReleasesAsync();
            }
        }
        catch (Exception ex)
        {
            ShowInfo(ReleasesInfoBar, InfoBarSeverity.Error, "Release Submission Failed",
                PlayApiService.DescribeError(ex));
        }
        finally
        {
            UploadProgressBar.Visibility = Visibility.Collapsed;
            UploadStatusText.Text = string.Empty;
            UploadSubmitButton.IsEnabled = true;
        }
    }

    private async void SaveListingButton_Click(object sender, RoutedEventArgs e)
    {
        if (_app is null || ShellContext.Current is null)
        {
            return;
        }

        string lang = GetSelectedLanguageCode();
        SaveListingButton.IsEnabled = false;
        SetBusy(true);
        try
        {
            await ShellContext.Current.ApiService.UpdateListingAsync(
                _app.PackageName,
                lang,
                ListingTitleBox.Text,
                ListingShortDescBox.Text,
                ListingFullDescBox.Text);

            ShowInfo(ListingInfoBar, InfoBarSeverity.Success, "Store Listing Published",
                $"Updated {lang} store listing for {_app.PackageName}.");
            await LoadListingsAsync();
        }
        catch (Exception ex)
        {
            ShowInfo(ListingInfoBar, InfoBarSeverity.Error, "Update Failed", PlayApiService.DescribeError(ex));
        }
        finally
        {
            SetBusy(false);
            SaveListingButton.IsEnabled = true;
        }
    }

    private async void UploadListingImageByTag_Click(object sender, RoutedEventArgs e)
    {
        if (_app is null || ShellContext.Current is null ||
            sender is not Button btn || btn.Tag is not string typeTag)
        {
            return;
        }

        FileOpenPicker picker = new();
        InitializeWithWindow.Initialize(picker, ShellContext.Current.WindowHandle);
        picker.FileTypeFilter.Add(".png");
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");

        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        EditsResource.ImagesResource.UploadMediaUpload.ImageTypeEnum imageType = typeTag switch
        {
            "featureGraphic" => EditsResource.ImagesResource.UploadMediaUpload.ImageTypeEnum.FeatureGraphic,
            "phoneScreenshots" => EditsResource.ImagesResource.UploadMediaUpload.ImageTypeEnum.PhoneScreenshots,
            _ => EditsResource.ImagesResource.UploadMediaUpload.ImageTypeEnum.Icon
        };

        string lang = GetSelectedLanguageCode();
        SetBusy(true);
        try
        {
            await ShellContext.Current.ApiService.UploadImageAsync(_app.PackageName, lang, imageType, file.Path);
            ShowInfo(ListingInfoBar, InfoBarSeverity.Success, "Image Uploaded",
                $"Uploaded {file.Name} to {typeTag} ({lang}).");
            await LoadListingImagesAsync(lang);
        }
        catch (Exception ex)
        {
            ShowInfo(ListingInfoBar, InfoBarSeverity.Error, "Image Upload Failed", PlayApiService.DescribeError(ex));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void DeleteScreenshotButton_Click(object sender, RoutedEventArgs e)
    {
        if (_app is null || ShellContext.Current is null ||
            sender is not Button btn || btn.Tag is not ListingScreenshotViewModel shot ||
            string.IsNullOrWhiteSpace(shot.Id))
        {
            return;
        }

        string lang = GetSelectedLanguageCode();
        SetBusy(true);
        try
        {
            await ShellContext.Current.ApiService.DeleteListingImageAsync(
                _app.PackageName,
                lang,
                EditsResource.ImagesResource.DeleteRequest.ImageTypeEnum.PhoneScreenshots,
                shot.Id);
            PhoneScreenshots.Remove(shot);
            ShowInfo(ListingInfoBar, InfoBarSeverity.Success, "Screenshot Removed",
                $"Removed screenshot from {lang}.");
        }
        catch (Exception ex)
        {
            ShowInfo(ListingInfoBar, InfoBarSeverity.Error, "Remove Failed", PlayApiService.DescribeError(ex));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void SendReviewReplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_app is null || ShellContext.Current is null ||
            sender is not Button btn || btn.Tag is not ReviewRowViewModel vm)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(vm.ReplyDraft))
        {
            ShowInfo(ReviewsInfoBar, InfoBarSeverity.Warning, "Reply required", "Enter a reply before sending.");
            return;
        }

        btn.IsEnabled = false;
        try
        {
            await ShellContext.Current.ApiService.ReplyToReviewAsync(_app.PackageName, vm.ReviewId, vm.ReplyDraft);
            vm.DeveloperReply = vm.ReplyDraft.Trim();
            vm.ReplyDraft = string.Empty;
            ShowInfo(ReviewsInfoBar, InfoBarSeverity.Success, "Reply Sent",
                $"Published reply to {vm.AuthorName}.");
        }
        catch (Exception ex)
        {
            ShowInfo(ReviewsInfoBar, InfoBarSeverity.Error, "Reply Failed", PlayApiService.DescribeError(ex));
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) => await LoadActiveTabAsync();

    private void OpenWebConsoleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_app is null || ShellContext.Current is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_app.WebAppUrl))
        {
            ShellContext.Current.OpenWebFallback(_app.WebAppUrl);
        }
        else
        {
            ShellContext.Current.OpenWebFallback("app-list");
        }
    }

    private void SetBusy(bool busy)
    {
        BusyRing.IsActive = busy;
        BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void ShowInfo(InfoBar bar, InfoBarSeverity severity, string title, string message)
    {
        bar.Severity = severity;
        bar.Title = title;
        bar.Message = message;
        bar.IsOpen = true;
    }
}
