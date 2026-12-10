using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using CheapLoc;
using Serilog;
using XIVLauncher.Accounts;
using XIVLauncher.Common;
using XIVLauncher.Common.Dalamud;
using XIVLauncher.Common.Game;
using XIVLauncher.Common.Util;
using XIVLauncher.Support;
using XIVLauncher.Windows.ViewModel;
using XIVLauncher.Xaml;
using Timer = System.Timers.Timer;

namespace XIVLauncher.Windows
{
    /// <summary>
    ///     Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private Timer _bannerChangeTimer;
        private Headlines _headlines;
        private IReadOnlyList<Banner> _banners;
        private BitmapImage[] _bannerBitmaps;
        private int _currentBannerIndex;
        private bool _everShown = false;

        class BannerDotInfo
        {
            public bool Active { get; set; }
            public int Index { get; set; }
        }

        private ObservableCollection<BannerDotInfo> _bannerDotList;

        private Timer _maintenanceQueueTimer;
        private int _isMaintenanceQueueChecking;

        private AccountManager _accountManager;

        private MainWindowViewModel Model => this.DataContext as MainWindowViewModel;
        private readonly Launcher _launcher;

        public MainWindow()
        {
            InitializeComponent();

            this.DataContext = new MainWindowViewModel(this);
            _launcher = Model.Launcher;

            Closed += Model.OnWindowClosed;
            Closing += Model.OnWindowClosing;

            Model.LoginCardTransitionerIndex = 1;
            UpdateLoginTypeFields();

            Model.Activate += () => this.Dispatcher.Invoke(() =>
            {
                this.Show();
                this.Activate();
                this.Focus();
            });

            Model.Hide += () => this.Dispatcher.Invoke(() =>
            {
                this.Hide();
            });

            Model.ReloadHeadlines += () => Task.Run(SetupHeadlines);
            Loaded += async (_, _) =>
            {
                try { await Model.LoadSdoAreas(); }
                catch (Exception ex) { Log.Warning(ex, "Could not preload CN area list"); }
            };


            NewsListView.ItemsSource = new List<News>
            {
                new News
                {
                    Title = Loc.Localize("NewsLoading", "Loading..."),
                    Tag = "DlError"
                }
            };

            Title += " v" + AppUtil.GetDisplayVersion();

            if (AppUtil.IsDisableUpdates)
            {
                Title += " - NO UPDATES";
            }

            if (DebugHelpers.IsDebugBuild)
                Title += " - Debug Build";

            if (EnvironmentSettings.IsWine)
                Title += " - Wine on Linux";
        }

        private async Task SetupHeadlines()
        {
            try
            {
                _bannerChangeTimer?.Stop();

                _headlines = await Headlines.GetNews(App.HttpClient).ConfigureAwait(false);
                await Dispatcher.InvokeAsync(() => NewsListView.ItemsSource = _headlines.News);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not get CN news");
                await Dispatcher.InvokeAsync(() => NewsListView.ItemsSource = new List<News>
                {
                    new News { Title = Loc.Localize("NewsDlFailed", "Could not download news data."), Tag = "DlError" }
                });
            }

            try
            {
                var banners = await Headlines.GetBanners(App.HttpClient).ConfigureAwait(false);
                if (banners.Count == 0) return;
                var bitmaps = new BitmapImage[banners.Count];
                for (var i = 0; i < banners.Count; i++)
                {
                    var imageBytes = await App.HttpClient.GetByteArrayAsync(banners[i].LsbBanner).ConfigureAwait(false);
                    using var stream = new MemoryStream(imageBytes);
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.StreamSource = stream;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    bitmaps[i] = bitmap;
                }
                await Dispatcher.InvokeAsync(() =>
                {
                    _bannerChangeTimer?.Dispose();
                    _banners = banners;
                    _bannerBitmaps = bitmaps;
                    _currentBannerIndex = 0;
                    _bannerDotList = new ObservableCollection<BannerDotInfo>(Enumerable.Range(0, banners.Count)
                        .Select(i => new BannerDotInfo { Index = i, Active = i == 0 }));
                    BannerImage.Source = bitmaps[0];
                    BannerDot.ItemsSource = _bannerDotList;
                    _bannerChangeTimer = new Timer { Interval = 5000, AutoReset = true };
                    _bannerChangeTimer.Elapsed += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!IsVisible) return;
                        _bannerDotList[_currentBannerIndex].Active = false;
                        _currentBannerIndex = (_currentBannerIndex + 1) % _banners.Count;
                        _bannerDotList[_currentBannerIndex].Active = true;
                        BannerImage.Source = _bannerBitmaps[_currentBannerIndex];
                        BannerDot.ItemsSource = _bannerDotList.ToList();
                    }));
                    _bannerChangeTimer.Start();
                });
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not get CN banners");
            }
        }

        private const int CURRENT_VERSION_LEVEL = 2;

        private void SetDefaults()
        {
            // Set the default Dalamud injection method
            App.Settings.InGameAddonLoadMethod ??= EnvironmentSettings.IsWine
                ? DalamudLoadMethod.DllInject
                : DalamudLoadMethod.EntryPoint;

            // Clean up invalid addons
            if (App.Settings.AddonList != null)
                App.Settings.AddonList = App.Settings.AddonList.Where(x => !string.IsNullOrEmpty(x.Addon.Path)).ToList();

            App.Settings.EncryptArguments ??= true;
            App.Settings.AskBeforePatchInstall ??= true;

            App.Settings.DpiAwareness ??= DpiAwareness.Unaware;

            App.Settings.TreatNonZeroExitCodeAsFailure ??= false;
            App.Settings.ExitLauncherAfterGameExit ??= true;

            App.Settings.Language = ClientLanguage.ChineseSimplified;

            App.Settings.ForceNorthAmerica ??= false;

            var versionLevel = App.Settings.VersionUpgradeLevel.GetValueOrDefault(0);

            while (versionLevel < CURRENT_VERSION_LEVEL)
            {
                switch (versionLevel)
                {
                    case 0:
                        // Check for RTSS & Special K injectors
                        try
                        {
                            var hasRtss = Process.GetProcesses().Any(x =>
                                x.ProcessName.ToLowerInvariant().Contains("rtss") ||
                                x.ProcessName.ToLowerInvariant().Contains("skifsvc64"));

                            if (hasRtss)
                            {
                                App.Settings.DalamudInjectionDelayMs = 4000;
                                Log.Information("RTSS/SpecialK detected, setting delay");
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Error(ex, "Could not check for RTSS/SpecialK");
                        }

                        break;

                    // 5.12.2022: Bad main window placement when using auto-launch
                    case 1:
                        App.Settings.MainWindowPlacement = null;
                        break;

                    default:
                        throw new ArgumentOutOfRangeException();
                }

                versionLevel++;
            }

            App.Settings.VersionUpgradeLevel = versionLevel;
        }

        public void Initialize()
        {
            if (DebugHelpers.IsDebugBuild || App.CommandLine.AllowFakeStart)
            {
                var fakeStartMenuItem = new MenuItem
                {
                    Header = "Fake start"
                };
                fakeStartMenuItem.Click += FakeStart_OnClick;

                var popupContent = LaunchOptionsPopupBox.PopupContent as Menu;
                popupContent!.Items.Add(fakeStartMenuItem);
            }

            this.SetDefaults();

            _accountManager = Model.AccountManager;

            var savedAccount = _accountManager.CurrentAccount;

            if (savedAccount != null)
                SwitchAccount(savedAccount, false);

            Model.IsAutoLogin = App.Settings.AutologinEnabled;

            if (App.Settings.UniqueIdCacheEnabled && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                App.UniqueIdCache.Reset();
                Console.Beep(523, 150); // Feedback without popup
            }

            if (App.GlobalIsDisableAutologin)
            {
                Log.Information("Autologin was disabled globally, saving into settings...");
                App.Settings.AutologinEnabled = false;
            }

            var canAutoLogin = savedAccount != null && (savedAccount.SdoLoginType == SdoLoginType.QrCode
                ? savedAccount.FastLoginEnabled && !string.IsNullOrEmpty(savedAccount.FastLoginKey)
                : savedAccount.SavePassword && !string.IsNullOrEmpty(savedAccount.Password));

            if ((App.Settings.AutologinEnabled || App.GlobalIsAutologin) && !App.GlobalIsDisableAutologin && canAutoLogin && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                Log.Information("Engaging Autologin...");
                Model.TryLogin(savedAccount.UserName, savedAccount.Password,
                    savedAccount.UseOtp,
                    savedAccount.UseSteamServiceAccount, true, MainWindowViewModel.AfterLoginAction.Start);

                return;
            }
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || bool.Parse(Environment.GetEnvironmentVariable("XL_NOAUTOLOGIN") ?? "false"))
            {
                App.Settings.AutologinEnabled = false;
                Model.IsAutoLogin = false;
            }

            if (App.Settings.GamePath?.Exists != true)
            {
                var setup = new FirstTimeSetup();
                setup.ShowDialog();

                // If the user didn't reach the end of the setup, we should quit
                if (!setup.WasCompleted)
                {
                    Environment.Exit(0);
                    return;
                }

                SettingsControl.ReloadSettings();
            }

            Task.Run(async () =>
            {
                await SetupHeadlines();
                Troubleshooting.LogTroubleshooting();
            });

            Log.Information("MainWindow initialized.");

            Show();
            Activate();

            _everShown = true;

            if (Model.SdoLoginType == SdoLoginType.QrCode)
                Model.StartInlineQrPreview();
        }

        private void BannerCard_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left)
                return;

            if (_headlines != null) PlatformHelpers.OpenBrowser(_banners[_currentBannerIndex].Link.ToString());
        }

        private void NewsListView_OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left)
                return;

            if (_headlines == null)
                return;

            if (!(NewsListView.SelectedItem is News item))
                return;

            if (!string.IsNullOrEmpty(item.Url))
            {
                PlatformHelpers.OpenBrowser(item.Url);
            }
            else
            {
                string url;

                switch (App.Settings.Language)
                {
                    case ClientLanguage.Japanese:
                        url = "https://jp.finalfantasyxiv.com/lodestone/news/detail/";
                        break;

                    case ClientLanguage.English when GameHelpers.IsRegionNorthAmerica():
                        url = "https://na.finalfantasyxiv.com/lodestone/news/detail/";
                        break;

                    case ClientLanguage.English:
                        url = "https://eu.finalfantasyxiv.com/lodestone/news/detail/";
                        break;

                    case ClientLanguage.German:
                        url = "https://de.finalfantasyxiv.com/lodestone/news/detail/";
                        break;

                    case ClientLanguage.French:
                        url = "https://fr.finalfantasyxiv.com/lodestone/news/detail/";
                        break;

                    default:
                        url = "https://eu.finalfantasyxiv.com/lodestone/news/detail/";
                        break;
                }

                PlatformHelpers.OpenBrowser(url + item.Id);
            }
        }

        private void LoginButton_OnMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Right)
                return;

            LaunchOptionsPopupBox.IsPopupOpen = true;
        }

        private void WorldStatusButton_Click(object sender, RoutedEventArgs e)
        {
            PlatformHelpers.OpenBrowser("https://is.xivup.com/");
        }

        private void QueueButton_OnClick(object sender, RoutedEventArgs e)
        {
            if (_maintenanceQueueTimer == null)
                SetupMaintenanceQueueTimer();

            Model.LoadingDialogCancelButtonVisibility = Visibility.Visible;
            Model.LoadingDialogMessage = Model.WaitingForMaintenanceLoc;
            Model.IsLoadingDialogOpen = true;

            _maintenanceQueueTimer.Start();

            // Manually fire the first event, avoid waiting the first timer interval
            Task.Run(() =>
            {
                OnMaintenanceQueueTimerEvent(null, null);
            });
        }

        private void SetupMaintenanceQueueTimer()
        {
            // This is a good indicator that we should clear the UID cache
            App.UniqueIdCache.Reset();

            _maintenanceQueueTimer = new Timer
            {
                Interval = 20000
            };

            _maintenanceQueueTimer.Elapsed += OnMaintenanceQueueTimerEvent;
        }

        private async void OnMaintenanceQueueTimerEvent(Object source, System.Timers.ElapsedEventArgs e)
        {
            if (!_maintenanceQueueTimer.Enabled)
            {
                return;
            }

            if (Interlocked.Exchange(ref _isMaintenanceQueueChecking, 1) == 1)
            {
                return;
            }

            try
            {
                await CheckMaintenanceQueue();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not check maintenance queue");
            }
            finally
            {
                Interlocked.Exchange(ref _isMaintenanceQueueChecking, 0);
            }
        }

        private async Task CheckMaintenanceQueue()
        {
            var bootPatches = await _launcher.CheckBootVersion(App.Settings.GamePath);

            var gateStatus = false;

            try
            {
                gateStatus = Task.Run(() => _launcher.GetGateStatus(ClientLanguage.ChineseSimplified)).Result.Status;
            }
            catch
            {
                // ignored
            }

            if (!_maintenanceQueueTimer.Enabled)
            {
                return;
            }

            var hasBootPatch = bootPatches.Length > 0;
            if (gateStatus || hasBootPatch)
            {
                if (hasBootPatch)
                {
                    CustomMessageBox.Show(Loc.Localize("MaintenanceQueueBootPatch",
                        "A patch for the official launcher was detected.\nThis usually means that there is a patch for the game as well.\n\nYou will now be logged in."), "XIVLauncher", parentWindow: this);
                }

                var isStillQueued = Dispatcher.Invoke(() =>
                {
                    if (!_maintenanceQueueTimer.Enabled)
                    {
                        return false;
                    }

                    QuitMaintenanceQueueButton_OnClick(null, null);

                    Model.TryLogin(Model.Username, LoginPassword.Password, Model.IsOtp, Model.IsSteam, false, MainWindowViewModel.AfterLoginAction.Start);
                    return true;
                });

                if (!isStillQueued)
                {
                    return;
                }

                Console.Beep(523, 150);
                Thread.Sleep(25);
                Console.Beep(523, 150);
                Thread.Sleep(25);
                Console.Beep(523, 150);
                Thread.Sleep(25);
                Console.Beep(523, 300);
                Thread.Sleep(150);
                Console.Beep(415, 300);
                Thread.Sleep(150);
                Console.Beep(466, 300);
                Thread.Sleep(150);
                Console.Beep(523, 300);
                Thread.Sleep(25);
                Console.Beep(466, 150);
                Thread.Sleep(25);
                Console.Beep(523, 900);
            }
        }

        private void QuitMaintenanceQueueButton_OnClick(object sender, RoutedEventArgs e)
        {
            _maintenanceQueueTimer.Stop();
            Model.IsLoadingDialogOpen = false;
        }

        private void Card_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter && e.Key != Key.Return)
                return;

            if (Model.IsLoggingIn)
                return;

            Model.StartLoginCommand.Execute(null);
        }

        private void AccountSwitcherButton_OnClick(object sender, RoutedEventArgs e)
        {
            var switcher = new AccountSwitcher(_accountManager);

            var locationFromScreen = AccountSwitcherButton.PointToScreen(new Point(0, 0));
            var source = PresentationSource.FromVisual(this);

            if (source != null)
            {
                var targetPoints = source.CompositionTarget!.TransformFromDevice.Transform(locationFromScreen);

                switcher.WindowStartupLocation = WindowStartupLocation.Manual;
                switcher.Left = targetPoints.X - 15;
                switcher.Top = targetPoints.Y - 15;
            }

            switcher.OnAccountSwitchedEventHandler += OnAccountSwitchedEventHandler;

            switcher.Show();
        }

        private void OnAccountSwitchedEventHandler(object sender, XivAccount e)
        {
            SwitchAccount(e, true);
        }

        private void SwitchAccount(XivAccount account, bool saveAsCurrent)
        {
            Model.Username = account.UserName;
            Model.SdoLoginType = account.SdoLoginType;
            Model.SdoAreaId = "1";
            Model.IsFastLogin = account.FastLoginEnabled;
            Model.SaveSdoPassword = account.SavePassword;
            Model.IsOtp = account.UseOtp;
            Model.IsSteam = account.UseSteamServiceAccount;
            Model.IsAutoLogin = App.Settings.AutologinEnabled;

            LoginPassword.Password = account.SavePassword ? account.Password : string.Empty;
            UpdateLoginTypeFields();

            if (saveAsCurrent)
            {
                _accountManager.CurrentAccount = account;
            }
        }

        private void LoginTypeSelection_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateLoginTypeFields();
        }

        private void QrCodePanel_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            Model?.StartInlineQrPreview(forceRestart: true);
        }

        private void UpdateLoginTypeFields()
        {
            if (LoginUsername == null || LoginPassword == null || SavePasswordCheckBox == null || FastLoginCheckBox == null || QrCodePanel == null)
                return;

            var loginType = LoginTypeSelection != null && LoginTypeSelection.SelectedIndex >= 0
                ? (SdoLoginType)LoginTypeSelection.SelectedIndex
                : Model?.SdoLoginType ?? SdoLoginType.Password;

            if (loginType == SdoLoginType.QrCode)
            {
                LoginUsername.Visibility = Visibility.Collapsed;
                LoginPassword.Visibility = Visibility.Collapsed;
                SavePasswordCheckBox.Visibility = Visibility.Collapsed;
                FastLoginCheckBox.Visibility = Visibility.Visible;
                QrCodePanel.Visibility = Visibility.Visible;
                if (_everShown)
                    Model?.StartInlineQrPreview();
            }
            else
            {
                LoginUsername.Visibility = Visibility.Visible;
                LoginPassword.Visibility = Visibility.Visible;
                SavePasswordCheckBox.Visibility = Visibility.Visible;
                FastLoginCheckBox.Visibility = Visibility.Collapsed;
                QrCodePanel.Visibility = Visibility.Collapsed;
                if (_everShown)
                    Model?.StopInlineQrPreview(silentCancelWaiter: true);
            }
        }

        private void SettingsControl_OnSettingsDismissed(object sender, EventArgs e)
        {
            Task.Run(SetupHeadlines);
        }

        private void FakeStart_OnClick(object sender, RoutedEventArgs e)
        {
            _ = Model.StartGameAndAddon(new Launcher.LoginResult
            {
                OauthLogin = new Launcher.OauthLoginResult
                {
                    MaxExpansion = 5,
                    Playable = true,
                    Region = 0,
                    SessionId = "0",
                    TermsAccepted = true
                },
                State = Launcher.LoginState.Ok,
                UniqueId = "0"
            }, false, false, false, false).ConfigureAwait(false);
        }

        private void CancelSdoLogin_OnClick(object sender, RoutedEventArgs e) => Model.CancelSdoLogin();

        private void LoginPassword_OnPasswordChanged(object sender, RoutedEventArgs e)
        {
            if (this.DataContext != null)
                ((MainWindowViewModel)this.DataContext).Password = ((PasswordBox)sender).Password;
        }

        private void RadioButton_MouseEnter(object sender, MouseEventArgs e)
        {
            ((RadioButton)sender).IsChecked = true;
            _currentBannerIndex = _bannerDotList.FirstOrDefault(x => x.Active)?.Index ?? _currentBannerIndex;
            Dispatcher.BeginInvoke(new Action(() => BannerImage.Source = _bannerBitmaps[_currentBannerIndex]));

            if (!_bannerChangeTimer.Enabled)
                return;

            _bannerChangeTimer.Stop();
        }

        private void RadioButton_MouseLeave(object sender, MouseEventArgs e)
        {
            if (_bannerChangeTimer.Enabled)
                return;

            _bannerChangeTimer.Start();
        }

        private void MainWindow_OnClosing(object sender, CancelEventArgs e)
        {
            Model?.StopInlineQrPreview(silentCancelWaiter: true);

            if (!_everShown)
                return;

            try
            {
                PreserveWindowPosition.SaveWindowPosition(this);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Couldn't save window position");
            }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            try
            {
                PreserveWindowPosition.RestorePosition(this);

                // Restore the size of the window to what we expect it to be
                // There's no better way to do it that doesn't make me wanna off myself
                Width = 700;
                Height = 376;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Couldn't restore window position");
            }
        }
    }
}
