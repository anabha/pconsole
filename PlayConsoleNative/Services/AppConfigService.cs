using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PlayConsoleNative.Services;

/// <summary>
/// Persisted application configuration stored in %LocalAppData%\PlayConsoleNative\config.json.
/// </summary>
public sealed class AppConfig
{
    public string? ServiceAccountKeyPath { get; set; }
    public string? LastDeveloperBaseUrl { get; set; }
    public string ThemePreference { get; set; } = "System";
    public string BackdropPreference { get; set; } = "Mica";
}

/// <summary>
/// Persisted Play Console app entry stored in %LocalAppData%\PlayConsoleNative\apps.json.
/// </summary>
public sealed class TrackedApp
{
    public string PackageName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public string? WebAppUrl { get; set; }
    public bool IsFromApi { get; set; }
}

/// <summary>
/// Persisted reusable Google Group / tester group preset stored in
/// %LocalAppData%\PlayConsoleNative\tester-groups.json.
/// </summary>
public sealed class SavedTesterGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string GoogleGroupEmail { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
}

/// <summary>
/// Manages local JSON configuration, service account key path resolution,
/// and tracked Play Console apps under %LocalAppData%\PlayConsoleNative\.
/// </summary>
public sealed class AppConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string AppDataDirectory { get; }
    public string DefaultServiceAccountKeyPath { get; }
    public string ConfigFilePath { get; }
    public string AppsFilePath { get; }
    public string TesterGroupsFilePath { get; }

    public AppConfig Config { get; private set; } = new();

    public AppConfigService()
    {
        AppDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PlayConsoleNative");
        Directory.CreateDirectory(AppDataDirectory);

        DefaultServiceAccountKeyPath = Path.Combine(AppDataDirectory, "service-account.json");
        ConfigFilePath = Path.Combine(AppDataDirectory, "config.json");
        AppsFilePath = Path.Combine(AppDataDirectory, "apps.json");
        TesterGroupsFilePath = Path.Combine(AppDataDirectory, "tester-groups.json");

        LoadConfig();
    }

    public void LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigFilePath))
            {
                string json = File.ReadAllText(ConfigFilePath);
                AppConfig? loaded = JsonSerializer.Deserialize<AppConfig>(json);
                if (loaded is not null)
                {
                    Config = loaded;
                }
            }
        }
        catch
        {
            Config = new AppConfig();
        }

        if (string.IsNullOrWhiteSpace(Config.ServiceAccountKeyPath) &&
            File.Exists(DefaultServiceAccountKeyPath))
        {
            Config.ServiceAccountKeyPath = DefaultServiceAccountKeyPath;
            SaveConfig();
        }
    }

    public void SaveConfig()
    {
        Directory.CreateDirectory(AppDataDirectory);
        string json = JsonSerializer.Serialize(Config, JsonOptions);
        File.WriteAllText(ConfigFilePath, json);
    }

    public string? GetEffectiveKeyPath()
    {
        if (!string.IsNullOrWhiteSpace(Config.ServiceAccountKeyPath) &&
            File.Exists(Config.ServiceAccountKeyPath))
        {
            return Config.ServiceAccountKeyPath;
        }

        if (File.Exists(DefaultServiceAccountKeyPath))
        {
            return DefaultServiceAccountKeyPath;
        }

        return null;
    }

    public bool HasValidServiceAccountKey() => GetEffectiveKeyPath() is not null;

    public string? GetServiceAccountEmail()
    {
        string? keyPath = GetEffectiveKeyPath();
        if (string.IsNullOrWhiteSpace(keyPath) || !File.Exists(keyPath))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(keyPath));
            return doc.RootElement.TryGetProperty("client_email", out JsonElement emailEl)
                ? emailEl.GetString()
                : null;
        }
        catch
        {
            return null;
        }
    }

    public List<TrackedApp> LoadApps()
    {
        try
        {
            if (!File.Exists(AppsFilePath))
            {
                return [];
            }

            string json = File.ReadAllText(AppsFilePath);
            List<TrackedApp> apps = JsonSerializer.Deserialize<List<TrackedApp>>(json)?
                .Where(a => !string.IsNullOrWhiteSpace(a.PackageName))
                .OrderBy(a => string.IsNullOrWhiteSpace(a.DisplayName) ? a.PackageName : a.DisplayName,
                    StringComparer.CurrentCultureIgnoreCase)
                .ToList() ?? [];

            EnrichFromLegacyIconCache(apps);
            return apps;
        }
        catch
        {
            return [];
        }
    }

    private void EnrichFromLegacyIconCache(List<TrackedApp> apps)
    {
        string legacyCachePath = Path.Combine(AppDataDirectory, "apps-cache.json");
        if (!File.Exists(legacyCachePath) || apps.Count == 0)
        {
            return;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(legacyCachePath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            Dictionary<string, (string Url, string? IconUrl)> byName = new(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    string? name = prop.Value.TryGetProperty("Name", out JsonElement nEl) ? nEl.GetString() : null;
                    string? icon = prop.Value.TryGetProperty("IconUrl", out JsonElement iEl) ? iEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        byName[name.Trim()] = (prop.Name, icon);
                    }
                }
            }

            foreach (TrackedApp app in apps)
            {
                if (byName.TryGetValue(app.DisplayName, out (string Url, string? IconUrl) cached))
                {
                    if (string.IsNullOrWhiteSpace(app.IconUrl) && !string.IsNullOrWhiteSpace(cached.IconUrl))
                    {
                        app.IconUrl = cached.IconUrl;
                    }
                    if (string.IsNullOrWhiteSpace(app.WebAppUrl))
                    {
                        app.WebAppUrl = $"{cached.Url.TrimEnd('/')}/app-dashboard";
                    }
                }
            }
        }
        catch
        {
            // Optional icon enrichment only.
        }
    }

    public void SaveApps(IEnumerable<TrackedApp> apps)
    {
        Directory.CreateDirectory(AppDataDirectory);
        List<TrackedApp> normalized = apps
            .Where(a => !string.IsNullOrWhiteSpace(a.PackageName))
            .GroupBy(a => a.PackageName.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                TrackedApp first = g.First();
                return new TrackedApp
                {
                    PackageName = first.PackageName.Trim(),
                    DisplayName = string.IsNullOrWhiteSpace(first.DisplayName)
                        ? first.PackageName.Trim()
                        : first.DisplayName.Trim(),
                    IconUrl = first.IconUrl,
                    WebAppUrl = first.WebAppUrl,
                    IsFromApi = g.Any(x => x.IsFromApi)
                };
            })
            .OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        string json = JsonSerializer.Serialize(normalized, JsonOptions);
        File.WriteAllText(AppsFilePath, json);
    }

    public List<TrackedApp> AddOrUpdateApp(TrackedApp app)
    {
        List<TrackedApp> apps = LoadApps();
        int existingIndex = apps.FindIndex(a =>
            string.Equals(a.PackageName, app.PackageName, StringComparison.OrdinalIgnoreCase));

        if (existingIndex >= 0)
        {
            TrackedApp existing = apps[existingIndex];
            apps[existingIndex] = new TrackedApp
            {
                PackageName = app.PackageName.Trim(),
                DisplayName = string.IsNullOrWhiteSpace(app.DisplayName)
                    ? existing.DisplayName
                    : app.DisplayName.Trim(),
                IconUrl = !string.IsNullOrWhiteSpace(app.IconUrl) ? app.IconUrl : existing.IconUrl,
                WebAppUrl = !string.IsNullOrWhiteSpace(app.WebAppUrl) ? app.WebAppUrl : existing.WebAppUrl,
                IsFromApi = app.IsFromApi || existing.IsFromApi
            };
        }
        else
        {
            apps.Add(app);
        }

        SaveApps(apps);
        return LoadApps();
    }

    public List<TrackedApp> RemoveApp(string packageName)
    {
        List<TrackedApp> apps = LoadApps();
        apps.RemoveAll(a => string.Equals(a.PackageName, packageName, StringComparison.OrdinalIgnoreCase));
        SaveApps(apps);
        return LoadApps();
    }

    public List<SavedTesterGroup> LoadTesterGroups()
    {
        try
        {
            if (File.Exists(TesterGroupsFilePath))
            {
                string json = File.ReadAllText(TesterGroupsFilePath);
                List<SavedTesterGroup>? loaded = JsonSerializer.Deserialize<List<SavedTesterGroup>>(json);
                if (loaded is not null)
                {
                    return loaded
                        .Where(g => !string.IsNullOrWhiteSpace(g.GoogleGroupEmail))
                        .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
                        .ToList();
                }
            }
        }
        catch
        {
            // Ignore malformed local preset file.
        }

        return [];
    }

    public void SaveTesterGroups(IEnumerable<SavedTesterGroup> groups)
    {
        Directory.CreateDirectory(AppDataDirectory);
        List<SavedTesterGroup> normalized = groups
            .Where(g => !string.IsNullOrWhiteSpace(g.GoogleGroupEmail))
            .GroupBy(g => g.GoogleGroupEmail.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(grp =>
            {
                SavedTesterGroup first = grp.First();
                string email = first.GoogleGroupEmail.Trim();
                return new SavedTesterGroup
                {
                    Id = string.IsNullOrWhiteSpace(first.Id) ? Guid.NewGuid().ToString("N") : first.Id,
                    Name = string.IsNullOrWhiteSpace(first.Name) ? email : first.Name.Trim(),
                    GoogleGroupEmail = email,
                    Notes = first.Notes?.Trim() ?? string.Empty
                };
            })
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        string json = JsonSerializer.Serialize(normalized, JsonOptions);
        File.WriteAllText(TesterGroupsFilePath, json);
    }

    public List<SavedTesterGroup> AddOrUpdateTesterGroup(SavedTesterGroup group)
    {
        List<SavedTesterGroup> groups = LoadTesterGroups();
        groups.RemoveAll(g =>
            string.Equals(g.GoogleGroupEmail, group.GoogleGroupEmail.Trim(), StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(group.Id) && string.Equals(g.Id, group.Id, StringComparison.OrdinalIgnoreCase)));
        groups.Add(group);
        SaveTesterGroups(groups);
        return LoadTesterGroups();
    }

    public List<SavedTesterGroup> RemoveTesterGroup(string googleGroupEmail)
    {
        List<SavedTesterGroup> groups = LoadTesterGroups();
        groups.RemoveAll(g => string.Equals(g.GoogleGroupEmail, googleGroupEmail, StringComparison.OrdinalIgnoreCase));
        SaveTesterGroups(groups);
        return LoadTesterGroups();
    }
}
