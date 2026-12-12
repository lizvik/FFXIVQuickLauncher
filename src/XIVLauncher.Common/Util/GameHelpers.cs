using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;

namespace XIVLauncher.Common.Util;

public static class GameHelpers
{
    /// <summary>
    ///     Returns <see langword="true"/> if the current system region is set to North America.
    /// </summary>
    public static bool IsRegionNorthAmerica()
    {
        return RegionInfo.CurrentRegion.TwoLetterISORegionName is "US" or "MX" or "CA";
    }

    public static bool PathHasExistingInstall(string path)
    {
        if (string.IsNullOrEmpty(path))
            return false;

        return Directory.Exists(Path.Combine(path, "game")) && Directory.Exists(Path.Combine(path, "boot"));
    }

    public static bool CanMightNotBeInternationalClient(string path) 
    {
        if (Directory.Exists(Path.Combine(path, "sdo")))
            return true;

        if (File.Exists(Path.Combine(path, "boot", "FFXIV_Boot.exe")))
            return true;

        return false;
    }

    public static bool LetChoosePath(string path)
    {
        if (string.IsNullOrEmpty(path))
            return true;

        var di = new DirectoryInfo(path);

        if (di.Name == "game")
            return false;

        if (di.Name == "boot")
            return false;

        if (di.Name == "sqpack")
            return false;

        return true;
    }

    public const string OfficialLauncherExecutableName = "FFXIVBootV3.exe";
    public const string OfficialLauncherDownloadUrl = "https://ff.web.sdo.com/web8/index.html#/download";

    public static FileInfo GetOfficialLauncherPath(DirectoryInfo gamePath) => new(Path.Combine(gamePath.FullName, OfficialLauncherExecutableName));

    public static bool TryStartOfficialLauncher(DirectoryInfo? gamePath)
    {
        if (gamePath == null)
            return false;

        var launcherPath = GetOfficialLauncherPath(gamePath);
        if (!launcherPath.Exists)
            return false;

        Process.Start(new ProcessStartInfo
        {
            FileName = launcherPath.FullName,
            WorkingDirectory = launcherPath.DirectoryName ?? gamePath.FullName,
            UseShellExecute = true,
        });

        return true;
    }

    public static void StartOfficialLauncher(DirectoryInfo gamePath, bool isSteam, bool isFreeTrial)
    {
        if (!TryStartOfficialLauncher(gamePath))
            PlatformHelpers.OpenBrowser(OfficialLauncherDownloadUrl);
    }

    public static bool CheckIsGameOpen()
    {
        if (DebugHelpers.IsDebugBuild)
            return false;

        var procs = Process.GetProcesses();

        if (procs.Any(x => x.ProcessName.Equals("ffxiv", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (procs.Any(x => x.ProcessName.Equals("ffxiv_dx11", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (procs.Any(x => x.ProcessName.Equals("ffxivboot", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (procs.Any(x => x.ProcessName.Equals("FFXIVBootV3", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (procs.Any(x => x.ProcessName.Equals("ffxivlauncher", StringComparison.OrdinalIgnoreCase)))
            return true;

        return false;
    }

    public static string ToMangledSeBase64(byte[] input)
    {
        return Convert.ToBase64String(input)
                      .Replace('+', '-')
                      .Replace('/', '_')
                      .Replace('=', '*');
    }
}
