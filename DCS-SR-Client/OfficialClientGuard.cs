using System;
using System.Diagnostics;
using System.Windows.Forms;
using System.Windows.Threading;
using NLog;

namespace Ciribob.DCS.SimpleRadio.Standalone.Client;

/// <summary>
/// Official SRS and this client bind the same DCS UDP ports, so whichever starts second gets no DCS data.
/// DCS's "Auto Launch SRS" only knows the official client and starts it on server join, so this watches for
/// it for the whole session, not only at startup.
/// </summary>
public static class OfficialClientGuard
{
    private const string OfficialProcessName = "SR-ClientRadio";
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private static int _keptProcessId; // an instance the pilot chose to keep: don't ask again about it
    private static bool _asking; // the dialog pumps messages, so the timer can tick while it is open

    public static void Start()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => Check();
        timer.Start();
        Check();
    }

    private static void Check()
    {
        if (_asking) return;

        var official = Process.GetProcessesByName(OfficialProcessName);
        try
        {
            if (official.Length == 0 || Array.Exists(official, p => p.Id == _keptProcessId)) return;

            Logger.Warn("Official SRS client is running alongside " + ForkBranding.ProductName);
            _asking = true;
            var close = new TaskDialogButton("Close official SRS");
            var keep = new TaskDialogButton("Leave it running");
            var choice = TaskDialog.ShowDialog(new TaskDialogPage
            {
                Caption = ForkBranding.ProductName,
                Heading = "The official SRS client is also running",
                Text = "Both clients use the same DCS ports, so radios will not work properly while both are open.\n\n" +
                       "To stop DCS starting it, turn off Auto Launch SRS in DCS under Options > Special > DCS-SRS.",
                Icon = TaskDialogIcon.Warning,
                Buttons = { close, keep }
            });

            if (choice != close)
            {
                _keptProcessId = official[0].Id;
                return;
            }

            foreach (var process in official)
                try
                {
                    process.Kill();
                }
                catch (Exception ex)
                {
                    // e.g. official SRS runs as admin and this client does not
                    Logger.Warn(ex, "Could not close official SRS client");
                    _keptProcessId = process.Id;
                    TaskDialog.ShowDialog(new TaskDialogPage
                    {
                        Caption = ForkBranding.ProductName,
                        Heading = "Could not close the official SRS client",
                        Text = "Close it yourself from its window or the system tray.",
                        Icon = TaskDialogIcon.Error,
                        Buttons = { TaskDialogButton.OK }
                    });
                }
        }
        finally
        {
            _asking = false;
            foreach (var process in official) process.Dispose();
        }
    }
}
