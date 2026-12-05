using System;
using System.Media;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Collections.Generic;
using Newtonsoft.Json;
using Serilog;
using XIVLauncher.Support;
using XIVLauncher.Windows.ViewModel;

namespace XIVLauncher.Windows
{
    /// <summary>
    /// Interaction logic for ErrorWindow.xaml
    /// </summary>
    public partial class ChangelogWindow : Window
    {
        private readonly bool _prerelease;
        private string _preloadedChangelog;
        private const string LATEST_RELEASE_API_URL = "https://api.github.com/repos/lizvik/FFXIVQuickLauncher/releases/latest";

        private sealed class GitHubReleaseDto
        {
            [JsonProperty("name")]
            public string Name { get; set; }

            [JsonProperty("tag_name")]
            public string TagName { get; set; }

            [JsonProperty("body")]
            public string Body { get; set; }
        }

        private ChangeLogWindowViewModel Model => this.DataContext as ChangeLogWindowViewModel;

        public ChangelogWindow(bool prerelease)
        {
            _prerelease = prerelease;
            InitializeComponent();

            DiscordButton.Click += SupportLinks.OpenDiscord;

            var vm = new ChangeLogWindowViewModel();
            DataContext = vm;

            ChangeLogViewer.Document = BuildFlowDocumentFromPlainText(vm.ChangelogLoadingLoc);

            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        }

        public void UpdateVersion(string version)
        {
            UpdateNotice.Text = string.Format(Model.UpdateNoticeLoc, version);
        }

        public void SetChangelogText(string text)
        {
            _preloadedChangelog = text;
            if (!string.IsNullOrWhiteSpace(text))
            {
                ChangeLogViewer.Document = BuildFlowDocumentFromPlainText(text);
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        public new void Show()
        {
            LoadChangelog();

            SystemSounds.Asterisk.Play();
            base.Show();
        }

        public new void ShowDialog()
        {
            LoadChangelog();

            base.ShowDialog();
        }

        private void LoadChangelog()
        {
            if (!string.IsNullOrWhiteSpace(_preloadedChangelog))
            {
                ChangeLogViewer.Document = BuildFlowDocumentFromPlainText(_preloadedChangelog);
                return;
            }

            var _ = Task.Run(() => this.FetchChangelogAsync(App.HttpClient));
        }

        private async Task FetchChangelogAsync(HttpClient client)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, LATEST_RELEASE_API_URL);
                request.Headers.UserAgent.ParseAdd("XIVLauncherCN/" + AppUtil.GetGitHash());
                request.Headers.Accept.ParseAdd("application/vnd.github+json");

                using var response = await client.SendAsync(request).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var release = JsonConvert.DeserializeObject<GitHubReleaseDto>(json);
                var text = string.IsNullOrWhiteSpace(release?.Body)
                    ? $"{release?.Name ?? release?.TagName ?? "XIVLauncher CN"}"
                    : release.Body;

                Dispatcher.Invoke(() => ChangeLogViewer.Document = BuildFlowDocumentFromPlainText(text));
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not get changelog");
                Dispatcher.Invoke(() => ChangeLogViewer.Document = BuildFlowDocumentFromPlainText(Model.ChangelogLoadingErrorLoc));
            }
        }

        private FlowDocument BuildFlowDocumentFromPlainText(string text)
        {
            var doc = new FlowDocument
            {
                FontFamily = new FontFamily("pack://application:,,,/MaterialDesignThemes.Wpf;component/Resources/Roboto/#Roboto"),
                FontSize = 12,
                PagePadding = new Thickness(0),
                ColumnWidth = double.PositiveInfinity // don't flow into newspaper columns
            };

            if (string.IsNullOrEmpty(text))
                return doc;

            // Normalize line endings
            var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
            var lines = normalized.Split('\n');

            List currentList = null;
            var paraLines = new List<string>();

            foreach (var raw in lines)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    // Empty line -> flush current list or paragraph
                    if (currentList != null)
                    {
                        doc.Blocks.Add(currentList);
                        currentList = null;
                    }

                    if (paraLines.Count > 0)
                    {
                        var p = new Paragraph(new Run(string.Join(" ", paraLines)));
                        p.Margin = new Thickness(0, 0, 0, 8);
                        doc.Blocks.Add(p);
                        paraLines.Clear();
                    }

                    continue;
                }

                var trimmedStart = raw.TrimStart();
                if (trimmedStart.StartsWith('*'))
                {
                    // Flush paragraph buffer
                    if (paraLines.Count > 0)
                    {
                        var p = new Paragraph(new Run(string.Join(" ", paraLines)));
                        p.Margin = new Thickness(0, 0, 0, 8);
                        doc.Blocks.Add(p);
                        paraLines.Clear();
                    }

                    // Start a new list if needed
                    currentList ??= new List
                    {
                        MarkerStyle = TextMarkerStyle.Disc,
                        Margin = new Thickness(6, 0, 0, 8),
                        MarkerOffset = 15
                    };

                    var itemText = trimmedStart.TrimStart('*').Trim();
                    var itemPara = new Paragraph(new Run(itemText)) { Margin = new Thickness(0, 0, 0, 4) };
                    currentList.ListItems.Add(new ListItem(itemPara));
                }
                else
                {
                    // Normal text line, accumulate into paragraph
                    paraLines.Add(raw.Trim());
                }
            }

            // Flush remaining buffers
            if (currentList != null)
                doc.Blocks.Add(currentList);

            if (paraLines.Count > 0)
            {
                var p = new Paragraph(new Run(string.Join(" ", paraLines)));
                p.Margin = new Thickness(0, 0, 0, 8);
                doc.Blocks.Add(p);
            }

            return doc;
        }
    }
}


