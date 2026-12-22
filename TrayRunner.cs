using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[DataContract]
public sealed class Configuration
{
    [DataMember(Order = 0)]
    public Sequence[] sequences { get; set; }
}

[DataContract]
public sealed class Sequence
{
    [DataMember(Order = 0)]
    public string name { get; set; }
    [DataMember(Order = 1, EmitDefaultValue = false)]
    public int? delayBetweenStepsMs { get; set; }
    [DataMember(Order = 2)]
    public Step[] steps { get; set; }
}

[DataContract]
public sealed class Step
{
    [DataMember(Order = 0, EmitDefaultValue = false)]
    public string name { get; set; }
    [DataMember(Order = 1)]
    public string program { get; set; }
    [DataMember(Order = 2, EmitDefaultValue = false)]
    public string[] arguments { get; set; }
    [DataMember(Order = 3, EmitDefaultValue = false)]
    public string workingDirectory { get; set; }
    [DataMember(Order = 4, EmitDefaultValue = false)]
    public string[] requiredFiles { get; set; }
    [DataMember(Order = 5, EmitDefaultValue = false)]
    public string[] failureMessages { get; set; }
    [DataMember(Order = 6, EmitDefaultValue = false)]
    public bool runAsAdmin { get; set; }
    [DataMember(Order = 7, EmitDefaultValue = false)]
    public int? timeoutSeconds { get; set; }
    [DataMember(Order = 8, EmitDefaultValue = false)]
    public string outputEncoding { get; set; }
}

internal sealed class SequenceBusyException : InvalidOperationException
{
    internal SequenceBusyException()
        : base(Language.Text("Another sequence is already running.", "Inna sekwencja jest już uruchomiona.")) { }
}

internal sealed class OutputCapture
{
    private const int TailLimit = 65536;
    private readonly object sync = new object();
    private readonly StringBuilder tail = new StringBuilder();
    private readonly string[] messages;
    private readonly int overlapLength;
    private string overlap = "";
    private string found;
    private bool truncated;

    internal OutputCapture(string[] messages)
    {
        this.messages = messages ?? new string[0];
        overlapLength = this.messages.Length == 0 ? 0 : this.messages.Max(message => message.Length) - 1;
    }

    internal async Task Read(StreamReader reader)
    {
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
        {
            string chunk = new string(buffer, 0, count);
            lock (sync)
            {
                string text = overlap + chunk;
                if (found == null)
                    found = messages.FirstOrDefault(message => text.IndexOf(message, StringComparison.OrdinalIgnoreCase) >= 0);
                overlap = text.Substring(Math.Max(0, text.Length - overlapLength));
                tail.Append(chunk);
                if (tail.Length > TailLimit)
                {
                    tail.Remove(0, tail.Length - TailLimit);
                    truncated = true;
                }
            }
        }
    }

    internal string Text { get { lock (sync) return (truncated ? "[earlier output truncated]" + Environment.NewLine : "") + tail.ToString(); } }
    internal string Failure { get { lock (sync) return found; } }
}

internal static class Runner
{
    private const int OutputDrainMilliseconds = 3000;
    private const long MaxLogBytes = 5 * 1024 * 1024;
    internal static readonly string DirectoryPath = NormalizeDirectoryPath(AppDomain.CurrentDomain.BaseDirectory);
    internal static readonly string ConfigPath = Path.Combine(DirectoryPath, "sequences.json");
    internal static readonly string LogPath = Path.Combine(DirectoryPath, "tray-runner.log");

    internal static string NormalizeDirectoryPath(string path)
    {
        string root = Path.GetPathRoot(path);
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!String.IsNullOrEmpty(root) && String.Equals(trimmed,
            root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            return path;
        return trimmed;
    }

    internal static string Expand(string value)
    {
        const string token = "%TRAY_DIR%";
        var result = new StringBuilder();
        int start = 0;
        int index;
        while ((index = value.IndexOf(token, start, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            result.Append(Environment.ExpandEnvironmentVariables(value.Substring(start, index - start)));
            result.Append(DirectoryPath);
            start = index + token.Length;
        }
        result.Append(Environment.ExpandEnvironmentVariables(value.Substring(start)));
        return result.ToString();
    }

    private static string Resolve(string value)
    {
        return Path.GetFullPath(Path.Combine(DirectoryPath, Expand(value)));
    }

    internal static Sequence[] Load()
    {
        return ParseConfiguration(File.ReadAllText(ConfigPath, Encoding.UTF8));
    }

    internal static Sequence[] ParseConfiguration(string text, bool allowEmpty = false)
    {
        var serializer = new JavaScriptSerializer();
        object json = serializer.DeserializeObject(text);
        ValidateJson(json);
        var config = serializer.ConvertToType<Configuration>(json);
        var sequences = config == null ? null : config.sequences;
        ValidateConfiguration(sequences, allowEmpty);
        return sequences;
    }

    internal static void ValidateConfiguration(Sequence[] sequences, bool allowEmpty = false)
    {
        if (sequences == null || (!allowEmpty && sequences.Length == 0))
            throw new InvalidDataException(Language.Text("No sequences in sequences.json.", "Brak sekwencji w sequences.json."));

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sequence in sequences)
        {
            if (sequence == null || String.IsNullOrWhiteSpace(sequence.name) || !names.Add(sequence.name))
                throw new InvalidDataException(Language.Text("Each sequence must have a unique name.", "Każda sekwencja musi mieć unikatową nazwę."));
            if (sequence.steps == null || sequence.steps.Length == 0)
                throw new InvalidDataException(sequence.name + Language.Text(": no steps.", ": brak kroków."));
            if (sequence.delayBetweenStepsMs.HasValue && sequence.delayBetweenStepsMs.Value < 0)
                throw new InvalidDataException(sequence.name + Language.Text(": delayBetweenStepsMs must be a non-negative whole number.", ": delayBetweenStepsMs musi być nieujemną liczbą całkowitą."));
            foreach (var step in sequence.steps)
            {
                if (step == null || String.IsNullOrWhiteSpace(step.program))
                    throw new InvalidDataException(sequence.name + Language.Text(": step has no program.", ": krok bez programu."));
                if (step.runAsAdmin && (step.failureMessages ?? new string[0]).Length > 0)
                    throw new InvalidDataException(sequence.name + Language.Text(": cannot capture output from a runAsAdmin step.", ": nie można przechwycić tekstu programu runAsAdmin."));
                if ((step.arguments ?? new string[0]).Any(argument => argument == null))
                    throw new InvalidDataException(sequence.name + Language.Text(": null JSON argument.", ": pusty argument JSON (null)."));
                if ((step.arguments ?? new string[0]).Any(argument => argument.IndexOf('\0') >= 0))
                    throw new InvalidDataException(sequence.name + Language.Text(": arguments cannot contain NUL characters.", ": argumenty nie mogą zawierać znaków NUL."));
                if ((step.requiredFiles ?? new string[0]).Any(String.IsNullOrWhiteSpace))
                    throw new InvalidDataException(sequence.name + Language.Text(": requiredFiles must not contain empty paths.", ": requiredFiles nie może zawierać pustych ścieżek."));
                if ((step.failureMessages ?? new string[0]).Any(String.IsNullOrWhiteSpace))
                    throw new InvalidDataException(sequence.name + Language.Text(": failureMessages must not contain empty messages.", ": failureMessages nie może zawierać pustych komunikatów."));
                if (step.timeoutSeconds.HasValue && step.timeoutSeconds.Value <= 0)
                    throw new InvalidDataException(sequence.name + Language.Text(": timeoutSeconds must be a positive whole number.", ": timeoutSeconds musi być dodatnią liczbą całkowitą."));
                if (step.outputEncoding != null)
                {
                    if (step.runAsAdmin)
                        throw new InvalidDataException(sequence.name + Language.Text(": outputEncoding cannot be used with runAsAdmin.", ": outputEncoding nie można użyć razem z runAsAdmin."));
                    try { Encoding.GetEncoding(step.outputEncoding); }
                    catch (ArgumentException)
                    {
                        throw new InvalidDataException(sequence.name + Language.Text(": unknown outputEncoding: ", ": nieznane outputEncoding: ") + step.outputEncoding);
                    }
                }
            }
        }
    }

    private static IDictionary<string, object> JsonObject(object value, string location, params string[] allowed)
    {
        var result = value as IDictionary<string, object>;
        if (result == null)
            throw new InvalidDataException(location + Language.Text(": expected an object.", ": oczekiwano obiektu."));
        foreach (string key in result.Keys)
            if (!allowed.Contains(key, StringComparer.Ordinal))
                throw new InvalidDataException(location + Language.Text(": unknown property: ", ": nieznane pole: ") + key);
        return result;
    }

    private static IList JsonArray(object value, string location)
    {
        var result = value as IList;
        if (result == null)
            throw new InvalidDataException(location + Language.Text(": expected an array.", ": oczekiwano tablicy."));
        return result;
    }

    private static void ValidateJson(object json)
    {
        var root = JsonObject(json, "sequences.json", "sequences");
        object sequences;
        if (!root.TryGetValue("sequences", out sequences) || sequences == null)
            return;
        int sequenceIndex = 0;
        foreach (object sequenceValue in JsonArray(sequences, "sequences"))
        {
            string sequencePath = "sequences[" + sequenceIndex++ + "]";
            if (sequenceValue == null)
                continue;
            var sequence = JsonObject(sequenceValue, sequencePath, "name", "delayBetweenStepsMs", "steps");
            ValidateJsonString(sequence, "name", sequencePath);
            object delay;
            if (sequence.TryGetValue("delayBetweenStepsMs", out delay) && delay != null && !(delay is int))
                throw new InvalidDataException(sequencePath + ".delayBetweenStepsMs" + Language.Text(": expected a whole number.", ": oczekiwano liczby całkowitej."));
            object steps;
            if (!sequence.TryGetValue("steps", out steps) || steps == null)
                continue;
            int stepIndex = 0;
            foreach (object stepValue in JsonArray(steps, sequencePath + ".steps"))
            {
                string stepPath = sequencePath + ".steps[" + stepIndex++ + "]";
                if (stepValue == null)
                    continue;
                var step = JsonObject(stepValue, stepPath, "name", "program", "arguments", "workingDirectory", "requiredFiles", "failureMessages", "runAsAdmin", "timeoutSeconds", "outputEncoding");
                foreach (string key in new[] { "name", "program", "workingDirectory", "outputEncoding" })
                    ValidateJsonString(step, key, stepPath);
                foreach (string key in new[] { "arguments", "requiredFiles", "failureMessages" })
                {
                    object array;
                    if (!step.TryGetValue(key, out array) || array == null)
                        continue;
                    foreach (object entry in JsonArray(array, stepPath + "." + key))
                        if (entry != null && !(entry is string))
                            throw new InvalidDataException(stepPath + "." + key + Language.Text(": expected strings.", ": oczekiwano tekstu."));
                }
                object field;
                if (step.TryGetValue("runAsAdmin", out field) && !(field is bool))
                    throw new InvalidDataException(stepPath + ".runAsAdmin" + Language.Text(": expected true or false.", ": oczekiwano true lub false."));
                if (step.TryGetValue("timeoutSeconds", out field) && field != null && !(field is int))
                    throw new InvalidDataException(stepPath + ".timeoutSeconds" + Language.Text(": expected a whole number.", ": oczekiwano liczby całkowitej."));
            }
        }
    }

    private static void ValidateJsonString(IDictionary<string, object> item, string key, string location)
    {
        object value;
        if (item.TryGetValue(key, out value) && value != null && !(value is string))
            throw new InvalidDataException(location + "." + key + Language.Text(": expected text.", ": oczekiwano tekstu."));
    }

    internal static void Check(Sequence sequence)
    {
        foreach (var step in sequence.steps)
        {
            string executable = Resolve(step.program);
            if (!File.Exists(executable))
                throw new FileNotFoundException(Language.Text("Program not found: ", "Nie znaleziono programu: ") + executable);
            string workingDirectory = GetWorkingDirectory(step, executable);
            if (!Directory.Exists(workingDirectory))
                throw new DirectoryNotFoundException(Language.Text("Working directory not found: ", "Nie znaleziono katalogu roboczego: ") + workingDirectory);
            foreach (string file in step.requiredFiles ?? new string[0])
            {
                string path = Resolve(file);
                if (!File.Exists(path))
                    throw new FileNotFoundException(Language.Text("File not found: ", "Nie znaleziono pliku: ") + path);
            }
        }
    }

    private static string GetWorkingDirectory(Step step, string executable)
    {
        return String.IsNullOrWhiteSpace(step.workingDirectory)
            ? Path.GetDirectoryName(executable)
            : Resolve(step.workingDirectory);
    }

    // Quote each argument according to Windows command-line escaping rules.
    internal static string Quote(string value)
    {
        if (value.Length > 0 && value.IndexOfAny(new[] { ' ', '\t', '\n', '\r', '"' }) < 0)
            return value;

        var result = new StringBuilder("\"");
        int slashes = 0;
        foreach (char character in value)
        {
            if (character == '\\')
            {
                slashes++;
                continue;
            }
            result.Append('\\', character == '"' ? slashes * 2 + 1 : slashes);
            result.Append(character);
            slashes = 0;
        }
        result.Append('\\', slashes * 2);
        return result.Append('"').ToString();
    }

    internal static bool Log(string message)
    {
        bool written = TryLog(message);
        if (!written)
            Program.ReportLogFailure();
        return written;
    }

    private static bool TryLog(string message)
    {
        bool acquired = false;
        try
        {
            using (var mutex = new Mutex(false, "Local\\UtilsTrayRunnerLog"))
            {
                try
                {
                    try { acquired = mutex.WaitOne(250); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired)
                        return false;
                    try
                    {
                        if (File.Exists(LogPath) && new FileInfo(LogPath).Length >= MaxLogBytes)
                        {
                            string previous = LogPath + ".1";
                            if (File.Exists(previous))
                                File.Delete(previous);
                            File.Move(LogPath, previous);
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine, Encoding.UTF8);
                    return true;
                }
                finally
                {
                    if (acquired)
                        mutex.ReleaseMutex();
                }
            }
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (SecurityException) { return false; }
        catch (WaitHandleCannotBeOpenedException) { return false; }
    }

    internal static void Run(Sequence sequence, CancellationToken cancellation)
    {
        bool acquired = false;
        using (var mutex = new Mutex(false, "Local\\UtilsTrayRunnerExecution"))
        {
            try
            {
                cancellation.ThrowIfCancellationRequested();
                try { acquired = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired)
                    throw new SequenceBusyException();
                RunSteps(sequence, cancellation);
            }
            finally
            {
                if (acquired)
                    mutex.ReleaseMutex();
            }
        }
    }

    private static void RunSteps(Sequence sequence, CancellationToken cancellation)
    {
        Check(sequence);
        Log("START " + sequence.name);
        int delay = sequence.delayBetweenStepsMs.GetValueOrDefault();
        for (int index = 0; index < sequence.steps.Length; index++)
        {
            var step = sequence.steps[index];
            cancellation.ThrowIfCancellationRequested();
            if (index > 0 && delay > 0)
            {
                Log("WAIT " + delay + " ms before next step");
                cancellation.WaitHandle.WaitOne(delay);
                cancellation.ThrowIfCancellationRequested();
            }
            string executable = Resolve(step.program);
            string label = String.IsNullOrWhiteSpace(step.name) ? Path.GetFileName(executable) : step.name;
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = String.Join(" ", (step.arguments ?? new string[0]).Select(argument => Quote(Expand(argument)))),
                WorkingDirectory = GetWorkingDirectory(step, executable),
                UseShellExecute = step.runAsAdmin,
                CreateNoWindow = !step.runAsAdmin,
                RedirectStandardOutput = !step.runAsAdmin,
                RedirectStandardError = !step.runAsAdmin
            };
            if (step.runAsAdmin)
                startInfo.Verb = "runas";
            else
            {
                Encoding encoding = step.outputEncoding == null
                    ? Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)
                    : Encoding.GetEncoding(step.outputEncoding);
                startInfo.StandardOutputEncoding = encoding;
                startInfo.StandardErrorEncoding = encoding;
            }

            Log(label + ": " + Quote(executable) + " " + startInfo.Arguments);
            using (var process = Process.Start(startInfo))
            {
                if (process == null)
                    throw new InvalidOperationException(label + Language.Text(": could not track the launched process.", ": nie można śledzić uruchomionego procesu."));

                var elapsed = Stopwatch.StartNew();
                Task stdout = null;
                Task stderr = null;
                OutputCapture outCapture = null;
                OutputCapture errCapture = null;
                if (!step.runAsAdmin)
                {
                    outCapture = new OutputCapture(step.failureMessages);
                    errCapture = new OutputCapture(step.failureMessages);
                    stdout = outCapture.Read(process.StandardOutput);
                    ObserveTaskFault(stdout);
                    stderr = errCapture.Read(process.StandardError);
                    ObserveTaskFault(stderr);
                }
                try
                {
                while (!process.WaitForExit(100))
                    ThrowIfStopped(process, step, label, elapsed, cancellation);
                ThrowIfStopped(process, step, label, elapsed, cancellation);

                if (stdout != null)
                {
                    var drain = Stopwatch.StartNew();
                    while (!stdout.IsCompleted || !stderr.IsCompleted)
                    {
                        ThrowIfStopped(process, step, label, elapsed, cancellation);
                        if (drain.ElapsedMilliseconds >= OutputDrainMilliseconds)
                            throw new IOException(label + Language.Text(": output pipes stayed open after the process exited; exit code ", ": potoki wyjściowe pozostały otwarte po zakończeniu procesu; kod wyjścia ") + process.ExitCode + ".");
                        Thread.Sleep(50);
                    }
                    stdout.GetAwaiter().GetResult();
                    stderr.GetAwaiter().GetResult();
                }
                if (process.ExitCode != 0)
                    throw new InvalidOperationException(label + Language.Text(": exit code ", ": kod wyjścia ") + process.ExitCode + ".");
                string failure = outCapture == null ? null : outCapture.Failure ?? errCapture.Failure;
                if (failure != null)
                    throw new InvalidOperationException(label + ": " + failure + ".");
                }
                finally
                {
                    if (stdout != null && (!stdout.IsCompleted || !stderr.IsCompleted))
                    {
                        try { Task.WaitAll(new[] { stdout, stderr }, 250); }
                        catch (AggregateException) { }
                    }
                    string standardOutput = outCapture == null ? "" : outCapture.Text;
                    string standardError = errCapture == null ? "" : errCapture.Text;
                    string separator = standardOutput.Length > 0 && standardError.Length > 0 &&
                        !standardOutput.EndsWith("\n") && !standardOutput.EndsWith("\r") ? Environment.NewLine : "";
                    string output = standardOutput + separator + standardError;
                    if (!String.IsNullOrWhiteSpace(output)) Log(output.TrimEnd());
                }
            }
            Log("OK " + label);
        }
        Log("DONE " + sequence.name);
    }

    private static void ObserveTaskFault(Task task)
    {
        task.ContinueWith(completed => { var ignored = completed.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private static void ThrowIfStopped(Process process, Step step, string label, Stopwatch elapsed, CancellationToken cancellation)
    {
        bool timedOut = step.timeoutSeconds.HasValue && elapsed.ElapsedMilliseconds >= (long)step.timeoutSeconds.Value * 1000 && !process.HasExited;
        if (!cancellation.IsCancellationRequested && !timedOut)
            return;
        bool alreadyExited;
        string stopError = StopProcess(process, out alreadyExited);
        if (stopError != null)
            throw new InvalidOperationException(label + Language.Text(": could not stop the process; it may still be running: ", ": nie można zatrzymać procesu; może nadal działać: ") + stopError);
        if (cancellation.IsCancellationRequested)
            throw new OperationCanceledException(cancellation);
        if (!alreadyExited)
            throw new TimeoutException(label + Language.Text(": timed out after ", ": przekroczono limit czasu: ") + step.timeoutSeconds.Value + Language.Text(" seconds.", " s."));
    }

    private static string StopProcess(Process process, out bool alreadyExited)
    {
        alreadyExited = false;
        try
        {
            if (process.HasExited)
            {
                alreadyExited = true;
                return null;
            }
            process.Kill();
            if (!process.WaitForExit(2000))
                return Language.Text("the process did not exit", "proces nie zakończył pracy");
            return null;
        }
        catch (InvalidOperationException) { alreadyExited = true; return null; }
        catch (Win32Exception ex)
        {
            try
            {
                if (process.HasExited)
                {
                    alreadyExited = true;
                    return null;
                }
            }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }
            catch (NotSupportedException) { }
            return ex.Message;
        }
        catch (NotSupportedException ex) { return ex.Message; }
    }
}

internal static class Startup
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "TrayRunner";

    private static string Command(string executable)
    {
        return "\"" + executable + "\"";
    }

    private static bool Matches(RegistryKey key, string executable)
    {
        return key != null && String.Equals(key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string,
            Command(executable), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsEnabled(string executable, string registryPath = RunKeyPath)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(registryPath))
            return Matches(key, executable);
    }

    internal static void SetEnabled(string executable, bool enabled, string registryPath = RunKeyPath)
    {
        if (enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(registryPath))
                key.SetValue(ValueName, Command(executable), RegistryValueKind.String);
        }
        else
        {
            using (var key = Registry.CurrentUser.OpenSubKey(registryPath, true))
                if (Matches(key, executable))
                    key.DeleteValue(ValueName, false);
        }
    }
}

internal sealed class Tray : ApplicationContext
{
    private enum RunState
    {
        Ready,
        Running,
        Completed,
        Canceled,
        Failed
    }

    private static readonly MethodInfo ShowContextMenuMethod = typeof(NotifyIcon).GetMethod(
        "ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic);
    private readonly NotifyIcon icon;
    private readonly Icon appIcon;
    private readonly ContextMenuStrip menu = new ContextMenuStrip();
    private readonly System.Windows.Forms.Timer logWarningTimer = new System.Windows.Forms.Timer();
    private bool logWarningShown;
    private RunState state = RunState.Ready;
    private string sequenceName;
    private CancellationTokenSource cancellation;
    private bool disposed;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr handle);

    private bool Busy { get { return state == RunState.Running; } }

    private string StatusText()
    {
        switch (state)
        {
            case RunState.Running:
                if (cancellation != null && cancellation.IsCancellationRequested)
                    return Language.Text("Canceling: ", "Anulowanie: ") + sequenceName;
                return Language.Text("Running: ", "W toku: ") + sequenceName;
            case RunState.Completed:
                return Language.Text("Last run: ", "Ostatnia: ") + sequenceName;
            case RunState.Failed:
                return Language.Text("Failed: ", "Błąd: ") + sequenceName;
            case RunState.Canceled:
                return Language.Text("Canceled: ", "Anulowano: ") + sequenceName;
            default:
                return Language.Text("Choose a sequence", "Wybierz sekwencję");
        }
    }

    internal Tray()
    {
        menu.ShowItemToolTips = true;
        appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? (Icon)SystemIcons.Application.Clone();
        icon = new NotifyIcon
        {
            Icon = appIcon,
            Text = "Tray Runner",
            ContextMenuStrip = menu,
            Visible = true
        };
        logWarningTimer.Interval = 1000;
        logWarningTimer.Tick += delegate
        {
            if (!logWarningShown && Program.LogFailed)
            {
                logWarningShown = true;
                icon.ShowBalloonTip(8000, "Tray Runner", Language.Text("Could not write the log.", "Nie można zapisać dziennika."), ToolTipIcon.Warning);
            }
        };
        logWarningTimer.Start();
        menu.Opening += delegate { BuildMenu(); };
        icon.MouseClick += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (ShowContextMenuMethod != null)
                    ShowContextMenuMethod.Invoke(icon, null);
                else
                {
                    SetForegroundWindow(menu.Handle);
                    menu.Show(Cursor.Position);
                }
            }
        };
        BuildMenu();
    }

    private void BuildMenu()
    {
        var oldItems = menu.Items.Cast<ToolStripItem>().ToArray();
        menu.Items.Clear();
        foreach (var oldItem in oldItems)
            oldItem.Dispose();

        menu.Items.Add(new ToolStripMenuItem(StatusText().Replace("&", "&&")) { Enabled = false });
        if (Program.LogFailed)
            menu.Items.Add(new ToolStripMenuItem(Language.Text("Warning: could not write the log", "Uwaga: nie można zapisać dziennika")) { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        try
        {
            foreach (var sequence in Runner.Load())
            {
                var item = new ToolStripMenuItem(sequence.name.Replace("&", "&&")) { Enabled = !Busy };
                item.Click += async delegate { await Execute(sequence); };
                menu.Items.Add(item);
            }
        }
        catch (Exception ex)
        {
            menu.Items.Add(new ToolStripMenuItem(Language.Text("Configuration error", "Błąd konfiguracji")) { ToolTipText = ex.Message, Enabled = false });
        }
        menu.Items.Add(new ToolStripSeparator());
        if (Busy)
            menu.Items.Add(new ToolStripMenuItem(Language.Text("Cancel sequence", "Anuluj sekwencję"), null,
                delegate { if (cancellation != null) cancellation.Cancel(); }) { Enabled = cancellation != null && !cancellation.IsCancellationRequested });
        var optionsMenu = new ToolStripMenuItem(Language.Text("Options", "Opcje"));
        optionsMenu.DropDownItems.Add(Language.Text("Edit sequences...", "Edytuj sekwencje..."), null, delegate { EditSequences(); });
        optionsMenu.DropDownItems.Add(Language.Text("View log...", "Pokaż dziennik..."), null, delegate { OpenFile(Runner.LogPath); });
        optionsMenu.DropDownItems.Add(CreateStartupMenuItem());
        var languageMenu = new ToolStripMenuItem(Language.Text("Language", "Język")) { Enabled = !Busy };
        languageMenu.DropDownItems.Add(new ToolStripMenuItem("English", null, delegate { ChangeLanguage("en"); }) { Checked = Language.Code == "en" });
        languageMenu.DropDownItems.Add(new ToolStripMenuItem("Polski", null, delegate { ChangeLanguage("pl"); }) { Checked = Language.Code == "pl" });
        optionsMenu.DropDownItems.Add(languageMenu);
        optionsMenu.DropDownItems.Add(new ToolStripSeparator());
        optionsMenu.DropDownItems.Add(new ToolStripMenuItem(Language.Text("Exit", "Zakończ"), null, delegate { ExitThread(); }) { Enabled = !Busy });
        menu.Items.Add(optionsMenu);
    }

    private ToolStripMenuItem CreateStartupMenuItem()
    {
        var item = new ToolStripMenuItem(Language.Text("Start with Windows", "Uruchamiaj z systemem Windows"));
        try
        {
            item.Checked = Startup.IsEnabled(Application.ExecutablePath);
            item.Click += delegate
            {
                try
                {
                    Startup.SetEnabled(Application.ExecutablePath, !item.Checked);
                    item.Checked = Startup.IsEnabled(Application.ExecutablePath);
                }
                catch (Exception ex)
                {
                    icon.ShowBalloonTip(5000, "Tray Runner", Language.Text("Could not change startup: ", "Nie można zmienić autostartu: ") + ex.Message, ToolTipIcon.Error);
                }
            };
        }
        catch (Exception ex)
        {
            item.Enabled = false;
            item.ToolTipText = Language.Text("Could not read startup: ", "Nie można odczytać autostartu: ") + ex.Message;
        }
        return item;
    }

    private void ChangeLanguage(string code)
    {
        if (Language.Code == code)
            return;
        try
        {
            Language.Change(code);
        }
        catch (Exception ex)
        {
            icon.ShowBalloonTip(5000, "Tray Runner", Language.Text("Could not save language: ", "Nie można zapisać języka: ") + ex.Message, ToolTipIcon.Error);
        }
    }

    internal static void EnsureEditableFile(string path)
    {
        if (path == Runner.ConfigPath && !File.Exists(path))
        {
            string example = Path.Combine(Runner.DirectoryPath, "sequences.example.json");
            if (File.Exists(example))
                File.Copy(example, path);
            else
            {
                // Create a file even when only the executable was distributed.
                using (var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew), new UTF8Encoding(false)))
                    writer.WriteLine("{\"sequences\": []}");
            }
        }
        if (path == Runner.LogPath && !File.Exists(path) && !Runner.Log("Log initialized"))
            throw new IOException(Language.Text("Could not create the log file.", "Nie można utworzyć pliku dziennika."));
    }

    private void EditSequences()
    {
        string editor = Path.Combine(Runner.DirectoryPath, "SequenceEditor.exe");
        if (File.Exists(editor))
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(editor)
                {
                    WorkingDirectory = Runner.DirectoryPath,
                    UseShellExecute = false
                })) { }
                return;
            }
            catch (Win32Exception ex)
            {
                Runner.Log("ERROR SequenceEditor: " + ex.Message);
            }
        }
        OpenFile(Runner.ConfigPath);
    }

    private void OpenFile(string path)
    {
        try
        {
            EnsureEditableFile(path);
            var editor = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "notepad.exe"),
                Arguments = Runner.Quote(path),
                WorkingDirectory = Path.GetDirectoryName(path),
                UseShellExecute = false
            };
            try { using (Process.Start(editor)) { } }
            catch (Win32Exception)
            {
                // Notepad may be unavailable on systems with a different default editor.
                using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })) { }
            }
        }
        catch (Exception ex)
        {
            string error = Language.Text("Could not open ", "Nie można otworzyć ") + path + ": " + ex.Message;
            Runner.Log("ERROR " + error);
            icon.ShowBalloonTip(5000, "Tray Runner", error, ToolTipIcon.Error);
        }
    }

    private async Task Execute(Sequence sequence)
    {
        if (Busy)
            return;
        state = RunState.Running;
        sequenceName = sequence.name;
        cancellation = new CancellationTokenSource();
        var currentCancellation = cancellation;
        icon.Text = Language.Text("Tray Runner — running", "Tray Runner — w toku");
        try
        {
            await Task.Run(() => Runner.Run(sequence, currentCancellation.Token));
            state = RunState.Completed;
            if (!disposed)
                icon.ShowBalloonTip(3000, "Tray Runner", sequence.name + Language.Text(": steps completed.", ": kroki zakończone."), ToolTipIcon.Info);
        }
        catch (OperationCanceledException)
        {
            state = RunState.Canceled;
            Runner.Log("CANCELED " + sequence.name);
            if (!disposed)
                icon.ShowBalloonTip(3000, "Tray Runner", sequence.name + Language.Text(": canceled.", ": anulowano."), ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            state = RunState.Failed;
            Runner.Log("ERROR " + sequence.name + ": " + ex.Message);
            if (!disposed)
                icon.ShowBalloonTip(8000, Language.Text("Tray Runner — error", "Tray Runner — błąd"), ex.Message, ToolTipIcon.Error);
        }
        finally
        {
            cancellation = null;
            currentCancellation.Dispose();
            if (!disposed)
                icon.Text = "Tray Runner";
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            logWarningTimer.Dispose();
            if (cancellation != null)
                cancellation.Cancel();
            icon.Visible = false;
            icon.Dispose();
            if (appIcon != null)
                appIcon.Dispose();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal static class Program
{
    private const int StandardOutputHandle = -11;
    private const int StandardErrorHandle = -12;
    private static bool commandLine;
    private static int logWarningWritten;
    internal static bool LogFailed { get { return Interlocked.CompareExchange(ref logWarningWritten, 0, 0) != 0; } }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetStdHandle(int standardHandle, IntPtr handle);

    private static void PrepareConsole()
    {
        IntPtr stdout = GetStdHandle(StandardOutputHandle);
        IntPtr stderr = GetStdHandle(StandardErrorHandle);
        if (AttachConsole(UInt32.MaxValue))
        {
            if (stdout != IntPtr.Zero && stdout != new IntPtr(-1))
                SetStdHandle(StandardOutputHandle, stdout);
            if (stderr != IntPtr.Zero && stderr != new IntPtr(-1))
                SetStdHandle(StandardErrorHandle, stderr);
        }
    }

    internal static void ReportLogFailure()
    {
        if (Interlocked.Exchange(ref logWarningWritten, 1) != 0 || !commandLine)
            return;
        try { Console.Error.WriteLine(Language.Text("Warning: could not write the log.", "Uwaga: nie można zapisać dziennika.")); }
        catch (Exception) { }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        commandLine = args.Length > 0;
        if (commandLine)
            PrepareConsole();
        if (args.Length == 1 && args[0] == "--check")
        {
            try
            {
                foreach (var sequence in Runner.Load())
                    Runner.Check(sequence);
                Console.WriteLine("OK");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        if (args.Length == 2 && args[0] == "--run")
        {
            try
            {
                var sequence = Runner.Load().SingleOrDefault(s => String.Equals(s.name, args[1], StringComparison.OrdinalIgnoreCase));
                if (sequence == null)
                    throw new InvalidDataException(Language.Text("Sequence not found: ", "Nie znaleziono sekwencji: ") + args[1]);
                Runner.Run(sequence, CancellationToken.None);
                return 0;
            }
            catch (SequenceBusyException ex)
            {
                Runner.Log("ERROR " + args[1] + ": " + ex.Message);
                Console.Error.WriteLine(ex.Message);
                return 2;
            }
            catch (Exception ex)
            {
                Runner.Log("ERROR " + args[1] + ": " + ex.Message);
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }
        if (args.Length != 0)
        {
            Console.Error.WriteLine(Language.Text("Usage: TrayRunner.exe [--check | --run <sequence>]", "Użycie: TrayRunner.exe [--check | --run <sekwencja>]"));
            return 1;
        }

        bool created;
        using (var mutex = new Mutex(true, "Local\\UtilsTrayRunner", out created))
        {
            if (!created)
                return 2;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var tray = new Tray())
                Application.Run(tray);
        }
        return 0;
    }

}
