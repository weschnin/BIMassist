internal static class ExportConsentWiringTests
{
    public static void Run(Action<string, Action> test)
    {
        test("GAEB exports and Excel use a noncreating picker and the same explicit overwrite consent", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "Commands/AvaX31ReviewCommand.cs"))) root = root.Parent;
            var source = File.ReadAllText(Path.Combine(root!.FullName, "Commands/AvaX31ReviewCommand.cs"));
            var start = source.IndexOf("private void ExportMeasuredX31(", StringComparison.Ordinal);
            var end = source.IndexOf("private bool ClearPreviousTemporaryIsolation(", start, StringComparison.Ordinal);
            var exports = source[start..end];
            Check(!exports.Contains("new FileSaveDialog("), "Native Revit save picker can leave a placeholder before protection/validation checks");
            Check(exports.Contains("CheckFileExists = false") && exports.Contains("CreateTestFile = false")
                && exports.Contains("CreatePrompt = false") && exports.Contains("OverwritePrompt = false"),
                "Pickers must accept a new name without creating a placeholder");
            Check(exports.Contains("AvaExportDestination.Choose(") && exports.Contains("DefaultButton = TaskDialogResult.No")
                && System.Text.RegularExpressions.Regex.IsMatch(exports, @"dialog\.Show\(\)\s*(==|!=)\s*TaskDialogResult\.Yes"),
                "Existing output needs an explicit Yes with default No");
            foreach (var (method, write) in new[] { ("ExportMeasuredX31", "SaveX31("),
                ("ExportMeasuredX82", "SaveX82("), ("ExportConfiguredExcel", "destination.SavePrepared(") })
            {
                var methodStart = exports.IndexOf("private void " + method + "(", StringComparison.Ordinal);
                var next = exports.IndexOf("\n        private ", methodStart + 1, StringComparison.Ordinal);
                var body = next < 0 ? exports[methodStart..] : exports[methodStart..next];
                var picker = body.IndexOf("ShowDialog() != true", StringComparison.Ordinal);
                var consent = body.IndexOf("ChooseExportDestination(", StringComparison.Ordinal);
                var cancelled = body.IndexOf("destination == null", StringComparison.Ordinal);
                var save = body.IndexOf(write, StringComparison.Ordinal);
                Check(picker >= 0 && consent > picker && cancelled > consent && save > cancelled,
                    method + " must neither request consent on picker cancellation nor write after declined overwrite");
                if (method == "ExportMeasuredX82")
                {
                    var choice = body.IndexOf("PromptX82Quantities()", StringComparison.Ordinal);
                    var makePicker = body.IndexOf("CreateExportPicker(", StringComparison.Ordinal);
                    Check(choice >= 0 && makePicker > choice && body[choice..makePicker].Contains("return;"),
                        "Cancelling the quantity choice must return before creating the destination picker");
                    Check(body[save..].Split(';')[0].Contains("includeQuantities"),
                        "Measured X82 must pass the chosen mode to the actual save");
                }
                if (method != "ExportConfiguredExcel")
                    Check(System.Text.RegularExpressions.Regex.IsMatch(body[save..].Split(';')[0], @",\s*destination\s*[,)]"),
                        method + " must publish with the checked consent");
            }
            Check(exports.Contains("sources:", StringComparison.Ordinal) && exports.Contains("sourceLv, editorSource.Stamp", StringComparison.Ordinal)
                && exports.Contains("editorSource?.KnownPath", StringComparison.Ordinal),
                "All formats must receive the saved-run and live editor stamps plus the known editor-source path.");
            foreach (var token in new[] { "document.PathName", "quantityRun?.ProjectPath", "workspace.LastTemplatePath",
                "AvaWorkspace.DefaultSettingsPath", "AvaExportDestination.UserSettingsPaths()", "sourceLv" })
                Check(exports.Contains(token), "Protected export path missing: " + token);
        });
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
