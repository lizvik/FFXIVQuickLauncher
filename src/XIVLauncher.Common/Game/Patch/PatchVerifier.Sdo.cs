using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Serilog;
using XIVLauncher.Common.Patching.IndexedZiPatch;
using XIVLauncher.Common.Patching.SdoFileDownload;
using XIVLauncher.Common.Util;

namespace XIVLauncher.Common.Game.Patch;

public partial class PatchVerifier
{
    private async Task RunSdoVerifier()
    {
        var token = _cancellationTokenSource.Token;
        ISdoFileDownloadInstaller? installer = null;
        try
        {
            State = VerifyState.DownloadMeta;
            CurrentFile = "client_all_files_list.dat";
            // The official CN manifest is authoritative even if the local version is newer.
            var manifest = await SdoIntegrity.Download(_client, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            installer = _external
                ? new SdoFileDownloadRemoteInstaller(Path.Combine(AppContext.BaseDirectory, "patcher", "XIVLauncher.PatchInstaller.exe"),
                    !EnvironmentSettings.IsNoRunas && PlatformHelpers.IsElevationRequiredForWrite(_gamePath))
                : new SdoFileDownloadLocalInstaller();
            await installer.ConstructFromRemoteIntegrity(manifest, ProgressUpdateInterval).ConfigureAwait(false);
            var targets = manifest.Hashes.Keys.ToArray();
            var repairedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var progressSync = new object();
            PatchSetCount = 1;
            State = VerifyState.VerifyAndRepair;
            installer.OnVerifyProgress += (index, count, progress, max) =>
            {
                lock (progressSync)
                {
                    CurrentFile = targets[index];
                    TaskIndex = count;
                    Progress = progress;
                    Total = max;
                    RecordProgressForEstimation();
                }
            };
            installer.OnInstallProgress += (index, progress, max, state) =>
            {
                lock (progressSync)
                {
                    CurrentFile = targets[index];
                    Progress = progress;
                    Total = max;
                    CurrentMetaInstallState = state switch
                    {
                        SdoFileDownloadInstaller.InstallTaskState.Connecting => IndexedZiPatchInstaller.InstallTaskState.Connecting,
                        SdoFileDownloadInstaller.InstallTaskState.Downloading => IndexedZiPatchInstaller.InstallTaskState.Working,
                        SdoFileDownloadInstaller.InstallTaskState.Complete => IndexedZiPatchInstaller.InstallTaskState.Done,
                        _ => IndexedZiPatchInstaller.InstallTaskState.NotStarted
                    };
                    RecordProgressForEstimation();
                    if (state == SdoFileDownloadInstaller.InstallTaskState.Complete) TaskIndex++;
                }
            };

            const int attempts = 3;
            for (var attempt = 0; attempt <= attempts; attempt++)
            {
                token.ThrowIfCancellationRequested();
                CurrentMetaInstallState = IndexedZiPatchInstaller.InstallTaskState.NotStarted;
                Progress = Total = TaskIndex = 0;
                TaskCount = targets.Length;
                _reportedProgresses.Clear();
                await installer.VerifyFiles(_gamePath.FullName, attempt > 0, Math.Min(Environment.ProcessorCount, 8), token).ConfigureAwait(false);
                var broken = await installer.GetBrokenFiles(token).ConfigureAwait(false);
                if (broken.Count == 0)
                {
                    await installer.CompleteVersionFiles(token).ConfigureAwait(false);
                    await MoveUnnecessaryFiles(installer, Path.Combine(_gamePath.FullName, "game"),
                        new HashSet<string>(targets.Select(path => path.TrimStart('\\').Replace('\\', '/')["game/".Length..]),
                            StringComparer.OrdinalIgnoreCase)).ConfigureAwait(false);
                    NumBrokenFiles = repairedFiles.Count;
                    PatchSetIndex = PatchSetCount;
                    State = VerifyState.Done;
                    return;
                }
                if (attempt == attempts) throw new IOException("国服文件修复重试后仍未通过校验。");
                var missing = new HashSet<string>(broken, StringComparer.OrdinalIgnoreCase);
                repairedFiles.UnionWith(missing);
                Progress = Total = TaskIndex = 0;
                TaskCount = broken.Count;
                _reportedProgresses.Clear();
                for (var i = 0; i < targets.Length; i++)
                    if (missing.Contains(targets[i])) await installer.QueueInstall(i, targets[i], token).ConfigureAwait(false);
                try { await installer.Install(4, token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException && !token.IsCancellationRequested && attempt < attempts - 1)
                {
                    Log.Warning(ex, "Retrying CN file repair");
                    await Task.Delay(1000, token).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException || token.IsCancellationRequested || ex is Win32Exception { NativeErrorCode: 1223 })
                State = VerifyState.Cancelled;
            else
            {
                LastException = ex;
                State = VerifyState.Error;
                Log.Error(ex, "CN repair failed");
            }
        }
        finally { installer?.Dispose(); }
    }
}
