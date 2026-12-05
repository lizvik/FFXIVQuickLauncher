using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace XIVLauncher.Common.Game;

public sealed class SdoArea
{
    public string Areaid { get; set; } = "";
    public string AreaName { get; set; } = "";
    public int AreaOrder { get; set; }
    public string AreaLobby { get; set; } = "";
    public string AreaGm { get; set; } = "";
    public string AreaConfigUpload { get; set; } = "";
    public string AreaPatch { get; set; } = "";

    public static async Task<SdoArea[]> Get(HttpClient client, CancellationToken token)
    {
        var text = await client.GetStringAsync("https://ff.dorado.sdo.com/ff/area/serverlist_new.js", token);
        return Parse(text);
    }

    public static SdoArea[] Parse(string text)
    {
        var json = text.Trim();
        const string prefix = "var servers=";
        if (!json.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidDataException("国服区服列表格式无效。");
        var areas = JsonConvert.DeserializeObject<SdoArea[]>(json[prefix.Length..].TrimEnd(';'));
        if (areas == null || areas.Length == 0 || areas.Any(a => string.IsNullOrWhiteSpace(a.Areaid) ||
            string.IsNullOrWhiteSpace(a.AreaName) || !ValidHost(a.AreaLobby) || !ValidHost(a.AreaGm) || !ValidHost(a.AreaConfigUpload)))
            throw new InvalidDataException("国服区服列表不完整。");
        return areas.OrderBy(a => a.AreaOrder).ToArray();
    }

    private static bool ValidHost(string host) => Uri.CheckHostName(host) == UriHostNameType.Dns &&
        host.EndsWith(".sdo.com", StringComparison.OrdinalIgnoreCase);
}
