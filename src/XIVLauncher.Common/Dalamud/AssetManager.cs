using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using Serilog;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using XIVLauncher.Common.Util;

namespace XIVLauncher.Common.Dalamud
{
    public class AssetManager
    {
        private const string ASSET_STORE_URL = "https://github.com/lizvik/DalamudAssets/releases/latest/download/meta.json";

        internal class AssetInfo
        {
            [JsonPropertyName("version")]
            public int Version { get; set; }

            [JsonPropertyName("assets")]
            public IReadOnlyList<Asset> Assets { get; set; }

            [JsonPropertyName("packageUrl")]
            public string PackageUrl { get; set; }

            public class Asset
            {
                [JsonPropertyName("url")]
                public string Url { get; set; }

                [JsonPropertyName("fileName")]
                public string FileName { get; set; }

                [JsonPropertyName("hash")]
                public string Hash { get; set; }
            }
        }

        private static string ResolveAssetPath(DirectoryInfo currentDir, string fileName)
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(currentDir.FullName)) + Path.DirectorySeparatorChar;
            var filePath = Path.GetFullPath(Path.Combine(root, fileName));
            if (!filePath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new DalamudIntegrityException("Asset path is outside the resource directory: " + fileName);
            return filePath;
        }

        private static void ValidateExtractedAssets(SHA1 sha1, DirectoryInfo currentDir, AssetInfo info)
        {
            foreach (var entry in info.Assets)
            {
                var filePath = ResolveAssetPath(currentDir, entry.FileName);
                if (!File.Exists(filePath))
                    throw new DalamudIntegrityException("Extracted asset missing: " + entry.FileName);

                if (string.IsNullOrEmpty(entry.Hash))
                    continue;

                using var file = File.OpenRead(filePath);
                var hash = Convert.ToHexString(sha1.ComputeHash(file));
                if (!string.Equals(hash, entry.Hash, StringComparison.OrdinalIgnoreCase))
                    throw new DalamudIntegrityException($"Asset hash mismatch: {entry.FileName} (got {hash}, expected {entry.Hash})");
            }
        }

        public static async Task<(DirectoryInfo AssetDir, int Version)> EnsureAssets(HttpClient client, DalamudUpdater updater, DirectoryInfo baseDir)
        {
            using var sha1 = SHA1.Create();

            Log.Verbose("[DASSET] Starting asset download");

            var (isRefreshNeeded, info) = await CheckAssetRefreshNeeded(client, baseDir);

            var currentDir = new DirectoryInfo(Path.Combine(baseDir.FullName, info.Version.ToString()));
            var devDir = new DirectoryInfo(Path.Combine(baseDir.FullName, "dev"));

            // If we don't need a refresh, let's check if all hashes are good
            if (!isRefreshNeeded)
            {
                foreach (var entry in info.Assets)
                {
                    var filePath = ResolveAssetPath(currentDir, entry.FileName);

                    if (!File.Exists(filePath))
                    {
                        Log.Error("[DASSET] {0} not found locally", entry.FileName);
                        isRefreshNeeded = true;
                        break;
                    }

                    if (string.IsNullOrEmpty(entry.Hash))
                        continue;

                    try
                    {
                        using var file = File.OpenRead(filePath);
                        var stringHash = Convert.ToHexString(sha1.ComputeHash(file));

                        if (!string.Equals(stringHash, entry.Hash, StringComparison.OrdinalIgnoreCase))
                        {
                            Log.Error("[DASSET] {0} has {1}, remote {2}, need refresh", entry.FileName, stringHash, entry.Hash);
                            isRefreshNeeded = true;
                            //break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "[DASSET] Could not read asset");
                        isRefreshNeeded = true;
                        break;
                    }
                }
            }

            if (isRefreshNeeded)
            {
                if (currentDir.Exists && GameHelpers.CheckIsGameOpen())
                {
                    throw new DalamudIntegrityException("Cannot replace assets while the game is running");
                }

                PlatformHelpers.DeleteAndRecreateDirectory(currentDir);

                // Wait for it to be gone
                Thread.Sleep(1000);

                if (string.IsNullOrEmpty(info.PackageUrl))
                {
                    foreach (var entry in info.Assets)
                    {
                        var filePath = ResolveAssetPath(currentDir, entry.FileName);
                        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                        await updater.DownloadFile(entry.Url, filePath);
                        using var file = File.OpenRead(filePath);
                        var hash = Convert.ToHexString(sha1.ComputeHash(file));
                        if (!string.IsNullOrEmpty(entry.Hash) && !string.Equals(hash, entry.Hash, StringComparison.OrdinalIgnoreCase))
                            throw new DalamudIntegrityException("Asset hash mismatch: " + entry.FileName);
                    }
                }
                else
                {
                    var packageUrl = info.PackageUrl;

                    var tempPath = PlatformHelpers.GetTempFileName();

                    if (File.Exists(tempPath))
                        File.Delete(tempPath);

                    try
                    {
                        await updater.DownloadFile(packageUrl, tempPath);

                        using (var packageStream = File.OpenRead(tempPath))
                        using (var packageArc = new ZipArchive(packageStream, ZipArchiveMode.Read))
                        {
                            packageArc.ExtractToDirectory(currentDir.FullName);
                        }

                        ValidateExtractedAssets(sha1, currentDir, info);
                    }
                    finally
                    {
                        PlatformHelpers.DeleteTempFile(tempPath);
                    }
                }

                try
                {
                    PlatformHelpers.DeleteAndRecreateDirectory(devDir);
                    PlatformHelpers.CopyFilesRecursively(currentDir, devDir);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "[DASSET] Could not copy to dev dir");
                }
            }

            if (isRefreshNeeded)
                SetLocalAssetVer(baseDir, info.Version);

            Log.Verbose("[DASSET] Assets OK at {0}", currentDir.FullName);

            try
            {
                CleanUpOld(baseDir, devDir, currentDir);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[DASSET] Could not clean up old assets");
            }

            return (currentDir, info.Version);
        }

        private static string GetAssetVerPath(DirectoryInfo baseDir)
        {
            return Path.Combine(baseDir.FullName, "asset.ver");
        }

        /// <summary>
        ///     Check if an asset update is needed.
        /// </summary>
        /// <exception cref="Exception">The remote asset info could not be fetched or parsed.</exception>
        /// <param name="client"><see cref="HttpClient"/> to use for download</param>
        /// <param name="baseDir">Base directory for assets</param>
        /// <returns>Update state</returns>
        private static async Task<(bool isRefreshNeeded, AssetInfo info)> CheckAssetRefreshNeeded(HttpClient client, DirectoryInfo baseDir)
        {
            var localVerFile = GetAssetVerPath(baseDir);
            var localVer = 0;

            try
            {
                if (File.Exists(localVerFile))
                    localVer = int.Parse(File.ReadAllText(localVerFile));
            }
            catch (Exception ex)
            {
                // This means it'll stay on 0, which will redownload all assets - good by me
                Log.Error(ex, "[DASSET] Could not read asset.ver");
            }

            using var message = new HttpRequestMessage(HttpMethod.Get, ASSET_STORE_URL);
            message.Headers.CacheControl = new CacheControlHeaderValue
            {
                NoCache = true,
            };

            using var response = await client.SendAsync(message);
            response.EnsureSuccessStatusCode();

            var remoteVer = JsonSerializer.Deserialize<AssetInfo>(await response.Content.ReadAsStringAsync(),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (remoteVer == null || remoteVer.Version <= 0 || remoteVer.Assets == null || remoteVer.Assets.Count == 0)
                throw new Exception("Could not get remote asset info");

            Log.Verbose("[DASSET] Ver check - local:{0} remote:{1}", localVer, remoteVer.Version);

            var needsUpdate = remoteVer.Version != localVer;

            return (needsUpdate, remoteVer);
        }

        private static void SetLocalAssetVer(DirectoryInfo baseDir, int version)
        {
            try
            {
                var localVerFile = GetAssetVerPath(baseDir);
                File.WriteAllText(localVerFile, version.ToString());
            }
            catch (Exception e)
            {
                Log.Error(e, "[DASSET] Could not write local asset version");
            }
        }

        private static void CleanUpOld(DirectoryInfo baseDir, DirectoryInfo devDir, DirectoryInfo currentDir)
        {
            if (GameHelpers.CheckIsGameOpen())
                return;

            if (!baseDir.Exists)
                return;

            foreach (var toDelete in baseDir.GetDirectories())
            {
                if (toDelete.Name != devDir.Name && toDelete.Name != currentDir.Name)
                {
                    PlatformHelpers.ForceDeleteDirectory(toDelete);
                    Log.Verbose("[DASSET] Cleaned out {Path}", toDelete.FullName);
                }
            }

            Log.Verbose("[DASSET] Finished cleaning");
        }
    }
}
