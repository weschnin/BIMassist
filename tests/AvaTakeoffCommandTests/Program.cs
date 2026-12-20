
if (args.Contains("--execute-only", StringComparer.Ordinal))
{
    ExecuteTests.Run();
    return;
}
string? root = AppContext.BaseDirectory;
while (root != null && !File.Exists(Path.Combine(root, "App.cs"))) root = Directory.GetParent(root)?.FullName;
if (root == null) throw new Exception("Repository not found");
void Check(bool yes, string message) { if (!yes) throw new Exception(message); }
var app = File.ReadAllText(Path.Combine(root, "App.cs"));
var ava = app.IndexOf("new PushButtonData(\"AVA\", \"LV/AVA\"", StringComparison.Ordinal);
var info = app.IndexOf("new PushButtonData(\"BIMassist Info\"", StringComparison.Ordinal);
Check(ava >= 0 && info > ava && app[ava..info].Contains("BIMassist.Commands.AvaTemplateCommand")
    && !app[ava..info].Contains("BIMassist.Commands.AvaQuantityTakeoffCommand")
    && !app[ava..info].Contains("BIMassist.Commands.BgkTransferFromReferenceCommand")
    && !app[ava..info].Contains("BIMassist.Commands.AvaLvViewerCommand")
    && !app.Contains("BIMassist.Commands.BGKManagerCommandStartup")
    && !app.Contains("new PulldownButtonData(\"BGK\"", StringComparison.Ordinal), "The direct LV/AVA workspace action must replace the old group and takeoff entry");
var source = File.ReadAllText(Path.Combine(root, "Commands", "AvaQuantityTakeoffCommand.cs"));
Check(!source.Contains("AvaGroupingDialog") && !source.Contains("AvaTakeoffOptionsWindow"),
    "The ribbon command must not open a separate grouping or scope dialog.");
Check(source.Contains("dauerhaft in Ansicht oder Kategorie sowie temporär ausgeblendete Elemente ausgeschlossen")
    && source.Contains("Elemente außerhalb des Zuschneidebereichs können dennoch enthalten sein")
    && source.Contains("keine pixelgenaue Sichtbarkeits- oder Verdeckungsprüfung"), "Scope results must disclose crop-boundary and pixel-visibility limitations");
Check(source.Contains("TransactionMode.Manual")
    && source.Contains("transactions.Commit(\"BIMassist AVA letzter Mengenermittlungslauf\"")
    && source.Contains("AvaQuantityRunStorage.Save(document, run)"), "The last takeoff run must be written in one explicit project-storage transaction");
// ExecuteTests covers permitted default writes against the writable parameter boundary.
Check(!source.Contains("ParameterBindings") && !source.Contains("ElementTransformUtils."), "Takeoff must not create bindings or change geometry explicitly");
Check(source.Contains("document.IsFamilyDocument") && source.Contains("ActiveUIDocument"), "Command must reject missing project/family context");
Check(source.Contains("QuantityTakeoff.Calculate") && source.Contains("RevitQuantityReader.Elements")
    && source.Contains("AvaQuantityRunFactory.Create") && source.Contains("AvaQuantityRunWindowHost.Show"),
    "The command must calculate, persist, and open the unified measured-run window.");

Check(!source.Contains("X31Writer.Save") && !source.Contains("X82QuantityWriter.Save")
    && !source.Contains("MainInstruction = \"Mengenermittlung als X31 exportieren?\""),
    "Export must start from the unified run window instead of separate immediate dialogs.");
var validation = File.ReadAllText(Path.Combine(root, "Ava", "Core", "TemplateValidation.cs"));
Check(validation.Contains("LV-Einheit") && validation.Contains("nicht umrechenbare Einheiten blockieren den Export"),
    "Quantity unit conversion and incompatible-unit blocking must remain validated before persistence/export");
Check(source.Contains("result.Unmarked") && source.Contains("result.Unmapped"), "Scope omissions must be visible, not claimed a complete audit");
var transfer = File.ReadAllText(Path.Combine(root, "Commands", "BgkTransferFromReferenceCommand.cs"));
Check(transfer.Contains("Application.Documents") && transfer.Contains("!document.Equals(activeDocument)"), "Reference chooser must enumerate open projects and exclude the active document identity, even through a separate wrapper");
// Exact matching, the three built-in fields, report choices and commit/readback are exercised
// through the real workflow in BgkReferenceImportTests; do not pin its local variables here.
Check(transfer.Contains("BgkReferenceTransfer.CreatePlan") && transfer.Contains("writer.Write(activeDocument"),
    "Reference transfer must use the shared exact-match planner and writer on the active project");
ExecuteTests.Run();
Console.WriteLine("PASS AVA quantity command ribbon/context and deferred export wiring (static, no Revit-host claim)");
