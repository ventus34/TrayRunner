using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class InternalTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static int Run(string[] args)
    {
        string settings = Path.Combine(Runner.DirectoryPath, "language.txt");
        if (args[0] == "culture")
        {
            if (File.Exists(settings)) File.Delete(settings);
            Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo("pl-PL");
            Assert(Language.Code == "pl", "Polish UI culture was not detected.");
            return 0;
        }

        Assert(Runner.NormalizeDirectoryPath(@"C:\") == @"C:\", "Drive root was changed.");
        Assert(Runner.NormalizeDirectoryPath(@"C:\folder\") == @"C:\folder", "Trailing separator was not removed.");
        Assert(Runner.NormalizeDirectoryPath(@"\\server\share\") == @"\\server\share\", "UNC root was changed.");
        Assert(Runner.Expand(@"%tRaY_dIr%\marker") == Path.Combine(Runner.DirectoryPath, "marker"), "TRAY_DIR was not preserved.");

        string canceledMarker = Path.Combine(Runner.DirectoryPath, "canceled-marker.txt");
        var sequence = new Sequence
        {
            name = "Cancel test",
            steps = new[]
            {
                new Step { program = @"%TRAY_DIR%\Fixture.exe", arguments = new[] { "sleep", "15000" } },
                new Step { program = @"%TRAY_DIR%\Fixture.exe", arguments = new[] { "write", @"%TRAY_DIR%\canceled-marker.txt" } }
            }
        };
        bool canceled = false;
        var elapsed = Stopwatch.StartNew();
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.CancelAfter(500);
            try { Runner.Run(sequence, cancellation.Token); }
            catch (OperationCanceledException) { canceled = true; }
        }
        Assert(canceled && elapsed.ElapsedMilliseconds < 5000 && !File.Exists(canceledMarker), "Cancellation did not stop the sequence.");

        var stopCheck = typeof(Runner).GetMethod("ThrowIfStopped", BindingFlags.NonPublic | BindingFlags.Static);
        using (var completedProcess = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Runner.DirectoryPath, "Fixture.exe"),
            Arguments = "sleep 10",
            UseShellExecute = false,
            CreateNoWindow = true
        }))
        {
            var finishedElapsed = Stopwatch.StartNew();
            completedProcess.WaitForExit();
            Thread.Sleep(1050);
            var finishedStep = new Step { timeoutSeconds = 1 };
            stopCheck.Invoke(null, new object[] { completedProcess, finishedStep, "Completed", finishedElapsed, CancellationToken.None });
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                bool cancellationObserved = false;
                try { stopCheck.Invoke(null, new object[] { completedProcess, finishedStep, "Completed", finishedElapsed, cancellation.Token }); }
                catch (TargetInvocationException ex) { cancellationObserved = ex.InnerException is OperationCanceledException; }
                Assert(cancellationObserved, "Cancellation after process exit was ignored.");
            }
        }

        File.WriteAllText(settings, " PL ", new UTF8Encoding(false));
        Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        Assert(Language.Code == "pl", "Saved language was not normalized.");
        Language.Change("EN");
        Assert(Language.Code == "en" && File.ReadAllText(settings) == "en", "Language change failed.");
        bool rejected = false;
        try { Language.Change("de"); }
        catch (ArgumentException) { rejected = true; }
        Assert(rejected && Language.Code == "en" && File.ReadAllText(settings) == "en", "Invalid language was not rejected.");
        Language.Change("pl");
        Assert(Language.Code == "pl" && File.ReadAllText(settings) == "pl", "Atomic replacement failed.");

        if (Environment.UserInteractive)
        {
            File.WriteAllText(Runner.ConfigPath, "{\"sequences\":[{\"name\":\"Backup & Sync\",\"steps\":[{\"program\":\"%TRAY_DIR%\\\\Fixture.exe\"}]}]}");
            ContextMenuStrip menu;
            using (var tray = new Tray())
            {
                menu = (ContextMenuStrip)typeof(Tray).GetField("menu", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(tray);
                Assert(menu.Items.Cast<ToolStripItem>().Any(item => item.Text == "Backup && Sync"), "Menu did not escape the ampersand.");
                File.WriteAllText(Runner.ConfigPath, "{\"sequences\":[{\"name\":\"Bad\",\"steps\":[{\"program\":\"fixture.exe\",\"runAsAdminn\":true}]}]}");
                typeof(Tray).GetMethod("BuildMenu", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(tray, null);
                var error = menu.Items.Cast<ToolStripItem>().FirstOrDefault(item => item.ToolTipText != null && item.ToolTipText.Contains("runAsAdminn"));
                Assert(menu.ShowItemToolTips && error != null && !error.Enabled, "The configuration error tooltip is unavailable.");
                Program.ReportLogFailure();
                typeof(Tray).GetMethod("BuildMenu", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(tray, null);
                Assert(Program.LogFailed && menu.Items.Cast<ToolStripItem>().Any(item => item.Text.Contains("dziennika")), "The log failure warning is unavailable.");
            }
            Assert(menu.IsDisposed, "Disposing the tray did not dispose its menu.");
        }
        return 0;
    }
}
