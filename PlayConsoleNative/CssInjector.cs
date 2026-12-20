using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.Web.WebView2.Core;

namespace PlayConsoleNative;

/// <summary>
/// Minimal, layout-safe CSS injector for the fallback WebView2 view on play.google.com.
/// Never injects on accounts.google.com, never automates DOM clicks, and watches
/// Assets/fluent-play-console.css for live edits.
/// </summary>
public sealed class CssInjector : IDisposable
{
    private const string PlayConsoleHost = "play.google.com";
    private const string StyleElementId = "win11-fluent-override";
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(200);

    private readonly CoreWebView2 _coreWebView2;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly string _cssFilePath;
    private readonly object _debounceLock = new();

    private AccentPalette _accentPalette;
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _debounceCts;
    private string? _documentCreatedScriptId;
    private bool _disposed;

    public CssInjector(
        CoreWebView2 coreWebView2,
        DispatcherQueue dispatcherQueue,
        string cssFilePath,
        AccentPalette initialAccentPalette)
    {
        _coreWebView2 = coreWebView2 ?? throw new ArgumentNullException(nameof(coreWebView2));
        _dispatcherQueue = dispatcherQueue ?? throw new ArgumentNullException(nameof(dispatcherQueue));
        _cssFilePath = cssFilePath ?? throw new ArgumentNullException(nameof(cssFilePath));
        _accentPalette = initialAccentPalette;
    }

    public async Task InitializeAsync()
    {
        string css = await ReadCssWithRetryAsync().ConfigureAwait(true);
        await RegisterDocumentCreatedScriptAsync(css, _accentPalette).ConfigureAwait(true);
        StartFileWatcher();
    }

    public async Task ReloadCssAsync()
    {
        if (_disposed)
        {
            return;
        }

        string css = await ReadCssWithRetryAsync().ConfigureAwait(true);
        await RegisterDocumentCreatedScriptAsync(css, _accentPalette).ConfigureAwait(true);
        await PushAllIfPlayConsoleAsync(css, _accentPalette).ConfigureAwait(true);
    }

    public async Task UpdateAccentPaletteAsync(AccentPalette accentPalette)
    {
        if (_disposed)
        {
            return;
        }

        _accentPalette = accentPalette;
        string css = await ReadCssWithRetryAsync().ConfigureAwait(true);
        await RegisterDocumentCreatedScriptAsync(css, _accentPalette).ConfigureAwait(true);
        await PushAccentOnlyIfPlayConsoleAsync(_accentPalette).ConfigureAwait(true);
    }

    public async Task InjectIfPlayConsoleAsync()
    {
        if (_disposed || !IsCurrentPagePlayConsole())
        {
            return;
        }

        string css = await ReadCssWithRetryAsync().ConfigureAwait(true);
        await PushAllIfPlayConsoleAsync(css, _accentPalette).ConfigureAwait(true);
    }

    private bool IsCurrentPagePlayConsole()
    {
        string source = _coreWebView2.Source;
        return Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) &&
               uri.Host.Equals(PlayConsoleHost, StringComparison.OrdinalIgnoreCase);
    }

    private async Task RegisterDocumentCreatedScriptAsync(string css, AccentPalette accent)
    {
        if (_disposed)
        {
            return;
        }

        if (!string.IsNullOrEmpty(_documentCreatedScriptId))
        {
            _coreWebView2.RemoveScriptToExecuteOnDocumentCreated(_documentCreatedScriptId);
            _documentCreatedScriptId = null;
        }

        string bootstrapScript = BuildBootstrapperScript(css, accent);
        _documentCreatedScriptId = await _coreWebView2
            .AddScriptToExecuteOnDocumentCreatedAsync(bootstrapScript);
    }

    private async Task PushAllIfPlayConsoleAsync(string css, AccentPalette accent)
    {
        if (_disposed || !IsCurrentPagePlayConsole())
        {
            return;
        }

        string script = BuildBootstrapperScript(css, accent);
        await _coreWebView2.ExecuteScriptAsync(script);
    }

    private async Task PushAccentOnlyIfPlayConsoleAsync(AccentPalette accent)
    {
        if (_disposed || !IsCurrentPagePlayConsole())
        {
            return;
        }

        string script = BuildAccentOnlyScript(accent);
        await _coreWebView2.ExecuteScriptAsync(script);
    }

    private static string BuildBootstrapperScript(string css, AccentPalette accent)
    {
        string jsonCss = JsonSerializer.Serialize(css);
        string jsonStyleId = JsonSerializer.Serialize(StyleElementId);
        string jsonHost = JsonSerializer.Serialize(PlayConsoleHost);
        string jsonLight = JsonSerializer.Serialize(accent.LightHex);
        string jsonDark = JsonSerializer.Serialize(accent.DarkHex);
        string jsonHover = JsonSerializer.Serialize(accent.HoverHex);
        string jsonPressed = JsonSerializer.Serialize(accent.PressedHex);

        return $$"""
            (() => {
              if (window.location.hostname !== {{jsonHost}}) return;

              const STYLE_ID = {{jsonStyleId}};
              const state = window.__win11FluentState = window.__win11FluentState || {
                cssText: {{jsonCss}},
                light: {{jsonLight}},
                dark: {{jsonDark}},
                hover: {{jsonHover}},
                pressed: {{jsonPressed}},
                sharedSheet: null,
                observer: null,
                isUpdating: false
              };

              state.cssText = {{jsonCss}};
              state.light = {{jsonLight}};
              state.dark = {{jsonDark}};
              state.hover = {{jsonHover}};
              state.pressed = {{jsonPressed}};

              const applyAccentTokens = () => {
                const root = document.documentElement;
                if (!root) return;
                const isDark = window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches;
                root.style.setProperty('--win-accent-light', state.light);
                root.style.setProperty('--win-accent-dark', state.dark);
                root.style.setProperty('--win-accent', isDark ? state.dark : state.light);
                root.style.setProperty('--win-accent-hover', state.hover);
                root.style.setProperty('--win-accent-pressed', state.pressed);
              };

              const ensureStyleCascadeLast = () => {
                if (state.isUpdating) return;
                state.isUpdating = true;
                try {
                  applyAccentTokens();
                  const targetParent = document.head || document.documentElement;
                  if (!targetParent) return;

                  let styleApplied = false;
                  try {
                    let style = document.getElementById(STYLE_ID);
                    if (!style) {
                      style = document.createElement('style');
                      style.id = STYLE_ID;
                      style.type = 'text/css';
                    }
                    if (style.textContent !== state.cssText) {
                      style.textContent = state.cssText;
                    }
                    if (style.parentElement !== targetParent || targetParent.lastElementChild !== style) {
                      targetParent.appendChild(style);
                    }
                    styleApplied = style.sheet !== null;
                  } catch {
                    styleApplied = false;
                  }

                  if (!styleApplied && 'adoptedStyleSheets' in document && typeof CSSStyleSheet !== 'undefined') {
                    if (!state.sharedSheet) {
                      state.sharedSheet = new CSSStyleSheet();
                    }
                    state.sharedSheet.replaceSync(state.cssText);
                    if (!document.adoptedStyleSheets.includes(state.sharedSheet)) {
                      document.adoptedStyleSheets = [...document.adoptedStyleSheets, state.sharedSheet];
                    }
                  }
                } finally {
                  state.isUpdating = false;
                }
              };

              state.applyTokens = applyAccentTokens;

              const attachObserver = () => {
                const target = document.head || document.documentElement;
                if (!target) return;
                if (state.observer) {
                  state.observer.disconnect();
                }
                const observer = new MutationObserver(() => {
                  if (state.isUpdating) return;
                  const head = document.head || document.documentElement;
                  const style = document.getElementById(STYLE_ID);
                  if (!style || (head && head.lastElementChild !== style)) {
                    ensureStyleCascadeLast();
                  }
                });
                observer.observe(target, { childList: true });
                state.observer = observer;
              };

              const init = () => {
                ensureStyleCascadeLast();
                attachObserver();
              };

              applyAccentTokens();
              if (document.head || document.documentElement) {
                init();
              } else {
                document.addEventListener('DOMContentLoaded', init, { once: true });
              }

              if (window.matchMedia && !state.mediaBound) {
                state.mediaBound = true;
                window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', applyAccentTokens);
              }
            })();
            """;
    }

    private static string BuildAccentOnlyScript(AccentPalette accent)
    {
        string jsonHost = JsonSerializer.Serialize(PlayConsoleHost);
        string jsonLight = JsonSerializer.Serialize(accent.LightHex);
        string jsonDark = JsonSerializer.Serialize(accent.DarkHex);
        string jsonHover = JsonSerializer.Serialize(accent.HoverHex);
        string jsonPressed = JsonSerializer.Serialize(accent.PressedHex);

        return $$"""
            (() => {
              if (window.location.hostname !== {{jsonHost}}) return;
              const state = window.__win11FluentState;
              if (state) {
                state.light = {{jsonLight}};
                state.dark = {{jsonDark}};
                state.hover = {{jsonHover}};
                state.pressed = {{jsonPressed}};
                if (state.applyTokens) state.applyTokens();
              }
            })();
            """;
    }

    private void StartFileWatcher()
    {
        string? directory = Path.GetDirectoryName(_cssFilePath);
        string fileName = Path.GetFileName(_cssFilePath);

        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName) || !Directory.Exists(directory))
        {
            return;
        }

        _watcher = new FileSystemWatcher(directory, fileName)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            IncludeSubdirectories = false,
            EnableRaisingEvents = true
        };

        _watcher.Changed += OnCssFileEvent;
        _watcher.Created += OnCssFileEvent;
        _watcher.Renamed += OnCssFileRenamed;
    }

    private void OnCssFileEvent(object sender, FileSystemEventArgs e) => ScheduleDebouncedReload();

    private void OnCssFileRenamed(object sender, RenamedEventArgs e)
    {
        if (string.Equals(e.FullPath, _cssFilePath, StringComparison.OrdinalIgnoreCase))
        {
            ScheduleDebouncedReload();
        }
    }

    private void ScheduleDebouncedReload()
    {
        if (_disposed)
        {
            return;
        }

        CancellationTokenSource cts;
        lock (_debounceLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            cts = _debounceCts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(DebounceDelay, cts.Token).ConfigureAwait(false);
                if (cts.IsCancellationRequested || _disposed)
                {
                    return;
                }

                _dispatcherQueue.TryEnqueue(async () =>
                {
                    if (!_disposed)
                    {
                        await ReloadCssAsync().ConfigureAwait(true);
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Expected when rapid saves reset the debounce window.
            }
        });
    }

    private async Task<string> ReadCssWithRetryAsync()
    {
        if (!File.Exists(_cssFilePath))
        {
            return string.Empty;
        }

        const int maxAttempts = 5;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                using FileStream stream = new(
                    _cssFilePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using StreamReader reader = new(stream);
                return await reader.ReadToEndAsync().ConfigureAwait(false);
            }
            catch (IOException) when (attempt < maxAttempts - 1)
            {
                await Task.Delay(40).ConfigureAwait(false);
            }
        }

        return string.Empty;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnCssFileEvent;
            _watcher.Created -= OnCssFileEvent;
            _watcher.Renamed -= OnCssFileRenamed;
            _watcher.Dispose();
            _watcher = null;
        }

        lock (_debounceLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }
    }
}
