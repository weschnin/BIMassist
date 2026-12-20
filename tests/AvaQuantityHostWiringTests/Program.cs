using System.IO;

var root = new DirectoryInfo(AppContext.BaseDirectory);
while (root != null && !File.Exists(Path.Combine(root.FullName, "Commands", "AvaX31ReviewCommand.cs"))) root = root.Parent;
if (root == null) throw new Exception("Repository not found");
var host = File.ReadAllText(Path.Combine(root.FullName, "Ava/Revit/AvaQuantityRunWindowHost.cs"));
var handler = File.ReadAllText(Path.Combine(root.FullName, "Commands/AvaX31ReviewCommand.cs"));
void Check(bool yes, string message) { if (!yes) throw new Exception(message); }
Check(host.Contains("message != AvaQuantityViewSettingsSession.SavedMessage")
    && host.Contains("!editor.IsStopping") && host.Contains("pane?.ShowStatus(message)"),
    "Asynchronous settings status must route only errors to the live pane, not modal warnings after the workspace closes.");
Check(host.Contains("AvaQuantityViewSettingsSession.Attach(document,")
    && host.Contains("settingsSession!.Queue(") && host.Contains("settingsSession?.Close()")
    && host.Contains("postSettings:") && host.Contains("settings:"),
    "Window configuration must load/save inside its bound project using a close-safe settings session, not user globals.");
Check(host.Contains("postMissing: isolate => Post(h => h.SetMissingRequest(isolate))")
    && host.Contains("postExcel: table => Post(h => h.SetExcelRequest(table))") && host.Contains("externalEvent.Raise()"),
    "Missing-element selection/isolation and configured Excel export must be wired through ExternalEvent.");
Check(handler.Contains("public void SetExcelRequest(AvaQuantityTable table)")
    && handler.Contains("destination.SavePrepared(path, output => AvaQuantityXlsxWriter.WriteAndVerify(output, table))")
    && handler.Contains("*.xlsx") && handler.Contains("ExportConfiguredExcel(activeDocument"),
    "Configured XLSX must use the document-checked external event, explicit Excel picker and checked publication of the verified workbook.");
Check(handler.IndexOf("sourceDocument.Equals(activeDocument)", StringComparison.Ordinal)
    < handler.IndexOf("ExportConfiguredExcel(activeDocument", StringComparison.Ordinal),
    "Document equality must be checked before exporting the modeless table.");
Check(!handler.Contains("Vollständiges LV mit gemessenen Mengen")
    && !handler.Contains("Nicht gemessene LV-Positionen und ihre Einheit bleiben"),
    "X82 UI must describe measured-only positions and cumulative LV quantities, not the obsolete complete LV.");
var computedSave = handler.Split("private void SaveComputedElementIds(", StringSplitOptions.None)[1]
    .Split("private void ExportMeasuredX31(", StringSplitOptions.None)[0];
Check(computedSave.Contains("X31ReviewTransactionRecovery.Resolve(", StringComparison.Ordinal)
    && computedSave.Contains("!recovery.CanDispose", StringComparison.Ordinal)
    && computedSave.Contains("RetainPendingIsolation(app, transaction", StringComparison.Ordinal),
    "An unconfirmed computed-ID transaction must use terminal recovery and remain retained, never Dispose during unknown status or rollback failure.");
var isolation = handler.Split("var transaction = new Transaction(document,", StringSplitOptions.None)[1]
    .Split("private void SaveComputedElementIds(", StringSplitOptions.None)[0];
var reset = handler.Split("private bool ClearPreviousTemporaryIsolation(", StringSplitOptions.None)[1]
    .Split("private void RetainPendingIsolation(", StringSplitOptions.None)[0];
Check(isolation.Contains("X31ReviewTransactionRecovery.Resolve(", StringComparison.Ordinal)
    && isolation.Contains("!recovery.CanDispose", StringComparison.Ordinal)
    && reset.Contains("X31ReviewTransactionRecovery.Resolve(", StringComparison.Ordinal)
    && reset.Contains("!recovery.CanDispose", StringComparison.Ordinal),
    "Selection isolation and prior reset must retain unresolved transactions under the same terminal-status contract as computed-ID storage.");
Console.WriteLine("PASS project-settings, missing-actions and Excel host wiring (production-source checks only; not live Revit)");
var workspace = File.ReadAllText(Path.Combine(root.FullName, "Ava/Revit/AvaTemplateWindowHost.cs"));
RunRefreshTests.Run(host, workspace, handler, root.FullName);
RevitSelectionBoundaryTests.Run(host, handler, root.FullName);
ExportProtectionBoundaryTests.Run(handler, root.FullName);
ShutdownWiringTests.Run(File.ReadAllText(Path.Combine(root.FullName, "App.cs")), workspace);
