using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CheapLoc;
using Newtonsoft.Json;
using Serilog;
using Velopack;
using Velopack.Exceptions;
using Velopack.Sources;
using XIVLauncher.Common;
using XIVLauncher.Common.Http.HappyEyeballs;
using XIVLauncher.Common.Util;
using XIVLauncher.Windows;

#nullable enable

namespace XIVLauncher
{
    internal class Updates
    {
        public readonly record struct UpdateProgress(
            string StatusText,
            int? Percentage,
            long DownloadedBytes = 0,
            long? TotalBytes = null,
            double? BytesPerSecond = null);

        public event Action<bool>? OnUpdateCheckFinished;
        public event Action<UpdateProgress>? OnUpdateProgressChanged;

        private const string ReleaseFeedBaseUrl = "https://github.com/lizvik/FFXIVQuickLauncher/releases/latest/download/";
        private const string ReleasePageUrl = "https://github.com/lizvik/FFXIVQuickLauncher/releases/latest";

        private const int MaxTries = 3;
        private const int CopyBufferSize = 81920;
        internal static bool LauncherUpdatesEnabled => true;

        private static readonly TimeSpan RetryBackoff = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(2);

        public static Lease? UpdateLease { get; private set; }

#pragma warning disable CS8618
        [SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Local")]
        public class ErrorNewsData
        {
            [JsonPropertyName("until")]
            public uint ShowUntil { get; set; }

            [JsonPropertyName("message")]
            public string Message { get; set; }

            [JsonPropertyName("isError")]
            public bool IsError { get; set; }
        }
#pragma warning restore CS8618

        [Flags]
        public enum LeaseFeatureFlags
        {
            None = 0,
            GlobalDisableDalamud = 1,
        }

#pragma warning disable CS8618
        public class Lease
        {
            public bool Success { get; set; }

            public string? Message { get; set; }

            public string? CutOffBootver { get; set; }

            public string FrontierUrl { get; set; }

            public LeaseFeatureFlags Flags { get; set; }

            public string ReleasesList { get; set; }

            public string? ReleasesJson { get; set; }

            public DateTime? ValidUntil { get; set; }
        }
#pragma warning restore CS8618

        private sealed class ReleaseFeedDto
        {
            public List<ReleaseAssetDto>? Assets { get; set; }
        }

        private sealed class ReleaseAssetDto
        {
            public string? PackageId { get; set; }
            public string? Version { get; set; }
            public string? Type { get; set; }
            public string? FileName { get; set; }
            public string? NotesMarkdown { get; set; }
        }

        private sealed class GitHubReleaseFileDownloader : IFileDownloader
        {
            private const int ProgressReportIntervalMs = 150;
            private readonly HttpClient client;
            private readonly Action<long, long?, double?>? onTransferProgress;

            public GitHubReleaseFileDownloader(HttpClient client, Action<long, long?, double?>? onTransferProgress = null)
            {
                this.client = client;
                this.onTransferProgress = onTransferProgress;
            }

            private static string NormalizeUrl(string url)
            {
                if (url.StartsWith(ReleaseFeedBaseUrl, StringComparison.OrdinalIgnoreCase))
                {
                    var queryIndex = url.IndexOf('?');
                    if (queryIndex >= 0)
                        return url.Substring(0, queryIndex);
                }

                return url;
            }

            private static HttpRequestMessage CreateRequest(string url, IDictionary<string, string>? headers)
            {
                var request = new HttpRequestMessage(HttpMethod.Get, NormalizeUrl(url));
                request.Headers.UserAgent.Add(new ProductInfoHeaderValue("XIVLauncherCN", AppUtil.GetGitHash()));

                if (headers != null)
                {
                    foreach (var (key, value) in headers)
                    {
                        request.Headers.TryAddWithoutValidation(key, value);
                    }
                }

                return request;
            }

            public async Task DownloadFile(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers = null, double timeout = 30, CancellationToken cancelToken = default)
            {
                Log.Verbose("Updates: DownloadFile from {Url} to {Target}", url, targetFile);
                var numBytes = await Retry(() => this.DownloadFileCore(url, targetFile, progress, headers, cancelToken), cancelToken).ConfigureAwait(false);
                Log.Verbose("Updates: OK, downloaded {NumBytes}b for {Target}", numBytes, targetFile);
            }

            private async Task<long> DownloadFileCore(string url, string targetFile, Action<int> progress, IDictionary<string, string>? headers, CancellationToken cancelToken)
            {
                using var request = CreateRequest(url, headers);
                using var response = await this.client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancelToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var totalBytes = response.Content.Headers.ContentLength;
                using var contentStream = await response.Content.ReadAsStreamAsync(cancelToken).ConfigureAwait(false);
                using Stream fileStream = File.Open(targetFile, FileMode.Create);

                using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(cancelToken);
                var buffer = new byte[CopyBufferSize];
                long numBytes = 0;
                var lastPct = -1;
                var stopwatch = Stopwatch.StartNew();
                var lastReportMs = 0L;

                this.onTransferProgress?.Invoke(0, totalBytes, null);

                while (true)
                {
                    stallCts.CancelAfter(StallTimeout);
                    var read = await contentStream.ReadAsync(buffer, stallCts.Token).ConfigureAwait(false);

                    if (read == 0)
                    {
                        var finalElapsed = stopwatch.Elapsed.TotalSeconds;
                        double? finalSpeed = finalElapsed >= 0.2 ? numBytes / finalElapsed : null;
                        this.onTransferProgress?.Invoke(numBytes, totalBytes ?? numBytes, finalSpeed);
                        progress?.Invoke(100);
                        return numBytes;
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), cancelToken).ConfigureAwait(false);
                    numBytes += read;

                    var elapsedMs = stopwatch.ElapsedMilliseconds;
                    var pctChanged = false;
                    if (totalBytes is > 0)
                    {
                        var pct = (int)Math.Clamp(numBytes * 100 / totalBytes.Value, 0, 100);
                        if (pct != lastPct)
                        {
                            lastPct = pct;
                            pctChanged = true;
                            progress?.Invoke(pct);
                        }
                    }

                    if (pctChanged || elapsedMs - lastReportMs >= ProgressReportIntervalMs)
                    {
                        lastReportMs = elapsedMs;
                        var elapsedSec = elapsedMs / 1000.0;
                        double? speed = elapsedSec >= 0.2 ? numBytes / elapsedSec : null;
                        this.onTransferProgress?.Invoke(numBytes, totalBytes, speed);
                    }
                }
            }

            public async Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30)
            {
                Log.Verbose("Updates: DownloadBytes from {Url}", url);
                return await Retry(async () =>
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(timeout, RequestTimeout.TotalSeconds)));
                    using var request = CreateRequest(url, headers);
                    using var response = await this.client.SendAsync(request, cts.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
                }, CancellationToken.None).ConfigureAwait(false);
            }

            public async Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30)
            {
                Log.Verbose("Updates: DownloadString from {Url}", url);
                return await Retry(async () =>
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(timeout, RequestTimeout.TotalSeconds)));
                    using var request = CreateRequest(url, headers);
                    using var response = await this.client.SendAsync(request, cts.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                }, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task<T> Retry<T>(Func<Task<T>> action, CancellationToken cancelToken)
        {
            for (var tries = 1;; tries++)
            {
                try
                {
                    return await action().ConfigureAwait(false);
                }
                catch (Exception ex) when (tries < MaxTries && !cancelToken.IsCancellationRequested && IsTransient(ex))
                {
                    Log.Warning(ex, "Updates: Request failed, try {TryCnt}/{MaxTries}", tries, MaxTries);
                }

                await Task.Delay(RetryBackoff, cancelToken).ConfigureAwait(false);
            }
        }

        private static bool IsTransient(Exception ex) => ex switch
        {
            HttpRequestException { StatusCode: { } status } => status == HttpStatusCode.TooManyRequests || status >= HttpStatusCode.InternalServerError,
            HttpRequestException or IOException or OperationCanceledException => true,
            _ => false,
        };

        public static Task<ErrorNewsData?> GetErrorNews() => Task.FromResult<ErrorNewsData?>(null);

        public static bool HaveFeatureFlag(LeaseFeatureFlags flag)
        {
            return UpdateLease != null && UpdateLease.Flags.HasFlag(flag);
        }

        private static Version? ParseComparableVersion(string? rawVersion)
        {
            if (string.IsNullOrWhiteSpace(rawVersion))
                return null;

            var cleaned = rawVersion.Trim().TrimStart('v', 'V');
            var dashIndex = cleaned.IndexOf('-');
            if (dashIndex >= 0)
                cleaned = cleaned.Substring(0, dashIndex);

            var plusIndex = cleaned.IndexOf('+');
            if (plusIndex >= 0)
                cleaned = cleaned.Substring(0, plusIndex);

            if (!Version.TryParse(cleaned, out var parsed))
                return null;

            return new Version(
                Math.Max(parsed.Major, 0),
                Math.Max(parsed.Minor, 0),
                Math.Max(parsed.Build, 0),
                Math.Max(parsed.Revision, 0));
        }

        private static async Task CheckUnpackagedUpdateAsync(GitHubReleaseFileDownloader downloader)
        {
            var feedJson = await downloader.DownloadString($"{ReleaseFeedBaseUrl}releases.win.json", timeout: RequestTimeout.TotalSeconds).ConfigureAwait(false);
            var feed = JsonConvert.DeserializeObject<ReleaseFeedDto>(feedJson);
            var assets = feed?.Assets;

            if (assets == null || assets.Count == 0)
            {
                Log.Information("Updates: Release feed is empty.");
                return;
            }

            Version? latestVersion = null;
            string? latestVersionText = null;

            foreach (var asset in assets)
            {
                if (!string.Equals(asset.Type, "Full", StringComparison.OrdinalIgnoreCase))
                    continue;

                var parsed = ParseComparableVersion(asset.Version);
                if (parsed != null && (latestVersion == null || parsed > latestVersion))
                {
                    latestVersion = parsed;
                    latestVersionText = asset.Version;
                }
            }

            var currentRaw = AppUtil.GetAssemblyVersion();
            var currentVersion = ParseComparableVersion(currentRaw);

            if (latestVersion == null || currentVersion == null)
            {
                Log.Information("Updates: Could not compare versions (current={Current}, latest={Latest})", currentRaw, latestVersionText);
                return;
            }

            if (latestVersion > currentVersion)
            {
                Log.Information("Updates: New XIVLauncher CN version {Latest} available (current: {Current}, unpackaged mode).", latestVersionText, currentRaw);

                Application.Current?.Dispatcher.Invoke(() =>
                {
                    var result = CustomMessageBox.Show(
                        $"检测到 XIVLauncher CN 新版本 v{latestVersionText}（当前版本 v{currentVersion.Major}.{currentVersion.Minor}.{currentVersion.Build}）。\n\n当前未使用安装包或便携自动更新包运行，无法原地自动更新。\n是否打开发布页面下载最新版本？（推荐使用 Setup 安装包或 Portable 便携包以支持自动更新）",
                        "XIVLauncher CN - 发现新版本",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Information);

                    if (result == MessageBoxResult.Yes)
                    {
                        PlatformHelpers.OpenBrowser(ReleasePageUrl);
                    }
                });
            }
            else
            {
                Log.Information("Updates: XIVLauncher CN (unpackaged) is up to date (current={Current}, latest={Latest}).", currentRaw, latestVersionText);
            }
        }

        public async Task Run(bool downloadPrerelease, ChangelogWindow? changelogWindow)
        {
            if (!LauncherUpdatesEnabled)
            {
                Log.Information("Launcher updates are disabled.");
                OnUpdateCheckFinished?.Invoke(true);
                return;
            }

            try
            {
                using var client = new HttpClient(new SocketsHttpHandler
                {
                    AutomaticDecompression = DecompressionMethods.All,
                    ConnectCallback = new HappyEyeballsCallback().ConnectCallback,
                })
                {
                    Timeout = DownloadTimeout,
                };

                string? downloadingVersion = null;
                var hasTransferProgress = false;

                var downloader = new GitHubReleaseFileDownloader(client, (downloaded, total, speed) =>
                {
                    if (downloadingVersion == null)
                        return;

                    hasTransferProgress = true;
                    int? pct = total is > 0 ? (int)Math.Clamp(downloaded * 100 / total.Value, 0, 100) : null;
                    OnUpdateProgressChanged?.Invoke(new UpdateProgress(
                        $"正在下载更新 v{downloadingVersion}...",
                        pct,
                        downloaded,
                        total,
                        speed));
                });
                var source = new SimpleWebSource(ReleaseFeedBaseUrl, downloader, RequestTimeout.TotalSeconds);

                // Velopack bug: Delta updates are not reliable at the moment
                // https://github.com/velopack/velopack/issues/751
                var updateOptions = new UpdateOptions
                {
                    MaximumDeltasBeforeFallback = -1,
                };

                var updateManager = new UpdateManager(source, updateOptions);

                if (!updateManager.IsInstalled)
                {
                    Log.Information("Updates: Running in unpackaged mode, checking GitHub Release feed for newer versions...");
                    await CheckUnpackagedUpdateAsync(downloader).ConfigureAwait(false);
                    OnUpdateCheckFinished?.Invoke(true);
                    return;
                }

                Log.Information("Updates: Checking for updates from {FeedUrl} (current: {Version}, portable: {Portable})...",
                    ReleaseFeedBaseUrl, updateManager.CurrentVersion, updateManager.IsPortable);

                var updateInfo = await updateManager.CheckForUpdatesAsync().ConfigureAwait(false);

                if (updateInfo != null)
                {
                    downloadingVersion = updateInfo.TargetFullRelease.Version.ToString();
                    Log.Information("Downloading update {Version}", downloadingVersion);
                    OnUpdateProgressChanged?.Invoke(new UpdateProgress($"正在下载更新 v{downloadingVersion}...", 0));
                    await updateManager.DownloadUpdatesAsync(updateInfo, progress: pct =>
                    {
                        if (!hasTransferProgress)
                        {
                            OnUpdateProgressChanged?.Invoke(new UpdateProgress($"正在下载更新 v{downloadingVersion}...", Math.Clamp(pct, 0, 100)));
                        }
                    }).ConfigureAwait(false);
                    OnUpdateProgressChanged?.Invoke(new UpdateProgress("下载完成，正在准备更新...", 100));

                    try
                    {
                        // Reset UID cache after updating
                        App.UniqueIdCache.Reset();
                    }
                    catch
                    {
                        // ignored
                    }

                    Log.Information("Update ready to install");

                    if (changelogWindow == null)
                    {
                        Log.Error("changelogWindow was null");
                        Apply(updateManager, updateInfo);
                        return;
                    }

                    try
                    {
                        changelogWindow.Dispatcher.Invoke(() =>
                        {
                            changelogWindow.UpdateVersion(updateInfo.TargetFullRelease.Version.ToString());
                            if (!string.IsNullOrWhiteSpace(updateInfo.TargetFullRelease.NotesMarkdown))
                            {
                                changelogWindow.SetChangelogText(updateInfo.TargetFullRelease.NotesMarkdown);
                            }

                            changelogWindow.Show();
                            changelogWindow.Closed += (_, _) =>
                            {
                                Apply(updateManager, updateInfo);
                            };
                        });
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Could not show changelog window");
                        Apply(updateManager, updateInfo);
                        return;
                    }

                    OnUpdateCheckFinished?.Invoke(false);
                }
                else
                {
                    Log.Information("Updates: XIVLauncher CN is up to date ({Version}).", updateManager.CurrentVersion);
                    OnUpdateCheckFinished?.Invoke(true);
                }
            }
            catch (AcquireLockFailedException ex)
            {
                Log.Error(ex, "Update failed, another instance is updating");
                CustomMessageBox.Show(Loc.Localize("updatelockerror", "Another XIVLauncher window is currently installing an update or your antivirus is blocking the installation.\n\nIf this issue persists, please report it."),
                    "XIVLauncher",
                    MessageBoxButton.OK,
                    MessageBoxImage.Asterisk);

                Environment.Exit(1);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Updates: Could not check for updates from {FeedUrl}, continuing startup", ReleaseFeedBaseUrl);
                OnUpdateCheckFinished?.Invoke(true);
            }
        }

        private static void Apply(UpdateManager manager, UpdateInfo info)
        {
            if (!LauncherUpdatesEnabled) return;
            try
            {
                var restartArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
                manager.ApplyUpdatesAndRestart(info, restartArgs);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not apply update");
                CustomMessageBox.Show(Loc.Localize("updateapplyerror", "XIVLauncher could not install a pending update. Please restart XIVLauncher to try again.\nYou may have to exclude XIVLauncher from your antivirus.\n\nIf this error persists, please report it."),
                    "XIVLauncher",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error, showOfficialLauncher: true);

                Environment.Exit(1);
            }
        }
    }
}
