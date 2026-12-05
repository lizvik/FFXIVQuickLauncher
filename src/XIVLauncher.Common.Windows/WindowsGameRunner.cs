using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Serilog;
using XIVLauncher.Common.Dalamud;
using XIVLauncher.Common.Game;
using XIVLauncher.Common.PlatformAbstractions;

namespace XIVLauncher.Common.Windows;

public class WindowsGameRunner : IGameRunner
{
    private readonly DalamudLauncher dalamudLauncher;
    private readonly bool dalamudOk;
    private readonly bool isSdo;

    public WindowsGameRunner(DalamudLauncher dalamudLauncher, bool dalamudOk, bool isSdo = false)
    {
        this.dalamudLauncher = dalamudLauncher;
        this.dalamudOk = dalamudOk;
        this.isSdo = isSdo;
    }

    public Process Start(string path, string workingDirectory, string arguments, IDictionary<string, string> environment, DpiAwareness dpiAwareness, string injectorArgs)
    {
        if (this.isSdo)
        {
            var game = NativeAclFix.LaunchGame(workingDirectory, path, arguments, environment, dpiAwareness, process =>
            {
                var fixer = new SdoArgumentFixer(process);
                fixer.Fix();
                // The generated login adapter must remain allocated until the game exits.
                process.Exited += (_, _) => GC.KeepAlive(fixer);
                process.EnableRaisingEvents = true;
            });
            if (this.dalamudOk)
            {
                try { this.dalamudLauncher.Inject(game.Id, injectorArgs); }
                catch (Exception ex) { Log.Warning(ex, "Could not inject Dalamud into the CN game"); }
            }
            return game;
        }
        if (dalamudOk)
        {
            var compat = "RunAsInvoker ";
            compat += dpiAwareness switch {
                DpiAwareness.Aware => "HighDPIAware",
                DpiAwareness.Unaware => "DPIUnaware",
                _ => throw new ArgumentOutOfRangeException()
            };
            environment.Add("__COMPAT_LAYER", compat);

            return this.dalamudLauncher.Run(new FileInfo(path), arguments, environment, injectorArgs);
        }
        else
        {
            return NativeAclFix.LaunchGame(workingDirectory, path, arguments, environment, dpiAwareness, process => { });
        }
    }

    public uint GetTickCount()
    {
        return (uint)Environment.TickCount;
    }
}
