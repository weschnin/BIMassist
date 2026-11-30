internal static class ExportConsentWiringTests
{
    public static void Run(Action<string, Action> test)
    {
        test("GAEB exports accept new file names and never request overwrite consent; Excel retains explicit consent", () =>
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
                && exports.Contains("dialog.Show() == TaskDialogResult.Yes"), "Existing output needs an explicit Yes with default No");
            foreach (var method in new[] { "ExportMeasuredX31", "ExportMeasuredX82" })
            {
                var methodStart = exports.IndexOf("private void " + method + "(", StringComparison.Ordinal);
                var next = exports.IndexOf("\n        private ", methodStart + 1, StringComparison.Ordinal);
                var body = next < 0 ? exports[methodStart..] : exports[methodStart..next];
                Check(!body.Contains("ChooseExportDestination(") && body.Contains("ChooseNewGaebDestination("),
                    method + " must use the new-file-only policy");
                Check(body.IndexOf("ShowDialog() != true", StringComparison.Ordinal) >= 0
                    && body.IndexOf("ShowDialog() != true", StringComparison.Ordinal) < body.IndexOf("ChooseNewGaebDestination(", StringComparison.Ordinal),
                    method + " must check for cancellation before preparing output");
            }
            Check(exports.Contains("sourceLv?.FileName", StringComparison.Ordinal)
                && exports.Contains("source: sourceLv", StringComparison.Ordinal),
                "All export formats must pass the full portable SourceStamp, not resolve its basename under the Revit cwd");
            foreach (var token in new[] { "document.PathName", "quantityRun?.ProjectPath", "workspace.LastTemplatePath",
                "AvaWorkspace.DefaultSettingsPath", "sourceLv" })
                Check(exports.Contains(token), "Protected export path missing: " + token);
        });
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
