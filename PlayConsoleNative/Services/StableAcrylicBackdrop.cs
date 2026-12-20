using System;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace PlayConsoleNative.Services;

/// <summary>
/// Custom SystemBackdrop wrapping DesktopAcrylicController with explicit theme-matched
/// TintColor and FallbackColor (never pure black) so minimize/maximize/resize/pane
/// transitions do not expose black fallback frames.
/// </summary>
public sealed class StableAcrylicBackdrop : SystemBackdrop
{
    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _configuration;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);

        if (!DesktopAcrylicController.IsSupported())
        {
            return;
        }

        _configuration = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
        // Keep acrylic active rather than snapping abruptly to opaque fallback on transient focus/resize shifts.
        _configuration.IsInputActive = true;

        _controller = new DesktopAcrylicController
        {
            Kind = DesktopAcrylicKind.Thin
        };

        ApplyThemeColors(_configuration.Theme);

        _controller.AddSystemBackdropTarget(connectedTarget);
        _controller.SetSystemBackdropConfiguration(_configuration);
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(
        ICompositionSupportsSystemBackdrop target,
        XamlRoot xamlRoot)
    {
        base.OnDefaultSystemBackdropConfigurationChanged(target, xamlRoot);

        if (_controller is null || _configuration is null)
        {
            return;
        }

        SystemBackdropConfiguration updated = GetDefaultSystemBackdropConfiguration(target, xamlRoot);
        _configuration.Theme = updated.Theme;
        _configuration.HighContrastBackgroundColor = updated.HighContrastBackgroundColor;
        _configuration.IsInputActive = true;

        ApplyThemeColors(_configuration.Theme);
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);

        _controller?.Dispose();
        _controller = null;
        _configuration = null;
    }

    private void ApplyThemeColors(SystemBackdropTheme theme)
    {
        if (_controller is null)
        {
            return;
        }

        if (theme == SystemBackdropTheme.Dark)
        {
            _controller.TintColor = Color.FromArgb(255, 32, 32, 32);
            _controller.TintOpacity = 0.45f;
            _controller.LuminosityOpacity = 0.85f;
            _controller.FallbackColor = Color.FromArgb(255, 32, 32, 32);
        }
        else
        {
            _controller.TintColor = Color.FromArgb(255, 243, 243, 243);
            _controller.TintOpacity = 0.35f;
            _controller.LuminosityOpacity = 0.85f;
            _controller.FallbackColor = Color.FromArgb(255, 243, 243, 243);
        }
    }
}

internal static class Win32WindowStyling
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int GCLP_HBRBACKGROUND = -10;

    private static nint _lightBrush = CreateSolidBrush(0x00F3F3F3); // COLORREF 0x00BBGGRR
    private static nint _darkBrush = CreateSolidBrush(0x00202020);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("gdi32.dll")]
    private static extern nint CreateSolidBrush(int crColor);

    [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW")]
    private static extern nint SetClassLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    public static void ApplyWindowThemeSurface(nint hwnd, bool isDark)
    {
        if (hwnd == 0)
        {
            return;
        }

        int useDark = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));

        nint brush = isDark ? _darkBrush : _lightBrush;
        if (brush != 0)
        {
            _ = SetClassLongPtr(hwnd, GCLP_HBRBACKGROUND, brush);
        }
    }
}
