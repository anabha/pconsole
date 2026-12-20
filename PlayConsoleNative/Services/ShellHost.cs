using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using PlayConsoleNative.Services;

namespace PlayConsoleNative;

public sealed record AppDetailNavigationArgs(TrackedApp App, string InitialTab = "Releases");

/// <summary>
/// Shared shell bridge used by native WinUI 3 pages to coordinate navigation,
/// configuration, Play API calls, and fallback WebView2 actions.
/// </summary>
public interface IShellHost
{
    AppConfigService ConfigService { get; }
    PlayApiService ApiService { get; }
    IReadOnlyList<TrackedApp> CurrentApps { get; }
    nint WindowHandle { get; }

    void NavigateToHome();
    void NavigateToApp(TrackedApp app, string initialTab = "Releases");
    void SyncSidebarAppTab(TrackedApp app, string tab);
    void NavigateToSettings();
    void OpenWebFallback(string relativeOrAbsoluteUrl);
    Task ShowAddAppDialogAsync();
    Task<ApiDiscoverResult> SyncAppsAsync();
    void RemoveTrackedApp(string packageName);
    void ApplyTheme(string themePreference);
    void ApplyBackdrop(string backdropPreference);
}

public static class ShellContext
{
    public static IShellHost? Current { get; set; }
}
