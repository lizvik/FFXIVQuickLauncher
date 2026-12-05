using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using XIVLauncher.Accounts;
using XIVLauncher.Common;
using XIVLauncher.Common.Game;

namespace XIVLauncher.Windows.ViewModel;

internal partial class MainWindowViewModel
{
    public ObservableCollection<SdoArea> SdoAreas { get; } = new();
    private string sdoAreaId = "1";
    public string SdoAreaId
    {
        get => sdoAreaId;
        set { if (string.IsNullOrEmpty(value)) return; sdoAreaId = value; OnPropertyChanged(nameof(SdoAreaId)); }
    }
    private SdoLoginType sdoLoginType;
    public SdoLoginType SdoLoginType
    {
        get => sdoLoginType;
        set { sdoLoginType = value; OnPropertyChanged(nameof(SdoLoginType)); OnPropertyChanged(nameof(SdoLoginTypeIndex)); }
    }
    public int SdoLoginTypeIndex
    {
        get => (int)SdoLoginType;
        set { if (Enum.IsDefined(typeof(SdoLoginType), value)) SdoLoginType = (SdoLoginType)value; }
    }
    private bool isFastLogin = true;
    public bool IsFastLogin
    {
        get => isFastLogin;
        set { isFastLogin = value; OnPropertyChanged(nameof(IsFastLogin)); }
    }
    private bool saveSdoPassword = true;
    public bool SaveSdoPassword
    {
        get => saveSdoPassword;
        set { saveSdoPassword = value; OnPropertyChanged(nameof(SaveSdoPassword)); }
    }
    private CancellationTokenSource sdoCancellation;
    public void CancelSdoLogin() => sdoCancellation?.Cancel();

    public async Task LoadSdoAreas(CancellationToken token = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var areas = await SdoArea.Get(App.HttpClient, timeout.Token).ConfigureAwait(false);
        await _window.Dispatcher.InvokeAsync(() =>
        {
            var selected = SdoAreaId ?? AccountManager.CurrentAccount?.SdoAreaId ?? "1";
            SdoAreas.Clear();
            foreach (var area in areas) SdoAreas.Add(area);
            SdoAreaId = selected;
        });
    }

    private async Task LoginSdo(string username, string password, bool doingAutoLogin, AfterLoginAction action)
    {
        if (App.Settings.GamePath == null || !Directory.Exists(Path.Combine(App.Settings.GamePath.FullName, "game")))
        {
            CustomMessageBox.Show("请选择国服游戏目录，目录中应包含 game 文件夹。", "国服游戏", parentWindow: _window);
            return;
        }

        using var cancellation = new CancellationTokenSource();
        sdoCancellation = cancellation;
        try
        {
            if (SdoAreas.Count == 0) await LoadSdoAreas(cancellation.Token);
            var area = await _window.Dispatcher.InvokeAsync(() => SdoAreas.FirstOrDefault(a => a.Areaid == SdoAreaId));
            if (area == null) throw new InvalidOperationException("请选择要登录的大区。");
            App.Settings.PatchPath ??= new DirectoryInfo(Path.Combine(Paths.RoamingPath, "patches"));
            if (action == AfterLoginAction.Repair)
            {
                if (CustomMessageBox.Show("修复将校验国服游戏文件，并从官方 CDN 下载缺失或损坏的文件。游戏模组可能被覆盖。\n是否继续？",
                        "国服修复", MessageBoxButton.YesNo, MessageBoxImage.Question, parentWindow: _window) != MessageBoxResult.Yes)
                    return;
                var repairResult = new Launcher.LoginResult
                {
                    State = Launcher.LoginState.NeedsPatchGame, SdoArea = area,
                    OauthLogin = new Launcher.OauthLoginResult { MaxExpansion = Launcher.SdoMaxExpansion }
                };
                if (!await RepairGame(repairResult).ConfigureAwait(false)) return;
                Activate();
                action = AfterLoginAction.Start;
            }
            var update = await Launcher.CheckGameUpdate(area, App.Settings.GamePath, cancellation.Token).ConfigureAwait(false);
            if (update.State == Launcher.LoginState.NeedsPatchBoot)
                throw new InvalidOperationException("盛趣要求更新或修复官方启动器文件，请先运行官方启动器，再重试。");
            if (update.State == Launcher.LoginState.NeedsPatchGame)
            {
                if ((App.Settings.AskBeforePatchInstall ?? true) && CustomMessageBox.Show("发现国服游戏更新，是否下载并安装？",
                        "国服更新", MessageBoxButton.YesNo, MessageBoxImage.Question, parentWindow: _window) != MessageBoxResult.Yes)
                    return;
                if (!await InstallGamePatch(update).ConfigureAwait(false)) return;
                Activate();
            }
            if (action == AfterLoginAction.UpdateOnly)
            {
                CustomMessageBox.Show("国服游戏已更新到最新版本。", "国服更新", parentWindow: _window);
                return;
            }
            cancellation.Token.ThrowIfCancellationRequested();
            cancellation.CancelAfter(TimeSpan.FromMinutes(5));
            using var client = new SdoLoginClient();
            username = username?.Trim() ?? "";
            var saved = AccountManager.Accounts.FirstOrDefault(a => string.Equals(a.UserName, username, StringComparison.OrdinalIgnoreCase));
            SdoSession session = null;
            var usedPassword = false;
            if (IsFastLogin && saved != null && !string.IsNullOrEmpty(saved.FastLoginKey))
            {
                try { session = await client.FastLogin(username, saved.FastLoginKey, cancellation.Token); }
                catch (SdoLoginException)
                {
                    saved.FastLoginKey = string.Empty;
                    // An expired/revoked key falls back to the selected interactive login method.
                }
            }
            if (session == null)
            {
                if (SdoLoginType == SdoLoginType.QrCode)
                {
                    session = await _window.Dispatcher.InvokeAsync(() =>
                        new SdoQrLoginWindow(_window).Authenticate(client, IsFastLogin, cancellation.Token)).Task.Unwrap();
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
                        throw new InvalidOperationException("请输入盛趣账号和密码，或选择扫码登录。");
                    session = await client.PasswordLogin(username, password, IsFastLogin, cancellation.Token);
                    usedPassword = true;
                }
            }
            cancellation.Token.ThrowIfCancellationRequested();
            try
            {
                await _window.Dispatcher.InvokeAsync(() =>
                {
                    var account = AccountManager.Accounts.FirstOrDefault(a => string.Equals(a.UserName, session.Account, StringComparison.OrdinalIgnoreCase));
                    if (account == null)
                    {
                        account = new XivAccount(session.Account);
                        AccountManager.Accounts.Add(account);
                    }
                    account.SdoAreaId = area.Areaid;
                    account.SdoLoginType = SdoLoginType;
                    account.FastLoginEnabled = IsFastLogin;
                    account.SavePassword = SaveSdoPassword;
                    if (!SaveSdoPassword) account.Password = string.Empty;
                    else if (usedPassword) account.Password = password;
                    account.FastLoginKey = IsFastLogin ? session.FastLoginKey : string.Empty;
                    AccountManager.CurrentAccount = account;
                    AccountManager.Save();
                    Username = session.Account;
                    if (!doingAutoLogin) App.Settings.AutologinEnabled = IsAutoLogin;
                });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
            {
                App.Settings.AutologinEnabled = false;
                CustomMessageBox.Show("登录成功，但保存账号或凭据失败，下次可能需要重新登录。\n" + ex.Message, "保存账号", parentWindow: _window);
            }
            var result = new Launcher.LoginResult
            {
                State = Launcher.LoginState.Ok,
                SdoSession = session,
                SdoArea = area,
                OauthLogin = new Launcher.OauthLoginResult { SessionId = session.SessionId, Playable = true, TermsAccepted = true, MaxExpansion = Launcher.SdoMaxExpansion }
            };
            if (await TryProcessLoginResult(result, false, action).ConfigureAwait(false) && (App.Settings.ExitLauncherAfterGameExit ?? true))
                Environment.Exit(0);
        }
        catch (OperationCanceledException)
        {
            CustomMessageBox.Show("登录已取消或超时，请重试。", "盛趣登录", parentWindow: _window);
        }
        catch (Exception ex)
        {
            // Avoid exception details/stack traces containing CAS request URLs and login secrets.
            var message = ex is Common.Game.Exceptions.InvalidVersionFilesException
                ? "国服版本文件损坏，请使用登录菜单中的修复功能。"
                : ex is SdoLoginException or InvalidOperationException or InvalidDataException
                    ? ex.Message : "无法完成国服更新或登录，请检查网络连接后重试。";
            CustomMessageBox.Show(message, "盛趣登录", parentWindow: _window);
        }
        finally { sdoCancellation = null; }
    }
}
