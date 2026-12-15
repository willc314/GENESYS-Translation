using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Pentateuch.Absyn.Schema;
using Pentateuch.Genesys;

namespace Pentateuch.GenesysAddin
{
    /// <summary>An entity the user had selected in GENESYS when the panel was opened.</summary>
    public sealed class Selected
    {
        public Selected(string name, string concept)
        {
            Name = name;
            Concept = concept;
        }

        public string Name { get; private set; }
        /// <summary>A SchemaConcepts name, or null for a class the tool does not use.</summary>
        public string Concept { get; private set; }
    }

    /// <summary>
    /// The Pentateuch panel: the four translations, with their options, run against
    /// the project GENESYS has open. Each run is the translator itself, so what it
    /// shows, asks and writes is what the command line shows, asks and writes, the
    /// panel adds the fields, the pickers filled from the project, and buttons for
    /// its questions.
    /// </summary>
    public sealed class PanelForm : Form
    {
        private const string CodeToActivity = "code-to-activity";

        private readonly IGenesysRepository repository;
        private readonly string projectName;
        private readonly PanelSettings settings = PanelSettings.Load();

        private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        private readonly TextBox output = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            Dock = DockStyle.Fill, Font = new Font(FontFamily.GenericMonospace, 9f), BackColor = SystemColors.Window
        };
        private readonly Button run = new Button { Text = "Run", AutoSize = true };
        private readonly Button stop = new Button { Text = "Stop", AutoSize = true, Enabled = false };
        private readonly Button refresh = new Button { Text = "Refresh lists", AutoSize = true };
        private readonly Panel questionBar = new Panel { Dock = DockStyle.Bottom, Height = 40, Visible = false, BackColor = Color.LightYellow };
        private readonly Label question = new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) };
        private readonly Button yes = new Button { Text = "Apply", AutoSize = true, Dock = DockStyle.Right };
        private readonly Button no = new Button { Text = "Don't apply", AutoSize = true, Dock = DockStyle.Right };
        private readonly ToolStripStatusLabel status = new ToolStripStatusLabel("Ready") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly TextBox translator = new TextBox { Dock = DockStyle.Fill };

        // Model to code (unfinished): only the structure traversal, written to a text file
        private readonly ComboBox m2cFunction = Picker();
        private readonly TextBox m2cFile = new TextBox { Dock = DockStyle.Fill };
        private readonly Func<string, string> structureOf;
        private Action<bool> localAnswer;

        // Code to model
        private readonly RadioButton c2aSolution = new RadioButton { Text = "A project or solution", AutoSize = true, Checked = true };
        private readonly RadioButton c2aSources = new RadioButton { Text = "Loose .cs / .vb files", AutoSize = true };
        private readonly CheckBox c2aMore = new CheckBox { Text = "More options", AutoSize = true };
        private readonly CheckBox c2aAll = new CheckBox { Text = "Every method (each becomes its own function)", AutoSize = true };
        private readonly CheckBox c2aStates = new CheckBox { Text = "Also make a state diagram of the method", AutoSize = true, Checked = true };
        private readonly TextBox c2aPath = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox c2aEntry = new TextBox { Dock = DockStyle.Fill };
        private readonly NumericUpDown c2aDepth = new NumericUpDown { Minimum = 0, Maximum = 20, Value = 1, Width = 60 };
        private readonly ComboBox c2aExitPolicy = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        private readonly TextBox c2aConditions = new TextBox { Multiline = true, Height = 44, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };



        private TranslatorRun current;
        private PipeHost host;

        /// <summary>
        /// A function's structure as text (model to code, unfinished), or null where it
        /// is not available: it needs the GENESYS API itself, so the stand-in has none.
        /// </summary>
        public PanelForm(IGenesysRepository repository, string projectName, IList<Selected> selection, string translatorPath,
            Func<string, string> structureOf = null)
        {
            this.repository = repository;
            this.projectName = projectName;
            this.structureOf = structureOf;

            Text = "Pentateuch — " + projectName;
            Size = new Size(900, 780);
            MinimumSize = new Size(640, 480);
            StartPosition = FormStartPosition.CenterScreen;
            Font = SystemFonts.MessageBoxFont;

            c2aExitPolicy.Items.AddRange(new object[] { "Report them (default)", "Allow them" });

            tabs.TabPages.Add(ModelToCodePage());
            tabs.TabPages.Add(CodeToModelPage());
            tabs.Height = 260;

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            buttons.Controls.AddRange(new Control[] { run, stop, refresh });

            questionBar.Controls.Add(question);
            questionBar.Controls.Add(no);
            questionBar.Controls.Add(yes);

            var translatorRow = Row("Translator", translator, Browse(translator, "Pentateuch.Translator.exe|Pentateuch.Translator.exe|Programs|*.exe"));
            translatorRow.Dock = DockStyle.Bottom;

            var statusStrip = new StatusStrip();
            statusStrip.Items.Add(status);

            var top = new Panel { Dock = DockStyle.Top, Height = 380 };
            top.Controls.Add(tabs);
            var split = new Splitter { Dock = DockStyle.Top, Height = 5 };

            Controls.Add(output);
            Controls.Add(questionBar);
            Controls.Add(buttons);
            Controls.Add(split);
            Controls.Add(top);
            Controls.Add(translatorRow);
            Controls.Add(statusStrip);

            run.Click += (s, e) => Run();
            stop.Click += (s, e) => { if (current != null) current.Stop(); };
            refresh.Click += (s, e) => FillPickers();
            yes.Click += (s, e) => AnswerQuestion(true);
            no.Click += (s, e) => AnswerQuestion(false);
            AcceptButton = run;

            Restore(translatorPath);
            Load += (s, e) =>
            {
                FillPickers();
                ApplySelection(selection);
                Write("Project: " + projectName + Environment.NewLine
                    + "Choose a translation, fill it in and press Run. Nothing is written to GENESYS or to disk until you apply it."
                    + Environment.NewLine);
            };
            FormClosing += (s, e) =>
            {
                Remember();
                EndRun();
            };
        }

        // -- the four pages ----------------------------------------------------------------

        private TabPage ModelToCodePage()
        {
            var page = Page("Model → Code (unfinished)");
            var grid = Grid(page);
            AddRow(grid, "Function", m2cFunction);
            AddRow(grid, "Save to file", m2cFile, BrowseSave(m2cFile));
            AddNote(grid, "UNFINISHED. No code is generated yet. For now this walks the function's behaviour diagram, "
                + "as Vitech's StructureTraversal sample does, and saves the branches and constructs it finds to a text file.");
            return page;
        }

        private TabPage CodeToModelPage()
        {
            var page = Page("Code → Model");
            var grid = Grid(page);
            var kind = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
            kind.Controls.AddRange(new Control[] { c2aSolution, c2aSources });
            AddRow(grid, "Read from", kind);
            AddRow(grid, "File(s)", c2aPath, Browse(c2aPath, "Solutions and projects|*.sln;*.slnx;*.csproj;*.vbproj|Source files|*.cs;*.vb|All files|*.*"));
            AddRow(grid, "Method (Class.Method)", c2aEntry);
            AddRow(grid, "", c2aAll);
            AddRow(grid, "", c2aStates);
            // a state diagram is of one method: with every method there is no one to draw
            c2aAll.CheckedChanged += (s, e) => { c2aEntry.Enabled = !c2aAll.Checked; c2aStates.Enabled = !c2aAll.Checked; };

            // the rarely needed ones, in the same grid so they line up, hidden until asked for
            AddRow(grid, "", c2aMore);
            var before = grid.Controls.Count;
            var depthRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0), WrapContents = false };
            depthRow.Controls.AddRange(new Control[] { c2aDepth, new Label { Text = "levels of calls (0 = only the method itself)", AutoSize = true, Padding = new Padding(4, 6, 0, 0) } });
            AddRow(grid, "Follow calls", depthRow);
            AddRow(grid, "Returns inside loops", c2aExitPolicy);
            AddRow(grid, "Initial conditions", c2aConditions);
            AddRow(grid, "", new Label { Text = "One name=value per line, e.g. beans=0. Not used yet: nothing is written to GENESYS for them.",
                AutoSize = true, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 2, 0, 0) });
            var advanced = grid.Controls.Cast<Control>().Skip(before).ToList();
            Action showAdvanced = () => { foreach (var c in advanced) c.Visible = c2aMore.Checked; };
            c2aMore.CheckedChanged += (s, e) => showAdvanced();
            showAdvanced();

            AddNote(grid, "Reads the method and proposes the functions, their behaviour diagram and (if ticked) the state diagram to add to the open project. You review them all together before anything is written.");
            return page;
        }

        // -- running ---------------------------------------------------------------------------

        private List<string> Arguments()
        {
            var list = new List<string>();
            // the Code → Model tab: Model → Code (tab 0) does not run the translator
            {
                list.Add(CodeToActivity);
                var path = Required(c2aPath.Text, "the solution, project or source file");
                if (c2aSolution.Checked) list.AddRange(new[] { "--solution", path });
                else foreach (var file in path.Split(';').Select(f => f.Trim()).Where(f => f.Length > 0)) list.AddRange(new[] { "--source", file });
                if (c2aAll.Checked) list.Add("--all-methods");
                else list.AddRange(new[] { "--entry", Required(c2aEntry.Text, "the method (Class.Method), or tick Every method") });
                list.AddRange(new[] { "--depth", ((int)c2aDepth.Value).ToString() });
                list.AddRange(new[] { "--exit-policy", c2aExitPolicy.SelectedIndex == 1 ? "anywhere" : "tail-only" });
                foreach (var condition in c2aConditions.Lines.Select(l => l.Trim()).Where(l => l.Length > 0))
                    list.AddRange(new[] { "--condition", condition });
                if (c2aStates.Checked && !c2aAll.Checked) list.Add("--state-diagram");
            }
            list.AddRange(new[] { "--project", projectName });
            list.AddRange(new[] { "--log", Path.Combine(PanelSettings.Folder, "logs") });
            return list;
        }

        private static string Required(string value, string what)
        {
            value = (value ?? "").Trim();
            if (value.Length == 0) throw new ArgumentException("Give " + what + ".");
            return value;
        }

        private void Run()
        {
            if (current != null || localAnswer != null) return;
            if (tabs.SelectedIndex == 0)
            {
                RunStructureTraversal();
                return;
            }
            List<string> arguments;
            try
            {
                arguments = Arguments();
            }
            catch (ArgumentException ex)
            {
                MessageBox.Show(this, ex.Message, "Pentateuch", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var exe = translator.Text.Trim();
            if (!File.Exists(exe))
            {
                MessageBox.Show(this, "Pentateuch.Translator.exe was not found at '" + exe + "'. Build the translator, then point the Translator field at it.",
                    "Pentateuch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Remember();
            output.Clear();
            Write("> Pentateuch.Translator " + TranslatorRun.CommandLine(arguments) + Environment.NewLine + Environment.NewLine);
            try
            {
                host = new PipeHost(repository);
                current = TranslatorRun.Start(exe, arguments, host.Name);
            }
            catch (Exception ex)
            {
                Write("Could not start the translator: " + ex.Message + Environment.NewLine);
                EndRun();
                return;
            }
            var started = current;
            started.Output += text => OnUi(() => Write(text));
            started.Question += text => OnUi(() => Ask(text));
            started.Finished += code => OnUi(() => { if (current == started) Done(code); });
            Busy(true);
        }

        /// <summary>
        /// Model to code as far as it goes: the structure traversal, shown, then saved
        /// once the user applies it, like every other change the panel makes.
        /// </summary>
        private void RunStructureTraversal()
        {
            if (structureOf == null)
            {
                MessageBox.Show(this, "This needs GENESYS itself: open the panel from the Pentateuch button in GENESYS.",
                    "Pentateuch", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string function, file;
            try
            {
                function = Required(m2cFunction.Text, "the function");
                file = Path.GetFullPath(Required(m2cFile.Text, "the file to save to"));
            }
            catch (ArgumentException ex)
            {
                MessageBox.Show(this, ex.Message, "Pentateuch", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Remember();
            output.Clear();
            Write("Model → Code (unfinished): structure traversal of '" + function + "'" + Environment.NewLine + Environment.NewLine);
            string text;
            try
            {
                text = structureOf(function);
            }
            catch (Exception ex)
            {
                Write("Could not read it: " + ex.Message + Environment.NewLine);
                status.Text = "Failed";
                return;
            }
            Write(text + Environment.NewLine);
            Write((File.Exists(file) ? "Replace " : "Create ") + file + Environment.NewLine);
            localAnswer = accept =>
            {
                if (!accept) { Write("Nothing was written." + Environment.NewLine); status.Text = "Nothing was written"; return; }
                try
                {
                    var folder = Path.GetDirectoryName(file);
                    if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
                    File.WriteAllText(file, text);
                    Write("Saved." + Environment.NewLine);
                    status.Text = "Done";
                }
                catch (Exception ex)
                {
                    Write("Could not save it: " + ex.Message + Environment.NewLine);
                    status.Text = "Failed";
                }
            };
            run.Enabled = false;
            tabs.Enabled = false;
            Ask("Save this to " + Path.GetFileName(file) + "?");
        }

        private void Ask(string text)
        {
            question.Text = text.Replace(" [y/N]", "");
            questionBar.Visible = true;
            status.Text = "Waiting for your answer";
            yes.Focus();
        }

        private void AnswerQuestion(bool accept)
        {
            questionBar.Visible = false;
            if (localAnswer != null)
            {
                var answer = localAnswer;
                localAnswer = null;
                answer(accept);
                run.Enabled = true;
                tabs.Enabled = true;
                return;
            }
            Write((accept ? "y" : "n") + Environment.NewLine);
            status.Text = accept ? "Applying…" : "Running…";
            if (current != null) current.Answer(accept);
        }

        private void Done(int exitCode)
        {
            var failure = host != null ? host.Failure : null;
            EndRun();
            if (failure != null) Write(Environment.NewLine + "The host inside GENESYS stopped: " + failure.Message + Environment.NewLine);
            status.Text = exitCode == 0 ? "Done" : exitCode == 1 ? "Done, with parts that could not be translated (see the report)"
                : exitCode == 2 ? "Check the options" : exitCode == 3 ? "Nothing was written" : "Failed (exit " + exitCode + ")";
            // a translation into the model may have added functions or states to choose from
            if (exitCode == 0 || exitCode == 1) FillPickers();
        }

        private void EndRun()
        {
            questionBar.Visible = false;
            if (current != null) { current.Dispose(); current = null; }
            if (host != null) { host.Dispose(); host = null; }
            Busy(false);
        }

        private void Busy(bool busy)
        {
            run.Enabled = !busy;
            stop.Enabled = busy;
            refresh.Enabled = !busy;
            tabs.Enabled = !busy;
            translator.Enabled = !busy;
            status.Text = busy ? "Running…" : status.Text;
            UseWaitCursor = false;
        }

        private void Write(string text)
        {
            output.AppendText(text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine));
        }

        private void OnUi(Action action)
        {
            if (IsDisposed) return;
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }

        // -- pickers, selection, remembering ----------------------------------------------------

        private void FillPickers()
        {
            try
            {
                var schema = new SchemaMap(repository.ReadSchema());
                var functions = Names(schema, SchemaConcepts.Function);
                Fill(m2cFunction, functions);
                status.Text = functions.Count + " functions in " + projectName;
            }
            catch (Exception ex)
            {
                status.Text = "Could not read the project: " + ex.Message;
            }
        }

        private List<string> Names(SchemaMap schema, string concept)
        {
            if (schema.FindClass(concept) == null) return new List<string>();
            return repository.GetEntities(schema.ClassName(concept)).Select(e => e.Name)
                .Where(n => !string.IsNullOrEmpty(n)).Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static void Fill(ComboBox box, List<string> names)
        {
            var text = box.Text;
            box.BeginUpdate();
            box.Items.Clear();
            box.Items.AddRange(names.Cast<object>().ToArray());
            box.EndUpdate();
            box.Text = text;
        }

        private void ApplySelection(IList<Selected> selection)
        {
            if (selection == null) return;
            var function = selection.FirstOrDefault(s => s.Concept == SchemaConcepts.Function);
            if (function != null)
            {
                m2cFunction.Text = function.Name;
                tabs.SelectedIndex = 0;
            }
        }

        private void Restore(string translatorPath)
        {
            var saved = settings.Get("translator");
            // The translator the panel was installed with wins over a remembered one: after
            // installing from another folder, a remembered path would keep the old translator
            // running with the new panel. The remembered one is for when that one is missing.
            translator.Text = !string.IsNullOrEmpty(translatorPath) && File.Exists(translatorPath) ? translatorPath
                : File.Exists(saved) ? saved : translatorPath ?? saved;
            tabs.SelectedIndex = Math.Max(0, Math.Min(tabs.TabCount - 1, int.TryParse(settings.Get("tab", "0"), out var tab) ? tab : 0));
            m2cFunction.Text = settings.Get("m2c.function");
            m2cFile.Text = settings.Get("m2c.file");
            c2aMore.Checked = settings.Get("c2a.more") == "true";
            c2aAll.Checked = settings.Get("c2a.all") == "true";
            c2aSources.Checked = settings.Get("c2a.kind") == "sources";
            c2aSolution.Checked = !c2aSources.Checked;
            c2aPath.Text = settings.Get("c2a.path");
            c2aEntry.Text = settings.Get("c2a.entry");
            c2aDepth.Value = Math.Max(0, Math.Min(20, int.TryParse(settings.Get("c2a.depth", "1"), out var depth) ? depth : 1));
            c2aExitPolicy.SelectedIndex = settings.Get("c2a.exitPolicy") == "anywhere" ? 1 : 0;
            c2aConditions.Text = settings.Get("c2a.conditions");
            c2aStates.Checked = settings.Get("c2a.states", "true") == "true";
        }

        private void Remember()
        {
            settings.Set("translator", translator.Text.Trim());
            settings.Set("tab", tabs.SelectedIndex.ToString());
            settings.Set("m2c.function", m2cFunction.Text);
            settings.Set("m2c.file", m2cFile.Text);
            settings.Set("c2a.more", c2aMore.Checked ? "true" : "false");
            settings.Set("c2a.all", c2aAll.Checked ? "true" : "false");
            settings.Set("c2a.kind", c2aSources.Checked ? "sources" : "solution");
            settings.Set("c2a.path", c2aPath.Text);
            settings.Set("c2a.entry", c2aEntry.Text);
            settings.Set("c2a.depth", ((int)c2aDepth.Value).ToString());
            settings.Set("c2a.exitPolicy", c2aExitPolicy.SelectedIndex == 1 ? "anywhere" : "tail-only");
            settings.Set("c2a.conditions", c2aConditions.Text);
            settings.Set("c2a.states", c2aStates.Checked ? "true" : "false");
            settings.Save();
        }

        // -- layout helpers ----------------------------------------------------------------------

        private static ComboBox Picker()
        {
            return new ComboBox
            {
                Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown,
                AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems
            };
        }

        private static TabPage Page(string title)
        {
            return new TabPage(title) { Padding = new Padding(8), UseVisualStyleBackColor = true };
        }

        private static TableLayoutPanel Grid(TabPage page)
        {
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoScroll = true };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            page.Controls.Add(grid);
            return grid;
        }

        private static void AddRow(TableLayoutPanel grid, string label, Control field, Control extra = null)
        {
            var row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 8, 0) }, 0, row);
            grid.Controls.Add(field, 1, row);
            if (extra != null) grid.Controls.Add(extra, 2, row);
        }

        private static void AddNote(TableLayoutPanel grid, string text)
        {
            var row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var note = new Label { Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 10, 0, 0), MaximumSize = new Size(700, 0) };
            grid.Controls.Add(note, 0, row);
            grid.SetColumnSpan(note, 3);
        }

        private static TableLayoutPanel Row(string label, Control field, Control extra)
        {
            var grid = new TableLayoutPanel { ColumnCount = 3, Height = 34, Padding = new Padding(4, 2, 4, 2) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 4, 8, 0) }, 0, 0);
            grid.Controls.Add(field, 1, 0);
            grid.Controls.Add(extra, 2, 0);
            return grid;
        }

        /// <summary>A "…" button that fills target from a save-file picker.</summary>
        private Button BrowseSave(TextBox target)
        {
            var button = new Button { Text = "…", Width = 32, Height = target.Height + 2 };
            button.Click += (s, e) =>
            {
                using (var dialog = new SaveFileDialog { Filter = "Text files|*.txt|All files|*.*", DefaultExt = "txt", OverwritePrompt = false })
                {
                    if (string.IsNullOrWhiteSpace(target.Text) && m2cFunction.Text.Trim().Length > 0)
                        dialog.FileName = string.Concat(m2cFunction.Text.Trim().Split(Path.GetInvalidFileNameChars())) + " structure.txt";
                    else
                        dialog.FileName = target.Text;
                    if (dialog.ShowDialog(this) == DialogResult.OK) target.Text = dialog.FileName;
                }
            };
            return button;
        }

        /// <summary>
        /// A "…" button that fills target from a file picker, or a folder picker when
        /// filter is null.
        /// </summary>
        private Button Browse(TextBox target, string filter)
        {
            var button = new Button { Text = "…", Width = 32, Height = target.Height + 2 };
            button.Click += (s, e) =>
            {
                if (filter == null)
                {
                    using (var dialog = new FolderBrowserDialog { SelectedPath = target.Text })
                        if (dialog.ShowDialog(this) == DialogResult.OK) target.Text = dialog.SelectedPath;
                    return;
                }
                var many = target == c2aPath && c2aSources.Checked;
                using (var dialog = new OpenFileDialog { Filter = filter, Multiselect = many, CheckFileExists = true })
                {
                    try { if (File.Exists(target.Text)) dialog.InitialDirectory = Path.GetDirectoryName(target.Text); }
                    catch (ArgumentException) { }
                    if (dialog.ShowDialog(this) == DialogResult.OK) target.Text = string.Join(";", dialog.FileNames);
                }
            };
            return button;
        }
    }
}
