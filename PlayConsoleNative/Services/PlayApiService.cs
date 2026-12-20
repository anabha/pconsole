using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Google;
using Google.Apis.AndroidPublisher.v3;
using Google.Apis.AndroidPublisher.v3.Data;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Playdeveloperreporting.v1beta1;
using Google.Apis.Playdeveloperreporting.v1beta1.Data;
using Google.Apis.Services;
using Google.Apis.Upload;

namespace PlayConsoleNative.Services;

public sealed record ApiDiscoverResult(
    IReadOnlyList<TrackedApp> Apps,
    bool ApiSucceeded,
    string StatusMessage);

public sealed record TrackSummary(
    string TrackName,
    string DisplayName,
    string Status,
    string VersionCodesDisplay,
    string RolloutDisplay,
    string ReleaseNotes,
    string ReleaseName = "");

public sealed record UploadedBundleSummary(
    int VersionCode,
    string TrackBadgesDisplay,
    string ReleaseNameDisplay,
    string ExistingReleaseNotes,
    string Sha256Short)
{
    public string DisplayLabel
    {
        get
        {
            string cleanName = ReleaseNameDisplay.Trim();
            string codePrefix = VersionCode.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(cleanName) &&
                cleanName.StartsWith(codePrefix, StringComparison.Ordinal))
            {
                string suffix = cleanName[codePrefix.Length..].Trim();
                return string.IsNullOrEmpty(suffix)
                    ? $"v{VersionCode}  •  {TrackBadgesDisplay}"
                    : $"v{VersionCode} {suffix}  •  {TrackBadgesDisplay}";
            }

            return string.IsNullOrWhiteSpace(cleanName)
                ? $"v{VersionCode}  •  {TrackBadgesDisplay}"
                : $"v{VersionCode} ({cleanName})  •  {TrackBadgesDisplay}";
        }
    }
}

public sealed record ReleasesWorkspaceData(
    IReadOnlyList<TrackSummary> Tracks,
    IReadOnlyList<UploadedBundleSummary> UploadedBundles);

public sealed record UploadReleaseResult(
    bool Success,
    long? VersionCode,
    string Message);

public sealed record ListingInfo(
    string Language,
    string Title,
    string ShortDescription,
    string FullDescription);

public sealed record ListingImageAsset(
    string Id,
    string Url);

public sealed record ListingImagesSummary(
    ListingImageAsset? Icon,
    ListingImageAsset? FeatureGraphic,
    IReadOnlyList<ListingImageAsset> PhoneScreenshots);

public sealed record TrackTestersInfo(
    string TrackName,
    string DisplayName,
    bool SupportsTestersApi,
    IReadOnlyList<string> GoogleGroups,
    string StatusNote,
    string ActiveReleaseSummary = "");

public sealed record TestersWorkspaceData(
    IReadOnlyList<TrackTestersInfo> Tracks,
    string ContactEmail,
    string ContactWebsite);

public sealed record ReviewItem(
    string ReviewId,
    string AuthorName,
    int StarRating,
    string CommentText,
    string AppVersionDisplay,
    string LastModifiedDisplay,
    string? DeveloperReply);

public sealed record VitalsSummary(
    bool HasData,
    string CrashRateDisplay,
    string UserPerceivedCrashRateDisplay,
    string AnrRateDisplay,
    string UserPerceivedAnrRateDisplay,
    string ActiveUsersDisplay,
    string StatusMessage);

/// <summary>
/// Wraps Google Play AndroidPublisher v3 and PlayDeveloperReporting v1beta1 APIs
/// using local Service Account credentials.
/// </summary>
public sealed class PlayApiService
{
    private const string ReportingScope = "https://www.googleapis.com/auth/playdeveloperreporting";
    private const string ApplicationName = "PlayConsoleNative";

    private readonly AppConfigService _configService;
    private readonly object _clientLock = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _packageEditLocks = new(StringComparer.OrdinalIgnoreCase);

    private AndroidPublisherService? _publisherService;
    private PlaydeveloperreportingService? _reportingService;
    private string? _loadedKeyPath;

    /// <summary>
    /// Turns a Google API response into the server's concrete reason instead of
    /// the SDK's generic "service has thrown an exception" wrapper.
    /// </summary>
    public static string DescribeError(Exception exception)
    {
        if (exception is null)
        {
            return "An unknown error occurred.";
        }

        if (exception is GoogleApiException googleError)
        {
            object? response = ReadProperty(googleError, "Error");
            string? status = ReadStringProperty(googleError, "HttpStatusCode");
            string? message = ReadStringProperty(response, "Message");
            List<string> details = [];

            if (ReadProperty(response, "Errors") is IEnumerable errors)
            {
                foreach (object? detail in errors)
                {
                    string? detailMessage = ReadStringProperty(detail, "Message");
                    string? reason = ReadStringProperty(detail, "Reason");
                    string? location = ReadStringProperty(detail, "Location");
                    string text = string.Join("; ", new[] { detailMessage, reason, location }
                        .Where(value => !string.IsNullOrWhiteSpace(value)));
                    if (!string.IsNullOrWhiteSpace(text) && !details.Contains(text, StringComparer.OrdinalIgnoreCase))
                    {
                        details.Add(text);
                    }
                }
            }

            List<string> lines = [];
            if (!string.IsNullOrWhiteSpace(status))
            {
                lines.Add($"Google Play response: {status}.");
            }
            if (!string.IsNullOrWhiteSpace(message))
            {
                lines.Add($"Reason: {message}");
            }
            lines.AddRange(details.Select(detail => $"Detail: {detail}"));

            if (lines.Count > 0)
            {
                return string.Join(Environment.NewLine, lines);
            }
        }

        Exception root = exception;
        while (root.InnerException is not null)
        {
            root = root.InnerException;
        }

        return string.Equals(exception.Message, root.Message, StringComparison.Ordinal)
            ? exception.Message
            : $"{exception.Message}{Environment.NewLine}Reason: {root.Message}";
    }

    private static object? ReadProperty(object? instance, string name) =>
        instance?.GetType().GetProperty(name)?.GetValue(instance);

    private static string? ReadStringProperty(object? instance, string name) =>
        ReadProperty(instance, name)?.ToString();

    private async Task<T> RunWithEditLockAsync<T>(string packageName, Func<Task<T>> action)
    {
        SemaphoreSlim gate = _packageEditLocks.GetOrAdd(packageName, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            return await action();
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task RunWithEditLockAsync(string packageName, Func<Task> action)
    {
        SemaphoreSlim gate = _packageEditLocks.GetOrAdd(packageName, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await action();
        }
        finally
        {
            gate.Release();
        }
    }

    public PlayApiService(AppConfigService configService)
    {
        _configService = configService ?? throw new ArgumentNullException(nameof(configService));
    }

    public void ResetClient()
    {
        lock (_clientLock)
        {
            _publisherService?.Dispose();
            _reportingService?.Dispose();
            _publisherService = null;
            _reportingService = null;
            _loadedKeyPath = null;
        }
    }

    private (AndroidPublisherService Publisher, PlaydeveloperreportingService Reporting) GetClients()
    {
        string? keyPath = _configService.GetEffectiveKeyPath();
        if (string.IsNullOrWhiteSpace(keyPath) || !File.Exists(keyPath))
        {
            throw new InvalidOperationException(
                "Service Account JSON key not found. Configure it in Settings.");
        }

        lock (_clientLock)
        {
            if (_publisherService is not null &&
                _reportingService is not null &&
                string.Equals(_loadedKeyPath, keyPath, StringComparison.OrdinalIgnoreCase))
            {
                return (_publisherService, _reportingService);
            }

            GoogleCredential credential = CredentialFactory
                .FromFile<ServiceAccountCredential>(keyPath)
                .ToGoogleCredential()
                .CreateScoped(AndroidPublisherService.Scope.Androidpublisher, ReportingScope);

            BaseClientService.Initializer initializer = new()
            {
                HttpClientInitializer = credential,
                ApplicationName = ApplicationName
            };

            _publisherService?.Dispose();
            _reportingService?.Dispose();

            _publisherService = new AndroidPublisherService(initializer);
            _reportingService = new PlaydeveloperreportingService(initializer);
            _loadedKeyPath = keyPath;

            return (_publisherService, _reportingService);
        }
    }

    /// <summary>
    /// Auto-discovers apps via PlaydeveloperreportingService.Apps.Search()
    /// and merges them with manually tracked apps in apps.json.
    /// </summary>
    public async Task<ApiDiscoverResult> DiscoverAppsAsync()
    {
        List<TrackedApp> localApps = _configService.LoadApps();

        if (!_configService.HasValidServiceAccountKey())
        {
            return new ApiDiscoverResult(
                localApps,
                false,
                "No Service Account JSON key configured yet.");
        }

        try
        {
            (_, PlaydeveloperreportingService reporting) = GetClients();
            List<TrackedApp> apiApps = [];
            string? pageToken = null;

            do
            {
                AppsResource.SearchRequest request = reporting.Apps.Search();
                request.PageSize = 50;
                if (!string.IsNullOrEmpty(pageToken))
                {
                    request.PageToken = pageToken;
                }

                GooglePlayDeveloperReportingV1beta1SearchAccessibleAppsResponse response =
                    await request.ExecuteAsync();

                if (response.Apps is not null)
                {
                    foreach (GooglePlayDeveloperReportingV1beta1App app in response.Apps)
                    {
                        if (string.IsNullOrWhiteSpace(app.PackageName))
                        {
                            continue;
                        }

                        apiApps.Add(new TrackedApp
                        {
                            PackageName = app.PackageName.Trim(),
                            DisplayName = string.IsNullOrWhiteSpace(app.DisplayName)
                                ? app.PackageName.Trim()
                                : app.DisplayName.Trim(),
                            IsFromApi = true
                        });
                    }
                }

                pageToken = response.NextPageToken;
            }
            while (!string.IsNullOrEmpty(pageToken));

            foreach (TrackedApp apiApp in apiApps)
            {
                localApps = _configService.AddOrUpdateApp(apiApp);
            }

            string msg = apiApps.Count > 0
                ? $"Connected. Synced {apiApps.Count} app(s) from Play Developer Reporting API."
                : "Connected, but Apps.Search() returned 0 apps. Ensure the Service Account has View app information permissions in Play Console, or add apps manually.";

            return new ApiDiscoverResult(localApps, true, msg);
        }
        catch (GoogleApiException ex)
        {
            string reportingError = DescribeError(ex);
            string? publisherProbeError = await ProbePublisherConnectionAsync(localApps);
            if (publisherProbeError is null)
            {
                return new ApiDiscoverResult(
                    localApps,
                    true,
                    "Connected to the Google Play Android Publisher API. App discovery could not run because the Play Developer Reporting API is unavailable for this account. " +
                    reportingError);
            }

            return new ApiDiscoverResult(
                localApps,
                false,
                $"Play Developer Reporting API: {reportingError}{Environment.NewLine}Android Publisher API: {publisherProbeError}");
        }
        catch (OperationCanceledException)
        {
            const string reportingError =
                "The request timed out or was cancelled before Google Play responded. Check the internet connection, firewall, proxy, and system clock.";
            string? publisherProbeError = await ProbePublisherConnectionAsync(localApps);
            if (publisherProbeError is null)
            {
                return new ApiDiscoverResult(
                    localApps,
                    true,
                    "Connected to the Google Play Android Publisher API. App discovery could not complete because the Play Developer Reporting API request timed out. " +
                    reportingError);
            }

            return new ApiDiscoverResult(
                localApps,
                false,
                $"Play Developer Reporting API: {reportingError}{Environment.NewLine}Android Publisher API: {publisherProbeError}");
        }
        catch (Exception ex)
        {
            return new ApiDiscoverResult(
                localApps,
                false,
                $"Could not sync apps via API: {DescribeError(ex)}");
        }
    }

    /// <summary>
    /// Confirms Publisher API access using an already tracked package. This is used when
    /// the optional Reporting API cannot enumerate apps for the account.
    /// </summary>
    private async Task<string?> ProbePublisherConnectionAsync(IReadOnlyList<TrackedApp> apps)
    {
        string? packageName = apps.FirstOrDefault(app => !string.IsNullOrWhiteSpace(app.PackageName))?.PackageName;
        if (string.IsNullOrWhiteSpace(packageName))
        {
            return "Not checked because no app is tracked yet. Add an app, then test again.";
        }

        try
        {
            return await RunWithEditLockAsync(packageName, async () =>
            {
                (AndroidPublisherService publisher, _) = GetClients();
                AppEdit edit = await publisher.Edits.Insert(new AppEdit(), packageName).ExecuteAsync();
                try
                {
                    await publisher.Edits.Tracks.List(packageName, edit.Id).ExecuteAsync();
                    return (string?)null;
                }
                finally
                {
                    try
                    {
                        await publisher.Edits.Delete(packageName, edit.Id).ExecuteAsync();
                    }
                    catch
                    {
                        // The temporary edit is automatically discarded by Google if deletion fails.
                    }
                }
            });
        }
        catch (Exception ex)
        {
            return DescribeError(ex);
        }
    }

    /// <summary>
    /// Validates a package name against AndroidPublisher v3 (when key is present)
    /// and saves it to apps.json.
    /// </summary>
    public async Task<(TrackedApp App, string Message)> ValidateAndAddAppAsync(
        string packageName,
        string? displayName)
    {
        string pkg = packageName.Trim();
        string resolvedName = string.IsNullOrWhiteSpace(displayName) ? pkg : displayName.Trim();
        string statusMessage = $"Added {pkg} to local apps list.";
        bool verifiedByApi = false;

        if (_configService.HasValidServiceAccountKey())
        {
            await RunWithEditLockAsync(pkg, async () =>
            {
                (AndroidPublisherService publisher, _) = GetClients();
                AppEdit edit = await publisher.Edits.Insert(new AppEdit(), pkg).ExecuteAsync();
                try
                {
                    ListingsListResponse listings = await publisher.Edits.Listings.List(pkg, edit.Id).ExecuteAsync();
                    Listing? preferred = listings.Listings?.FirstOrDefault(l =>
                        string.Equals(l.Language, "en-US", StringComparison.OrdinalIgnoreCase))
                        ?? listings.Listings?.FirstOrDefault();

                    if (string.IsNullOrWhiteSpace(displayName) && !string.IsNullOrWhiteSpace(preferred?.Title))
                    {
                        resolvedName = preferred.Title.Trim();
                    }

                    verifiedByApi = true;
                    statusMessage = $"Verified {pkg} via Google Play Android Publisher API.";
                }
                finally
                {
                    try
                    {
                        await publisher.Edits.Delete(pkg, edit.Id).ExecuteAsync();
                    }
                    catch
                    {
                        // Ignore edit cleanup failures.
                    }
                }
            });
        }

        TrackedApp saved = new()
        {
            PackageName = pkg,
            DisplayName = resolvedName,
            IsFromApi = verifiedByApi
        };

        _configService.AddOrUpdateApp(saved);
        return (saved, statusMessage);
    }

    public Task<IReadOnlyList<TrackSummary>> GetTracksAsync(string packageName) =>
        RunWithEditLockAsync(packageName, async () =>
        {
            (AndroidPublisherService publisher, _) = GetClients();
            AppEdit edit = await publisher.Edits.Insert(new AppEdit(), packageName).ExecuteAsync();

            try
            {
                TracksListResponse response = await publisher.Edits.Tracks.List(packageName, edit.Id).ExecuteAsync();
                return BuildTrackSummaries(response);
            }
            finally
            {
                try
                {
                    await publisher.Edits.Delete(packageName, edit.Id).ExecuteAsync();
                }
                catch
                {
                    // Ignore read-only edit cleanup errors.
                }
            }
        });

    public Task<ReleasesWorkspaceData> GetReleasesWorkspaceDataAsync(string packageName) =>
        RunWithEditLockAsync(packageName, async () =>
        {
            (AndroidPublisherService publisher, _) = GetClients();
            AppEdit edit = await publisher.Edits.Insert(new AppEdit(), packageName).ExecuteAsync();

            try
            {
                Task<TracksListResponse> tracksTask = publisher.Edits.Tracks.List(packageName, edit.Id).ExecuteAsync();
                Task<BundlesListResponse> bundlesTask = publisher.Edits.Bundles.List(packageName, edit.Id).ExecuteAsync();
                Task<ApksListResponse> apksTask = publisher.Edits.Apks.List(packageName, edit.Id).ExecuteAsync();

                await Task.WhenAll(tracksTask, bundlesTask, apksTask);

                TracksListResponse tracksResponse = tracksTask.Result;
                IReadOnlyList<TrackSummary> tracks = BuildTrackSummaries(tracksResponse);

                Dictionary<int, List<(string TrackDisplay, string ReleaseName, string Notes, int SortOrder)>> versionMeta = new();
                if (tracksResponse.Tracks is not null)
                {
                    foreach (Track track in tracksResponse.Tracks)
                    {
                        string trackName = track.TrackValue ?? "unknown";
                        string trackDisplay = FormatTrackDisplayName(trackName);
                        int sortOrder = GetTrackSortOrder(trackName);

                        if (track.Releases is null)
                        {
                            continue;
                        }

                        foreach (TrackRelease rel in track.Releases)
                        {
                            if (rel.VersionCodes is null)
                            {
                                continue;
                            }

                            string relName = rel.Name ?? string.Empty;
                            string relNotes = rel.ReleaseNotes?.FirstOrDefault()?.Text ?? string.Empty;
                            string statusTag = string.Equals(rel.Status, "draft", StringComparison.OrdinalIgnoreCase)
                                ? $"{trackDisplay} (Draft)"
                                : trackDisplay;

                            foreach (long? code in rel.VersionCodes)
                            {
                                if (code is not long rawCode)
                                {
                                    continue;
                                }

                                int vc = checked((int)rawCode);
                                if (!versionMeta.TryGetValue(vc, out List<(string, string, string, int)>? list))
                                {
                                    list = [];
                                    versionMeta[vc] = list;
                                }

                                list.Add((statusTag, relName, relNotes, sortOrder));
                            }
                        }
                    }
                }

                Dictionary<int, string> bundleHashes = new();
                if (bundlesTask.Result.Bundles is not null)
                {
                    foreach (Bundle b in bundlesTask.Result.Bundles)
                    {
                        if (b.VersionCode is int vc)
                        {
                            string sha = string.IsNullOrWhiteSpace(b.Sha256)
                                ? string.Empty
                                : b.Sha256[..Math.Min(12, b.Sha256.Length)];
                            bundleHashes.TryAdd(vc, sha);
                        }
                    }
                }

                if (apksTask.Result.Apks is not null)
                {
                    foreach (Apk a in apksTask.Result.Apks)
                    {
                        if (a.VersionCode is int vc)
                        {
                            string sha = string.IsNullOrWhiteSpace(a.Binary?.Sha256)
                                ? string.Empty
                                : a.Binary.Sha256[..Math.Min(12, a.Binary.Sha256.Length)];
                            bundleHashes.TryAdd(vc, sha);
                        }
                    }
                }

                foreach (int vc in versionMeta.Keys)
                {
                    bundleHashes.TryAdd(vc, string.Empty);
                }

                List<UploadedBundleSummary> uploadedBundles = bundleHashes
                    .OrderByDescending(kvp => kvp.Key)
                    .Select(kvp =>
                    {
                        int vc = kvp.Key;
                        if (versionMeta.TryGetValue(vc, out List<(string TrackDisplay, string ReleaseName, string Notes, int SortOrder)>? meta) && meta.Count > 0)
                        {
                            List<(string TrackDisplay, string ReleaseName, string Notes, int SortOrder)> ordered =
                                meta.OrderBy(m => m.SortOrder).ToList();
                            string trackBadges = string.Join(", ", ordered.Select(m => m.TrackDisplay).Distinct(StringComparer.OrdinalIgnoreCase));
                            string relName = ordered.Select(m => m.ReleaseName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? string.Empty;
                            string notes = ordered.Select(m => m.Notes).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? string.Empty;
                            return new UploadedBundleSummary(vc, trackBadges, relName, notes, kvp.Value);
                        }

                        return new UploadedBundleSummary(vc, "App bundle library", string.Empty, string.Empty, kvp.Value);
                    })
                    .ToList();

                return new ReleasesWorkspaceData(tracks, uploadedBundles);
            }
            finally
            {
                try
                {
                    await publisher.Edits.Delete(packageName, edit.Id).ExecuteAsync();
                }
                catch
                {
                    // Ignore read-only edit cleanup errors.
                }
            }
        });

    private static IReadOnlyList<TrackSummary> BuildTrackSummaries(TracksListResponse response)
    {
        List<TrackSummary> results = [];

        if (response.Tracks is not null)
        {
            foreach (Track track in response.Tracks)
            {
                string trackName = track.TrackValue ?? "unknown";
                TrackRelease? latest = track.Releases?.FirstOrDefault();
                string versions = latest?.VersionCodes is { Count: > 0 }
                    ? string.Join(", ", latest.VersionCodes)
                    : "None";
                string rollout = latest?.UserFraction is double fraction
                    ? $"{fraction * 100:0.#}%"
                    : latest?.Status is not null
                        ? "100%"
                        : "-";
                string notes = latest?.ReleaseNotes?.FirstOrDefault()?.Text ?? string.Empty;

                results.Add(new TrackSummary(
                    TrackName: trackName,
                    DisplayName: FormatTrackDisplayName(trackName),
                    Status: latest?.Status ?? "No releases",
                    VersionCodesDisplay: versions,
                    RolloutDisplay: rollout,
                    ReleaseNotes: notes,
                    ReleaseName: latest?.Name ?? string.Empty));
            }
        }

        return results
            .OrderBy(t => GetTrackSortOrder(t.TrackName))
            .ToList();
    }

    public Task<UploadReleaseResult> UploadReleaseAsync(
        string packageName,
        string aabPath,
        string trackName,
        string releaseNotes,
        double rolloutFraction,
        bool isDraft,
        IProgress<string>? progress = null)
    {
        if (!File.Exists(aabPath))
        {
            return Task.FromResult(new UploadReleaseResult(false, null, "Selected .aab file does not exist."));
        }

        return RunWithEditLockAsync(packageName, async () =>
        {
            (AndroidPublisherService publisher, _) = GetClients();

            progress?.Report("Creating Google Play edit session...");
            AppEdit edit = await publisher.Edits.Insert(new AppEdit(), packageName).ExecuteAsync();

            try
            {
                progress?.Report($"Uploading {Path.GetFileName(aabPath)}...");
                await using FileStream stream = File.OpenRead(aabPath);
                EditsResource.BundlesResource.UploadMediaUpload upload =
                    publisher.Edits.Bundles.Upload(packageName, edit.Id, stream, "application/octet-stream");

                IUploadProgress uploadResult = await upload.UploadAsync();
                if (uploadResult.Status != UploadStatus.Completed || upload.ResponseBody?.VersionCode is not int versionCode)
                {
                    string err = uploadResult.Exception is null
                        ? "Bundle upload did not complete."
                        : DescribeError(uploadResult.Exception);
                    return new UploadReleaseResult(false, null, err);
                }

                return await CommitTrackReleaseAsync(
                    publisher, packageName, edit.Id, trackName, versionCode, releaseNotes, rolloutFraction, isDraft, progress);
            }
            catch
            {
                try
                {
                    await publisher.Edits.Delete(packageName, edit.Id).ExecuteAsync();
                }
                catch
                {
                    // Best-effort cleanup of failed edit.
                }

                throw;
            }
        });
    }

    public Task<UploadReleaseResult> PromoteExistingBundleAsync(
        string packageName,
        int versionCode,
        string trackName,
        string releaseNotes,
        double rolloutFraction,
        bool isDraft,
        IProgress<string>? progress = null) =>
        RunWithEditLockAsync(packageName, async () =>
        {
            (AndroidPublisherService publisher, _) = GetClients();

            progress?.Report("Creating Google Play edit session...");
            AppEdit edit = await publisher.Edits.Insert(new AppEdit(), packageName).ExecuteAsync();

            try
            {
                return await CommitTrackReleaseAsync(
                    publisher, packageName, edit.Id, trackName, versionCode, releaseNotes, rolloutFraction, isDraft, progress);
            }
            catch
            {
                try
                {
                    await publisher.Edits.Delete(packageName, edit.Id).ExecuteAsync();
                }
                catch
                {
                    // Best-effort cleanup of failed edit.
                }

                throw;
            }
        });

    private static async Task<UploadReleaseResult> CommitTrackReleaseAsync(
        AndroidPublisherService publisher,
        string packageName,
        string editId,
        string trackName,
        int versionCode,
        string releaseNotes,
        double rolloutFraction,
        bool isDraft,
        IProgress<string>? progress)
    {
        progress?.Report($"Assigning version code {versionCode} to '{trackName}' track...");

        double clampedFraction = Math.Clamp(rolloutFraction, 0.01, 1.0);
        string releaseStatus = isDraft
            ? "draft"
            : clampedFraction < 0.999
                ? "inProgress"
                : "completed";

        TrackRelease release = new()
        {
            VersionCodes = [versionCode],
            Status = releaseStatus,
            UserFraction = releaseStatus == "inProgress" ? clampedFraction : null,
            ReleaseNotes = string.IsNullOrWhiteSpace(releaseNotes)
                ? null
                : [new LocalizedText { Language = "en-US", Text = releaseNotes.Trim() }]
        };

        Track trackBody = new()
        {
            TrackValue = trackName,
            Releases = [release]
        };

        await publisher.Edits.Tracks.Update(trackBody, packageName, editId, trackName).ExecuteAsync();

        progress?.Report("Committing release edit...");
        await publisher.Edits.Commit(packageName, editId).ExecuteAsync();

        return new UploadReleaseResult(
            true,
            versionCode,
            $"Successfully submitted version {versionCode} to '{trackName}' ({releaseStatus}).");
    }

    public Task<TestersWorkspaceData> GetTestersWorkspaceDataAsync(string packageName) =>
        RunWithEditLockAsync(packageName, async () =>
        {
            (AndroidPublisherService publisher, _) = GetClients();
            AppEdit edit = await publisher.Edits.Insert(new AppEdit(), packageName).ExecuteAsync();

            try
            {
                Task<TracksListResponse> tracksTask = publisher.Edits.Tracks.List(packageName, edit.Id).ExecuteAsync();
                Task<AppDetails?> detailsTask = GetOptionalAppDetailsAsync(publisher, packageName, edit.Id);

                await Task.WhenAll(tracksTask, detailsTask);

                TracksListResponse tracksResp = tracksTask.Result;
                AppDetails? details = detailsTask.Result;

                Dictionary<string, string> releaseSummaryByTrack = new(StringComparer.OrdinalIgnoreCase);
                HashSet<string> candidateTracks = new(StringComparer.OrdinalIgnoreCase)
                {
                    "internal",
                    "alpha",
                    "beta"
                };

                if (tracksResp.Tracks is not null)
                {
                    foreach (Track tr in tracksResp.Tracks)
                    {
                        if (string.IsNullOrWhiteSpace(tr.TrackValue) ||
                            string.Equals(tr.TrackValue, "production", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        candidateTracks.Add(tr.TrackValue);
                        TrackRelease? latest = tr.Releases?.FirstOrDefault();
                        if (latest?.VersionCodes is { Count: > 0 })
                        {
                            string vc = string.Join(", ", latest.VersionCodes);
                            string relName = !string.IsNullOrWhiteSpace(latest.Name) ? $"v{latest.Name}" : $"Build {vc}";
                            releaseSummaryByTrack[tr.TrackValue] = relName.Contains(vc, StringComparison.Ordinal)
                                ? relName
                                : $"{relName} ({vc})";
                        }
                    }
                }

                List<string> orderedTracks = candidateTracks
                    .OrderBy(GetTestersTrackSortOrder)
                    .ThenBy(t => t, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                Task<TrackTestersInfo>[] trackTesterTasks = orderedTracks
                    .Select(trackName => FetchSingleTrackTestersAsync(publisher, packageName, edit.Id, trackName, releaseSummaryByTrack))
                    .ToArray();

                TrackTestersInfo[] results = await Task.WhenAll(trackTesterTasks);

                return new TestersWorkspaceData(
                    Tracks: results,
                    ContactEmail: details?.ContactEmail ?? string.Empty,
                    ContactWebsite: details?.ContactWebsite ?? string.Empty);
            }
            finally
            {
                try
                {
                    await publisher.Edits.Delete(packageName, edit.Id).ExecuteAsync();
                }
                catch
                {
                    // Ignore read-only edit cleanup errors.
                }
            }
        });

    private static async Task<AppDetails?> GetOptionalAppDetailsAsync(
        AndroidPublisherService publisher,
        string packageName,
        string editId)
    {
        try
        {
            return await publisher.Edits.Details.Get(packageName, editId).ExecuteAsync();
        }
        catch
        {
            return null;
        }
    }

    private static async Task<TrackTestersInfo> FetchSingleTrackTestersAsync(
        AndroidPublisherService publisher,
        string packageName,
        string editId,
        string trackName,
        Dictionary<string, string> releaseSummaryByTrack)
    {
        string display = FormatFullTestersTrackName(trackName);
        string relSummary = releaseSummaryByTrack.TryGetValue(trackName, out string? rs)
            ? rs
            : "No active release";
        try
        {
            Testers testers = await publisher.Edits.Testers
                .Get(packageName, editId, trackName)
                .ExecuteAsync();
            List<string> groups = testers.GoogleGroups?
                .Where(g => !string.IsNullOrWhiteSpace(g))
                .Select(g => g.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g, StringComparer.OrdinalIgnoreCase)
                .ToList() ?? [];

            return new TrackTestersInfo(
                TrackName: trackName,
                DisplayName: display,
                SupportsTestersApi: true,
                GoogleGroups: groups,
                StatusNote: $"{groups.Count} active group(s)",
                ActiveReleaseSummary: relSummary);
        }
        catch (GoogleApiException ex)
        {
            return new TrackTestersInfo(
                TrackName: trackName,
                DisplayName: display,
                SupportsTestersApi: false,
                GoogleGroups: [],
                StatusNote: DescribeError(ex),
                ActiveReleaseSummary: relSummary);
        }
    }

    private static string FormatFullTestersTrackName(string trackName) => trackName.ToLowerInvariant() switch
    {
        "alpha" => "Closed testing (Alpha)",
        "beta" => "Open testing (Beta)",
        "internal" => "Internal testing",
        _ => trackName
    };

    public Task UpdateTrackTestersAsync(
        string packageName,
        string trackName,
        IEnumerable<string> googleGroups) =>
        RunWithEditLockAsync(packageName, async () =>
        {
            (AndroidPublisherService publisher, _) = GetClients();
            AppEdit edit = await publisher.Edits.Insert(new AppEdit(), packageName).ExecuteAsync();

            try
            {
                List<string> normalized = googleGroups
                    .Where(g => !string.IsNullOrWhiteSpace(g))
                    .Select(g => g.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                Testers body = new()
                {
                    GoogleGroups = normalized
                };

                await publisher.Edits.Testers
                    .Update(body, packageName, edit.Id, trackName)
                    .ExecuteAsync();
                await publisher.Edits.Commit(packageName, edit.Id).ExecuteAsync();
            }
            catch
            {
                try
                {
                    await publisher.Edits.Delete(packageName, edit.Id).ExecuteAsync();
                }
                catch
                {
                    // Ignore cleanup failure.
                }

                throw;
            }
        });

    public Task<(IReadOnlyList<ListingInfo> Listings, string ActiveLanguage, ListingImagesSummary Images)> GetListingsWithImagesAsync(
        string packageName,
        string? preferredLanguage = null) =>
        RunWithEditLockAsync(packageName, async () =>
        {
            (AndroidPublisherService publisher, _) = GetClients();
            AppEdit edit = await publisher.Edits.Insert(new AppEdit(), packageName).ExecuteAsync();

            try
            {
                ListingsListResponse response = await publisher.Edits.Listings.List(packageName, edit.Id).ExecuteAsync();
                List<ListingInfo> listings = response.Listings?
                    .Select(l => new ListingInfo(
                        Language: l.Language ?? "en-US",
                        Title: l.Title ?? string.Empty,
                        ShortDescription: l.ShortDescription ?? string.Empty,
                        FullDescription: l.FullDescription ?? string.Empty))
                    .OrderBy(l => l.Language, StringComparer.OrdinalIgnoreCase)
                    .ToList() ?? [];

                string activeLang = preferredLanguage
                    ?? listings.FirstOrDefault(l => string.Equals(l.Language, "en-US", StringComparison.OrdinalIgnoreCase))?.Language
                    ?? listings.FirstOrDefault()?.Language
                    ?? "en-US";

                Task<ImagesListResponse> iconTask = publisher.Edits.Images
                    .List(packageName, edit.Id, activeLang, EditsResource.ImagesResource.ListRequest.ImageTypeEnum.Icon)
                    .ExecuteAsync();
                Task<ImagesListResponse> featureTask = publisher.Edits.Images
                    .List(packageName, edit.Id, activeLang, EditsResource.ImagesResource.ListRequest.ImageTypeEnum.FeatureGraphic)
                    .ExecuteAsync();
                Task<ImagesListResponse> phoneTask = publisher.Edits.Images
                    .List(packageName, edit.Id, activeLang, EditsResource.ImagesResource.ListRequest.ImageTypeEnum.PhoneScreenshots)
                    .ExecuteAsync();

                await Task.WhenAll(iconTask, featureTask, phoneTask);

                ListingImageAsset? icon = iconTask.Result.Images?.FirstOrDefault() is { Url: not null } ic
                    ? new ListingImageAsset(ic.Id ?? string.Empty, ic.Url)
                    : null;
                ListingImageAsset? feature = featureTask.Result.Images?.FirstOrDefault() is { Url: not null } fg
                    ? new ListingImageAsset(fg.Id ?? string.Empty, fg.Url)
                    : null;
                List<ListingImageAsset> phones = phoneTask.Result.Images?
                    .Where(i => !string.IsNullOrWhiteSpace(i.Url))
                    .Select(i => new ListingImageAsset(i.Id ?? string.Empty, i.Url!))
                    .ToList() ?? [];

                return ((IReadOnlyList<ListingInfo>)listings, activeLang, new ListingImagesSummary(icon, feature, phones));
            }
            finally
            {
                try
                {
                    await publisher.Edits.Delete(packageName, edit.Id).ExecuteAsync();
                }
                catch
                {
                    // Ignore read-only edit cleanup errors.
                }
            }
        });

    public Task<IReadOnlyList<ListingInfo>> GetListingsAsync(string packageName) =>
        RunWithEditLockAsync(packageName, async () =>
        {
            (AndroidPublisherService publisher, _) = GetClients();
            AppEdit edit = await publisher.Edits.Insert(new AppEdit(), packageName).ExecuteAsync();

            try
            {
                ListingsListResponse response = await publisher.Edits.Listings.List(packageName, edit.Id).ExecuteAsync();
                return (IReadOnlyList<ListingInfo>)(response.Listings?
                    .Select(l => new ListingInfo(
                        Language: l.Language ?? "en-US",
                        Title: l.Title ?? string.Empty,
                        ShortDescription: l.ShortDescription ?? string.Empty,
                        FullDescription: l.FullDescription ?? string.Empty))
                    .OrderBy(l => l.Language, StringComparer.OrdinalIgnoreCase)
                    .ToList() ?? []);
            }
            finally
            {
                try
                {
                    await publisher.Edits.Delete(packageName, edit.Id).ExecuteAsync();
                }
                catch
                {
                    // Ignore read-only edit cleanup errors.
                }
            }
        });

    public Task UpdateListingAsync(
        string packageName,
        string language,
        string title,
        string shortDesc,
        string fullDesc) =>
        RunWithEditLockAsync(packageName, async () =>
        {
            (AndroidPublisherService publisher, _) = GetClients();
            AppEdit edit = await publisher.Edits.Insert(new AppEdit(), packageName).ExecuteAsync();

            try
            {
                Listing body = new()
                {
                    Language = language,
                    Title = title.Trim(),
                    ShortDescription = shortDesc.Trim(),
                    FullDescription = fullDesc.Trim()
                };

                await publisher.Edits.Listings.Update(body, packageName, edit.Id, language).ExecuteAsync();
                await publisher.Edits.Commit(packageName, edit.Id).ExecuteAsync();
            }
            catch
            {
                try
                {
                    await publisher.Edits.Delete(packageName, edit.Id).ExecuteAsync();
                }
                catch
                {
                    // Ignore cleanup failure.
                }

                throw;
            }
        });

    public Task<ListingImagesSummary> GetListingImagesAsync(string packageName, string language) =>
        RunWithEditLockAsync(packageName, async () =>
        {
            (AndroidPublisherService publisher, _) = GetClients();
            AppEdit edit = await publisher.Edits.Insert(new AppEdit(), packageName).ExecuteAsync();

            try
            {
                ImagesListResponse iconResp = await publisher.Edits.Images
                    .List(packageName, edit.Id, language, EditsResource.ImagesResource.ListRequest.ImageTypeEnum.Icon)
                    .ExecuteAsync();
                ImagesListResponse featureResp = await publisher.Edits.Images
                    .List(packageName, edit.Id, language, EditsResource.ImagesResource.ListRequest.ImageTypeEnum.FeatureGraphic)
                    .ExecuteAsync();
                ImagesListResponse phoneResp = await publisher.Edits.Images
                    .List(packageName, edit.Id, language, EditsResource.ImagesResource.ListRequest.ImageTypeEnum.PhoneScreenshots)
                    .ExecuteAsync();

                ListingImageAsset? icon = iconResp.Images?.FirstOrDefault() is { Url: not null } ic
                    ? new ListingImageAsset(ic.Id ?? string.Empty, ic.Url)
                    : null;
                ListingImageAsset? feature = featureResp.Images?.FirstOrDefault() is { Url: not null } fg
                    ? new ListingImageAsset(fg.Id ?? string.Empty, fg.Url)
                    : null;
                List<ListingImageAsset> phones = phoneResp.Images?
                    .Where(i => !string.IsNullOrWhiteSpace(i.Url))
                    .Select(i => new ListingImageAsset(i.Id ?? string.Empty, i.Url!))
                    .ToList() ?? [];

                return new ListingImagesSummary(icon, feature, phones);
            }
            finally
            {
                try
                {
                    await publisher.Edits.Delete(packageName, edit.Id).ExecuteAsync();
                }
                catch
                {
                    // Ignore read-only edit cleanup errors.
                }
            }
        });

    public Task DeleteListingImageAsync(
        string packageName,
        string language,
        EditsResource.ImagesResource.DeleteRequest.ImageTypeEnum imageType,
        string imageId) =>
        RunWithEditLockAsync(packageName, async () =>
        {
            (AndroidPublisherService publisher, _) = GetClients();
            AppEdit edit = await publisher.Edits.Insert(new AppEdit(), packageName).ExecuteAsync();

            try
            {
                await publisher.Edits.Images.Delete(packageName, edit.Id, language, imageType, imageId).ExecuteAsync();
                await publisher.Edits.Commit(packageName, edit.Id).ExecuteAsync();
            }
            catch
            {
                try
                {
                    await publisher.Edits.Delete(packageName, edit.Id).ExecuteAsync();
                }
                catch
                {
                    // Ignore cleanup failure.
                }

                throw;
            }
        });

    public Task UploadImageAsync(
        string packageName,
        string language,
        EditsResource.ImagesResource.UploadMediaUpload.ImageTypeEnum imageType,
        string filePath) =>
        RunWithEditLockAsync(packageName, async () =>
        {
            (AndroidPublisherService publisher, _) = GetClients();
            AppEdit edit = await publisher.Edits.Insert(new AppEdit(), packageName).ExecuteAsync();

            try
            {
                string ext = Path.GetExtension(filePath).ToLowerInvariant();
                string contentType = ext is ".jpg" or ".jpeg" ? "image/jpeg" : "image/png";

                await using FileStream stream = File.OpenRead(filePath);
                EditsResource.ImagesResource.UploadMediaUpload upload =
                    publisher.Edits.Images.Upload(packageName, edit.Id, language, imageType, stream, contentType);

                IUploadProgress result = await upload.UploadAsync();
                if (result.Status != UploadStatus.Completed)
                {
                    throw new InvalidOperationException(
                        result.Exception?.Message ?? "Image upload failed.");
                }

                await publisher.Edits.Commit(packageName, edit.Id).ExecuteAsync();
            }
            catch
            {
                try
                {
                    await publisher.Edits.Delete(packageName, edit.Id).ExecuteAsync();
                }
                catch
                {
                    // Ignore cleanup failure.
                }

                throw;
            }
        });

    public async Task<IReadOnlyList<ReviewItem>> GetReviewsAsync(string packageName)
    {
        (AndroidPublisherService publisher, _) = GetClients();
        ReviewsListResponse response = await publisher.Reviews.List(packageName).ExecuteAsync();

        List<ReviewItem> items = [];
        if (response.Reviews is not null)
        {
            foreach (Review review in response.Reviews)
            {
                UserComment? userComment = review.Comments?.FirstOrDefault(c => c.UserComment is not null)?.UserComment;
                DeveloperComment? devComment = review.Comments?.FirstOrDefault(c => c.DeveloperComment is not null)?.DeveloperComment;

                string versionInfo = string.IsNullOrWhiteSpace(userComment?.AppVersionName)
                    ? (userComment?.AppVersionCode?.ToString(CultureInfo.InvariantCulture) ?? "Unknown version")
                    : $"v{userComment.AppVersionName}";

                string modifiedDisplay = userComment?.LastModified?.Seconds is long secs
                    ? DateTimeOffset.FromUnixTimeSeconds(secs).ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture)
                    : string.Empty;

                items.Add(new ReviewItem(
                    ReviewId: review.ReviewId ?? string.Empty,
                    AuthorName: string.IsNullOrWhiteSpace(review.AuthorName) ? "Google Play User" : review.AuthorName,
                    StarRating: userComment?.StarRating ?? 0,
                    CommentText: userComment?.Text ?? string.Empty,
                    AppVersionDisplay: versionInfo,
                    LastModifiedDisplay: modifiedDisplay,
                    DeveloperReply: devComment?.Text));
            }
        }

        return items;
    }

    public async Task ReplyToReviewAsync(string packageName, string reviewId, string replyText)
    {
        (AndroidPublisherService publisher, _) = GetClients();
        ReviewsReplyRequest body = new() { ReplyText = replyText.Trim() };
        await publisher.Reviews.Reply(body, packageName, reviewId).ExecuteAsync();
    }

    public async Task<VitalsSummary> GetVitalsSummaryAsync(string packageName)
    {
        try
        {
            (_, PlaydeveloperreportingService reporting) = GetClients();

            DateTime endDate = DateTime.UtcNow.AddDays(-2).Date;
            DateTime startDate = endDate.AddDays(-28);

            GooglePlayDeveloperReportingV1beta1TimelineSpec timeline = new()
            {
                AggregationPeriod = "DAILY",
                StartTime = ToGoogleDateTime(startDate),
                EndTime = ToGoogleDateTime(endDate)
            };

            GooglePlayDeveloperReportingV1beta1QueryCrashRateMetricSetRequest crashReq = new()
            {
                TimelineSpec = timeline,
                Metrics = ["crashRate", "userPerceivedCrashRate", "distinctUsers"]
            };

            GooglePlayDeveloperReportingV1beta1QueryAnrRateMetricSetRequest anrReq = new()
            {
                TimelineSpec = timeline,
                Metrics = ["anrRate", "userPerceivedAnrRate", "distinctUsers"]
            };

            Task<GooglePlayDeveloperReportingV1beta1QueryCrashRateMetricSetResponse> crashTask =
                reporting.Vitals.Crashrate.Query(crashReq, $"apps/{packageName}/crashRateMetricSet").ExecuteAsync();
            Task<GooglePlayDeveloperReportingV1beta1QueryAnrRateMetricSetResponse> anrTask =
                reporting.Vitals.Anrrate.Query(anrReq, $"apps/{packageName}/anrRateMetricSet").ExecuteAsync();

            await Task.WhenAll(crashTask, anrTask);

            IList<GooglePlayDeveloperReportingV1beta1MetricsRow>? crashRows = crashTask.Result.Rows;
            IList<GooglePlayDeveloperReportingV1beta1MetricsRow>? anrRows = anrTask.Result.Rows;

            if ((crashRows is null || crashRows.Count == 0) &&
                (anrRows is null || anrRows.Count == 0))
            {
                return new VitalsSummary(
                    false,
                    "—", "—", "—", "—", "—",
                    "Not enough active user sessions in the last 28 days for Play Developer Reporting Vitals.");
            }

            string crashRate = FormatLatestMetricPercent(crashRows, "crashRate");
            string perceivedCrash = FormatLatestMetricPercent(crashRows, "userPerceivedCrashRate");
            string anrRate = FormatLatestMetricPercent(anrRows, "anrRate");
            string perceivedAnr = FormatLatestMetricPercent(anrRows, "userPerceivedAnrRate");
            string activeUsers = FormatSumMetricInteger(crashRows, "distinctUsers");

            return new VitalsSummary(
                true,
                crashRate,
                perceivedCrash,
                anrRate,
                perceivedAnr,
                activeUsers,
                $"Showing latest daily vitals window ({startDate:MMM d} – {endDate:MMM d}).");
        }
        catch (GoogleApiException ex)
        {
            return new VitalsSummary(
                false,
                "—", "—", "—", "—", "—",
                $"Vitals unavailable: {DescribeError(ex)}");
        }
        catch (Exception ex)
        {
            return new VitalsSummary(
                false,
                "—", "—", "—", "—", "—",
                $"Vitals unavailable: {DescribeError(ex)}");
        }
    }

    private static GoogleTypeDateTime ToGoogleDateTime(DateTime dateUtc) => new()
    {
        Year = dateUtc.Year,
        Month = dateUtc.Month,
        Day = dateUtc.Day,
        Hours = 0,
        Minutes = 0,
        Seconds = 0,
        Nanos = 0,
        TimeZone = new GoogleTypeTimeZone { Id = "America/Los_Angeles" }
    };

    private static string FormatLatestMetricPercent(
        IList<GooglePlayDeveloperReportingV1beta1MetricsRow>? rows,
        string metricName)
    {
        if (rows is null || rows.Count == 0)
        {
            return "—";
        }

        List<double> values = [];
        foreach (GooglePlayDeveloperReportingV1beta1MetricsRow row in rows)
        {
            GooglePlayDeveloperReportingV1beta1MetricValue? mv = row.Metrics?
                .FirstOrDefault(m => string.Equals(m.Metric, metricName, StringComparison.Ordinal));
            if (double.TryParse(mv?.DecimalValue?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            {
                values.Add(val);
            }
        }

        if (values.Count == 0)
        {
            return "—";
        }

        double avg = values.Average() * 100.0;
        return $"{avg:0.00}%";
    }

    private static string FormatSumMetricInteger(
        IList<GooglePlayDeveloperReportingV1beta1MetricsRow>? rows,
        string metricName)
    {
        if (rows is null || rows.Count == 0)
        {
            return "—";
        }

        double sum = 0;
        bool any = false;
        foreach (GooglePlayDeveloperReportingV1beta1MetricsRow row in rows)
        {
            GooglePlayDeveloperReportingV1beta1MetricValue? mv = row.Metrics?
                .FirstOrDefault(m => string.Equals(m.Metric, metricName, StringComparison.Ordinal));
            if (double.TryParse(mv?.DecimalValue?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            {
                sum += val;
                any = true;
            }
        }

        return any ? $"{sum:N0}" : "—";
    }

    private static string FormatTrackDisplayName(string trackName) => trackName.ToLowerInvariant() switch
    {
        "production" => "Production",
        "beta" => "Open testing",
        "alpha" => "Closed testing",
        "internal" => "Internal testing",
        _ => trackName
    };

    private static int GetTrackSortOrder(string trackName) => trackName.ToLowerInvariant() switch
    {
        "production" => 0,
        "beta" => 1,
        "alpha" => 2,
        "internal" => 3,
        _ => 10
    };

    private static int GetTestersTrackSortOrder(string trackName) => trackName.ToLowerInvariant() switch
    {
        "internal" => 0,
        "alpha" => 1,
        "beta" => 10,
        _ => 2
    };
}
