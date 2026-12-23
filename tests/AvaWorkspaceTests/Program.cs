using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using BIMassist.Ava.Core;
using BIMassist.Ava.Views;

internal static class Program
{
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr handle);

    private static string directory = "";
    private static int passed, failed;
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.FirstOrDefault() == "--remember") { new AvaWorkspace().Remember(args[1]); return 0; }
        if (args.FirstOrDefault() == "--reopen")
        {
            var window = new AvaTemplateWindow(); window.Show();
            var editor = Field<TemplateEditor>(window, "editor");
            Console.WriteLine(editor.FilePath); Console.WriteLine(editor.Document.Name); Console.WriteLine(editor.IsDirty);
            window.Close(); return 0;
        }
        directory = Path.Combine(Environment.GetEnvironmentVariable("TMPDIR") ?? Path.GetTempPath(), "ava-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            TemplateSaveTests.Run(Test, directory);
            Test("workspace remembers successful validated template across instances", () => {
                var path = Template("working.json", "Working template");
                var workspaceType = typeof(TemplateEditor).Assembly.GetType("BIMassist.Ava.Core.AvaWorkspace");
                Check(workspaceType != null, "Missing public AvaWorkspace persistence service");
                var workspace = Activator.CreateInstance(workspaceType!, new object[] { Settings })!;
                workspaceType!.GetMethod("Remember")!.Invoke(workspace, new object[] { path });
                var reopened = Activator.CreateInstance(workspaceType, new object[] { Settings })!;
                Check((string?)workspaceType.GetProperty("LastTemplatePath")!.GetValue(reopened) == path, "Last editing path was not persisted");
                Check(((AvaTemplate)workspaceType.GetMethod("LoadLast")!.Invoke(reopened, null)!).Name == "Working template", "LoadLast did not load real template");
            });
            Test("per-user default workspace survives separate processes and reopens the real window", () => {
                string settings = Path.Combine(directory, "cross-process-settings.json");
                string path = Template("cross-process.json", "Remembered in another process");
                RunChild(settings, "--remember", path);
                string[] output = RunChild(settings, "--reopen").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                Check(output.SequenceEqual(new[] { path, "Remembered in another process", "False" }), "next process did not auto-load the persisted editing file cleanly: " + string.Join(" / ", output));
            });
            Test("LoadLast without remembered file gives actionable InvalidDataException", () => {
                var workspace = new AvaWorkspace(Path.Combine(directory, "none.json"));
                Reject(() => workspace.LoadLast(), "Vorlageneditor");
            });
            Test("corrupt settings are nonfatal and reported by LoadLast", () => {
                string settings = Path.Combine(directory, "corrupt-settings.json"); File.WriteAllText(settings, "{not json");
                var workspace = new AvaWorkspace(settings);
                Check(workspace.LastTemplatePath == null, "corrupt settings supplied a path");
                Reject(() => workspace.LoadLast(), "Vorlageneditor");
                Check(File.ReadAllText(settings) == "{not json", "corrupt settings were overwritten during read");
            });
            Test("structurally corrupt settings are nonfatal on actual window Loaded and remain untouched", () => {
                string settings = Path.Combine(directory, "malformed-shape-settings.json");
                foreach (string contents in new[] { "null", "[]", "{}", "{\"LastTemplatePath\":null}", "{\"LastTemplatePath\":17}", "{\"LastTemplatePath\":\" \"}", "{\"LastTemplatePath\":\"relative.json\"}" })
                {
                    File.WriteAllText(settings, contents);
                    var window = Window(new AvaWorkspace(settings));
                    try
                    {
                        var editor = Field<TemplateEditor>(window, "editor");
                        var warning = (TextBlock)window.FindName("WorkspaceWarning");
                        Check(editor.FilePath == null && !editor.IsDirty && warning.Visibility == Visibility.Visible && warning.Text.Contains("Vorlageneditor"), "corrupt settings did not leave a clean editor and actionable warning: " + contents);
                        Check(File.ReadAllText(settings) == contents, "window modified corrupt settings while opening");
                    }
                    finally { window.Close(); }
                }
            });
            Test("missing corrupt invalid and malformed remembered paths are actionable", () => {
                var good = Template("remembered.json", "Valid");
                var workspace = new AvaWorkspace(Path.Combine(directory, "missing-settings.json")); workspace.Remember(good);
                File.Delete(good); Reject(() => workspace.LoadLast(), "Vorlageneditor");
                File.WriteAllText(good, "bad json"); Reject(() => workspace.LoadLast(), "Vorlageneditor");
                var invalid = new AvaTemplate { Name = "Invalid", Mappings = [new MappingRule { BgkKey = "unknown" }] };
                File.WriteAllText(good, TemplateJson.Serialize(invalid)); Reject(() => workspace.LoadLast(), "Vorlageneditor");
                string settings = Path.Combine(directory, "bad-path-settings.json");
                File.WriteAllText(settings, "{\"LastTemplatePath\":\"\\u0000\"}");
                Reject(() => new AvaWorkspace(settings).LoadLast(), "Vorlageneditor");
            });
            Test("Remember failure preserves previous settings and successful path atomically", () => {
                var first = Template("atomic-first.json", "First"); var second = Template("atomic-second.json", "Second");
                var settings = Path.Combine(directory, "atomic-settings.json"); var workspace = new AvaWorkspace(settings); workspace.Remember(first);
                var before = File.ReadAllBytes(settings);
                string bad = Path.Combine(directory, "rejected.json"); File.WriteAllText(bad, "bad json");
                Reject(() => workspace.Remember(bad));
                Check(workspace.LastTemplatePath == first && File.ReadAllBytes(settings).SequenceEqual(before), "failed template changed successful workspace");
                using (var locked = new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    try { workspace.Remember(second); throw new Exception("locked settings write unexpectedly succeeded"); }
                    catch (IOException) { }
                    Check(workspace.LastTemplatePath == first, "failed settings write advanced in-memory path");
                }
                Check(File.ReadAllBytes(settings).SequenceEqual(before), "failed settings write damaged prior settings");
                Check(!Directory.EnumerateFiles(directory, "*.tmp", SearchOption.AllDirectories).Any(), "atomic write leaked temporary file");
                workspace.Remember(second);
                Check(new AvaWorkspace(settings).LoadLast().Name == "Second", "atomic replacement failed");
            });
            Test("autoload is deferred to actual Loaded and runs exactly once without replacing later edits", () => {
                string path = Template("loaded-once.json", "At construction");
                var workspace = new AvaWorkspace(Path.Combine(directory, "loaded-once-settings.json")); workspace.Remember(path);
                var window = new AvaTemplateWindow(workspace);
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No));
                try
                {
                    Check(Field<TemplateEditor>(window, "editor").FilePath == null, "constructor performed autoload before Loaded");
                    File.WriteAllText(path, TemplateJson.Serialize(new AvaTemplate { Name = "At Loaded", ReviewScope = "Alle Bauteile" }));
                    window.Show();
                    var editor = Field<TemplateEditor>(window, "editor");
                    Check(editor.Document.Name == "At Loaded" && editor.FilePath == path && !editor.IsDirty, "Loaded did not load current saved template");
                    ((TextBox)window.FindName("ProfileName")).Text = "Keep live edits";
                    File.WriteAllText(path, TemplateJson.Serialize(new AvaTemplate { Name = "Do not reload", ReviewScope = "Alle Bauteile" }));
                    window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    Check(ReferenceEquals(editor, Field<TemplateEditor>(window, "editor")) && editor.Document.Name == "Keep live edits" && editor.IsDirty, "repeated Loaded replaced live edits");
                }
                finally { window.Close(); }
            });
            Test("LV/AVA hosts Mengenermittlung as register 8 without closing the editing workspace", () => {
                var window = Window(new AvaWorkspace(Path.Combine(directory, "unified-settings.json")));
                int closePrompts = 0;
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => { closePrompts++; return MessageBoxResult.No; }));
                try
                {
                    window.Show();
                    var tabs = (TabControl)window.FindName("EditorTabs");
                    Check(tabs.Items.Cast<TabItem>().Select(tab => tab.Header).SequenceEqual(
                        new[] { "BGK-Katalog", "LV-Katalog", "Zuordnungen", "Mengenermittlung" }), "Expected four named work tabs in LV/AVA");
                    Check(window.Title.StartsWith("LV/AVA", StringComparison.Ordinal), "The workspace caption must start with LV/AVA");
                    Check(window.FindName("OpenQuantityTakeoff") == null, "The obsolete navigation button is still registered");
                    var name = (TextBox)window.FindName("ProfileName");
                    name.Text = "Do not discard this change";
                    tabs.SelectedIndex = 3;
                    window.UpdateLayout();
                    tabs.SelectedIndex = 0;
                    Check(window.IsVisible && name.Text == "Do not discard this change" && closePrompts == 0,
                        "Switching to Mengenermittlung closed, discarded or saved edits in the workspace");
                }
                finally { window.Close(); }
            });
            Test("LV/AVA remains modeless and real closing still uses the save guard", TestModelessClose);
            Test("actual editor auto-loads same last editing template on two reopens cleanly", () => {
                string path = Template("reopen.json", "Automatically reopened");
                string settings = Path.Combine(directory, "reopen-settings.json"); new AvaWorkspace(settings).Remember(path);
                byte[] before = File.ReadAllBytes(path);
                for (int i = 0; i < 2; i++)
                {
                    var window = Window(new AvaWorkspace(settings)); var editor = Field<TemplateEditor>(window, "editor");
                    Check(editor.Document.Name == "Automatically reopened" && editor.FilePath == path && !editor.IsDirty, "actual window did not reopen clean document");
                    Check(((TextBox)window.FindName("ProfileName")).Text == editor.Document.Name, "autoload did not refresh UI");
                    window.Show(); window.Close();
                }
                Check(File.ReadAllBytes(path).SequenceEqual(before), "auto-open modified source template");
            });
            Test("failed auto-open leaves clean new editor and persistent visible warning without overwriting source", () => {
                string path = Template("bad-autoload.json", "Will become corrupt");
                string settings = Path.Combine(directory, "bad-autoload-settings.json"); new AvaWorkspace(settings).Remember(path);
                File.WriteAllText(path, "corrupt source - preserve me");
                var window = Window(new AvaWorkspace(settings));
                Check(Field<TemplateEditor>(window, "editor").FilePath == null && !Field<TemplateEditor>(window, "editor").IsDirty, "failed auto-open committed bad path or dirty document");
                var warning = (TextBlock?)window.FindName("WorkspaceWarning");
                Check(warning != null && warning.Visibility == Visibility.Visible && warning.Text.Contains("Vorlageneditor"), "auto-open failure has no visible actionable warning");
                ((TabControl)window.FindName("EditorTabs")).SelectedIndex = 2;
                Check(warning!.Text.Length > 0 && warning.Visibility == Visibility.Visible, "validation refresh hid auto-open warning");
                window.Show(); window.Close();
                Check(File.ReadAllText(path) == "corrupt source - preserve me", "failed auto-open overwrote source");
                File.Delete(path);
                var missing = Window(new AvaWorkspace(settings));
                Check(((TextBlock)missing.FindName("WorkspaceWarning")).Text.Length > 0, "missing source has no warning"); missing.Close();
                File.WriteAllText(settings, "bad settings");
                var corrupt = Window(new AvaWorkspace(settings));
                Check(((TextBlock)corrupt.FindName("WorkspaceWarning")).Text.Length > 0, "corrupt settings crash or have no warning"); corrupt.Close();
            });
            Test("dimension-invalid remembered template opens as a repairable draft but remains blocked from takeoff", () => {
                string path = Path.Combine(directory, "dimension-invalid-draft.json");
                var invalid = FormulaDimensionInvalidTemplate();
                byte[] original = System.Text.Encoding.UTF8.GetBytes(TemplateJson.Serialize(invalid));
                File.WriteAllBytes(path, original);
                string settings = Path.Combine(directory, "dimension-invalid-draft-settings.json");
                File.WriteAllText(settings, System.Text.Json.JsonSerializer.Serialize(new { LastTemplatePath = path }));
                var workspace = new AvaWorkspace(settings);
                var window = new AvaTemplateWindow(workspace);
                var reportedErrors = new List<Exception>();
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No));
                Hook(window, "ErrorReporter", (Action<Exception>)reportedErrors.Add);
                try
                {
                    window.Show();
                    var editor = Field<TemplateEditor>(window, "editor");
                    var warning = (TextBlock)window.FindName("WorkspaceWarning");
                    Check(editor.FilePath == path && editor.Document.Name == invalid.Name && !editor.IsDirty,
                        "semantically invalid but structurally valid working template was not loaded into the editor");
                    Check(warning.Visibility != Visibility.Visible, "semantic formula diagnostics were misreported as a file-load failure");
                    Check(TemplateValidator.Validate(editor.Document).Any(d => d.Code == "FORMULA_DIMENSION" && d.Severity == DiagnosticSeverity.Error),
                        "the loaded draft did not retain its formula-dimension diagnostic");
                    Check(Field<DataGrid>(window, "diagnostics").Items.Cast<Diagnostic>().Any(d => d.Code == "FORMULA_DIMENSION"),
                        "the actual editor did not show formula diagnostics after loading the draft");
                    Reject(() => workspace.LoadLast(), "FORMULA_DIMENSION");
                    Reject(() => editor.SaveAs(path), "FORMULA_DIMENSION");
                    window.ShowQuantityTab();
                    var draftSnapshot = window.CaptureTakeoffTemplate();
                    Reject(() => TemplateEditor.EnsureValid(TemplateJson.Deserialize(draftSnapshot.Json)), "FORMULA_DIMENSION");
                    Check(window.IsVisible && reportedErrors.Count == 0 && ((TabControl)window.FindName("EditorTabs")).SelectedItem is TabItem { Header: "Mengenermittlung" },
                        "Opening the quantity tab must leave the editable invalid draft open without saving or throwing");

                    var mapping = editor.Document.Mappings.Single();
                    var mappingEditor = new MappingEditorWindow(editor.Document, mapping, null, null, null, editor.AllowsInvalidDraft);
                    try
                    {
                        var repaired = TemplateJson.Copy(mapping.Positions.Single());
                        repaired.Quantity!.Expression = "V / 0.115[m]";
                        mappingEditor.UpsertPosition(repaired);
                        FindButton(mappingEditor, "Zuordnung übernehmen").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Check(mappingEditor.Result != null, "the actual mapping dialog did not accept the corrected position");
                        editor.UpsertMapping(mappingEditor.Result!);
                    }
                    finally { mappingEditor.Close(); }
                    Check(!TemplateValidator.Validate(editor.Document).Any(d => d.Code == "FORMULA_DIMENSION" && d.Severity == DiagnosticSeverity.Error),
                        "the editor could not repair the formula while preserving strict dimensional validation");
                    Check(File.ReadAllBytes(path).SequenceEqual(original), "editing the invalid draft modified its original source without an explicit save");
                    string repairedPath = Path.Combine(directory, "dimension-repaired.json");
                    Hook(window, "SavePathSelector", (Func<string?>)(() => repairedPath));
                    Check(Call<bool>(window, "Save", true), "the corrected template did not save through the actual editor save path");
                    Check(TemplateValidator.Validate(TemplateJson.Load(repairedPath)).All(d => d.Severity != DiagnosticSeverity.Error)
                        && workspace.LoadLast().Name == invalid.Name,
                        "the corrected template did not save and become the valid remembered working template");
                    TemplateEditor.EnsureValid(TemplateJson.Deserialize(window.CaptureTakeoffTemplate().Json));
                    Check(window.IsVisible, "Capturing the repaired template unexpectedly closed the workspace");
                }
                finally { window.Close(); }
                Check(File.ReadAllBytes(path).SequenceEqual(original), "closing the repaired draft changed its original source");
            });
            Test("opening a dimension-invalid file remembers it for editing without enabling takeoff", () => {
                string path = Path.Combine(directory, "opened-invalid-draft.json");
                byte[] original = System.Text.Encoding.UTF8.GetBytes(TemplateJson.Serialize(FormulaDimensionInvalidTemplate()));
                File.WriteAllBytes(path, original);
                string settings = Path.Combine(directory, "opened-invalid-draft-settings.json");
                var workspace = new AvaWorkspace(settings);
                var window = Window(workspace);
                try
                {
                    Check(Call<bool>(window, "OpenPath", path, false), "the actual Open action rejected a semantic formula error instead of opening a repair draft");
                    Check(Field<TemplateEditor>(window, "editor").FilePath == path
                        && new AvaWorkspace(settings).LastTemplatePath == path,
                        "opening the invalid draft did not persist its editing path");
                    Reject(() => new AvaWorkspace(settings).LoadLast(), "FORMULA_DIMENSION");
                    Check(File.ReadAllBytes(path).SequenceEqual(original), "opening the invalid draft modified its source");
                }
                finally { window.Close(); }
                Check(File.ReadAllBytes(path).SequenceEqual(original), "closing the opened draft modified its source");
            });
            Test("actual clean close and edit-then-revert do not prompt or show false dirty title", () => {
                var window = Window(new AvaWorkspace(Path.Combine(directory, "clean-close.json")));
                int prompts = 0, saves = 0;
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => { prompts++; return MessageBoxResult.Cancel; }));
                Hook(window, "SavePathSelector", (Func<string?>)(() => { saves++; return null; }));
                var name = (TextBox)window.FindName("ProfileName"); string initial = name.Text;
                name.Text = "Changed"; Check(window.Title.EndsWith(" *"), "real edit does not show dirty title");
                name.Text = initial;
                Check(!Field<TemplateEditor>(window, "editor").IsDirty && !window.Title.EndsWith(" *"), "reverted edit has false dirty title");
                bool closed = false; window.Closed += (_, _) => closed = true; window.Show(); window.Close();
                Check(closed && prompts == 0 && saves == 0, "clean Closing handler prompted or saved");
            });
            Test("actual Closing during dispatcher shutdown never prompts or saves", () => {
                Exception? failure = null;
                var thread = new Thread(() => {
                    try
                    {
                        var window = Window(new AvaWorkspace(Path.Combine(directory, "shutdown-settings.json")));
                        int prompts = 0, saves = 0; bool closed = false;
                        Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => { prompts++; return MessageBoxResult.No; }));
                        Hook(window, "SavePathSelector", (Func<string?>)(() => { saves++; return null; }));
                        ((TextBox)window.FindName("ProfileName")).Text = "Dirty at shutdown";
                        window.Closed += (_, _) => closed = true;
                        var dispatcher = window.Dispatcher;
                        dispatcher.ShutdownStarted += (_, _) => window.Close();
                        dispatcher.InvokeShutdown();
                        Check(closed && prompts == 0 && saves == 0, "shutdown Closing showed a pending-save prompt or attempted to save");
                    }
                    catch (Exception ex) { failure = ex; }
                });
                thread.SetApartmentState(ApartmentState.STA); thread.IsBackground = true; thread.Start();
                Check(thread.Join(TimeSpan.FromSeconds(30)), "shutdown test thread did not finish");
                if (failure != null) throw failure;
            });
            Test("actual Closing cancel keeps dirty editor open and discard closes without saving", () => {
                var window = Window(new AvaWorkspace(Path.Combine(directory, "cancel-close.json")));
                int prompts = 0, saves = 0;
                MessageBoxResult answer = MessageBoxResult.Cancel;
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => { prompts++; return answer; }));
                Hook(window, "SavePathSelector", (Func<string?>)(() => { saves++; return null; }));
                ((TextBox)window.FindName("ProfileName")).Text = "Dirty";
                bool closed = false; window.Closed += (_, _) => closed = true; window.Show(); window.Close();
                Check(!closed && window.IsVisible && prompts == 1 && saves == 0, "Cancel did not cancel actual Closing or invoked save");
                answer = MessageBoxResult.No; window.Close();
                Check(closed && prompts == 2 && saves == 0, "discard did not close without saving");
            });
            Test("actual Closing save cancellation and file failure keep document dirty and window open", () => {
                var window = Window(new AvaWorkspace(Path.Combine(directory, "save-close-failure.json")));
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.Yes));
                Hook(window, "DraftPrompt", (Func<int, bool>)(_ => true));
                string? target = null; int errors = 0;
                Hook(window, "SavePathSelector", (Func<string?>)(() => target));
                Hook(window, "ErrorReporter", (Action<Exception>)(_ => errors++));
                ((TextBox)window.FindName("ProfileName")).Text = "Unsaved";
                bool closed = false; window.Closed += (_, _) => closed = true; window.Show(); window.Close();
                Check(!closed && Field<TemplateEditor>(window, "editor").IsDirty && errors == 0, "cancelled Save As allowed close");
                target = Path.Combine(directory, "missing-parent", "cannot-save.json"); window.Close();
                Check(!closed && window.IsVisible && Field<TemplateEditor>(window, "editor").IsDirty && errors == 1, "failed save allowed close or lost dirty state");
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No)); window.Close();
            });
            Test("actual Closing file-write failure preserves existing working path document and reversible baseline", () => {
                string path = Template("locked-working.json", "Original baseline");
                string settings = Path.Combine(directory, "locked-working-settings.json");
                var workspace = new AvaWorkspace(settings); workspace.Remember(path);
                byte[] remembered = File.ReadAllBytes(settings), source = File.ReadAllBytes(path);
                var window = Window(workspace); var editor = Field<TemplateEditor>(window, "editor");
                int prompts = 0, selectors = 0, errors = 0; bool closed = false;
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => { prompts++; return MessageBoxResult.Yes; }));
                Hook(window, "DraftPrompt", (Func<int, bool>)(_ => true));
                Hook(window, "SavePathSelector", (Func<string?>)(() => { selectors++; return null; }));
                Hook(window, "ErrorReporter", (Action<Exception>)(_ => errors++));
                window.Closed += (_, _) => closed = true;
                try
                {
                    ((TextBox)window.FindName("ProfileName")).Text = "Unsaved locked changes";
                    using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) window.Close();
                    Check(!closed && window.IsVisible && prompts == 1 && selectors == 0 && errors == 1, "failed existing-file save closed window or chose a different destination");
                    Check(ReferenceEquals(editor, Field<TemplateEditor>(window, "editor")) && editor.FilePath == path && editor.IsDirty && workspace.LastTemplatePath == path, "failed actual close lost working editor/path/dirty state");
                    Check(File.ReadAllBytes(path).SequenceEqual(source) && File.ReadAllBytes(settings).SequenceEqual(remembered), "failed save modified source or remembered settings");
                    ((TextBox)window.FindName("ProfileName")).Text = "Original baseline";
                    Check(!editor.IsDirty, "file failure advanced the dirty baseline");
                    window.Close(); Check(closed && prompts == 1, "reverted file failure still prompted");
                }
                finally { Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No)); if (!closed) window.Close(); }
            });
            Test("actual Closing successful save persists edit path and next window loads saved content", () => {
                string settings = Path.Combine(directory, "save-close-success.json"), target = Path.Combine(directory, "saved-on-close.json");
                var window = Window(new AvaWorkspace(settings));
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.Yes));
                Hook(window, "DraftPrompt", (Func<int, bool>)(_ => true));
                Hook(window, "SavePathSelector", (Func<string?>)(() => target));
                ((TextBox)window.FindName("ProfileName")).Text = "Saved by actual Closing";
                bool closed = false; window.Closed += (_, _) => closed = true; window.Show(); window.Close();
                Check(closed && TemplateJson.Load(target).Name == "Saved by actual Closing", "Closing did not save real template");
                Check(new AvaWorkspace(settings).LastTemplatePath == target, "successful save did not remember editing path");
                var next = Window(new AvaWorkspace(settings));
                Check(Field<TemplateEditor>(next, "editor").Document.Name == "Saved by actual Closing" && !Field<TemplateEditor>(next, "editor").IsDirty, "saved template not cleanly reopened"); next.Close();
            });
            Test("actual open persists editing path and rejected replacement preserves loaded dirty state", () => {
                var workspace = new AvaWorkspace(Path.Combine(directory, "open-settings.json")); var window = Window(workspace);
                string path = Template("opened.json", "Opened normally"); int prompts = 0, errors = 0;
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => { prompts++; return MessageBoxResult.Cancel; }));
                Hook(window, "ErrorReporter", (Action<Exception>)(_ => errors++));
                Check(Call<bool>(window, "OpenPath", path, false), "actual open failed");
                var editor = Field<TemplateEditor>(window, "editor");
                Check(editor.FilePath == path && !editor.IsDirty && workspace.LastTemplatePath == path, "open did not commit clean editing path");
                ((TextBox)window.FindName("ProfileName")).Text = "Keep dirty changes"; var document = editor.Document;
                string bad = Path.Combine(directory, "open-invalid.json"); File.WriteAllText(bad, "invalid");
                Check(!Call<bool>(window, "OpenPath", bad, false) && errors == 1 && prompts == 0, "bad candidate prompted/discarded before validation");
                string other = Template("other-open.json", "Other");
                Check(!Call<bool>(window, "OpenPath", other, false) && prompts == 1, "cancelled replacement succeeded");
                Check(ReferenceEquals(editor.Document, document) && editor.FilePath == path && editor.IsDirty && workspace.LastTemplatePath == path, "failed/cancelled open changed current state");
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No)); window.Close();
            });
            Test("opening the working file after saving pending edits never loads a stale pre-save snapshot", () => {
                string path = Template("same-open.json", "Before pending save");
                var workspace = new AvaWorkspace(Path.Combine(directory, "same-open-settings.json")); workspace.Remember(path);
                var window = Window(workspace);
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.Yes));
                Hook(window, "DraftPrompt", (Func<int, bool>)(_ => true));
                try
                {
                    ((TextBox)window.FindName("ProfileName")).Text = "Saved before replacement";
                    Check(Call<bool>(window, "OpenPath", path, false), "opening existing working file failed");
                    var editor = Field<TemplateEditor>(window, "editor");
                    Check(editor.Document.Name == TemplateJson.Load(path).Name && editor.Document.Name == "Saved before replacement" && !editor.IsDirty,
                        "Open committed stale pre-save content as clean over newly saved pending edits");
                }
                finally { Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No)); window.Close(); }
            });
            Test("import and export copies never hijack last editing path or silently clean imported changes", () => {
                string settings = Path.Combine(directory, "copy-settings.json"), working = Template("copy-working.json", "Original");
                var workspace = new AvaWorkspace(settings); workspace.Remember(working); var window = Window(workspace);
                string imported = Template("portable.json", "Imported"), exported = Path.Combine(directory, "exported.json");
                var importedDocument = TemplateJson.Load(imported);
                importedDocument.BgkCatalog = new(new("manual", "BIMassist manuell bearbeitet", ""), [new("01-10", "Bearbeitete BGK", "", [new("100", "Bearbeiteter Typ")])]);
                File.WriteAllText(imported, TemplateJson.Serialize(importedDocument));
                byte[] original = File.ReadAllBytes(working), source = File.ReadAllBytes(imported);
                Check(Call<bool>(window, "OpenPath", imported, true), "import failed");
                var editor = Field<TemplateEditor>(window, "editor");
                Check(editor.FilePath == null && editor.IsDirty && workspace.LastTemplatePath == working, "import hijacked working source path or marked copy clean");
                Call<object?>(window, "ExportPath", exported);
                Check(TemplateJson.Load(exported).Name == "Imported" && editor.FilePath == null && editor.IsDirty, "export changed editing state");
                Check(TemplateJson.Load(exported).BgkCatalog.Entries.Single().Types.Single().Description == "Bearbeiteter Typ",
                    "portable export did not include the edited BGK catalog snapshot");
                Check(new AvaWorkspace(settings).LastTemplatePath == working && File.ReadAllBytes(working).SequenceEqual(original) && File.ReadAllBytes(imported).SequenceEqual(source), "copy operation overwrote source or persisted copy path");
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No)); window.Close();
            });
            Test("Save As may replace the active template only after exact confirmation", () => {
                string working = Template("overwrite-active.json", "Working before Save As");
                string settings = Path.Combine(directory, "overwrite-active-settings.json");
                var workspace = new AvaWorkspace(settings); workspace.Remember(working);
                var window = Window(workspace);
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No));
                Hook(window, "DraftPrompt", (Func<int, bool>)(_ => true));
                Hook(window, "SavePathSelector", (Func<string?>)(() => working));
                int prompts = 0;
                Exception? error = null;
                Hook(window, "OverwritePrompt", (Func<string, bool>)(path => { Check(path == working, "Save As confirmed a different target"); prompts++; return true; }));
                Hook(window, "ErrorReporter", (Action<Exception>)(ex => error = ex));
                try
                {
                    ((TextBox)window.FindName("ProfileName")).Text = "Saved over active template";
                    Check(Call<bool>(window, "Save", true) && prompts == 1 && error == null,
                        "Save As blocked the active template instead of requiring exact overwrite confirmation");
                    Check(TemplateJson.Load(working).Name == "Saved over active template" && !Field<TemplateEditor>(window, "editor").IsDirty,
                        "Confirmed Save As did not replace the active template and advance its clean baseline");
                    Check(workspace.LastTemplatePath == working, "Save As changed the active path when replacing the same template");
                }
                finally { window.Close(); }
            });
            Test("Save As and portable export require fresh consent to replace exact files", () => {
                string working = Template("overwrite-working.json", "Working");
                string target = Template("overwrite-target.json", "Previous");
                string copy = Template("overwrite-copy.json", "Previous copy");
                var workspace = new AvaWorkspace(Path.Combine(directory, "overwrite-settings.json")); workspace.Remember(working);
                var window = Window(workspace);
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No));
                Hook(window, "DraftPrompt", (Func<int, bool>)(_ => true));
                Hook(window, "SavePathSelector", (Func<string?>)(() => target));
                Exception? error = null;
                var concurrent = TemplateJson.Serialize(new AvaTemplate { Name = "Changed during confirmation" });
                Hook(window, "ErrorReporter", (Action<Exception>)(ex => error = ex));
                try
                {
                    int prompts = 0;
                    string expected = target;
                    bool confirm = false, changeDuringPrompt = false;
                    var overwrite = window.GetType().GetProperty("OverwritePrompt", BindingFlags.Instance | BindingFlags.NonPublic);
                    Check(overwrite != null, "Save As and portable export have no separate checked overwrite prompt");
                    overwrite!.SetValue(window, (Func<string, bool>)(path => {
                        Check(path == expected, "Overwrite did not identify exact target");
                        prompts++;
                        if (changeDuringPrompt) File.WriteAllText(path, concurrent);
                        return confirm;
                    }));
                    ((TextBox)window.FindName("ProfileName")).Text = "Edited";
                    Check(!Call<bool>(window, "Save", true) && prompts == 1 && error == null && TemplateJson.Load(target).Name == "Previous",
                        "Declined Save As touched file or reported failure");
                    Check(Field<TemplateEditor>(window, "editor").IsDirty && workspace.LastTemplatePath == working, "Decline updated editing state");
                    confirm = true; changeDuringPrompt = true;
                    Check(!Call<bool>(window, "Save", true) && error is IOException && File.ReadAllText(target) == concurrent,
                        "Stale Save As overwrote a changed destination or hid its failure");
                    error = null; changeDuringPrompt = false;
                    Check(Call<bool>(window, "Save", true) && prompts == 3 && error == null && TemplateJson.Load(target).Name == "Edited",
                        "Confirmed Save As did not persist edited JSON");
                    Check(workspace.LastTemplatePath == target && !Field<TemplateEditor>(window, "editor").IsDirty && TemplateJson.Load(working).Name == "Working",
                        "Save As did not update only the new working path");
                    ((TextBox)window.FindName("ProfileName")).Text = "Copy edit";
                    expected = copy; confirm = false;
                    Call<object?>(window, "ExportPath", copy);
                    Check(prompts == 4 && TemplateJson.Load(copy).Name == "Previous copy", "Declined export changed existing copy");
                    confirm = true;
                    Call<object?>(window, "ExportPath", copy);
                    Check(prompts == 5 && TemplateJson.Load(copy).Name == "Copy edit" && TemplateJson.Load(target).Name == "Edited" &&
                        workspace.LastTemplatePath == target && Field<TemplateEditor>(window, "editor").IsDirty, "Consent did not save only the portable copy");
                    Reject(() => Call<object?>(window, "ExportPath", target));
                    Check(prompts == 5, "Export prompted for the working template");
                    Check(Call<bool>(window, "Save", false) && prompts == 5 && TemplateJson.Load(target).Name == "Copy edit",
                        "Normal Save did not perform the intentional working-file update");
                }
                finally { window.Close(); }
            });
            foreach (string change in new[] { "different template", "same template bytes changed", "deleted", "during draft confirmation", "after successful save" })
            Test("ordinary Save refuses a working file changed since its read or successful save: " + change, () => {
                string path = Template("conflict-working-" + Guid.NewGuid().ToString("N") + ".json", "Opened");
                var workspace = new AvaWorkspace(Path.Combine(directory, "conflict-settings-" + Guid.NewGuid().ToString("N") + ".json"));
                if (change != "different template") workspace.Remember(path);
                var window = Window(workspace);
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No));
                var errors = new List<Exception>();
                Hook(window, "ErrorReporter", (Action<Exception>)errors.Add);
                int draftPrompts = 0;
                byte[]? external = null;
                void ChangeFile()
                {
                    if (change == "deleted") { File.Delete(path); return; }
                    if (change == "same template bytes changed") File.AppendAllText(path, "\n ");
                    else File.WriteAllText(path, TemplateJson.Serialize(new AvaTemplate { Name = "Coworker" }));
                    external = File.ReadAllBytes(path);
                }
                Hook(window, "DraftPrompt", (Func<int, bool>)(_ => {
                    draftPrompts++;
                    if (change == "during draft confirmation") ChangeFile();
                    return true;
                }));
                Hook(window, "OverwritePrompt", (Func<string, bool>)(_ => throw new Exception("Ordinary Save offered to overwrite a conflict")));
                try
                {
                    if (change == "different template") Check(Call<bool>(window, "OpenPath", path, false), "Manual open failed");
                    var name = (TextBox)window.FindName("ProfileName");
                    if (change == "after successful save")
                    {
                        name.Text = "Saved first edit";
                        Check(Call<bool>(window, "Save", false), "Initial ordinary Save failed: " + string.Join("; ", errors));
                        name.Text = "Saved second edit";
                        Check(Call<bool>(window, "Save", false) && TemplateJson.Load(path).Name == name.Text,
                            "Second ordinary Save did not use the first save as its baseline");
                    }
                    var editor = Field<TemplateEditor>(window, "editor");
                    name.Text = "Unsaved local edit";
                    if (change != "during draft confirmation") ChangeFile();
                    draftPrompts = 0;
                    Check(!Call<bool>(window, "Save", false), "Ordinary Save silently replaced a changed working file");
                    Check(draftPrompts == (change == "during draft confirmation" ? 1 : 0), "Conflict was not checked before draft confirmation");
                    Check(errors.Count == 1 && errors[0].Message.Contains("Speichern unter", StringComparison.Ordinal)
                        && errors[0].Message.Contains("neu öffnen", StringComparison.Ordinal), "Conflict did not explain how to keep both versions");
                    Check(ReferenceEquals(Field<TemplateEditor>(window, "editor"), editor) && editor.FilePath == path
                        && editor.IsDirty && editor.Document.Name == name.Text && workspace.LastTemplatePath == path,
                        "Conflict changed the editor, working path, or dirty state");
                    Check(external == null ? !File.Exists(path) : external.SequenceEqual(File.ReadAllBytes(path)), "Conflict changed the disk version");
                    if (change == "different template")
                    {
                        var copy = Template("conflict-copy.json", "Previous copy");
                        Hook(window, "SavePathSelector", (Func<string?>)(() => copy));
                        int replacements = 0;
                        Hook(window, "OverwritePrompt", (Func<string, bool>)(target => { Check(target == copy, "Wrong Save As target"); return ++replacements == 2; }));
                        Check(!Call<bool>(window, "Save", true) && editor.IsDirty && TemplateJson.Load(copy).Name == "Previous copy", "Declined conflict Save As changed the copy");
                        Check(Call<bool>(window, "Save", true) && TemplateJson.Load(copy).Name == name.Text
                            && external!.SequenceEqual(File.ReadAllBytes(path)), "Confirmed conflict Save As did not preserve both versions");
                    }
                }
                finally { window.Close(); }
            });
            Test("path-only template writers cannot replace a file or create configured settings", () => {
                var editor = new TemplateEditor();
                string path = Template("path-only-existing.json", "Existing template");
                var before = File.ReadAllBytes(path);
                Action<string>[] writers = [target => TemplateJson.Save(target, editor.Document), editor.SaveAs, editor.Export];
                foreach (var write in writers)
                {
                    try { write(path); throw new Exception("A path-only writer replaced an existing file without consent"); }
                    catch (IOException) { }
                    Check(File.ReadAllBytes(path).SequenceEqual(before), "A path-only writer modified the existing file");
                    foreach (string key in new[] { "BIMASSIST_AVA_WORKSPACE_SETTINGS", "BIMASSIST_AVA_PARAMETER_CHOICES" })
                    {
                        string reserved = Path.Combine(directory, key + ".json");
                        string? prior = Environment.GetEnvironmentVariable(key);
                        try
                        {
                            Environment.SetEnvironmentVariable(key, reserved);
                            Reject(() => write(reserved));
                            Check(!File.Exists(reserved), "A path-only writer created a reserved settings file");
                        }
                        finally { Environment.SetEnvironmentVariable(key, prior); }
                    }
                }
            });
            Test("template Save, Save As and portable export reject a wrong JSON file before any overwrite prompt", () => {
                string working = Template("wrong-file-working.json", "Working");
                string other = Path.Combine(directory, "wrong-file-other.json");
                const string wrong = "{\"LastTemplatePath\":\"Some other workspace\"}";
                File.WriteAllText(other, wrong);
                var workspace = new AvaWorkspace(Path.Combine(directory, "wrong-file-settings.json")); workspace.Remember(working);
                var window = Window(workspace);
                var errors = new List<Exception>(); int overwritePrompts = 0;
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No));
                Hook(window, "DraftPrompt", (Func<int, bool>)(_ => true));
                Hook(window, "SavePathSelector", (Func<string?>)(() => other));
                Hook(window, "OverwritePrompt", (Func<string, bool>)(_ => { overwritePrompts++; return true; }));
                Hook(window, "ErrorReporter", (Action<Exception>)(errors.Add));
                try
                {
                    ((TextBox)window.FindName("ProfileName")).Text = "Not on disk";
                    File.WriteAllText(working, wrong);
                    Check(!Call<bool>(window, "Save", false), "Save replaced a non-template now at the active path");
                    Check(!Call<bool>(window, "Save", true), "Save As replaced a non-template");
                    Reject(() => Call<object?>(window, "ExportPath", other));
                    Check(overwritePrompts == 0 && errors.Count == 2 && errors[0] is IOException && errors[1] is InvalidDataException,
                        "Wrong files should be rejected before requesting consent");
                    Check(File.ReadAllText(working) == wrong && File.ReadAllText(other) == wrong, "A wrong file was changed");
                    Check(Field<TemplateEditor>(window, "editor").IsDirty && workspace.LastTemplatePath == working,
                        "Failed save advanced the baseline or changed the workspace");
                }
                finally { window.Close(); }
            });
            // Opt-in: use only an explicitly supplied disposable local/mapped/loopback test root.
            if (Environment.GetEnvironmentVariable("BIMASSIST_AVA_TEMPLATE_SAVE_TEST_ROOT") is { Length: > 0 } testRoot)
            Test("Save, Save As and portable export publish correct files on the supplied filesystem", () => {
                string targetDir = Path.Combine(testRoot, "bimassist-template-test-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(targetDir);
                try
                {
                    string working = Path.Combine(targetDir, "working.json"), target = Path.Combine(targetDir, "save-as.json"),
                        copy = Path.Combine(targetDir, "copy.json");
                    var workspace = new AvaWorkspace(Path.Combine(directory, "filesystem-settings.json"));
                    var window = Window(workspace);
                    string selected = working; int prompts = 0;
                    var errors = new List<Exception>();
                    Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No));
                    Hook(window, "DraftPrompt", (Func<int, bool>)(_ => true));
                    Hook(window, "SavePathSelector", (Func<string?>)(() => selected));
                    Hook(window, "OverwritePrompt", (Func<string, bool>)(path => { Check(path == selected, "Wrong replace target"); prompts++; return true; }));
                    Hook(window, "ErrorReporter", (Action<Exception>)(errors.Add));
                    try
                    {
                        var name = (TextBox)window.FindName("ProfileName");
                        name.Text = "New file";
                        Check(Call<bool>(window, "Save", false), "New template: " + string.Join("; ", errors));
                        name.Text = "Existing active file";
                        Check(Call<bool>(window, "Save", false) && TemplateJson.Load(working).Name == name.Text && prompts == 0,
                            "Active Save: " + string.Join("; ", errors));
                        File.Copy(working, target); File.Copy(working, copy);
                        selected = target; name.Text = "Save As";
                        Check(Call<bool>(window, "Save", true) && TemplateJson.Load(target).Name == name.Text && prompts == 1,
                            "Confirmed Save As: " + string.Join("; ", errors));
                        selected = copy; name.Text = "Portable copy";
                        Call<object?>(window, "ExportPath", copy);
                        Check(TemplateJson.Load(copy).Name == name.Text && prompts == 2 && TemplateJson.Load(working).Name == "Existing active file"
                            && workspace.LastTemplatePath == target && Field<TemplateEditor>(window, "editor").IsDirty
                            && Directory.GetFiles(targetDir).Length == 3, "Portable export changed editor state or left temporary files");
                        if (Environment.GetEnvironmentVariable("BIMASSIST_AVA_TEMPLATE_SAVE_TEST_LOCAL_ROOT") is { Length: > 0 } localRoot)
                        {
                            string physicalDir = Path.Combine(localRoot, Path.GetFileName(targetDir));
                            Check(!string.Equals(physicalDir, targetDir, StringComparison.OrdinalIgnoreCase)
                                && File.ReadAllBytes(Path.Combine(physicalDir, "working.json")).SequenceEqual(File.ReadAllBytes(working)),
                                "The opt-in roots must give distinct names for the same test directory");
                            foreach (string file in new[] { "working.json", "absent-settings.json" })
                            foreach (var (selectedRoot, protectedRoot) in new[] { (targetDir, physicalDir), (physicalDir, targetDir) })
                            {
                                var chosen = Path.Combine(selectedRoot, file);
                                var protectedPath = Path.Combine(protectedRoot, file);
                                Reject(() => AvaTemplateDestination.Choose(chosen, new AvaTemplate(), [protectedPath],
                                    _ => throw new Exception("A protected alias was offered for replacement")));
                            }
                            Check(!File.Exists(Path.Combine(physicalDir, "absent-settings.json")), "An absent protected alias was created");
                        }
                    }
                    finally { window.Close(); }
                }
                finally { Directory.Delete(targetDir, true); }
            });
            Test("failed Save As preserves working path baseline and last successful path", () => {
                string working = Template("failed-save-working.json", "Before"); var workspace = new AvaWorkspace(Path.Combine(directory, "failed-save-settings.json")); workspace.Remember(working);
                var window = Window(workspace); int errors = 0;
                Hook(window, "ErrorReporter", (Action<Exception>)(_ => errors++)); Hook(window, "DraftPrompt", (Func<int, bool>)(_ => true));
                Hook(window, "SavePathSelector", (Func<string?>)(() => Path.Combine(directory, "not-created", "failure.json")));
                ((TextBox)window.FindName("ProfileName")).Text = "After";
                Check(!Call<bool>(window, "Save", true), "invalid Save As succeeded");
                var editor = Field<TemplateEditor>(window, "editor");
                Check(errors == 1 && editor.IsDirty && editor.FilePath == working && workspace.LastTemplatePath == working && TemplateJson.Load(working).Name == "Before", "failed Save As lost baseline or overwrote working file");
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No)); window.Close();
            });
            Test("refused draft and invalid document both cancel actual Closing without writing", () => {
                var window = Window(new AvaWorkspace(Path.Combine(directory, "refused-draft-settings.json"))); int errors = 0, saves = 0;
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.Yes)); Hook(window, "DraftPrompt", (Func<int, bool>)(_ => false));
                Hook(window, "SavePathSelector", (Func<string?>)(() => { saves++; return Path.Combine(directory, "must-not-exist.json"); }));
                Hook(window, "ErrorReporter", (Action<Exception>)(_ => errors++));
                ((TextBox)window.FindName("ProfileName")).Text = "Draft"; bool closed = false; window.Closed += (_, _) => closed = true;
                window.Show(); window.Close(); Check(!closed && saves == 0 && errors == 0, "refused draft allowed close or wrote file");
                Field<TemplateEditor>(window, "editor").Document.Mappings.Add(new MappingRule { BgkKey = "missing" });
                window.Close(); Check(!closed && saves == 0 && errors == 1, "invalid document allowed close or invoked Save As");
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No)); window.Close();
            });
            Test("settings persistence failure cancels actual Closing without advancing editor baseline", () => {
                string settings = Path.Combine(directory, "locked-close-settings.json"), working = Template("locked-close-working.json", "Before");
                var workspace = new AvaWorkspace(settings); workspace.Remember(working); var window = Window(workspace);
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.Yes)); Hook(window, "DraftPrompt", (Func<int, bool>)(_ => true));
                int errors = 0; Hook(window, "ErrorReporter", (Action<Exception>)(_ => errors++));
                ((TextBox)window.FindName("ProfileName")).Text = "Pending persistence"; bool closed = false; window.Closed += (_, _) => closed = true;
                window.Show();
                using (var locked = new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    window.Close();
                    Check(!closed && errors == 1 && Field<TemplateEditor>(window, "editor").IsDirty, "failed settings save lost pending baseline or closed editor");
                }
                window.Close(); Check(closed && new AvaWorkspace(settings).LoadLast().Name == "Pending persistence", "retry did not complete persistence and close");
            });
            Test("workspace settings path cannot overwrite template source", () => {
                string path = Template("settings-collision.json", "Never overwrite source"); byte[] original = File.ReadAllBytes(path);
                var workspace = new AvaWorkspace(path);
                Reject(() => workspace.Remember(path));
                Check(File.ReadAllBytes(path).SequenceEqual(original), "Remember overwrote source with settings");
            });
            Test("Save As and JSON export cannot overwrite workspace settings", () => {
                string working = Template("reserved-working.json", "Keep working");
                string settings = Path.Combine(directory, "reserved-settings.json");
                var workspace = new AvaWorkspace(settings); workspace.Remember(working);
                byte[] original = File.ReadAllBytes(settings);
                var window = Window(workspace); int errors = 0;
                Hook(window, "ErrorReporter", (Action<Exception>)(_ => errors++));
                Hook(window, "DraftPrompt", (Func<int, bool>)(_ => true));
                Hook(window, "SavePathSelector", (Func<string?>)(() => settings));
                Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No));
                try
                {
                    ((TextBox)window.FindName("ProfileName")).Text = "Still dirty";
                    Check(!Call<bool>(window, "Save", true) && errors == 1, "Save As accepted reserved settings destination");
                    Check(File.ReadAllBytes(settings).SequenceEqual(original), "failed Save As overwrote workspace settings before rejecting path");
                    var editor = Field<TemplateEditor>(window, "editor");
                    Check(editor.IsDirty && editor.FilePath == working && workspace.LastTemplatePath == working, "rejected save changed editing baseline or path");
                    Reject(() => Call<object?>(window, "ExportPath", settings));
                    Check(File.ReadAllBytes(settings).SequenceEqual(original), "JSON export overwrote workspace settings");
                }
                finally { window.Close(); }
            });
            Test("every JSON and catalog dialog has explicit selectable type plus All Files and safe flags", () => {
                Type? type = typeof(AvaTemplateWindow).Assembly.GetType("BIMassist.Ava.Views.AvaFileDialogs");
                Check(type != null && type.IsPublic, "Missing shared public AVA file-dialog factory");
                foreach (bool import in new[] { false, true })
                {
                    var open = (Microsoft.Win32.OpenFileDialog)type!.GetMethod("OpenTemplate")!.Invoke(null, null)!;
                    CheckOpen(open, ".json");
                }
                foreach (var pair in new[] { ("lv", ".x82"), ("parameters", ".txt") })
                    CheckOpen((Microsoft.Win32.OpenFileDialog)type!.GetMethod("OpenCatalog")!.Invoke(null, new object[] { pair.Item1 })!, pair.Item2);
                try
                {
                    _ = type!.GetMethod("OpenCatalog")!.Invoke(null, new object[] { "bgk" });
                    throw new Exception("BGK XML import is still exposed by the file-dialog factory");
                }
                catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException) { }
                foreach (string title in new[] { "Speichern", "Speichern unter", "JSON exportieren" })
                {
                    var save = (Microsoft.Win32.SaveFileDialog)type!.GetMethod("SaveTemplate")!.Invoke(null, new object?[] { title, null })!;
                    CheckFilter(save.Filter, ".json");
                    Check(save.Title == title && save.FilterIndex == 1 && "." + save.DefaultExt.TrimStart('.') == ".json" && save.AddExtension &&
                        !save.OverwritePrompt && !save.CheckFileExists && !save.CreateTestFile && !save.CreatePrompt && save.CheckPathExists, "unsafe JSON save/export dialog flags");
                }
                var named = (Microsoft.Win32.SaveFileDialog)type!.GetMethod("SaveTemplate")!.Invoke(null, new object?[] { "Save", Path.Combine(directory, "current.json") })!;
                Check(named.FileName == "current.json", "Save As default lost editing filename");
            });
            Test("editor notice explains the template used by register 8", () => {
                var window = Window(new AvaWorkspace(Path.Combine(directory, "notice-settings.json")));
                var text = string.Join(" ", ((DockPanel)window.Content).Children.OfType<TextBlock>().Select(b => b.Text));
                Check(text.Contains("Mengenermittlung") && text.Contains("aktuellen Bearbeitungsstand") && text.Contains("nicht gespeichert")
                    && !text.Contains("Zur Mengenermittlung"), "Editor notice must explain the snapshot and avoid retired navigation.");
                window.Close();
            });
            Test("parameterless editor supports isolated default-workspace path without real user settings", () => {
                var defaultPath = typeof(AvaWorkspace).GetProperty("DefaultSettingsPath", BindingFlags.Static | BindingFlags.NonPublic);
                Check(defaultPath != null, "Missing isolated default-workspace path strategy for legacy parameterless UI tests");
                const string variable = "BIMASSIST_AVA_WORKSPACE_SETTINGS"; string? previous = Environment.GetEnvironmentVariable(variable);
                try
                {
                    string isolated = Path.Combine(directory, "isolated-default-settings.json"); Environment.SetEnvironmentVariable(variable, isolated);
                    Check((string?)defaultPath!.GetValue(null) == isolated, "default workspace ignores explicit settings override");
                    string path = Template("parameterless.json", "Parameterless reopened"); new AvaWorkspace().Remember(path);
                    var window = new AvaTemplateWindow(); window.Show();
                    Check(Field<TemplateEditor>(window, "editor").Document.Name == "Parameterless reopened", "parameterless window did not use isolated default workspace on Loaded"); window.Close();
                    Environment.SetEnvironmentVariable(variable, null);
                    Check((string?)defaultPath.GetValue(null) == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BIMassist", "ava-workspace.json"), "default settings no longer live under LocalApplicationData/BIMassist");
                }
                finally { Environment.SetEnvironmentVariable(variable, previous); }
            });
        }
        finally { Directory.Delete(directory, true); }
        Console.WriteLine($"AvaWorkspaceTests: {passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }
    private static string RunChild(string settings, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["BIMASSIST_AVA_WORKSPACE_SETTINGS"] = settings;
        using var process = Process.Start(start) ?? throw new Exception("Failed to start workspace child process");
        if (!process.WaitForExit(30000)) { process.Kill(true); throw new Exception("Workspace child process timed out"); }
        string output = process.StandardOutput.ReadToEnd(), errors = process.StandardError.ReadToEnd();
        Check(process.ExitCode == 0, "Workspace child process failed: " + output + errors);
        return output;
    }
    private static string Settings => Path.Combine(directory, "settings", "workspace.json");
    private static void TestModelessClose()
    {
        var path = Template("navigate.json", "Remembered for navigation");
        var workspace = new AvaWorkspace(Path.Combine(directory, "navigate-settings.json"));
        workspace.Remember(path);
        var window = new AvaTemplateWindow(workspace);

        var prompt = MessageBoxResult.Cancel;
        var errors = 0;
        Hook(window, "DraftPrompt", (Func<int, bool>)(_ => true));
        Hook(window, "ErrorReporter", (Action<Exception>)(_ => errors++));

        var prompts = 0;
        Hook(window, "PendingPrompt", (Func<MessageBoxResult>)(() => { prompts++; return prompt; }));
        var closed = false;
        window.Closed += (_, _) => closed = true;
        var host = new Window { Title = "Revit main window test double" };
        host.Show();
        try
        {
            var handle = new WindowInteropHelper(host).Handle;
            // If a regression opens a modal dialog, unwind its nested dispatcher instead
            // of hanging this isolated test desktop.
            var unexpectedlyModal = false;
            var unwind = window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                unexpectedlyModal = true;
                window.Close();
            }));
            BIMassist.Views.WpfOwner.ShowModeless(window, new Autodesk.Revit.UI.UIApplication { MainWindowHandle = handle });
            unwind.Abort();
            Check(!unexpectedlyModal && window.IsVisible && new WindowInteropHelper(window).Owner == handle && IsWindowEnabled(handle),
                "Real WPF modeless ownership must leave the native Revit parent enabled for input.");
            var name = (TextBox)window.FindName("ProfileName");
            Check(name.Text == "Remembered for navigation", "Modeless editor must load the remembered file.");
            name.Text = "Saved by closing";
            window.ShowQuantityTab();
            var snapshot = window.CaptureTakeoffTemplate();
            Check(window.IsVisible && prompts == 0 && snapshot.IsDirty && snapshot.Path == path
                && TemplateJson.Deserialize(snapshot.Json).Name == "Saved by closing" && TemplateJson.Load(path).Name == "Remembered for navigation",
                "Mengenermittlung must capture the live edits without saving or closing.");
            window.Close();
            Check(window.IsVisible && prompts == 1 && name.Text == "Saved by closing",
                "Cancel must preserve the open editor and its edits.");
            prompt = MessageBoxResult.Yes;
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                window.Close();
                Check(window.IsVisible && errors == 1, "A failed save must keep the same editor open.");
            }
            window.Close();
            Check(closed && TemplateJson.Load(path).Name == "Saved by closing",
                "Ordinary close must finish after saving to the remembered file.");
            Check(prompts == 3, "One request per close attempt; no duplicate prompt.");
        }
        finally
        {
            if (!closed) { prompt = MessageBoxResult.No; window.Close(); }
            host.Close();
        }

        var ordinary = Window(workspace);

        Hook(ordinary, "PendingPrompt", (Func<MessageBoxResult>)(() => prompt));
        ((TextBox)ordinary.FindName("ProfileName")).Text = "Discard only";
        prompt = MessageBoxResult.Cancel;
        ordinary.Close();
        Check(ordinary.IsVisible, "Cancel must leave the second editor open.");
        prompt = MessageBoxResult.No;
        ordinary.Close();
        Check(!ordinary.IsVisible && TemplateJson.Load(path).Name == "Saved by closing",
            "An ordinary Close after cancellation can discard edits without saving.");

        var shutdown = Window(workspace);
        var shutdownPrompts = 0;
        Hook(shutdown, "PendingPrompt", (Func<MessageBoxResult>)(() => { shutdownPrompts++; return MessageBoxResult.Cancel; }));
        ((TextBox)shutdown.FindName("ProfileName")).Text = "Do not save during host shutdown";
        try
        {
            shutdown.Close();
            Check(shutdown.IsVisible, "Closing may be cancelled before shutdown.");
            Call<object?>(shutdown, "CloseForShutdown");
        }
        finally
        {
            if (shutdown.IsVisible) { Hook(shutdown, "PendingPrompt", (Func<MessageBoxResult>)(() => MessageBoxResult.No)); shutdown.Close(); }
        }
        Check(!shutdown.IsVisible && shutdownPrompts == 1 && TemplateJson.Load(path).Name == "Saved by closing",
            "Dedicated host shutdown must close the dirty editor without prompting or writing.");

        var shuttingDuringPrompt = Window(workspace);
        ((TextBox)shuttingDuringPrompt.FindName("ProfileName")).Text = "Shutdown during pending decision";
        Hook(shuttingDuringPrompt, "PendingPrompt", (Func<MessageBoxResult>)(() =>
        {
            Call<object?>(shuttingDuringPrompt, "CloseForShutdown");
            return MessageBoxResult.Yes;
        }));
        shuttingDuringPrompt.Close();
        Check(!shuttingDuringPrompt.IsVisible && TemplateJson.Load(path).Name == "Saved by closing",
            "Shutdown while a close prompt is open must not close recursively or save after the prompt returns.");
    }

    private static string Template(string file, string name)
    {
        string path = Path.Combine(directory, file); TemplateJson.Save(path, new AvaTemplate { Name = name, ReviewScope = "Alle Bauteile" }); return path;
    }
    private static AvaTemplate FormulaDimensionInvalidTemplate()
    {
        var template = new AvaTemplate { Name = "Formula-dimension repair draft", ReviewScope = "Alle Bauteile" };
        template.BgkCatalog.Entries.Add(new("44-40", "Flansche", "", [new("110", "Losflansch")]));
        template.LvCatalog.Entries.Add(new("lv-area", "boq", ["01"], "01", "Fläche", "", "m²"));
        template.Mappings.Add(new MappingRule
        {
            BgkKey = "44-40", TypeNumber = "110",
            Positions = [new MappingPosition
            {
                LvItemId = "lv-area",
                Quantity = new QuantitySource
                {
                    Kind = QuantityKind.Formula, Source = null, Unit = "m²", Expression = "V / 0.115",
                    Variables = [new FormulaVariable
                    {
                        Name = "V", Unit = "m³", Source = new ParameterSource
                        {
                            Kind = ParameterKind.ByName, Name = "Volumen", Spec = "VOLUME", Scope = ParameterScope.Instance
                        }
                    }]
                }
            }]
        });
        return template;
    }
    private static Button FindButton(DependencyObject root, string caption)
    {
        if (root is Button button && string.Equals(button.Content?.ToString(), caption, StringComparison.Ordinal)) return button;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindButton(child, caption) is { } found) return found;
        throw new InvalidOperationException("Button not found: " + caption);
    }
    private static void Test(string name, Action action)
    {
        try { action(); passed++; Console.WriteLine("PASS " + name); }
        catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.GetBaseException().Message); }
    }
    private static AvaTemplateWindow Window(AvaWorkspace workspace)
    {
        var constructor = typeof(AvaTemplateWindow).GetConstructor(new[] { typeof(AvaWorkspace) });
        Check(constructor != null, "Missing injectable workspace constructor on actual AVA editor");
        var window = (AvaTemplateWindow)constructor!.Invoke(new object[] { workspace });
        window.Show(); // Exercise real Loaded and Closing on a shown WPF window.
        return window;
    }
    private static T Field<T>(object value, string name) => (T)value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(value)!;
    private static void Hook(object target, string name, object callback)
    {
        var property = target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Check(property != null, "Missing injectable actual-window interaction: " + name); property!.SetValue(target, callback);
    }
    private static T Call<T>(object target, string name, params object[] args)
    {
        var method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Check(method != null, "Missing actual-window file operation: " + name);
        try { return (T)method!.Invoke(target, args)!; }
        catch (TargetInvocationException ex) { throw ex.InnerException!; }
    }
    private static void CheckOpen(Microsoft.Win32.OpenFileDialog dialog, string extension)
    {
        CheckFilter(dialog.Filter, extension);
        // WPF normalizes a configured '.json' DefaultExt to 'json' when read back.
        Check("." + dialog.DefaultExt.TrimStart('.') == extension && dialog.AddExtension && dialog.CheckFileExists && dialog.CheckPathExists && !dialog.Multiselect && dialog.FilterIndex == 1, $"unsafe single-open dialog flags: expected {extension}, actual DefaultExt={dialog.DefaultExt}, AddExtension={dialog.AddExtension}, CheckFileExists={dialog.CheckFileExists}, CheckPathExists={dialog.CheckPathExists}, Multiselect={dialog.Multiselect}, FilterIndex={dialog.FilterIndex}");
    }
    private static void CheckFilter(string filter, string extension)
    {
        string[] parts = filter.Split('|');
        Check(parts.Length == 4 && parts[0].Contains("*" + extension, StringComparison.Ordinal) && parts[1] == "*" + extension && parts[3] == "*.*", "only the supported file type and All Files must be separate selectable filters: " + filter);
    }
    private static void Reject(Action action, string? message = null)
    {
        try { action(); }
        catch (InvalidDataException ex) { Check(message == null || ex.Message.Contains(message), "Non-actionable error: " + ex.Message); return; }
        throw new Exception("Expected InvalidDataException");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
