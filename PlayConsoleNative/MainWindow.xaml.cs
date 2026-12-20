using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Web.WebView2.Core;
using PlayConsoleNative.Services;
using PlayConsoleNative.Views;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace PlayConsoleNative;

/// <summary>
/// Live Windows 11 system accent color palette synced from UISettings.
/// </summary>
public readonly record struct AccentPalette(
    string LightHex,
    string DarkHex,
    string HoverHex,
    string PressedHex);

/// <summary>
/// Quick-jump destination shown in the native title bar AutoSuggestBox.
/// </summary>
public sealed record QuickJumpRoute(string Title, string RouteTag);

/// <summary>
/// Main Windows 11 Hybrid App shell: native WinUI 3 TitleBar + NavigationView +
/// native XAML pages powered by Google Play APIs, with WebView2 strictly as fallback.
/// </summary>
public sealed partial class MainWindow : Window, IShellHost
{
    private const string PlayConsoleHomeUrl = "https://play.google.com/console";

    private static readonly QuickJumpRoute[] StaticQuickJumpRoutes =
    [
        new("Home", "native:home"),
        new("Add app", "action:add-app"),
        new("Inbox / Notifications (Web)", "web:notifications"),
        new("Users & permissions (Web)", "web:users-and-permissions"),
        new("Order management (Web)", "web:orders"),
        new("Download reports (Web)", "web:download-reports/statistics"),
        new("Activity log (Web)", "web:activity-log"),
        new("Policy status (Web)", "web:policy-overview"),
        new("Account details (Web)", "web:account-details"),
        new("Settings", "settings")
    ];

    [GeneratedRegex(@"^https://play\.google\.com/console/u/\d+/developers/\d+", RegexOptions.IgnoreCase)]
    private static partial Regex DeveloperBaseRegex();

    private readonly UISettings _uiSettings = new();
    private readonly AppConfigService _configService = new();
    private readonly PlayApiService _apiService;
    private readonly List<NavigationViewItem> _dynamicAppNavItems = [];

    private List<TrackedApp> _currentApps = [];
    private CssInjector? _cssInjector;
    private bool _isWebViewInitialized;
    private bool _isInitializingWebView;
    private bool _isSyncingNavSelection;
    private string _themePreference = "System";

    public AppConfigService ConfigService => _configService;
    public PlayApiService ApiService => _apiService;
    public IReadOnlyList<TrackedApp> CurrentApps => _currentApps;
    public nint WindowHandle => WindowNative.GetWindowHandle(this);

    public MainWindow()
    {
        InitializeComponent();

        _apiService = new PlayApiService(_configService);
        ShellContext.Current = this;

        ApplyTheme(_configService.Config.ThemePreference ?? "System", persist: false);
        ApplyBackdrop(_configService.Config.BackdropPreference ?? "Mica", persist: false);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        FallbackWebView.DefaultBackgroundColor = Color.FromArgb(0, 0, 0, 0);

        ConfigureWindowChrome();

        RootGrid.Loaded += (_, _) => QueuePassthroughRegionUpdate();
        AppTitleBar.SizeChanged += (_, _) => QueuePassthroughRegionUpdate();
        TitleBarSearchBox.SizeChanged += (_, _) => QueuePassthroughRegionUpdate();

        RootGrid.ActualThemeChanged += (_, _) => UpdateTitleBarCaptionColors();
        _uiSettings.ColorValuesChanged += UISettings_ColorValuesChanged;
        Closed += MainWindow_Closed;

        _currentApps = _configService.LoadApps();
        RebuildSidebarApps();

        _isSyncingNavSelection = true;
        NavView.SelectedItem = HomeNavItem;
        _isSyncingNavSelection = false;

        NavigateToHome();
    }

    private void ConfigureWindowChrome()
    {
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "PlayConsole.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            UpdateTitleBarCaptionColors();
            AppWindow.Changed += AppWindow_Changed;
        }
        else
        {
            Win32WindowStyling.ApplyWindowThemeSurface(WindowHandle, RootGrid.ActualTheme == ElementTheme.Dark);
        }
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidSizeChange || args.DidPresenterChange)
        {
            QueuePassthroughRegionUpdate();
        }
    }

    private void QueuePassthroughRegionUpdate()
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdateTitleBarPassthroughRegions);
    }

    private void UpdateTitleBarPassthroughRegions()
    {
        if (RootGrid.XamlRoot is null)
        {
            return;
        }

        if (AppWindow.Presenter is OverlappedPresenter presenter &&
            presenter.State == OverlappedPresenterState.Minimized)
        {
            return;
        }

        double scale = RootGrid.XamlRoot.RasterizationScale;
        if (scale <= 0)
        {
            scale = 1.0;
        }

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            double rightInsetDip = AppWindow.TitleBar.RightInset / scale;
            double safeRightMargin = Math.Max(156.0, Math.Ceiling(rightInsetDip) + 12.0);
            if (Math.Abs(TitleBarRightButtons.Margin.Right - safeRightMargin) > 0.5)
            {
                TitleBarRightButtons.Margin = new Thickness(0, 0, safeRightMargin, 0);
                // Re-run once layout settles on the new margin instead of calling synchronous UpdateLayout mid-resize.
                QueuePassthroughRegionUpdate();
                return;
            }
        }

        FrameworkElement[] interactiveElements =
        [
            TitleBarBackButton,
            PaneToggleButton,
            TitleBarSearchBox,
            RefreshButton,
            ThemeToggleButton,
            DevToolsButton,
            TitleBarSettingsButton
        ];

        List<RectInt32> passthroughRects = new(interactiveElements.Length);
        foreach (FrameworkElement element in interactiveElements)
        {
            if (element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                continue;
            }

            GeneralTransform transform = element.TransformToVisual(null);
            Rect bounds = transform.TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

            passthroughRects.Add(new RectInt32(
                (int)Math.Floor(bounds.X * scale),
                (int)Math.Floor(bounds.Y * scale),
                (int)Math.Ceiling(bounds.Width * scale),
                (int)Math.Ceiling(bounds.Height * scale)));
        }

        InputNonClientPointerSource nonClientInputSrc =
            InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        nonClientInputSrc.SetRegionRects(NonClientRegionKind.Passthrough, passthroughRects.ToArray());
    }

    public async Task<ApiDiscoverResult> SyncAppsAsync()
    {
        ApiDiscoverResult result = await _apiService.DiscoverAppsAsync();
        _currentApps = _configService.LoadApps();
        RebuildSidebarApps();
        return result with { Apps = _currentApps };
    }

    public void RemoveTrackedApp(string packageName)
    {
        _currentApps = _configService.RemoveApp(packageName);
        RebuildSidebarApps();
    }

    private void RebuildSidebarApps()
    {
        MyAppsNavItem.MenuItems.Clear();
        _dynamicAppNavItems.Clear();

        foreach (TrackedApp app in _currentApps)
        {
            NavigationViewItem item = new()
            {
                Content = new TextBlock
                {
                    Text = app.DisplayName,
                    FontSize = 13,
                    TextTrimming = TextTrimming.CharacterEllipsis
                },
                Tag = $"native:app:{app.PackageName}:Releases",
                Icon = CreateSidebarAppIcon(app.IconUrl),
                IsExpanded = false
            };
            AutomationProperties.SetName(item, app.DisplayName);
            ToolTipService.SetToolTip(item, $"{app.DisplayName}\n{app.PackageName}");

            AddAppRoute(item, app.PackageName, "Releases", "Releases", "\uE7C3");
            AddAppRoute(item, app.PackageName, "Testers", "Testers", "\uE716");
            AddAppRoute(item, app.PackageName, "Listing", "Store listing", "\uE8A5");
            AddAppRoute(item, app.PackageName, "Reviews", "Reviews", "\uE90A");
            AddAppRoute(item, app.PackageName, "Vitals", "Vitals", "\uE950");
            item.MenuItems.Add(new NavigationViewItem
            {
                Content = "Open in Web",
                Tag = $"webapp:{app.PackageName}",
                Icon = new FontIcon { Glyph = "\uE8A7" }
            });

            MyAppsNavItem.MenuItems.Add(item);
            _dynamicAppNavItems.Add(item);
        }

        NavigationViewItem addAppChild = new()
        {
            Content = "Add app",
            Tag = "action:add-app",
            SelectsOnInvoked = false,
            Icon = new FontIcon { Glyph = "\uE710" }
        };
        AutomationProperties.SetName(addAppChild, "Add app");
        MyAppsNavItem.MenuItems.Add(addAppChild);
    }

    private static void AddAppRoute(NavigationViewItem parent, string packageName, string tab, string label, string glyph)
    {
        parent.MenuItems.Add(new NavigationViewItem
        {
            Content = label,
            Tag = $"native:app:{packageName}:{tab}",
            Icon = new FontIcon { Glyph = glyph }
        });
    }

    private static IconElement CreateSidebarAppIcon(string? iconUrl)
    {
        if (!string.IsNullOrWhiteSpace(iconUrl) &&
            Uri.TryCreate(iconUrl, UriKind.Absolute, out Uri? uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return new ImageIcon
            {
                Source = new BitmapImage(uri) { DecodePixelWidth = 40, DecodePixelHeight = 40 },
                Width = 20,
                Height = 20
            };
        }

        return new FontIcon { Glyph = "\uECAA" };
    }

    public void NavigateToHome()
    {
        ShowNativeFrame();
        TitleBarBreadcrumbText.Text = "Play Console";
        NativeFrame.Navigate(typeof(HomePage));
        SelectNavItem(HomeNavItem);
        UpdateBackButtonState();
    }

    public void NavigateToApp(TrackedApp app, string initialTab = "Releases")
    {
        ShowNativeFrame();
        TitleBarBreadcrumbText.Text = $"Play Console  ›  {app.DisplayName}";
        NativeFrame.Navigate(typeof(AppDetailPage), new AppDetailNavigationArgs(app, initialTab));

        SelectSidebarAppRoute(app, initialTab);
        UpdateBackButtonState();
    }

    public void SyncSidebarAppTab(TrackedApp app, string tab)
    {
        SelectSidebarAppRoute(app, tab);
    }

    private void SelectSidebarAppRoute(TrackedApp app, string tab)
    {
        NavigationViewItem? parent = _dynamicAppNavItems.FirstOrDefault(i =>
            i.Tag is string t &&
            t.StartsWith($"native:app:{app.PackageName}:", StringComparison.OrdinalIgnoreCase));
        if (parent is null)
        {
            return;
        }

        MyAppsNavItem.IsExpanded = true;
        parent.IsExpanded = true;

        NavigationViewItem? child = parent.MenuItems
            .OfType<NavigationViewItem>()
            .FirstOrDefault(c => string.Equals(c.Tag as string, $"native:app:{app.PackageName}:{tab}", StringComparison.OrdinalIgnoreCase));

        SelectNavItem(child ?? parent);
    }

    public void NavigateToSettings()
    {
        ShowNativeFrame();
        TitleBarBreadcrumbText.Text = "Play Console  ›  Settings";
        NativeFrame.Navigate(typeof(SettingsPage));
        if (NavView.SettingsItem is NavigationViewItemBase settingsItem)
        {
            SelectNavItem(settingsItem);
        }

        UpdateBackButtonState();
    }

    public async void OpenWebFallback(string relativeOrAbsoluteUrl)
    {
        ShowFallbackWebView();
        TitleBarBreadcrumbText.Text = "Play Console  ›  Web Console";

        bool ready = await EnsureFallbackWebViewInitializedAsync();
        if (!ready || FallbackWebView.CoreWebView2 is null)
        {
            return;
        }

        string targetUrl;
        if (Uri.TryCreate(relativeOrAbsoluteUrl, UriKind.Absolute, out Uri? abs) &&
            (abs.Scheme == Uri.UriSchemeHttps || abs.Scheme == Uri.UriSchemeHttp))
        {
            targetUrl = abs.ToString();
        }
        else if (!string.IsNullOrWhiteSpace(_configService.Config.LastDeveloperBaseUrl))
        {
            string cleanRel = relativeOrAbsoluteUrl.TrimStart('/');
            targetUrl = $"{_configService.Config.LastDeveloperBaseUrl.TrimEnd('/')}/{cleanRel}";
        }
        else
        {
            targetUrl = PlayConsoleHomeUrl;
        }

        FallbackWebView.CoreWebView2.Navigate(targetUrl);
    }

    private void ShowNativeFrame()
    {
        NativeFrame.Visibility = Visibility.Visible;
        FallbackWebView.Visibility = Visibility.Collapsed;
        SetNavigationProgress(false);
        UpdateBackButtonState();
    }

    private void ShowFallbackWebView()
    {
        NativeFrame.Visibility = Visibility.Collapsed;
        FallbackWebView.Visibility = Visibility.Visible;
        UpdateBackButtonState();
    }

    private async Task<bool> EnsureFallbackWebViewInitializedAsync()
    {
        if (_isWebViewInitialized && FallbackWebView.CoreWebView2 is not null)
        {
            return true;
        }

        if (_isInitializingWebView)
        {
            while (_isInitializingWebView)
            {
                await Task.Delay(50);
            }
            return _isWebViewInitialized;
        }

        _isInitializingWebView = true;
        try
        {
            SetNavigationProgress(true);
            FallbackWebView.DefaultBackgroundColor = Color.FromArgb(0, 0, 0, 0);

            string userDataFolder = Path.Combine(_configService.AppDataDirectory, "WebView2Data");
            Directory.CreateDirectory(userDataFolder);

            CoreWebView2Environment environment =
                await CoreWebView2Environment.CreateWithOptionsAsync(null, userDataFolder, null);

            await FallbackWebView.EnsureCoreWebView2Async(environment);

            CoreWebView2? core = FallbackWebView.CoreWebView2;
            if (core is null)
            {
                return false;
            }

            // Keep default Edge UserAgent and security defaults intact for Google Sign-In & 2FA.
            core.NavigationStarting += (_, _) => SetNavigationProgress(true);
            core.NavigationCompleted += CoreWebView2_NavigationCompleted;
            core.SourceChanged += CoreWebView2_SourceChanged;
            core.HistoryChanged += (_, _) => UpdateBackButtonState();
            core.NewWindowRequested += CoreWebView2_NewWindowRequested;

            ApplyThemeToWebView(core);

            string cssPath = Path.Combine(AppContext.BaseDirectory, "Assets", "fluent-play-console.css");
            _cssInjector = new CssInjector(
                core,
                DispatcherQueue,
                cssPath,
                ReadCurrentAccentPalette());
            await _cssInjector.InitializeAsync();

            _isWebViewInitialized = true;
            DevToolsButton.IsEnabled = true;
            UpdateBackButtonState();
            return true;
        }
        catch (Exception ex)
        {
            SetNavigationProgress(false);
            Debug.WriteLine($"Fallback WebView2 initialization failed: {ex}");
            return false;
        }
        finally
        {
            _isInitializingWebView = false;
        }
    }

    private void CoreWebView2_SourceChanged(CoreWebView2 sender, CoreWebView2SourceChangedEventArgs args)
    {
        CaptureDeveloperBaseUrl(sender.Source);
    }

    private async void CoreWebView2_NavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        SetNavigationProgress(false);
        CaptureDeveloperBaseUrl(sender.Source);
        UpdateBackButtonState();

        if (args.IsSuccess && _cssInjector is not null)
        {
            await _cssInjector.InjectIfPlayConsoleAsync();
        }
    }

    private void CaptureDeveloperBaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        Match devMatch = DeveloperBaseRegex().Match(url);
        if (devMatch.Success &&
            !string.Equals(_configService.Config.LastDeveloperBaseUrl, devMatch.Value, StringComparison.OrdinalIgnoreCase))
        {
            _configService.Config.LastDeveloperBaseUrl = devMatch.Value;
            _configService.SaveConfig();
        }
    }

    private async void CoreWebView2_NewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? targetUri))
        {
            return;
        }

        string host = targetUri.Host;
        bool isAllowedInApp =
            host.Equals("play.google.com", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase);

        args.Handled = true;

        if (isAllowedInApp)
        {
            sender.Navigate(args.Uri);
        }
        else
        {
            await Launcher.LaunchUriAsync(targetUri);
        }
    }

    public async Task ShowAddAppDialogAsync()
    {
        if (RootGrid.XamlRoot is null)
        {
            return;
        }

        TextBox packageBox = new()
        {
            Header = "Android Package Name",
            PlaceholderText = "e.g. com.tyson.rupeeflow"
        };

        TextBox nameBox = new()
        {
            Header = "Display Name (optional)",
            PlaceholderText = "Fetched from Play Store listing if left blank"
        };

        TextBlock hintText = new()
        {
            Text = "Validates package access using your Service Account and saves it to apps.json.",
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        };

        StackPanel panel = new() { Spacing = 12 };
        panel.Children.Add(packageBox);
        panel.Children.Add(nameBox);
        panel.Children.Add(hintText);

        ContentDialog dialog = new()
        {
            Title = "Add Google Play App",
            Content = panel,
            PrimaryButtonText = "Add App",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        string pkg = packageBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(pkg))
        {
            return;
        }

        try
        {
            (TrackedApp added, _) = await _apiService.ValidateAndAddAppAsync(pkg, nameBox.Text);
            _currentApps = _configService.LoadApps();
            RebuildSidebarApps();
            NavigateToApp(added);
        }
        catch (Exception ex)
        {
            ContentDialog errDialog = new()
            {
                Title = "Could Not Verify Package",
                Content = $"{PlayApiService.DescribeError(ex)}\n\nSave '{pkg}' locally anyway?",
                PrimaryButtonText = "Save Locally",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = RootGrid.XamlRoot
            };

            if (await errDialog.ShowAsync() == ContentDialogResult.Primary)
            {
                TrackedApp fallbackApp = new()
                {
                    PackageName = pkg,
                    DisplayName = string.IsNullOrWhiteSpace(nameBox.Text) ? pkg : nameBox.Text.Trim(),
                    IsFromApi = false
                };
                _currentApps = _configService.AddOrUpdateApp(fallbackApp);
                RebuildSidebarApps();
                NavigateToApp(fallbackApp);
            }
        }
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_isSyncingNavSelection)
        {
            return;
        }

        if (args.IsSettingsSelected)
        {
            NavigateToSettings();
            return;
        }

        if (args.SelectedItemContainer is NavigationViewItem item && item.Tag is string tag)
        {
            HandleNavTag(tag);
        }
    }

    private async void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is NavigationViewItem item &&
            item.Tag is string tag &&
            string.Equals(tag, "action:add-app", StringComparison.Ordinal))
        {
            await ShowAddAppDialogAsync();
        }
    }

    private void HandleNavTag(string tag)
    {
        if (string.Equals(tag, "native:home", StringComparison.Ordinal))
        {
            NavigateToHome();
        }
        else if (string.Equals(tag, "native:my-apps", StringComparison.Ordinal))
        {
            MyAppsNavItem.IsExpanded = !MyAppsNavItem.IsExpanded;
        }
        else if (tag.StartsWith("native:app:", StringComparison.Ordinal))
        {
            string route = tag["native:app:".Length..];
            int separator = route.LastIndexOf(':');
            string pkg = separator > 0 ? route[..separator] : route;
            string tab = separator > 0 ? route[(separator + 1)..] : "Releases";
            TrackedApp? app = _currentApps.FirstOrDefault(a =>
                string.Equals(a.PackageName, pkg, StringComparison.OrdinalIgnoreCase));
            if (app is not null)
            {
                NavigateToApp(app, tab);
            }
        }
        else if (tag.StartsWith("webapp:", StringComparison.Ordinal))
        {
            string pkg = tag["webapp:".Length..];
            TrackedApp? app = _currentApps.FirstOrDefault(a =>
                string.Equals(a.PackageName, pkg, StringComparison.OrdinalIgnoreCase));
            OpenWebFallback(app?.WebAppUrl ?? "app-list");
        }
        else if (tag.StartsWith("web:", StringComparison.Ordinal))
        {
            OpenWebFallback(tag["web:".Length..]);
        }
        else if (string.Equals(tag, "settings", StringComparison.Ordinal))
        {
            NavigateToSettings();
        }
    }

    private void SelectNavItem(NavigationViewItemBase target)
    {
        if (ReferenceEquals(NavView.SelectedItem, target))
        {
            return;
        }

        _isSyncingNavSelection = true;
        try
        {
            NavView.SelectedItem = target;
        }
        finally
        {
            _isSyncingNavSelection = false;
        }
    }

    private void NativeFrame_Navigated(object sender, NavigationEventArgs e)
    {
        if (FallbackWebView.Visibility == Visibility.Collapsed)
        {
            if (e.Content is HomePage)
            {
                TitleBarBreadcrumbText.Text = "Play Console";
                SelectNavItem(HomeNavItem);
            }
            else if (e.Content is SettingsPage && NavView.SettingsItem is NavigationViewItemBase settingsItem)
            {
                TitleBarBreadcrumbText.Text = "Play Console  ›  Settings";
                SelectNavItem(settingsItem);
            }
        }

        UpdateBackButtonState();
    }

    private void UpdateBackButtonState()
    {
        if (FallbackWebView.Visibility == Visibility.Visible)
        {
            TitleBarBackButton.IsEnabled = true;
            return;
        }

        TitleBarBackButton.IsEnabled = NativeFrame.CanGoBack;
    }

    private void TitleBarBackButton_Click(object sender, RoutedEventArgs e)
    {
        if (FallbackWebView.Visibility == Visibility.Visible)
        {
            if (_isWebViewInitialized && FallbackWebView.CanGoBack)
            {
                FallbackWebView.GoBack();
            }
            else
            {
                NavigateToHome();
            }
            return;
        }

        if (NativeFrame.CanGoBack)
        {
            NativeFrame.GoBack();
        }
    }

    private void PaneToggleButton_Click(object sender, RoutedEventArgs e)
    {
        NavView.IsPaneOpen = !NavView.IsPaneOpen;
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (FallbackWebView.Visibility == Visibility.Visible && _isWebViewInitialized)
        {
            FallbackWebView.Reload();
            return;
        }

        if (NativeFrame.Content is HomePage homePage)
        {
            await SyncAppsAsync();
            await homePage.LoadDashboardAsync(queryApiOnEmpty: false);
        }
        else if (NativeFrame.Content is AppDetailPage detailPage)
        {
            await detailPage.RefreshAsync();
        }
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        string next = _themePreference switch
        {
            "System" => "Light",
            "Light" => "Dark",
            _ => "System"
        };
        ApplyTheme(next);
    }

    private void DevToolsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isWebViewInitialized && FallbackWebView.CoreWebView2 is not null)
        {
            FallbackWebView.CoreWebView2.OpenDevToolsWindow();
        }
    }

    private void TitleBarSettingsButton_Click(object sender, RoutedEventArgs e) => NavigateToSettings();

    private void TitleBarSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
        {
            return;
        }

        string query = sender.Text.Trim();
        IEnumerable<QuickJumpRoute> appRoutes = _currentApps.Select(a =>
            new QuickJumpRoute($"{a.DisplayName} ({a.PackageName})", $"native:app:{a.PackageName}"));

        IEnumerable<QuickJumpRoute> allRoutes = appRoutes.Concat(StaticQuickJumpRoutes);
        IEnumerable<QuickJumpRoute> matches = string.IsNullOrEmpty(query)
            ? allRoutes
            : allRoutes.Where(r => r.Title.Contains(query, StringComparison.OrdinalIgnoreCase));

        sender.ItemsSource = matches.ToArray();
    }

    private void TitleBarSearchBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is QuickJumpRoute route)
        {
            sender.Text = route.Title;
        }
    }

    private async void TitleBarSearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        string? tag = (args.ChosenSuggestion as QuickJumpRoute)?.RouteTag;
        if (string.IsNullOrEmpty(tag))
        {
            string query = args.QueryText.Trim();
            if (string.IsNullOrEmpty(query))
            {
                return;
            }

            IEnumerable<QuickJumpRoute> allRoutes = _currentApps
                .Select(a => new QuickJumpRoute($"{a.DisplayName} ({a.PackageName})", $"native:app:{a.PackageName}"))
                .Concat(StaticQuickJumpRoutes);

            tag = allRoutes.FirstOrDefault(r =>
                r.Title.Contains(query, StringComparison.OrdinalIgnoreCase))?.RouteTag;
        }

        if (string.IsNullOrEmpty(tag))
        {
            return;
        }

        if (tag == "action:add-app")
        {
            await ShowAddAppDialogAsync();
        }
        else
        {
            HandleNavTag(tag);
        }
    }

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.F5)
        {
            RefreshButton_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.F12 && _isWebViewInitialized && FallbackWebView.CoreWebView2 is not null)
        {
            FallbackWebView.CoreWebView2.OpenDevToolsWindow();
            e.Handled = true;
        }
    }

    public void ApplyTheme(string themePreference) => ApplyTheme(themePreference, persist: true);

    private void ApplyTheme(string themePreference, bool persist)
    {
        _themePreference = themePreference;
        RootGrid.RequestedTheme = themePreference switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        if (ThemeToggleIcon is not null && ThemeToggleButton is not null)
        {
            (string glyph, string tip) = themePreference switch
            {
                "Light" => ("\uE706", "Theme: Light"),
                "Dark" => ("\uE708", "Theme: Dark"),
                _ => ("\uE793", "Theme: System")
            };
            ThemeToggleIcon.Glyph = glyph;
            ToolTipService.SetToolTip(ThemeToggleButton, tip);
        }

        UpdateTitleBarCaptionColors();

        if (_isWebViewInitialized && FallbackWebView.CoreWebView2 is not null)
        {
            ApplyThemeToWebView(FallbackWebView.CoreWebView2);
            if (FallbackWebView.Visibility == Visibility.Visible &&
                Uri.TryCreate(FallbackWebView.CoreWebView2.Source, UriKind.Absolute, out Uri? currentUri) &&
                currentUri.Host.Equals("play.google.com", StringComparison.OrdinalIgnoreCase))
            {
                // PreferredColorScheme takes effect when Play Console creates its document.
                FallbackWebView.Reload();
            }
        }

        if (persist)
        {
            _configService.Config.ThemePreference = themePreference;
            _configService.SaveConfig();
        }
    }

    public void ApplyBackdrop(string backdropPreference) => ApplyBackdrop(backdropPreference, persist: true);

    private void ApplyBackdrop(string backdropPreference, bool persist)
    {
        SystemBackdrop = backdropPreference switch
        {
            "MicaAlt" => new MicaBackdrop { Kind = MicaKind.BaseAlt },
            "Acrylic" => DesktopAcrylicController.IsSupported()
                ? new StableAcrylicBackdrop()
                : new MicaBackdrop { Kind = MicaKind.Base },
            _ => new MicaBackdrop { Kind = MicaKind.Base }
        };

        if (persist)
        {
            _configService.Config.BackdropPreference = backdropPreference;
            _configService.SaveConfig();
        }
    }

    private void ApplyThemeToWebView(CoreWebView2 core)
    {
        core.Profile.PreferredColorScheme = _themePreference switch
        {
            "Light" => CoreWebView2PreferredColorScheme.Light,
            "Dark" => CoreWebView2PreferredColorScheme.Dark,
            _ => CoreWebView2PreferredColorScheme.Auto
        };
    }

    private AccentPalette ReadCurrentAccentPalette()
    {
        Color accent = _uiSettings.GetColorValue(UIColorType.Accent);
        Color accentLight2 = _uiSettings.GetColorValue(UIColorType.AccentLight2);
        Color accentDark1 = _uiSettings.GetColorValue(UIColorType.AccentDark1);
        Color accentDark2 = _uiSettings.GetColorValue(UIColorType.AccentDark2);

        return new AccentPalette(
            LightHex: $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}",
            DarkHex: $"#{accentLight2.R:X2}{accentLight2.G:X2}{accentLight2.B:X2}",
            HoverHex: $"#{accentDark1.R:X2}{accentDark1.G:X2}{accentDark1.B:X2}",
            PressedHex: $"#{accentDark2.R:X2}{accentDark2.G:X2}{accentDark2.B:X2}");
    }

    private void UISettings_ColorValuesChanged(UISettings sender, object args)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            UpdateTitleBarCaptionColors();
            if (_isWebViewInitialized && _cssInjector is not null)
            {
                await _cssInjector.UpdateAccentPaletteAsync(ReadCurrentAccentPalette());
            }
        });
    }

    private void UpdateTitleBarCaptionColors()
    {
        bool isDark = RootGrid.ActualTheme == ElementTheme.Dark;
        Win32WindowStyling.ApplyWindowThemeSurface(WindowHandle, isDark);

        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        AppWindowTitleBar titleBar = AppWindow.TitleBar;

        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        if (isDark)
        {
            titleBar.ButtonForegroundColor = Colors.White;
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonPressedForegroundColor = Colors.White;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF);
        }
        else
        {
            titleBar.ButtonForegroundColor = Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A);
            titleBar.ButtonHoverForegroundColor = Colors.Black;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0x12, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedForegroundColor = Colors.Black;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0x20, 0x00, 0x00, 0x00);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0x80, 0x1A, 0x1A, 0x1A);
        }
    }

    private void SetNavigationProgress(bool active)
    {
        NavigationProgressBar.IsIndeterminate = active;
        NavigationProgressBar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _uiSettings.ColorValuesChanged -= UISettings_ColorValuesChanged;
        _cssInjector?.Dispose();
        _cssInjector = null;
    }
}
