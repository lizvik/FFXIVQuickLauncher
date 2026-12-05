using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XIVLauncher.Common.Game;

#nullable enable

namespace XIVLauncher.Common.Patching.SdoFileDownload;

public class SdoFileDownloadLocalInstaller : ISdoFileDownloadInstaller
{
    private bool isDisposed;
    private SdoFileDownloadInstaller? instance;
    private string? gameRootPath;

    public event SdoFileDownloadInstaller.OnInstallProgressDelegate? OnInstallProgress;
    public event SdoFileDownloadInstaller.OnVerifyProgressDelegate? OnVerifyProgress;

    public void Dispose()
    {
        if (this.isDisposed)
            throw new ObjectDisposedException(GetType().FullName);

        this.instance?.Dispose();
        this.instance = null;
        this.isDisposed = true;
    }

    public Task ConstructFromRemoteIntegrity(IntegrityCheck.IntegrityCheckData remoteIntegrity, TimeSpan progressReportInterval = default)
    {
        this.instance?.Dispose();
        this.instance = new()
        {
            ProgressReportInterval = progressReportInterval.TotalMilliseconds > 0 ? (int)progressReportInterval.TotalMilliseconds : 250,
        };

        this.instance.OnInstallProgress += (index, progress, max, state) => this.OnInstallProgress?.Invoke(index, progress, max, state);
        this.instance.OnVerifyProgress += (index, count, progress, max) => this.OnVerifyProgress?.Invoke(index, count, progress, max);
        this.instance.ConstructFromRemoteIntegrity(remoteIntegrity);
        return Task.CompletedTask;
    }

    public async Task VerifyFiles(string gameRootPath, bool refine = false, int concurrentCount = 8, CancellationToken cancellationToken = default)
    {
        if (this.instance is null)
            throw new InvalidOperationException("Installer is not initialized.");

        this.gameRootPath = gameRootPath;
        await this.instance.VerifyFiles(gameRootPath, refine, concurrentCount, cancellationToken);
    }

    public Task QueueInstall(int targetIndex, string filePath, CancellationToken cancellationToken = default)
    {
        if (this.instance is null)
            throw new InvalidOperationException("Installer is not initialized.");

        this.instance.QueueInstall(targetIndex, filePath);
        return Task.CompletedTask;
    }

    public async Task Install(int concurrentCount = 8, CancellationToken cancellationToken = default)
    {
        if (this.instance is null)
            throw new InvalidOperationException("Installer is not initialized.");
        if (string.IsNullOrEmpty(this.gameRootPath))
            throw new InvalidOperationException("VerifyFiles must run before Install to initialize game root path.");

        await this.instance.Install(this.gameRootPath, concurrentCount, cancellationToken);
    }

    public Task<List<string>> GetBrokenFiles(CancellationToken cancellationToken = default)
    {
        if (this.instance is null)
            throw new InvalidOperationException("Installer is not initialized.");

        return Task.FromResult(this.instance.GetBrokenFiles());
    }

    public Task CompleteVersionFiles(CancellationToken cancellationToken = default)
    {
        if (this.instance is null || this.gameRootPath is null) throw new InvalidOperationException("Installer is not initialized.");
        return this.instance.CompleteVersionFiles(this.gameRootPath, cancellationToken);
    }
}
