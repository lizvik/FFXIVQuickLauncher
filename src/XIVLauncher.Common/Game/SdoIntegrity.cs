using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace XIVLauncher.Common.Game;

public static class SdoIntegrity
{
    public const string ManifestUrl = "https://v3launcher.jijiagames.com/v3launcher/build/100001900/8847/client-all-files-list/client_all_files_list.dat";
    public const string MappingUrl = "https://ff.autopatch.sdo.com/v3launcher/mapping/v2v3Check.json";

    public static async Task<IntegrityCheck.IntegrityCheckData> Download(HttpClient client, CancellationToken token = default)
    {
        var manifest = await client.GetStringAsync(ManifestUrl, token).ConfigureAwait(false);
        var mapping = await client.GetStringAsync(MappingUrl, token).ConfigureAwait(false);
        return Parse(manifest, mapping);
    }

    public static IntegrityCheck.IntegrityCheckData Parse(string manifest, string mapping)
    {
        using var reader = new StringReader(manifest.TrimStart('\uFEFF'));
        var header = reader.ReadLine()?.Split('|');
        if (header == null || header.Length != 3 || header[1] != "100001900" ||
            !Uri.TryCreate(header[0], UriKind.Absolute, out var baseUrl) ||
            baseUrl.Scheme != Uri.UriSchemeHttps ||
            !baseUrl.Host.EndsWith(".jijiagames.com", StringComparison.OrdinalIgnoreCase) ||
            !Version.TryParse(header[2], out _))
            throw new InvalidDataException("国服修复清单头部无效。");
        using var versions = JsonDocument.Parse(mapping);
        var version = versions.RootElement.EnumerateObject()
            .Where(v => v.Value.TryGetProperty("v", out var dataVersion) && dataVersion.GetString() == header[2])
            .Select(v => v.Name).SingleOrDefault();
        if (version == null || !Regex.IsMatch(version, @"^\d{4}\.\d{2}\.\d{2}\.\d{4}\.\d{4}$"))
            throw new InvalidDataException("无法取得国服修复清单对应的游戏版本。");
        var result = new IntegrityCheck.IntegrityCheckData
        {
            BaseUrl = header[0], AppId = header[1], DataVersion = header[2], GameVersion = version,
            Hashes = new(StringComparer.OrdinalIgnoreCase), Sizes = new(StringComparer.OrdinalIgnoreCase)
        };
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = line.Split('|');
            if (fields.Length != 3) throw new InvalidDataException("国服修复清单条目无效。");
            var relative = NormalizePath(fields[0]);
            if (!relative.StartsWith("game\\", StringComparison.OrdinalIgnoreCase)) continue;
            if (!ulong.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var size) ||
                size > long.MaxValue || !Regex.IsMatch(fields[2], "^[a-fA-F0-9]{32}$"))
                throw new InvalidDataException("国服修复清单的文件大小或哈希无效。");
            result.Hashes.Add("\\" + relative, fields[2]);
            result.Sizes.Add("\\" + relative, size);
        }
        if (result.Hashes.Count == 0 || !result.Hashes.ContainsKey("\\game\\ffxivgame.ver"))
            throw new InvalidDataException("国服修复清单不完整。");
        return result;
    }

    private static string NormalizePath(string relative)
    {
        relative = relative.Replace('/', '\\').TrimStart('\\');
        var segments = relative.Split('\\');
        if (segments.Length < 2 || segments.Any(p => string.IsNullOrWhiteSpace(p) || p is "." or ".." ||
            p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.EndsWith('.') || p.EndsWith(' ')))
            throw new InvalidDataException("国服修复清单包含无效路径。");
        return relative;
    }

    public static string GetLocalPath(string root, string relative)
    {
        relative = NormalizePath(relative);
        if (!relative.StartsWith("game\\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("修复目标必须位于 game 目录。");
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, relative.Replace('\\', Path.DirectorySeparatorChar)));
        if (!fullPath.StartsWith(Path.Combine(fullRoot, "game") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("修复目标超出游戏目录。");
        // Do not follow a junction/symlink out of the selected game installation.
        for (var current = fullPath; current != fullRoot; current = Path.GetDirectoryName(current)!)
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("修复目标包含符号链接：" + current);
        }
        return fullPath;
    }

    public static async Task<string> GetFileMd5Hash(string path, CancellationToken token = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = await MD5.HashDataAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }
}
