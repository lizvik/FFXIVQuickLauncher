using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using Newtonsoft.Json.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using XIVLauncher.Common.Util;

namespace XIVLauncher.Common.Game
{
    public partial class Headlines
    {
        [JsonProperty("news")]
        public News[] News { get; set; }

        [JsonProperty("topics")]
        public News[] Topics { get; set; }

        [JsonProperty("pinned")]
        public News[] Pinned { get; set; }
    }

    public class Banner
    {
        [JsonProperty("lsb_banner")]
        public Uri LsbBanner { get; set; }

        [JsonProperty("link")]
        public Uri Link { get; set; }

        [JsonProperty("order_priority")]
        public int? OrderPriority { get; set; }

        [JsonProperty("fix_order")]
        public int? FixOrder { get; set; }
    }

    public class BannerRoot
    {
        [JsonProperty("banner")]
        public List<Banner> Banner { get; set; }
    }

    public class News
    {
        [JsonProperty("date")]
        public DateTimeOffset Date { get; set; }

        [JsonProperty("title")]
        public string Title { get; set; }

        [JsonProperty("url")]
        public string Url { get; set; }

        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("tag", NullValueHandling = NullValueHandling.Ignore)]
        public string Tag { get; set; }
    }

    public partial class Headlines
    {
        private const string NewsApi = "https://cqnews.web.sdo.com/api/news/newsList?gameCode=ff&CategoryCode=";

        public static async Task<Headlines> GetNews(HttpClient client)
        {
            var json = await client.GetStringAsync(NewsApi + "8324,8325,8326,8327,5309,5310,5311,5312,5313&pageIndex=0&pageSize=16").ConfigureAwait(false);
            return ParseSdoNews(json);
        }

        public static Headlines ParseSdoNews(string json)
        {
            return new Headlines
            {
                News = GetSdoData(json).Select(row => new News
                {
                    Id = (string)row["Id"],
                    Title = WebUtility.HtmlDecode((string)row["Title"]),
                    Url = ArticleLink(row).AbsoluteUri,
                    Date = new DateTimeOffset(DateTime.SpecifyKind(DateTime.Parse((string)row["PublishDate"], CultureInfo.InvariantCulture), DateTimeKind.Unspecified), TimeSpan.FromHours(8)),
                    Tag = (int?)row["CategoryCode"] is 8324 or 8325 or 8326 or 8327 ? "Follow-up" : ""
                }).ToArray(),
                Topics = Array.Empty<News>(),
                Pinned = Array.Empty<News>()
            };
        }

        public static async Task<IReadOnlyList<Banner>> GetBanners(HttpClient client)
        {
            var json = await client.GetStringAsync(NewsApi + "5203&pageIndex=0&pageSize=8").ConfigureAwait(false);
            return ParseSdoBanners(json);
        }

        public static IReadOnlyList<Banner> ParseSdoBanners(string json) => GetSdoData(json)
            .Where(row => IsWebUri((string)row["HomeImagePath"]))
            .Select(row => new Banner { LsbBanner = new Uri((string)row["HomeImagePath"]), Link = ArticleLink(row) }).ToArray();

        private static JArray GetSdoData(string json) => JObject.Parse(json)["Data"] as JArray
            ?? throw new JsonException("Invalid SDO news response.");

        private static bool IsWebUri(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

        private static Uri ArticleLink(JToken row) => IsWebUri((string)row["OutLink"])
            ? new Uri((string)row["OutLink"])
            : new Uri($"https://ff.web.sdo.com/web8/index.html#/newstab/newscont/{Uri.EscapeDataString((string)row["Id"] ?? "")}");

        public static async Task<IReadOnlyCollection<Banner>> GetMessage(Launcher game, ClientLanguage language, bool forceNa = false)
        {
            var unixTimestamp = ApiHelpers.GetUnixMillis();
            var langCode = language.GetLangCode(forceNa);
            var url = $"https://frontier.ffxiv.com/v2/notice/{langCode}/message.json?_={unixTimestamp}";

            var json = Encoding.UTF8.GetString(await game.DownloadAsLauncher(url, language, "application/json, text/plain, */*").ConfigureAwait(false));

            return JsonConvert.DeserializeObject<BannerRoot>(json, Converter.SETTINGS).Banner;
        }

        public static async Task<IReadOnlyCollection<Banner>> GetWorlds(Launcher game, ClientLanguage language)
        {
            var unixTimestamp = ApiHelpers.GetUnixMillis();
            var url = $"https://frontier.ffxiv.com/v2/world/status.json?_={unixTimestamp}";

            var json = Encoding.UTF8.GetString(await game.DownloadAsLauncher(url, language, "application/json, text/plain, */*").ConfigureAwait(false));

            return JsonConvert.DeserializeObject<BannerRoot>(json, Converter.SETTINGS).Banner;
        }
    }

    internal static class Converter
    {
        public static readonly JsonSerializerSettings SETTINGS = new JsonSerializerSettings
        {
            MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
            DateParseHandling = DateParseHandling.None,
            Converters =
            {
                new IsoDateTimeConverter { DateTimeStyles = DateTimeStyles.AssumeUniversal }
            }
        };
    }
}
