using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PlayConsoleNative.Services;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace PlayConsoleNative.Views;

public sealed partial class SettingsPage : Page
{
    private bool _isInitializing;

    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        RefreshUi();
    }

    private void RefreshUi()
    {
        IShellHost? host = ShellContext.Current;
        if (host is null)
        {
            return;
        }

        _isInitializing = true;
        try
        {
            string? keyPath = host.ConfigService.GetEffectiveKeyPath();
            KeyPathText.Text = keyPath is not null
                ? keyPath
                : $"Not found (expected {host.ConfigService.DefaultServiceAccountKeyPath})";

            IReadOnlyList<TrackedApp> apps = host.CurrentApps;
            TrackedAppsListView.ItemsSource = apps;
            NoTrackedAppsText.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            string theme = host.ConfigService.Config.ThemePreference ?? "System";
            ThemeComboBox.SelectedIndex = theme switch
            {
                "Light" => 1,
                "Dark" => 2,
                _ => 0
            };

            string backdrop = host.ConfigService.Config.BackdropPreference ?? "Mica";
            BackdropComboBox.SelectedIndex = backdrop switch
            {
                "MicaAlt" => 1,
                "Acrylic" => 2,
                _ => 0
            };

            AppVersionText.Text = $"Version {GetAppVersionDisplay()}";
        }
        finally
        {
            _isInitializing = false;
        }
    }

    private static string GetAppVersionDisplay()
    {
        Assembly asm = typeof(SettingsPage).Assembly;
        string? infoVersion = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            return infoVersion.Split('+')[0];
        }

        Version? v = asm.GetName().Version;
        return v is not null ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.3";
    }

    private async void BrowseKeyButton_Click(object sender, RoutedEventArgs e)
    {
        IShellHost? host = ShellContext.Current;
        if (host is null)
        {
            return;
        }

        FileOpenPicker picker = new();
        InitializeWithWindow.Initialize(picker, host.WindowHandle);
        picker.FileTypeFilter.Add(".json");
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;

        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        try
        {
            // Copy securely into %LocalAppData%\PlayConsoleNative\service-account.json
            File.Copy(file.Path, host.ConfigService.DefaultServiceAccountKeyPath, overwrite: true);
            host.ConfigService.Config.ServiceAccountKeyPath = host.ConfigService.DefaultServiceAccountKeyPath;
            host.ConfigService.SaveConfig();
            host.ApiService.ResetClient();

            RefreshUi();
            ConnectionInfoBar.Severity = InfoBarSeverity.Success;
            ConnectionInfoBar.Title = "Key Updated";
            ConnectionInfoBar.Message = $"Saved key to {host.ConfigService.DefaultServiceAccountKeyPath}.";
            ConnectionInfoBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            ConnectionInfoBar.Severity = InfoBarSeverity.Error;
            ConnectionInfoBar.Title = "Key Copy Failed";
            ConnectionInfoBar.Message = PlayApiService.DescribeError(ex);
            ConnectionInfoBar.IsOpen = true;
        }
    }

    private async void TestSyncButton_Click(object sender, RoutedEventArgs e)
    {
        IShellHost? host = ShellContext.Current;
        if (host is null)
        {
            return;
        }

        TestSyncButton.IsEnabled = false;
        try
        {
            ApiDiscoverResult result = await host.SyncAppsAsync();
            RefreshUi();

            ConnectionInfoBar.Severity = result.ApiSucceeded ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
            ConnectionInfoBar.Title = result.ApiSucceeded ? "Connected" : "Connection Notice";
            ConnectionInfoBar.Message = result.StatusMessage;
            ConnectionInfoBar.IsOpen = true;
        }
        finally
        {
            TestSyncButton.IsEnabled = true;
        }
    }

    private async void AddAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (ShellContext.Current is not null)
        {
            await ShellContext.Current.ShowAddAppDialogAsync();
            RefreshUi();
        }
    }

    private void RemoveAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (ShellContext.Current is not null &&
            sender is Button btn &&
            btn.Tag is string packageName)
        {
            ShellContext.Current.RemoveTrackedApp(packageName);
            RefreshUi();
        }
    }

    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || ShellContext.Current is null ||
            ThemeComboBox.SelectedItem is not ComboBoxItem item ||
            item.Tag is not string theme)
        {
            return;
        }

        ShellContext.Current.ApplyTheme(theme);
    }

    private void BackdropComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || ShellContext.Current is null ||
            BackdropComboBox.SelectedItem is not ComboBoxItem item ||
            item.Tag is not string backdrop)
        {
            return;
        }

        ShellContext.Current.ApplyBackdrop(backdrop);
    }
}
