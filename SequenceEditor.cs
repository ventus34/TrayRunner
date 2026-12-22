using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class SequenceEditorProgram
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new SequenceEditorForm(args.Length == 1 ? args[0] : Runner.ConfigPath));
    }
}

internal sealed class EditorDocument
{
    internal string FilePath { get; private set; }
    internal List<Sequence> Sequences { get; private set; }
    private string originalText;

    private EditorDocument(string path, string originalText, Sequence[] sequences)
    {
        FilePath = path;
        this.originalText = originalText;
        Sequences = new List<Sequence>(sequences);
    }

    internal static EditorDocument Open(string path)
    {
        path = Path.GetFullPath(path);
        string original = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
        string text = original;
        if (text == null && String.Equals(path, Runner.ConfigPath, StringComparison.OrdinalIgnoreCase))
        {
            string example = Path.Combine(Path.GetDirectoryName(path), "sequences.example.json");
            if (File.Exists(example))
                text = File.ReadAllText(example, Encoding.UTF8);
        }
        return new EditorDocument(path, original, text == null ? new Sequence[0] : Runner.ParseConfiguration(text, true));
    }

    internal static EditorDocument Create(string path)
    {
        path = Path.GetFullPath(path);
        return new EditorDocument(path, File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null, new Sequence[0]);
    }

    internal void Save(string path)
    {
        path = Path.GetFullPath(path);
        var sequences = Sequences.ToArray();
        Runner.ValidateConfiguration(sequences);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var mutex = new Mutex(false, "Local\\UtilsTrayRunnerConfigurationEdit"))
        {
            bool acquired = false;
            try
            {
                try { acquired = mutex.WaitOne(3000); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired)
                    throw new IOException(Language.Text("Another editor is saving a configuration. Try again.", "Inny edytor zapisuje konfigurację. Spróbuj ponownie."));

                string current = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
                if (String.Equals(path, FilePath, StringComparison.OrdinalIgnoreCase) && current != originalText)
                    throw new IOException(Language.Text("The file has changed since it was opened. Reopen it or use Save as.", "Plik zmienił się od czasu otwarcia. Otwórz go ponownie lub użyj Zapisz jako."));

                var serializer = new DataContractJsonSerializer(typeof(Configuration));
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, new UTF8Encoding(false), false, true, "  "))
                    serializer.WriteObject(writer, new Configuration { sequences = sequences });

                string savedText = File.ReadAllText(temporary, Encoding.UTF8);
                Runner.ParseConfiguration(savedText);
                if (current != null)
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
                FilePath = path;
                originalText = savedText;
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                finally { if (acquired) mutex.ReleaseMutex(); }
            }
        }
    }
}

internal static class EditorUi
{
    internal static Button Button(string english, string polish, Action action)
    {
        var button = new Button { Text = Language.Text(english, polish), AutoSize = true, Padding = new Padding(3), Margin = new Padding(0, 0, 5, 0) };
        button.Click += delegate { action(); };
        return button;
    }

    internal static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, WrapContents = false };
        row.Controls.AddRange(controls);
        return row;
    }

    internal static Label Label(string english, string polish)
    {
        return new Label { Text = Language.Text(english, polish), AutoSize = true, Anchor = AnchorStyles.Left };
    }

    internal static TableLayoutPanel Stack(int rows)
    {
        return new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows, Padding = new Padding(8) };
    }

    internal static void Error(IWin32Window owner, Exception error)
    {
        MessageBox.Show(owner, error.Message, "Tray Runner", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    internal static string Optional(string value) { return value.Length == 0 ? null : value; }

    internal static string PortablePath(string path, string directory)
    {
        string prefix = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? path.Substring(prefix.Length) : path;
    }
}

internal sealed class SequenceEditorForm : Form
{
    private readonly ListBox sequences = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly ListBox steps = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly Label fileLabel = new Label { AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label stepLabel = EditorUi.Label("Steps", "Kroki");
    private readonly Label status = new Label { AutoSize = true, ForeColor = SystemColors.GrayText };
    private readonly Button save, saveAs, addSequence, editSequence, removeSequence, sequenceUp, sequenceDown;
    private readonly Button addStep, editStep, removeStep, stepUp, stepDown;
    private EditorDocument document;
    private bool dirty;
    private bool refreshing;

    internal SequenceEditorForm(string path)
    {
        Text = Language.Text("Sequence Editor", "Edytor sekwencji");
        Font = SystemFonts.MessageBoxFont;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(800, 420);
        Size = new Size(920, 560);

        var create = EditorUi.Button("New...", "Nowy...", NewFile);
        var open = EditorUi.Button("Open...", "Otwórz...", OpenFile);
        save = EditorUi.Button("Save", "Zapisz", delegate { SaveFile(false); });
        saveAs = EditorUi.Button("Save as...", "Zapisz jako...", delegate { SaveFile(true); });
        addSequence = EditorUi.Button("Add...", "Dodaj...", delegate { ChangeSequence(true); });
        editSequence = EditorUi.Button("Edit...", "Edytuj...", delegate { ChangeSequence(false); });
        removeSequence = EditorUi.Button("Remove", "Usuń", RemoveSequence);
        sequenceUp = EditorUi.Button("↑", "↑", delegate { MoveSequence(-1); });
        sequenceDown = EditorUi.Button("↓", "↓", delegate { MoveSequence(1); });
        addStep = EditorUi.Button("Add step...", "Dodaj krok...", delegate { ChangeStep(true); });
        editStep = EditorUi.Button("Edit...", "Edytuj...", delegate { ChangeStep(false); });
        removeStep = EditorUi.Button("Remove", "Usuń", RemoveStep);
        stepUp = EditorUi.Button("↑", "↑", delegate { MoveStep(-1); });
        stepDown = EditorUi.Button("↓", "↓", delegate { MoveStep(1); });

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, AutoSize = true };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(fileLabel, 0, 0);
        header.Controls.Add(EditorUi.Row(create, open, save, saveAs), 1, 0);

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
        body.Controls.Add(ListPanel(EditorUi.Label("Sequences", "Sekwencje"), sequences,
            EditorUi.Row(addSequence, editSequence, removeSequence, sequenceUp, sequenceDown)), 0, 0);
        body.Controls.Add(ListPanel(stepLabel, steps, EditorUi.Row(addStep, editStep, removeStep, stepUp, stepDown)), 1, 0);

        var layout = EditorUi.Stack(3);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(body, 0, 1);
        layout.Controls.Add(status, 0, 2);
        Controls.Add(layout);

        sequences.SelectedIndexChanged += delegate { if (!refreshing) RefreshSteps(0); };
        steps.SelectedIndexChanged += delegate { if (!refreshing) UpdateButtons(); };
        sequences.DoubleClick += delegate { if (CurrentSequence != null) ChangeSequence(false); };
        steps.DoubleClick += delegate { if (steps.SelectedIndex >= 0) ChangeStep(false); };
        FormClosing += delegate(object sender, FormClosingEventArgs e) { e.Cancel = !ConfirmChanges(); };
        try { document = EditorDocument.Open(path); }
        catch (Exception ex) { EditorUi.Error(this, ex); }
        RefreshSequences(0);
    }

    private static TableLayoutPanel ListPanel(Label title, ListBox list, Control buttons)
    {
        var panel = EditorUi.Stack(3);
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(title, 0, 0);
        panel.Controls.Add(list, 0, 1);
        panel.Controls.Add(buttons, 0, 2);
        return panel;
    }

    private Sequence CurrentSequence
    {
        get { return document == null || sequences.SelectedIndex < 0 ? null : document.Sequences[sequences.SelectedIndex]; }
    }

    private void RefreshSequences(int selection)
    {
        refreshing = true;
        sequences.Items.Clear();
        if (document != null)
            sequences.Items.AddRange(document.Sequences.Select(s => (object)s.name).ToArray());
        sequences.SelectedIndex = Math.Min(selection, sequences.Items.Count - 1);
        fileLabel.Text = document == null ? Language.Text("Open a configuration to begin.", "Otwórz konfigurację, aby rozpocząć.") : document.FilePath;
        refreshing = false;
        RefreshSteps(0);
    }

    private void RefreshSteps(int selection)
    {
        refreshing = true;
        steps.Items.Clear();
        var sequence = CurrentSequence;
        if (sequence != null)
            steps.Items.AddRange(sequence.steps.Select(s => (object)(String.IsNullOrWhiteSpace(s.name) ? s.program : s.name)).ToArray());
        steps.SelectedIndex = Math.Min(selection, steps.Items.Count - 1);
        stepLabel.Text = Language.Text("Steps", "Kroki") + (sequence == null ? "" : " — " + Language.Text("delay", "przerwa") + " " + sequence.delayBetweenStepsMs.GetValueOrDefault() + " ms");
        refreshing = false;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        save.Enabled = saveAs.Enabled = addSequence.Enabled = document != null;
        editSequence.Enabled = removeSequence.Enabled = addStep.Enabled = CurrentSequence != null;
        sequenceUp.Enabled = sequences.SelectedIndex > 0;
        sequenceDown.Enabled = sequences.SelectedIndex >= 0 && sequences.SelectedIndex < sequences.Items.Count - 1;
        editStep.Enabled = removeStep.Enabled = steps.SelectedIndex >= 0;
        stepUp.Enabled = steps.SelectedIndex > 0;
        stepDown.Enabled = steps.SelectedIndex >= 0 && steps.SelectedIndex < steps.Items.Count - 1;
        status.Text = dirty ? Language.Text("Unsaved changes", "Niezapisane zmiany") : "";
    }

    private void ChangeSequence(bool add)
    {
        var current = add ? new Sequence { steps = new Step[0] } : CurrentSequence;
        using (var dialog = new SequenceSettingsDialog(current, name => document.Sequences.Any(s => s != current && String.Equals(s.name, name, StringComparison.OrdinalIgnoreCase))))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            current.name = dialog.SequenceName;
            current.delayBetweenStepsMs = dialog.Delay == 0 ? (int?)null : dialog.Delay;
            if (add) document.Sequences.Add(current);
            dirty = true;
            RefreshSequences(document.Sequences.IndexOf(current));
        }
    }

    private void RemoveSequence()
    {
        int index = sequences.SelectedIndex;
        if (MessageBox.Show(this, Language.Text("Remove the selected sequence and its steps?", "Usunąć wybraną sekwencję i jej kroki?"), Text,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        document.Sequences.RemoveAt(index);
        dirty = true;
        RefreshSequences(index);
    }

    private void MoveSequence(int offset)
    {
        int index = sequences.SelectedIndex;
        var item = document.Sequences[index];
        document.Sequences.RemoveAt(index);
        document.Sequences.Insert(index + offset, item);
        dirty = true;
        RefreshSequences(index + offset);
    }

    private void ChangeStep(bool add)
    {
        var sequence = CurrentSequence;
        int index = add ? sequence.steps.Length : steps.SelectedIndex;
        using (var dialog = new StepSettingsDialog(add ? new Step() : sequence.steps[index], Path.GetDirectoryName(document.FilePath)))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var items = sequence.steps.ToList();
            if (add) items.Add(dialog.Result); else items[index] = dialog.Result;
            sequence.steps = items.ToArray();
            dirty = true;
            RefreshSteps(index);
        }
    }

    private void RemoveStep()
    {
        int index = steps.SelectedIndex;
        var items = CurrentSequence.steps.ToList();
        items.RemoveAt(index);
        CurrentSequence.steps = items.ToArray();
        dirty = true;
        RefreshSteps(index);
    }

    private void MoveStep(int offset)
    {
        int index = steps.SelectedIndex;
        var items = CurrentSequence.steps;
        var item = items[index];
        items[index] = items[index + offset];
        items[index + offset] = item;
        dirty = true;
        RefreshSteps(index + offset);
    }

    private void OpenFile()
    {
        if (!ConfirmChanges()) return;
        using (var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json", FileName = "sequences.json" })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                document = EditorDocument.Open(dialog.FileName);
                dirty = false;
                RefreshSequences(0);
            }
            catch (Exception ex) { EditorUi.Error(this, ex); }
        }
    }

    private void NewFile()
    {
        if (!ConfirmChanges()) return;
        using (var dialog = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "sequences.json", InitialDirectory = Runner.DirectoryPath, DefaultExt = "json" })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                document = EditorDocument.Create(dialog.FileName);
                dirty = true;
                RefreshSequences(0);
            }
            catch (Exception ex) { EditorUi.Error(this, ex); }
        }
    }

    private bool SaveFile(bool choosePath)
    {
        string path = document.FilePath;
        if (choosePath)
        {
            using (var dialog = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = Path.GetFileName(path), InitialDirectory = Path.GetDirectoryName(path), DefaultExt = "json" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                path = dialog.FileName;
            }
        }
        try
        {
            document.Save(path);
            dirty = false;
            fileLabel.Text = document.FilePath;
            status.Text = Language.Text("Saved. Reopen the tray menu to see the changes.", "Zapisano. Otwórz ponownie menu traya, aby zobaczyć zmiany.");
            return true;
        }
        catch (Exception ex) { EditorUi.Error(this, ex); return false; }
    }

    private bool ConfirmChanges()
    {
        if (!dirty) return true;
        var result = MessageBox.Show(this, Language.Text("Save your changes?", "Zapisać zmiany?"), Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        return result == DialogResult.No || (result == DialogResult.Yes && SaveFile(false));
    }
}

internal sealed class SequenceSettingsDialog : Form
{
    private readonly TextBox name = new TextBox { Dock = DockStyle.Fill };
    private readonly NumericUpDown delay = new NumericUpDown { Maximum = Int32.MaxValue, Dock = DockStyle.Fill };
    internal string SequenceName { get { return name.Text; } }
    internal int Delay { get { return (int)delay.Value; } }

    internal SequenceSettingsDialog(Sequence sequence, Func<string, bool> nameTaken)
    {
        Text = Language.Text("Sequence", "Sekwencja");
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ClientSize = new Size(435, 140);
        name.Text = sequence.name ?? "";
        delay.Value = sequence.delayBetweenStepsMs.GetValueOrDefault();
        var ok = EditorUi.Button("OK", "OK", delegate
        {
            if (String.IsNullOrWhiteSpace(name.Text) || nameTaken(name.Text))
            {
                MessageBox.Show(this, Language.Text("Enter a unique sequence name.", "Wpisz unikalną nazwę sekwencji."), Text);
                return;
            }
            DialogResult = DialogResult.OK;
        });
        var cancel = EditorUi.Button("Cancel", "Anuluj", delegate { DialogResult = DialogResult.Cancel; });
        AcceptButton = ok;
        CancelButton = cancel;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(15) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(EditorUi.Label("Name", "Nazwa"), 0, 0);
        layout.Controls.Add(name, 1, 0);
        layout.Controls.Add(EditorUi.Label("Delay between steps (ms)", "Przerwa między krokami (ms)"), 0, 1);
        layout.Controls.Add(delay, 1, 1);
        layout.Controls.Add(EditorUi.Row(ok, cancel), 1, 2);
        Controls.Add(layout);
    }
}

internal sealed class StringRows : UserControl
{
    private readonly DataGridView grid = new DataGridView
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, ColumnHeadersVisible = false, MultiSelect = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
        BackgroundColor = SystemColors.Window, SelectionMode = DataGridViewSelectionMode.CellSelect
    };

    internal StringRows(string[] values)
    {
        grid.Columns.Add(new DataGridViewTextBoxColumn { SortMode = DataGridViewColumnSortMode.NotSortable, DefaultCellStyle = new DataGridViewCellStyle { WrapMode = DataGridViewTriState.True } });
        foreach (string value in values ?? new string[0]) grid.Rows.Add((object)value);
        var add = EditorUi.Button("Add", "Dodaj", delegate
        {
            grid.EndEdit();
            int row = grid.Rows.Add("");
            grid.CurrentCell = grid.Rows[row].Cells[0];
            grid.BeginEdit(true);
        });
        var remove = EditorUi.Button("Remove", "Usuń", delegate
        {
            grid.EndEdit();
            if (grid.CurrentCell != null) grid.Rows.RemoveAt(grid.CurrentCell.RowIndex);
        });
        var layout = EditorUi.Stack(2);
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(grid, 0, 0);
        layout.Controls.Add(EditorUi.Row(add, remove, EditorUi.Button("↑", "↑", delegate { MoveRow(-1); }), EditorUi.Button("↓", "↓", delegate { MoveRow(1); })), 0, 1);
        Controls.Add(layout);
        Dock = DockStyle.Fill;
    }

    private void MoveRow(int offset)
    {
        if (grid.CurrentCell == null) return;
        grid.EndEdit();
        int index = grid.CurrentCell.RowIndex;
        int destination = index + offset;
        if (destination < 0 || destination >= grid.Rows.Count) return;
        object value = grid.Rows[index].Cells[0].Value;
        grid.Rows[index].Cells[0].Value = grid.Rows[destination].Cells[0].Value;
        grid.Rows[destination].Cells[0].Value = value;
        grid.CurrentCell = grid.Rows[destination].Cells[0];
    }

    internal string[] Values()
    {
        grid.EndEdit();
        return grid.Rows.Count == 0 ? null : grid.Rows.Cast<DataGridViewRow>().Select(row => Convert.ToString(row.Cells[0].Value)).ToArray();
    }
}

internal sealed class StepSettingsDialog : Form
{
    private readonly TextBox name = new TextBox { Dock = DockStyle.Fill };
    private readonly TextBox program = new TextBox { Dock = DockStyle.Fill };
    private readonly TextBox workingDirectory = new TextBox { Dock = DockStyle.Fill };
    private readonly TextBox encoding = new TextBox { Dock = DockStyle.Fill };
    private readonly NumericUpDown timeout = new NumericUpDown { Dock = DockStyle.Fill, Maximum = Int32.MaxValue };
    private readonly CheckBox admin = new CheckBox { AutoSize = true, Text = Language.Text("Run as administrator", "Uruchom jako administrator") };
    private readonly StringRows arguments, requiredFiles, failureMessages;
    internal Step Result { get; private set; }

    internal StepSettingsDialog(Step step, string directory)
    {
        Text = Language.Text("Step", "Krok");
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(680, 510);
        MinimumSize = new Size(620, 480);
        name.Text = step.name ?? "";
        program.Text = step.program ?? "";
        workingDirectory.Text = step.workingDirectory ?? "";
        encoding.Text = step.outputEncoding ?? "";
        timeout.Value = step.timeoutSeconds.GetValueOrDefault();
        admin.Checked = step.runAsAdmin;
        arguments = new StringRows(step.arguments);
        requiredFiles = new StringRows(step.requiredFiles);
        failureMessages = new StringRows(step.failureMessages);

        var basic = new TabPage(Language.Text("Step", "Krok"));
        var fields = Fields(4);
        AddField(fields, 0, EditorUi.Label("Name (optional)", "Nazwa (opcjonalnie)"), name, null);
        AddField(fields, 1, EditorUi.Label("Program", "Program"), program, EditorUi.Button("Browse...", "Przeglądaj...", delegate
        {
            using (var dialog = new OpenFileDialog { Filter = Language.Text("Programs", "Programy") + " (*.exe)|*.exe|*.*|*.*", InitialDirectory = directory })
                if (dialog.ShowDialog(this) == DialogResult.OK) program.Text = EditorUi.PortablePath(dialog.FileName, directory);
        }));
        fields.Controls.Add(admin, 1, 2);
        fields.Controls.Add(Group("Arguments (one per row)", "Argumenty (jeden na wiersz)", arguments), 0, 3);
        fields.SetColumnSpan(fields.GetControlFromPosition(0, 3), 3);
        fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        basic.Controls.Add(fields);

        var advanced = new TabPage(Language.Text("Advanced", "Zaawansowane"));
        var extra = Fields(5);
        AddField(extra, 0, EditorUi.Label("Working directory", "Katalog roboczy"), workingDirectory, EditorUi.Button("Browse...", "Przeglądaj...", delegate
        {
            using (var dialog = new FolderBrowserDialog { SelectedPath = directory })
                if (dialog.ShowDialog(this) == DialogResult.OK) workingDirectory.Text = EditorUi.PortablePath(dialog.SelectedPath, directory);
        }));
        AddField(extra, 1, EditorUi.Label("Timeout (s, 0 = unlimited)", "Limit (s, 0 = bez limitu)"), timeout, null);
        AddField(extra, 2, EditorUi.Label("Output encoding", "Kodowanie wyjścia"), encoding, null);
        var required = Group("Required files", "Wymagane pliki", requiredFiles);
        extra.Controls.Add(required, 0, 3);
        extra.SetColumnSpan(required, 3);
        var errors = Group("Failure messages", "Komunikaty błędów", failureMessages);
        extra.Controls.Add(errors, 0, 4);
        extra.SetColumnSpan(errors, 3);
        extra.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        extra.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        advanced.Controls.Add(extra);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(basic);
        tabs.TabPages.Add(advanced);
        var ok = EditorUi.Button("OK", "OK", AcceptStep);
        var cancel = EditorUi.Button("Cancel", "Anuluj", delegate { DialogResult = DialogResult.Cancel; });
        AcceptButton = ok;
        CancelButton = cancel;
        var layout = EditorUi.Stack(2);
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(tabs, 0, 0);
        layout.Controls.Add(EditorUi.Row(ok, cancel), 0, 1);
        Controls.Add(layout);
    }

    private static TableLayoutPanel Fields(int rows)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = rows, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int i = 0; i < 3; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        return layout;
    }

    private static void AddField(TableLayoutPanel layout, int row, Label label, Control field, Button browse)
    {
        layout.Controls.Add(label, 0, row);
        layout.Controls.Add(field, 1, row);
        if (browse == null) layout.SetColumnSpan(field, 2); else layout.Controls.Add(browse, 2, row);
    }

    private static GroupBox Group(string english, string polish, Control content)
    {
        var group = new GroupBox { Text = Language.Text(english, polish), Dock = DockStyle.Fill };
        group.Controls.Add(content);
        return group;
    }

    private void AcceptStep()
    {
        var result = new Step
        {
            name = EditorUi.Optional(name.Text), program = program.Text, arguments = arguments.Values(),
            workingDirectory = EditorUi.Optional(workingDirectory.Text), requiredFiles = requiredFiles.Values(),
            failureMessages = failureMessages.Values(), runAsAdmin = admin.Checked,
            timeoutSeconds = timeout.Value == 0 ? (int?)null : (int)timeout.Value, outputEncoding = EditorUi.Optional(encoding.Text)
        };
        try { Runner.ValidateConfiguration(new[] { new Sequence { name = Text, steps = new[] { result } } }); }
        catch (Exception ex) { EditorUi.Error(this, ex); return; }
        Result = result;
        DialogResult = DialogResult.OK;
    }
}
