using System.Windows;
using Heft.Core;
using Heft.UI;

namespace Heft;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Windows reads "C:\" as an escaped quote, gluing whatever follows onto the folder. Undo that.
        var a = e.Args.SelectMany(x => x.IndexOf('"') is >= 0 and var q
            ? x[(q + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries).Prepend(x[..q] + "\\") : [x]).ToArray();
        if (a is ["--helper", var pipe]) { Shutdown(FastScan.RunHelper(pipe)); return; }
        if (a is ["--verify", var drive, var report]) { Verify.Run(drive[0], report); Shutdown(); return; }

        // heft [folder] [--screen N] [--theme light|dark] [--look black|mondrian|fleece] [--background]
        string? folder = null, theme = null, look = null;
        int screen = 0;
        for (int i = 0; i < a.Length; i++)
            if (a[i] == "--screen" && i + 1 < a.Length) int.TryParse(a[++i], out screen);
            else if (a[i] == "--theme" && i + 1 < a.Length) theme = a[++i];
            else if (a[i] == "--look" && i + 1 < a.Length) look = a[++i];
            else if (!a[i].StartsWith("--")) folder = a[i];
        Theme.Start(theme, look);
        var window = new MainWindow(folder, screen, a.Contains("--background"));
        // A window asked for on another screen must never flash on this one.
        if (screen > 0 && !window.PlacedOn(screen)) { Shutdown(2); return; }
        window.Show();
    }
}
