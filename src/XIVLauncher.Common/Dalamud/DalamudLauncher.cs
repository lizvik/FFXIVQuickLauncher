using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Serilog;
using XIVLauncher.Common.PlatformAbstractions;

namespace XIVLauncher.Common.Dalamud
{
    public class DalamudLauncher
    {
        private readonly DalamudLoadMethod loadMethod;
        private readonly DirectoryInfo gamePath;
        private readonly DirectoryInfo configDirectory;
        private readonly DirectoryInfo logPath;
        private readonly ClientLanguage language;
        private readonly IDalamudRunner runner;
        private readonly DalamudUpdater updater;
        private readonly int injectionDelay;
        private readonly bool fakeLogin;
        private readonly bool noPlugin;
        private readonly bool noThirdPlugin;
        private readonly string troubleshootingData;

        public enum DalamudInstallState
        {
            Ok,
            OutOfDate,
        }

        public DalamudLauncher(IDalamudRunner runner, DalamudUpdater updater, DalamudLoadMethod loadMethod, DirectoryInfo gamePath, DirectoryInfo configDirectory, DirectoryInfo logPath,
                               ClientLanguage clientLanguage, int injectionDelay, bool fakeLogin, bool noPlugin, bool noThirdPlugin, string troubleshootingData)
        {
            this.runner = runner;
            this.updater = updater;
            this.loadMethod = loadMethod;
            this.gamePath = gamePath;
            this.configDirectory = configDirectory;
            this.logPath = logPath;
            this.language = clientLanguage;
            this.injectionDelay = injectionDelay;
            this.fakeLogin = fakeLogin;
            this.noPlugin = noPlugin;
            this.noThirdPlugin = noThirdPlugin;
            this.troubleshootingData = troubleshootingData;
        }

        public const string REMOTE_VERSION_INFO_URL = "https://github.com/lizvik/Dalamud/releases/latest/download/version.json";

        public DalamudInstallState HoldForUpdate(DirectoryInfo gamePath)
        {
            Log.Information("[HOOKS] DalamudLauncher::HoldForUpdate(gp:{0})", gamePath.FullName);

            if (this.updater.State == DalamudUpdater.DownloadState.Unknown)
            {
                throw new DalamudRunnerException("Updater was never started.");
            }

            if (this.updater.State != DalamudUpdater.DownloadState.Done)
                this.updater.ShowOverlay();

            this.updater.WaitForUpdate();

            if (this.updater.State == DalamudUpdater.DownloadState.NoIntegrity)
            {
                this.updater.CloseOverlay();
                throw new DalamudRunnerException("Updater returned no integrity.", this.updater.EnsurementException);
            }

            if (!this.updater.Runner.Exists)
                throw new DalamudRunnerException("Runner did not exist.");

            var applicable = this.updater.ReCheckVersion(gamePath) ?? throw new DalamudRunnerException("ReCheckVersion returned null.");

            if (!applicable)
            {
                this.updater.SetOverlayProgress(IDalamudLoadingOverlay.DalamudUpdateStep.Unavailable);
                this.updater.ShowOverlay();
                Log.Error("[HOOKS] ReCheckVersion fail");

                return DalamudInstallState.OutOfDate;
            }

            return DalamudInstallState.Ok;
        }

        public Process Run(FileInfo gameExe, string gameArgs, IDictionary<string, string> environment, string additionalInjectorArgs)
        {
            Log.Information("[HOOKS] DalamudLauncher::Run(gp:{0}, cl:{1})", this.gamePath.FullName, this.language);

            var ingamePluginPath = Path.Combine(this.configDirectory.FullName, "installedPlugins");

            Directory.CreateDirectory(ingamePluginPath);

            var startInfo = new DalamudStartInfo
            {
                Language = language,
                PluginDirectory = ingamePluginPath,
                ConfigurationPath = GetConfigPath(this.configDirectory),
                LoggingPath = this.logPath.FullName,
                AssetDirectory = this.updater.AssetDirectory.FullName,
                GameVersion = Repository.Ffxiv.GetVer(gamePath),
                WorkingDirectory = this.updater.Runner.Directory?.FullName,
                DelayInitializeMs = this.injectionDelay,
                TroubleshootingPackData = this.troubleshootingData,
            };

            if (this.loadMethod != DalamudLoadMethod.ACLonly)
                Log.Information("[HOOKS] DelayInitializeMs: {0}", startInfo.DelayInitializeMs);

            switch (this.loadMethod)
            {
                case DalamudLoadMethod.EntryPoint:
                    Log.Verbose("[HOOKS] Now running OEP rewrite");
                    break;

                case DalamudLoadMethod.DllInject:
                    Log.Verbose("[HOOKS] Now running DLL inject");
                    break;

                case DalamudLoadMethod.ACLonly:
                    Log.Verbose("[HOOKS] Now running ACL-only fix without injection");
                    break;
            }

            // Can be null for custom runners
            if (this.updater.ResolvedBranch != null)
                environment.Add("DALAMUD_BRANCH", this.updater.ResolvedBranch.Track);

            var process = this.runner.Run(this.updater.Runner, this.fakeLogin, this.noPlugin, this.noThirdPlugin, gameExe, gameArgs, additionalInjectorArgs, environment, this.loadMethod, startInfo);

            this.updater.CloseOverlay();

            if (this.loadMethod != DalamudLoadMethod.ACLonly)
                Log.Information("[HOOKS] Started dalamud!");

            return process;
        }

        public void Inject(int gamePid, string additionalInjectorArgs)
        {
            if (this.loadMethod == DalamudLoadMethod.ACLonly) return;
            var plugins = Path.Combine(this.configDirectory.FullName, "installedPlugins");
            Directory.CreateDirectory(plugins);
            var arguments = new List<string>
            {
                "inject", gamePid.ToString(),
                DalamudInjectorArgs.WorkingDirectory(this.updater.Runner.DirectoryName),
                DalamudInjectorArgs.ConfigurationPath(GetConfigPath(this.configDirectory)),
                DalamudInjectorArgs.LoggingPath(this.logPath.FullName),
                DalamudInjectorArgs.PluginDirectory(plugins),
                DalamudInjectorArgs.AssetDirectory(this.updater.AssetDirectory.FullName),
                DalamudInjectorArgs.ClientLanguage((int)this.language),
                DalamudInjectorArgs.DelayInitialize(this.injectionDelay),
                DalamudInjectorArgs.TsPackB64(System.Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(this.troubleshootingData)))
            };
            if (this.noPlugin) arguments.Add(DalamudInjectorArgs.NO_PLUGIN);
            if (this.noThirdPlugin) arguments.Add(DalamudInjectorArgs.NO_THIRD_PARTY);
            if (!string.IsNullOrWhiteSpace(additionalInjectorArgs)) arguments.Add(additionalInjectorArgs);
            var start = new ProcessStartInfo(this.updater.Runner.FullName)
            {
                Arguments = string.Join(" ", arguments), UseShellExecute = false, CreateNoWindow = true
            };
            start.Environment["DALAMUD_RUNTIME"] = this.updater.Runtime.FullName;
            start.Environment["DOTNET_ROOT"] = this.updater.Runtime.FullName;
            if (this.updater.ResolvedBranch != null) start.Environment["DALAMUD_BRANCH"] = this.updater.ResolvedBranch.Track;
            using var injector = Process.Start(start) ?? throw new System.InvalidOperationException("Could not start Dalamud injector.");
            if (!injector.WaitForExit(30000))
            {
                injector.Kill();
                throw new System.TimeoutException("Dalamud injection timed out.");
            }
            if (injector.ExitCode != 0) throw new System.InvalidOperationException("Dalamud injector failed: " + injector.ExitCode);
            this.updater.CloseOverlay();
        }

        private static string GetConfigPath(DirectoryInfo configFolder) => Path.Combine(configFolder.FullName, "dalamudConfig.json");
    }
}
