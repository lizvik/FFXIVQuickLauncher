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

    private string ResolveGamePath(string path)
    {
        if (this.gameRootPath is null) throw new InvalidOperationException("VerifyFiles must run before cleanup.");
        return SdoIntegrity.GetLocalPath(this.gameRootPath,
            Path.GetRelativePath(this.gameRootPath, Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))));
    }

    private string ResolveRecyclerPath(string path)
    {
        var full = ResolveGamePath(path);
        var recycler = Path.Combine(this.gameRootPath!, "game", "repair_recycler");
        if (!full.Equals(recycler, StringComparison.OrdinalIgnoreCase) &&
            !full.StartsWith(recycler + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Cleanup target must be inside the repair recycler.");
        return full;
    }

    public Task MoveFile(string sourceFile, string targetFile, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = ResolveGamePath(sourceFile);
        var target = ResolveRecyclerPath(targetFile);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (File.Exists(source)) File.Move(source, target);
        else Directory.Move(source, target);
        return Task.CompletedTask;
    }

    public Task CreateDirectory(string dir, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(ResolveRecyclerPath(dir));
        return Task.CompletedTask;
    }

    public Task RemoveDirectory(string dir, bool recursive = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.Delete(ResolveGamePath(dir), recursive);
        return Task.CompletedTask;
    }
}
