using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class InternalTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    [STAThread]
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

        // Test in a private registry key, never in the actual Windows startup key.
        string startupKey = @"Software\TrayRunnerTests_" + Guid.NewGuid().ToString("N");
        string executable = Path.Combine(Runner.DirectoryPath, "TrayRunner.exe");
        string otherExecutable = Path.Combine(Runner.DirectoryPath, "Other.exe");
        try
        {
            Assert(!Startup.IsEnabled(executable, startupKey), "Startup should initially be disabled.");
            Startup.SetEnabled(executable, true, startupKey);
            Assert(Startup.IsEnabled(executable, startupKey), "Startup was not enabled.");
            using (var key = Registry.CurrentUser.OpenSubKey(startupKey))
                Assert((string)key.GetValue("TrayRunner") == "\"" + executable + "\"", "Startup path was not quoted or preserved.");
            Startup.SetEnabled(otherExecutable, false, startupKey);
            Assert(Startup.IsEnabled(executable, startupKey), "Disabling another copy removed the existing startup entry.");
            Startup.SetEnabled(otherExecutable, true, startupKey);
            Assert(!Startup.IsEnabled(executable, startupKey) && Startup.IsEnabled(otherExecutable, startupKey), "Startup path was not updated.");
            Startup.SetEnabled(otherExecutable, false, startupKey);
            Assert(!Startup.IsEnabled(otherExecutable, startupKey), "Startup was not disabled.");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKey(startupKey, false);
        }

        string examplePath = Path.Combine(Runner.DirectoryPath, "sequences.example.json");
        string example = File.ReadAllText(examplePath);
        File.Delete(Runner.ConfigPath);
        Tray.EnsureEditableFile(Runner.ConfigPath);
        Assert(File.ReadAllText(Runner.ConfigPath) == example, "The example configuration was not copied.");
        File.WriteAllText(Runner.ConfigPath, "existing configuration");
        Tray.EnsureEditableFile(Runner.ConfigPath);
        Assert(File.ReadAllText(Runner.ConfigPath) == "existing configuration", "An existing configuration was overwritten.");
        File.Delete(Runner.ConfigPath);
        File.Delete(examplePath);
        Tray.EnsureEditableFile(Runner.ConfigPath);
        Assert(File.ReadAllText(Runner.ConfigPath).Contains("\"sequences\": []"), "A missing configuration could not be created without the example.");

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

        string firstMarker = Path.Combine(Runner.DirectoryPath, "first-delay-marker.txt");
        string secondMarker = Path.Combine(Runner.DirectoryPath, "second-delay-marker.txt");
        var firstStep = new Step { program = @"%TRAY_DIR%\Fixture.exe", arguments = new[] { "write", @"%TRAY_DIR%\first-delay-marker.txt" } };
        var secondStep = new Step { program = @"%TRAY_DIR%\Fixture.exe", arguments = new[] { "write", @"%TRAY_DIR%\second-delay-marker.txt" } };
        sequence.steps = new[] { firstStep };
        sequence.delayBetweenStepsMs = 10000;
        elapsed.Restart();
        Runner.Run(sequence, CancellationToken.None);
        Assert(elapsed.ElapsedMilliseconds < 5000 && File.Exists(firstMarker), "A one-step sequence waited unnecessarily.");

        sequence.steps = new[] { firstStep, secondStep };
        sequence.delayBetweenStepsMs = 1200;
        Runner.Run(sequence, CancellationToken.None);
        Assert((File.GetLastWriteTimeUtc(secondMarker) - File.GetLastWriteTimeUtc(firstMarker)).TotalMilliseconds >= 1150,
            "The second step started before the configured delay.");

        File.Delete(firstMarker);
        File.Delete(secondMarker);
        sequence.delayBetweenStepsMs = 10000;
        using (var cancellation = new CancellationTokenSource())
        {
            var run = Task.Run(() =>
            {
                try { Runner.Run(sequence, cancellation.Token); }
                catch (OperationCanceledException) { return true; }
                return false;
            });
            Assert(SpinWait.SpinUntil(() => File.Exists(firstMarker), 5000), "The first step did not start.");
            Thread.Sleep(150);
            cancellation.Cancel();
            Assert(run.Wait(3000) && run.Result && !File.Exists(secondMarker), "Cancellation did not interrupt the delay.");
        }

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
                var options = menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "Opcje");
                string[] expectedOptions = { "Edytuj sekwencje...", "Pokaż dziennik...", "Uruchamiaj z systemem Windows", "Język", "Zakończ" };
                Assert(options.DropDownItems.OfType<ToolStripMenuItem>().Select(item => item.Text).SequenceEqual(expectedOptions), "The Options submenu is incomplete.");
                Assert(!menu.Items.Cast<ToolStripItem>().Any(item => expectedOptions.Contains(item.Text)), "An option is still visible in the main menu.");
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
        TestEditor();
        return 0;
    }

    private static void TestEditor()
    {
        string editorPath = Path.Combine(Runner.DirectoryPath, "editor test.json");
        var editor = EditorDocument.Open(editorPath);
        Assert(editor.Sequences.Count == 0, "A new editor document should be empty.");
        var originalStep = new Step
        {
            name = "Test step", program = @"%TRAY_DIR%\Fixture.exe", arguments = new[] { "", "two words", "line\nbreak", "\"quoted\"" },
            workingDirectory = "%TRAY_DIR%", requiredFiles = new[] { "file.txt" }, failureMessages = new[] { "ERROR" },
            timeoutSeconds = 12, outputEncoding = "utf-8"
        };
        editor.Sequences.Add(new Sequence { name = "Test", delayBetweenStepsMs = 750, steps = new[] { originalStep, new Step { program = "admin.exe", runAsAdmin = true } } });
        editor.Save(editorPath);
        var reopened = EditorDocument.Open(editorPath);
        var restored = reopened.Sequences.Single();
        var step = restored.steps[0];
        Assert(restored.delayBetweenStepsMs == 750 && restored.steps[1].runAsAdmin && step.name == originalStep.name && step.program == originalStep.program &&
            step.arguments.SequenceEqual(originalStep.arguments) && step.workingDirectory == originalStep.workingDirectory && step.requiredFiles.SequenceEqual(originalStep.requiredFiles) &&
            step.failureMessages.SequenceEqual(originalStep.failureMessages) && step.timeoutSeconds == 12 && step.outputEncoding == "utf-8", "Editor lost configuration fields.");
        editor.Sequences[0].name = "Changed";
        editor.Save(editorPath);
        bool conflict = false;
        try { reopened.Save(editorPath); } catch (IOException) { conflict = true; }
        Assert(conflict && EditorDocument.Open(editorPath).Sequences[0].name == "Changed", "Editor overwrote a file changed by another editor.");
        editor.Sequences[0].steps[0].program = "";
        bool invalidSave = false;
        try { editor.Save(editorPath); } catch (InvalidDataException) { invalidSave = true; }
        Assert(invalidSave && EditorDocument.Open(editorPath).Sequences[0].steps[0].program == @"%TRAY_DIR%\Fixture.exe", "Editor accepted an invalid step or changed the existing file.");
        if (Environment.UserInteractive)
        {
            using (var form = new SequenceEditorForm(editorPath))
                Assert(form.Controls.Count != 0, "The editor window could not be constructed.");
            using (var rows = new StringRows(step.arguments))
                Assert(rows.Values().SequenceEqual(step.arguments), "The argument grid lost an empty or multiline argument.");
            using (var dialog = new StepSettingsDialog(step, Runner.DirectoryPath))
                Assert(dialog.Controls.Count != 0, "The step editor could not be constructed.");
        }
    }
}
