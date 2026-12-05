using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using XIVLauncher.Common.Game.Patch.PatchList;

namespace XIVLauncher.Common.Game;

public partial class Launcher
{
    public const int SdoMaxExpansion = 5;

    public async Task<LoginResult> CheckGameUpdate(SdoArea area, DirectoryInfo gamePath, CancellationToken token = default)
    {
        var host = area.AreaPatch;
        if (Uri.CheckHostName(host) != UriHostNameType.Dns || !host.EndsWith(".sdo.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("国服补丁服务器地址无效。");
        EnsureVersionSanity(gamePath, SdoMaxExpansion);
        var version = Repository.Ffxiv.GetVer(gamePath).Trim();
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"http://{host}/http/win32/shanda_release_chs_game/{Uri.EscapeDataString(version)}");
        request.Headers.TryAddWithoutValidation("User-Agent", "FFXIV_Patch");
        request.Headers.TryAddWithoutValidation("X-Hash-Check", "enabled");
        // V3-only CN installations may omit the legacy boot binaries.
        var report = FilesToHash.All(file => File.Exists(Path.Combine(gamePath.FullName, "boot", file)))
            ? GetVersionReport(gamePath, SdoMaxExpansion, false)
            : Repository.Boot.GetVer(gamePath) + "=\n" + string.Concat(Enumerable.Range(1, SdoMaxExpansion)
                .Select(i => $"ex{i}\t{((Repository)((int)Repository.Ffxiv + i)).GetVer(gamePath)}\n"));
        request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(report));
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Conflict)
            return new LoginResult { State = LoginState.NeedsPatchBoot, SdoArea = area };
        response.EnsureSuccessStatusCode();
        // CN patch URLs can be downloaded directly; some responses omit the international UID header.
        response.Headers.TryGetValues("X-Patch-Unique-Id", out var ids);
        var patches = string.IsNullOrWhiteSpace(text) ? Array.Empty<PatchListEntry>() : PatchListParser.Parse(text);
        foreach (var patch in patches)
        {
            if (!Uri.TryCreate(patch.Url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != "http" && uri.Scheme != "https") ||
                !uri.Host.EndsWith(".sdo.com", StringComparison.OrdinalIgnoreCase) || patch.Length <= 0)
                throw new InvalidDataException("盛趣补丁列表包含无效条目。");
            var path = patch.GetFilePath();
            if (Path.IsPathRooted(path) || path.Split(Path.DirectorySeparatorChar).Any(p => p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new InvalidDataException("盛趣补丁列表包含无效路径。");
            if (patch.HashType != "sha1" || patch.HashBlockSize <= 0 || patch.HashBlockSize > int.MaxValue || patch.Hashes == null ||
                patch.Hashes.LongLength != (long)Math.Ceiling((double)patch.Length / patch.HashBlockSize) ||
                patch.Hashes.Any(hash => hash.Length != 40 || !hash.All(Uri.IsHexDigit)))
                throw new InvalidDataException("盛趣补丁列表的校验信息无效。");
        }
        return new LoginResult
        {
            State = patches.Length == 0 ? LoginState.Ok : LoginState.NeedsPatchGame,
            PendingPatches = patches, UniqueId = ids?.FirstOrDefault(), SdoArea = area
        };
    }
}
