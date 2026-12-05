using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace XIVLauncher.Common.Game;

public enum SdoLoginType { Password, QrCode }

public sealed class SdoSession
{
    public string Account { get; init; } = "";
    public string SndaId { get; init; } = "";
    public string SessionId { get; init; } = "";
    public string? FastLoginKey { get; init; }
}

public sealed class SdoLoginException : Exception
{
    public int Code { get; }
    public SdoLoginException(int code, string message) : base(message) => Code = code;
}

// Keep the CAS cookie jar local to one login, independent of the patch/download client.
public sealed class SdoLoginClient : IDisposable
{
    private readonly HttpClient client;
    private readonly string mac;
    private readonly string deviceId;
    private readonly CookieContainer cookies = new();

    public SdoLoginClient(HttpClient? client = null, string? mac = null, string? deviceId = null)
    {
        this.client = client ?? new HttpClient(new HttpClientHandler { CookieContainer = cookies })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        this.mac = mac ?? SdoUtils.GetMac();
        this.deviceId = deviceId ?? SdoUtils.GetDeviceId();
    }

    private HttpRequestMessage Request(string endpoint, IEnumerable<KeyValuePair<string, string>> parameters, string? tgt = null)
    {
        var values = new Dictionary<string, string>
        {
            ["authenSource"] = "1", ["appId"] = "100001900", ["areaId"] = "1",
            ["appIdSite"] = "100001900", ["locale"] = "zh_CN", ["productId"] = "4",
            ["frameType"] = "1", ["endpointOS"] = "1", ["version"] = "21",
            ["customSecurityLevel"] = "2", ["deviceId"] = deviceId, ["thirdLoginExtern"] = "0",
            ["macId"] = mac, ["epIp"] = "", ["epName"] = Environment.MachineName,
            ["extendInfo"] = "", ["sdoVersion"] = "", ["runTimeId"] = "",
            ["productVersion"] = "1.9.7.10", ["tag"] = "0"
        };
        foreach (var pair in parameters) values[pair.Key] = pair.Value;
        var query = string.Join("&", values.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        var request = new HttpRequestMessage(HttpMethod.Get, $"https://cas.sdo.com/authen/{endpoint}?{query}");
        request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/4.0 (compatible; MSIE 8.0; Windows NT 5.1; Trident/4.0)");
        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
        var cookieHeader = new List<string>();
        if (!cookies.GetCookies(request.RequestUri!).Cast<Cookie>().Any(c => c.Name.Equals("CASCID", StringComparison.OrdinalIgnoreCase)))
        {
            var cid = "CID" + SdoUtils.GetMD5(System.Text.Encoding.ASCII.GetBytes(mac));
            cookieHeader.Add($"CASCID={cid}; SECURE_CASCID={cid}");
        }
        if (tgt != null) cookieHeader.Add($"CASTGC={tgt}; CAS_LOGIN_STATE=1");
        if (cookieHeader.Count > 0) request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookieHeader));
        return request;
    }

    private async Task<JObject> Json(string endpoint, Dictionary<string, string> values, CancellationToken cancellation, string? tgt = null)
    {
        using var request = Request(endpoint, values, tgt);
        using var response = await client.SendAsync(request, cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        // Never include a CAS response or request URI in errors/logs: both can contain credentials.
        JObject result;
        try { result = JObject.Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false)); }
        catch (Newtonsoft.Json.JsonException) { throw new InvalidDataException("盛趣登录服务器返回了无法识别的数据。"); }
        if (result["return_code"] == null || result["error_type"] == null || result["data"] is not JObject data)
            throw new InvalidDataException("盛趣登录服务器返回的数据不完整。");
        var code = (int)result["return_code"]!;
        if (code != 0 || (int)result["error_type"]! != 0)
            throw new SdoLoginException(code, (string?)data["failReason"] ?? "盛趣登录失败。");
        return data;
    }

    private static string Required(JObject data, string name)
    {
        var value = (string?)data[name];
        return !string.IsNullOrWhiteSpace(value) ? value : throw new InvalidDataException("盛趣登录响应缺少必要字段：" + name);
    }

    private async Task<string> Guid(CancellationToken token) => Required(await Json("getGuid.json", new() { ["generateDynamicKey"] = "1" }, token), "guid");

    public async Task<SdoSession> PasswordLogin(string account, string password, bool fastLogin, CancellationToken token)
    {
        var guid = await Guid(token);
        var data = await Json("staticLogin.json", new()
        {
            ["checkCodeFlag"] = "1", ["encryptFlag"] = "0", ["inputUserId"] = account,
            ["password"] = password, ["mac"] = SdoUtils.GetMD5(System.Text.Encoding.ASCII.GetBytes(mac)),
            ["guid"] = guid, ["inputUserType"] = "0", ["accountDomain"] = "1",
            ["autoLoginFlag"] = "0", ["autoLoginKeepTime"] = "0", ["supportPic"] = "2"
        }, token);
        if (string.IsNullOrEmpty((string?)data["tgt"]))
            throw new SdoLoginException(0, "本次密码登录需要验证码，请使用叨鱼扫码登录。");
        return await Complete(account, Required(data, "sndaId"), Required(data, "tgt"), guid, fastLogin, token);
    }

    public Task<SdoSession> QrLogin(bool fastLogin, Action<byte[]> showQrCode, CancellationToken token)
        => QrLogin(() => fastLogin, showQrCode, token);

    public async Task<SdoSession> QrLogin(Func<bool> fastLogin, Action<byte[]> showQrCode, CancellationToken token)
    {
        var guid = await Guid(token);
        using var request = Request("getCodeKey.json", new Dictionary<string, string> { ["maxsize"] = "89" });
        using var response = await client.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        var cookie = response.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies.FirstOrDefault(c => c.StartsWith("CODEKEY=", StringComparison.OrdinalIgnoreCase)) : null;
        var codeKey = cookie?.Split(';')[0].Substring("CODEKEY=".Length);
        if (string.IsNullOrEmpty(codeKey)) throw new InvalidDataException("下载盛趣登录二维码失败。");
        showQrCode(await response.Content.ReadAsByteArrayAsync(token));
        using var expiry = CancellationTokenSource.CreateLinkedTokenSource(token);
        expiry.CancelAfter(TimeSpan.FromMinutes(5));
        while (true)
        {
            var useFastLogin = fastLogin();
            JObject data;
            try
            {
                data = await Json("codeKeyLogin.json", new()
                {
                    ["codeKey"] = codeKey, ["guid"] = guid, ["autoLoginFlag"] = useFastLogin ? "1" : "0",
                    ["autoLoginKeepTime"] = useFastLogin ? "30" : "0", ["maxsize"] = "97"
                }, expiry.Token);
            }
            catch (SdoLoginException ex) when (ex.Code == -10515805)
            {
                await Task.Delay(1000, expiry.Token);
                continue;
            }
            if ((int?)data["nextAction"] != 0) throw new SdoLoginException(0, "请重新扫码并在叨鱼中确认登录。");
            var tgt = Required(data, "tgt");
            var sndaId = Required(data, "sndaId");
            var group = await Json("getAccountGroup", new() { ["serviceUrl"] = "http://www.sdo.com", ["tgt"] = tgt }, expiry.Token);
            var ids = group["sndaIdArray"]?.ToObject<List<string>>();
            var accounts = group["accountArray"]?.ToObject<List<string>>();
            var index = ids?.IndexOf(sndaId) ?? -1;
            if (index < 0 || accounts == null || index >= accounts.Count)
                throw new InvalidDataException("无法取得扫码账号，请重新登录。");
            return await Complete(accounts[index], sndaId, tgt, guid, fastLogin(), expiry.Token);
        }
    }

    public async Task<SdoSession> FastLogin(string account, string key, CancellationToken token)
    {
        var guid = await Guid(token);
        var renewed = await Json("autoLogin.json", new() { ["autoLoginSessionKey"] = key, ["guid"] = guid }, token);
        var data = await Json("fastLogin.json", new() { ["tgt"] = Required(renewed, "tgt"), ["guid"] = guid }, token);
        return await Session(account, Required(data, "sndaId"), Required(data, "tgt"), guid, Required(renewed, "autoLoginSessionKey"), token);
    }

    private async Task<SdoSession> Complete(string account, string sndaId, string tgt, string guid, bool fastLogin, CancellationToken token)
    {
        string? key = null;
        if (fastLogin)
        {
            var data = await Json("accountGroupLogin", new()
            {
                ["serviceUrl"] = "http://www.sdo.com", ["tgt"] = tgt, ["sndaId"] = sndaId,
                ["autoLoginFlag"] = "1", ["autoLoginKeepTime"] = "30"
            }, token);
            tgt = Required(data, "tgt");
            key = Required(data, "autoLoginSessionKey");
        }
        return await Session(account, sndaId, tgt, guid, key, token);
    }

    private async Task<SdoSession> Session(string account, string sndaId, string tgt, string guid, string? key, CancellationToken token)
    {
        await Json("getPromotionInfo.json", new() { ["tgt"] = tgt }, token, tgt);
        var data = await Json("ssoLogin.json", new() { ["tgt"] = tgt, ["guid"] = guid }, token, tgt);
        return new SdoSession { Account = account, SndaId = sndaId, SessionId = Required(data, "ticket"), FastLoginKey = key };
    }

    public void Dispose() => client.Dispose();
}
