using System.Text;
using System.Xml.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Core;
using BIMassist.Ava.Revit;
using BIMassist.Commands;
using Microsoft.Win32;

internal static class ExecuteTests
{
    private static int passed, failed;
    private static readonly XNamespace Ns = "http://www.gaeb.de/GAEB_DA_XML/DA31/3.3";
    private const string X82 = """
        <GAEB xmlns="http://www.gaeb.de/GAEB_DA_XML/DA82/3.3"><Award><DP>82</DP><BoQ ID="OriginalBoQ">
        <BoQInfo><Name>Command test</Name><Date>2026-01-01</Date>
        <BoQBkdn><Type>Item</Type><Length>4</Length><Num>Yes</Num></BoQBkdn></BoQInfo>
        <BoQBody><Itemlist><Item ID="FirstItem" RNoPart="0010"><Qty>999</Qty><QU>m</QU></Item></Itemlist></BoQBody>
        </BoQ></Award></GAEB>
        """;

    public static void Run()
    {
        Test("a reserved BGK exclusion skips full takeoff before any quantity reads", f =>
        {
            f.Type.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("BGK", SpecTypeId.String.Text,
                "001", StorageType.String);
            f.Document.IsModifiable = true;
            AvaQuantityExclusionStorage.Set(f.Document.GetElement(f.Instance.Id)!, true);
            f.Document.IsModifiable = false;
            var template = f.Template();
            // Use another configured identification source to ensure the marker is model-wide.
            template.BgkIdentification = new() { Kind = ParameterKind.ByName, Scope = ParameterScope.Instance,
                Name = "Alternate BGK", Spec = "TEXT" };
            f.Instance.Parameters.Add(new("Alternate BGK", SpecTypeId.String.Text, "001", StorageType.String));
            f.Remember(template);
            Equal(Result.Cancelled, f.Execute());
            Equal(null, AvaQuantityRunStorage.Load(f.Document));
        });
        Test("incremental takeoff prioritizes the selected IDs and removes addressed rows with no outcome", f =>
        {
            var other = new FamilyInstance { Id = new(429497), TypeId = f.Type.Id, UniqueId = "other" };
            other.VisibleInViews.Add(700);
            f.Document.Elements.Add(other);
            var template = f.Template();
            f.Remember(template);
            Equal(Result.Succeeded, f.Execute());
            var before = AvaQuantityRunStorage.Load(f.Document)!;
            Equal(2, before.Records.Count);
            var selection = f.Data.Application.ActiveUIDocument!.Selection.Ids;
            selection.Add(f.Instance.Id); // Outside the active-view collector, but explicitly selected.
            f.Type.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("BGK", SpecTypeId.String.Text, "", StorageType.String);
            var snapshot = new AvaTakeoffTemplateSnapshot(TemplateJson.Serialize(template), f.TemplatePath, false);
            AvaQuantityRun? updated = null;
            Equal(Result.Succeeded, AvaQuantityTakeoffCommand.Update(f.Data.Application, run => updated = run,
                out _, out _, snapshot, visibleOnly: false));
            Equal(other.Id.Value.ToString(), updated!.Records.Single().RevitElementId);
            Equal(before.Records.Single(r => r.RevitElementId == other.Id.Value.ToString()).RecordId, updated.Records.Single().RecordId);
            selection.Clear();
            Equal(Result.Succeeded, AvaQuantityTakeoffCommand.Update(f.Data.Application, run => updated = run,
                out _, out _, snapshot, visibleOnly: false));
            Equal(0, updated.Records.Count);
            Equal(updated.RunId, AvaQuantityRunStorage.Load(f.Document)!.RunId);
        });
        Test("a three-element Revit selection updates only those three rows in a 1028-element run", f =>
        {
            var template = f.Template();
            for (var index = 0; index < 1027; index++)
                f.Document.Elements.Add(new FamilyInstance { Id = new(429497 + index), TypeId = f.Type.Id, UniqueId = "bulk-" + index });
            f.Remember(template);
            Equal(Result.Succeeded, f.Execute());
            var previous = AvaQuantityRunStorage.Load(f.Document)!;
            Equal(1028, previous.Records.Count);
            var selected = f.Data.Application.ActiveUIDocument!.Selection.Ids;
            var selectedIds = new HashSet<long> { f.Instance.Id.Value, 429497, 429498 };
            foreach (var id in selectedIds) selected.Add(new(id));
            AvaComputedElementStorage.Stored = previous.Records.Select(row => long.Parse(row.RevitElementId)).ToHashSet();
            TaskDialog.Answers.Enqueue(TaskDialogResult.Yes);
            f.Type.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("BGK", SpecTypeId.String.Text, "", StorageType.String);
            AvaQuantityRun? updated = null;
            var snapshot = new AvaTakeoffTemplateSnapshot(TemplateJson.Serialize(template), f.TemplatePath, false);
            Equal(Result.Succeeded, AvaQuantityTakeoffCommand.Update(f.Data.Application, run => updated = run,
                out _, out var report, snapshot));
            Equal(1025, updated!.Records.Count);
            Check(updated.Records.All(row => !selectedIds.Contains(long.Parse(row.RevitElementId))),
                "Only selected rows should be replaced when their identification no longer matches.");
            Contains("3 Revit-ID(s)", report.Text);
            Contains("Für 3 Revit-Element(e)", TaskDialog.Confirmations.Single().MainContent);
            Check(selectedIds.All(id => !AvaComputedElementStorage.Stored.Contains(id))
                && AvaComputedElementStorage.Stored.Count == 1025,
                "Only checked markers belonging to the three addressed elements may be reset.");
            Equal(previous.Records.Single(row => row.RevitElementId == "429499"),
                updated.Records.Single(row => row.RevitElementId == "429499"));
        });
        Test("incremental update without a Revit selection honors the requested visible-only scope", f =>
        {
            f.Instance.VisibleInViews.Add(700);
            var other = new FamilyInstance { Id = new(429497), TypeId = f.Type.Id, UniqueId = "hidden-other" };
            f.Document.Elements.Add(other);
            var template = f.Template();
            f.Remember(template);
            Equal(Result.Succeeded, f.Execute());
            var before = AvaQuantityRunStorage.Load(f.Document)!;
            Equal(2, before.Records.Count);
            f.Data.Application.ActiveUIDocument!.Selection.Ids.Clear();
            AvaQuantityRun? updated = null;
            Equal(Result.Succeeded, AvaQuantityTakeoffCommand.Update(f.Data.Application, run => updated = run,
                out _, out _, new AvaTakeoffTemplateSnapshot(TemplateJson.Serialize(template), f.TemplatePath, false),
                visibleOnly: true));
            Equal(2, updated!.Records.Count);
            Equal(f.Instance.Id.Value.ToString(), updated.Records.Single(row => row.RevitElementId == f.Instance.Id.Value.ToString()).RevitElementId);
            Equal(other.Id.Value.ToString(), updated.Records.Single(row => row.RevitElementId == other.Id.Value.ToString()).RevitElementId);
            Equal(Result.Succeeded, AvaQuantityTakeoffCommand.Update(f.Data.Application, run => updated = run,
                out _, out _, new AvaTakeoffTemplateSnapshot(TemplateJson.Serialize(template), f.TemplatePath, false),
                visibleOnly: false));
            Contains("alle Modellelement-Instanzen", updated!.ScopeDescription);
            Equal(2, updated.Records.Count);
        });
        foreach (bool formula in new[] { false, true })
        Test($"a cumulative LV {(formula ? "formula" : "direct source")} rounds the saved total before unit conversion", f =>
        {
            var template = f.Template();
            f.Document.Elements.Add(new FamilyInstance { Id = new(429497), TypeId = f.Type.Id, UniqueId = "second-source" });
            template.Mappings[0].Positions[0].Quantity!.ConstantValue = 1.00025m;
            var x82 = X82.Replace("</Itemlist>", "<Item ID=\"TargetItem\" RNoPart=\"0020\"><QU>m</QU></Item></Itemlist>", StringComparison.Ordinal);
            template.LvCatalog = CatalogReaders.ReadX82(new MemoryStream(Encoding.UTF8.GetBytes(x82)), "missing-source.x82");
            f.Remember(template);
            Equal(Result.Succeeded, f.Execute());
            var previous = AvaQuantityRunStorage.Load(f.Document)!;
            var lv = template.EffectiveLvEntries.Single(entry => entry.Id == template.Mappings[0].Positions[0].LvItemId);
            Equal(2, previous.Records.Count);
            Equal(2.00050m, previous.Records.Where(record => record.LvItemId == lv.Id).Sum(record => record.Result));
            var source = new ParameterSource { Kind = ParameterKind.CumulativeLvQuantity, LvItemId = lv.Id, LvUnit = lv.Unit,
                Name = lv.Ordinal, Spec = UnitCatalog.SpecForUnit(lv.Unit)!, Scope = ParameterScope.Instance };
            var target = template.Mappings[0].Positions[0];
            target.LvItemId = "TargetItem";
            target.Quantity = formula
                ? new() { Kind = QuantityKind.Formula, Source = null, Expression = $"[{lv.Ordinal}] * 2", Unit = lv.Unit,
                    Variables = [new() { Name = lv.Ordinal, Source = source, Unit = "cm" }] }
                : new() { Kind = QuantityKind.Parameter, Source = source, Unit = "cm" };
            AvaQuantityRun? updated = null;
            Equal(Result.Succeeded, AvaQuantityTakeoffCommand.Update(f.Data.Application, run => updated = run,
                out _, out _, new AvaTakeoffTemplateSnapshot(TemplateJson.Serialize(template), f.TemplatePath, false),
                visibleOnly: false));
            Check(updated!.Records.Count == 2 && updated.Records.All(record => record.LvItemId == target.LvItemId
                && record.Result == (formula ? 4.002m : 2.001m) && record.Unit == lv.Unit),
                "Sum the unrounded saved rows, round that total in the LV unit, then convert and use it in the target quantity.");
        });
        foreach (var state in new[] { "two saved inputs", "second unmapped", "second newly mapped", "second condition not met", "neither in saved run", "no saved run" })
        Test($"sum of two cumulative LV positions uses only saved rows: {state}", f =>
        {
            var template = f.Template();
            const string second = "SecondItem", target = "TargetItem";
            var x82 = X82.Replace("</Itemlist>",
                $"<Item ID=\"{second}\" RNoPart=\"0020\"><Qty>999</Qty><QU>m</QU></Item>"
                + $"<Item ID=\"{target}\" RNoPart=\"0030\"><QU>m</QU></Item></Itemlist>", StringComparison.Ordinal)
                .Replace("<QU>m</QU>", "<QU>m3</QU>", StringComparison.Ordinal);
            template.LvCatalog = CatalogReaders.ReadX82(new MemoryStream(Encoding.UTF8.GetBytes(x82)), "two-inputs.x82");
            var positions = template.Mappings.Single().Positions;
            positions.Single().Quantity!.Unit = "m3";
            positions.Single().Quantity!.ConstantValue = 2.0005m;
            var secondPosition = new MappingPosition { LvItemId = second,
                Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 3.0005m, Unit = "m3" } };
            if (state == "neither in saved run") positions.Single().LvItemId = target;
            if (state == "two saved inputs") positions.Add(secondPosition);
            if (state == "second condition not met")
            {
                f.Instance.Parameters.Add(new("Baugrubentiefe", SpecTypeId.Length, 5d, StorageType.Double));
                var depth = new ParameterSource { Name = "Baugrubentiefe", Kind = ParameterKind.ByName, Scope = ParameterScope.Instance, Spec = "LENGTH" };
                template.Mappings.Add(new() { BgkKey = "001", TypeNumber = "02", Positions = [secondPosition], Conditions = [
                    new() { Source = depth, Operator = ConditionOperator.Greater, Operand = OperandKind.Numeric, Number = 2m, Unit = "m" },
                    new() { Source = depth, Operator = ConditionOperator.LessOrEqual, Operand = OperandKind.Numeric, Number = 4m, Unit = "m" }
                ] });
            }
            f.Remember(template);
            if (state == "neither in saved run")
            {
                f.Data.Application.ActiveUIDocument!.ActiveView.Name = "3D Ausführungsplanung ohne Baugruben";
                f.Instance.VisibleInViews.Add(700);
                Equal(Result.Succeeded, f.Recalculate(true, _ => { }));
                var previous = AvaQuantityRunStorage.Load(f.Document)!;
                Equal(target, previous.Records.Single().LvItemId);
                positions.Clear();
            }
            else if (state != "no saved run")
            {
                Equal(Result.Succeeded, f.Execute());
                var previous = AvaQuantityRunStorage.Load(f.Document)!;
                Equal(state == "two saved inputs" ? 2 : 1, previous.Records.Count);
            }
            if (state is "second newly mapped" or "no saved run") positions.Add(secondPosition);
            positions.Add(new() { LvItemId = target, Quantity = new() { Kind = QuantityKind.Formula, Source = null, Unit = "m3",
                Expression = "[0010] + [0020]", Variables = template.EffectiveLvEntries.Where(entry => entry.Id != target)
                    .Select(entry => new FormulaVariable { Name = entry.Ordinal, Unit = entry.Unit, Source = new()
                    {
                        Kind = ParameterKind.CumulativeLvQuantity, LvItemId = entry.Id, Name = entry.Ordinal,
                        LvUnit = entry.Unit, Spec = UnitCatalog.SpecForUnit(entry.Unit)!
                    } }).ToList() } });
            var snapshot = new AvaTakeoffTemplateSnapshot(TemplateJson.Serialize(template), f.TemplatePath, false);
            AvaQuantityRun? updated = null;
            Equal(Result.Succeeded, AvaQuantityTakeoffCommand.Recalculate(f.Data.Application, false, run => updated = run,
                out _, out var report, snapshot));
            var expected = state switch { "two saved inputs" => 5.002m, "neither in saved run" or "no saved run" => 0m, _ => 2.001m };
            var targetRow = updated!.Records.SingleOrDefault(row => row.LvItemId == target);
            Check(targetRow is { Unit: "m3" } && targetRow.Result == expected,
                "Missing saved inputs contribute zero, each saved input is rounded separately, and even a zero result needs a target row.");
            Equal(targetRow, AvaQuantityRunStorage.Load(f.Document)!.Records.Single(row => row.LvItemId == target));
            Check(!updated.ScopeDescription.StartsWith("Teilergebnis", StringComparison.Ordinal), "An absent saved quantity is not a takeoff error.");
            if (state != "two saved inputs") Contains("[0020]: 0", report.Text);
            if (state is "neither in saved run" or "no saved run") Contains("[0010]: 0", report.Text);
            if (state == "neither in saved run")
            {
                Equal(1, updated.Records.Count);
                Contains("alle Modellelement-Instanzen", updated.ScopeDescription);
                Contains("Umfang: Revit-Ansichtssichtbarkeit in „3D Ausführungsplanung ohne Baugruben“", report.Text);
            }
            Equal(state is "two saved inputs" or "second newly mapped" or "no saved run", updated.Records.Any(row => row.LvItemId == second));
            if (state == "second newly mapped")
            {
                Equal(Result.Succeeded, AvaQuantityTakeoffCommand.Recalculate(f.Data.Application, false, run => updated = run,
                    out _, out _, snapshot));
                Equal(5.002m, updated!.Records.Single(row => row.LvItemId == target).Result);
            }
        });
        foreach (var change in new[] { "source", "BoQ", "OZ", "unit", "binding OZ after a fresh run" })
        Test($"a cumulative source rejects a saved LV row when its {change} identity changes", f =>
        {
            var template = f.Template();
            if (change == "binding OZ after a fresh run")
                template.LvCatalog = CatalogReaders.ReadX82(new MemoryStream(Encoding.UTF8.GetBytes(X82.Replace("RNoPart=\"0010\"", "RNoPart=\"0020\"", StringComparison.Ordinal))), "reloaded-source.x82");
            f.Remember(template);
            Equal(Result.Succeeded, f.Execute());
            var previous = AvaQuantityRunStorage.Load(f.Document)!;
            var catalog = template.LvCatalog;
            var row = catalog.Entries.Single();
            if (change == "source")
                template.LvCatalog = CatalogReaders.ReadX82(new MemoryStream(Encoding.UTF8.GetBytes(X82.Replace("Command test", "Other catalog", StringComparison.Ordinal))), "other.x82");
            else if (change != "binding OZ after a fresh run")
                catalog.Entries[0] = change switch
                {
                    "BoQ" => row with { BoqId = "OtherBoQ" },
                    "OZ" => row with { NumberParts = ["0020"], Ordinal = "0020" },
                    _ => row with { Unit = "cm" }
                };
            var current = template.LvCatalog.Entries.Single();
            template.Mappings[0].Positions[0].Quantity = new()
            {
                Kind = QuantityKind.Parameter, Unit = current.Unit,
                Source = new() { Kind = ParameterKind.CumulativeLvQuantity, LvItemId = current.Id,
                    Name = change == "binding OZ after a fresh run" ? "0010" : current.Ordinal,
                    LvUnit = current.Unit, Spec = UnitCatalog.SpecForUnit(current.Unit)! }
            };
            bool presented = false;
            Equal(Result.Failed, AvaQuantityTakeoffCommand.Update(f.Data.Application, _ => presented = true,
                out _, out var report, new AvaTakeoffTemplateSnapshot(TemplateJson.Serialize(template), f.TemplatePath, false),
                visibleOnly: false));
            Check(!presented, "A different LV position was accepted.");
            Contains("stimmt nicht mit", report.Text);
            Equal(previous.RunId, AvaQuantityRunStorage.Load(f.Document)!.RunId);
        });
        foreach (var change in new[] { "rule", "catalog", "view metadata", "invalid" })
        Test("a selected update handles a " + change + " template change without mixing snapshots", f =>
        {
            var other = new FamilyInstance { Id = new(429497), TypeId = f.Type.Id, UniqueId = "other" };
            f.Document.Elements.Add(other); // Not selected and not in the active view.
            var template = f.Template();
            f.Remember(template);
            Equal(Result.Succeeded, f.Execute());
            var previous = AvaQuantityRunStorage.Load(f.Document)!;
            f.Data.Application.ActiveUIDocument!.Selection.Ids.Add(f.Instance.Id);
            switch (change)
            {
                case "rule": template.Mappings[0].Positions[0].Quantity!.ConstantValue = 7; break;
                case "catalog": template.LvCatalog.Entries[0] = template.LvCatalog.Entries[0] with { Text = "Neuer Kurztext" }; break;
                case "view metadata": template.Name = "Neu benannt"; break;
                case "invalid": template.Mappings[0].BgkKey = "NEVER-MATCH"; break;
            }
            AvaQuantityRun? updated = null;
            var snapshot = new AvaTakeoffTemplateSnapshot(TemplateJson.Serialize(template), f.TemplatePath, true);
            var outcome = AvaQuantityTakeoffCommand.Update(f.Data.Application, run => updated = run, out _, out var report, snapshot);
            if (change is "invalid" or "rule" or "catalog")
            {
                Equal(Result.Failed, outcome);
                Equal(null, updated);
                Equal(previous, AvaQuantityRunStorage.Load(f.Document));
                if (change == "invalid")
                {
                    Equal(1, Transaction.StartCount);
                    Contains("NEVER-MATCH", report.Text);
                }
                else Contains("ausgewählten Elemente", report.Text);
                return;
            }
            Equal(Result.Succeeded, outcome);
            Equal(2, updated!.Records.Count);
            Equal(snapshot.Json, updated.TemplateJson);
            if (change == "view metadata")
            {
                var previousOther = previous.Records.Single(row => row.RevitElementId == "429497");
                Equal(previousOther, updated.Records.Single(row => row.RevitElementId == "429497"));
                Contains("ausgewählte Elemente", report.Text);
                return;
            }
        });
        foreach (var mode in new[] { "update yes", "update no", "update remove", "update rollback", "update pending", "update write failure",
                     "recalculate yes", "recalculate no", "recalculate active view", "recalculate unchanged" })
        Test("checked result invalidation respects transaction and element scope: " + mode, f =>
        {
            const long changed = 429496, unchanged = 429497, outside = 429498, unrelatedMarker = 900001;
            var checkedIds = new HashSet<long> { changed, unchanged, outside, unrelatedMarker };
            var template = f.Template();
            template.Mappings[0].Positions[0].Quantity = new() { Source = new() { Kind = ParameterKind.ByName,
                Name = "Länge", Spec = "LENGTH", Scope = ParameterScope.Instance }, Unit = "m" };
            template.Mappings[0].Positions.Add(new() { LvItemId = "FirstItem", Quantity = new()
                { Kind = QuantityKind.Constant, Source = null, ConstantValue = 2m, Unit = "m" } });
            var length = new Parameter("Länge", SpecTypeId.Length, 10d, StorageType.Double);
            f.Instance.Parameters.Add(length);
            f.Instance.VisibleInViews.Add(700);
            foreach (var id in new[] { unchanged, outside })
            {
                var instance = new FamilyInstance { Id = new(id), TypeId = f.Type.Id, UniqueId = "element-" + id };
                instance.Parameters.Add(new("Länge", SpecTypeId.Length, 10d, StorageType.Double));
                if (id == unchanged) instance.VisibleInViews.Add(700);
                f.Document.Elements.Add(instance);
            }
            f.Remember(template);
            Equal(Result.Succeeded, f.Execute());
            var previous = AvaQuantityRunStorage.Load(f.Document)!;
            AvaComputedElementStorage.Stored = checkedIds.ToHashSet();
            if (mode == "update remove") f.Type.BuiltIns[BuiltInParameter.ASSEMBLY_CODE].ReplaceValue("");
            else if (mode != "recalculate unchanged") length.ReplaceValue(20d);
            if (mode == "update rollback") Transaction.NextCommitStatus = TransactionStatus.RolledBack;
            if (mode == "update pending") Transaction.NextCommitStatus = TransactionStatus.Pending;
            if (mode == "update write failure") AvaComputedElementStorage.RejectSave = true;
            // Deliberately pass no checked IDs from the UI; the stored IDs must decide.
            f.Data.Application.ActiveUIDocument!.Selection.Ids.Add(f.Instance.Id);
            var keep = mode.EndsWith("no", StringComparison.Ordinal) || mode == "recalculate unchanged";
            TaskDialog.Answers.Enqueue(keep ? TaskDialogResult.No : TaskDialogResult.Yes);
            AvaQuantityRun? updated = null;
            IReadOnlySet<long>? displayedMarkers = null;
            void ShowMarkers(IReadOnlySet<long> ids)
            {
                Check(!f.Document.IsModifiable && AvaComputedElementStorage.Stored.SetEquals(ids), "Markers published before committed readback");
                displayedMarkers = ids;
            }
            void Present(AvaQuantityRun run)
            {
                Check(displayedMarkers != null, "The new rows rendered before their checked state");
                updated = run;
            }
            AvaQuantityAttemptReport report;
            var incremental = mode.StartsWith("update", StringComparison.Ordinal);
            var outcome = incremental
                ? AvaQuantityTakeoffCommand.Update(f.Data.Application, Present, out _, out report, presentComputed: ShowMarkers)
                : AvaQuantityTakeoffCommand.Recalculate(f.Data.Application, mode == "recalculate active view", Present, out _, out report, presentComputed: ShowMarkers);
            var failed = mode is "update rollback" or "update pending" or "update write failure";
            Equal(failed ? Result.Failed : Result.Succeeded, outcome);
            if (mode != "recalculate unchanged")
            {
                var prompt = TaskDialog.Confirmations.Single();
                Equal(TaskDialogResult.No, prompt.DefaultButton);
                Contains("1 Revit-Element", prompt.MainContent);
            }
            else Equal(0, TaskDialog.Confirmations.Count);
            if (mode == "update pending")
            {
                Equal(0, Transaction.PendingDisposeAttempts);
                Transaction.Current!.Complete(TransactionStatus.RolledBack);
                f.Data.Application.RaiseIdling();
            }
            if (failed)
            {
                Equal(null, updated);
                Equal(null, displayedMarkers);
                Equal(previous, AvaQuantityRunStorage.Load(f.Document));
                Check(AvaComputedElementStorage.Stored.SetEquals(checkedIds), "Unconfirmed storage changed checked markers");
                Check(!report.Text.Contains("Neuer Mengenlauf im Revit-Projekt bestätigt"), "Failed transaction reported success");
                return;
            }
            Equal(updated, AvaQuantityRunStorage.Load(f.Document));
            Check(updated!.Records.Where(row => row.RevitElementId == unchanged.ToString()).Count() == 2,
                "Unrelated rows were lost");
            var affected = updated.Records.Where(row => row.RevitElementId == changed.ToString()).ToArray();
            if (mode == "update remove") Equal(0, affected.Length);
            else
            {
                Equal(2, affected.Length);
                Check(affected.Any(row => row.Result == (mode == "recalculate unchanged" ? 3.048m : 6.096m)),
                    "Checked selected element was not remeasured");
            }
            var expected = keep ? checkedIds : checkedIds.Where(id => id != changed).ToHashSet();
            Check(AvaComputedElementStorage.Stored.SetEquals(expected) && displayedMarkers!.SetEquals(expected),
                "Only the affected checked ElementID may be cleared in storage and on screen");
            Equal(keep ? 0 : 1, AvaComputedElementStorage.SaveCount);
            Equal(2, Transaction.StartCount); // Both stores commit together, not in two transactions.
            if (mode != "update remove") Contains(keep ? "enthalten und geprüft" : "enthalten, aber nicht geprüft (1 Element)", report.Text);
        });
        Test("a genuinely unset shared length is committed before the actual takeoff reads zero", f =>
        {
            var guid = Guid.NewGuid();
            var parameter = new Parameter("Shared length", SpecTypeId.Length, null, StorageType.Double, guid);
            f.Instance.Parameters.Add(parameter);
            var template = f.Template();
            template.ParameterCatalog.Entries.Add(new(guid, "Shared length", "LENGTH", "Test"));
            template.Mappings[0].Positions[0].Quantity = new()
            {
                Source = new() { Kind = ParameterKind.SharedGuid, SharedGuid = guid, Name = "Shared length", Spec = "LENGTH", Scope = ParameterScope.Instance },
                Unit = "m"
            };
            f.Remember(template);
            Equal(Result.Succeeded, f.Execute());
            Equal(true, parameter.HasValue);
            Equal(0d, parameter.AsDouble());
            Equal(2, Transaction.StartCount); // Parameter commit, then verified run storage.
            Equal(0m, AvaQuantityRunStorage.LastRun!.Records.Single().Result);
        });
        Test("a false shared YesNo condition commits without touching its unvisited quantity or saving an empty run", f =>
        {
            var template = f.Template();
            var (condition, flag) = AddShared(template, f.Instance, "Include", "YESNO", SpecTypeId.Boolean.YesNo, StorageType.Integer);
            var (quantity, unvisited) = AddShared(template, f.Instance, "Unvisited", "LENGTH", SpecTypeId.Length, StorageType.Double);
            template.Mappings[0].Conditions.Add(new() { Source = condition, Operand = OperandKind.Boolean, Boolean = true });
            template.Mappings[0].Positions[0].Quantity = new() { Source = quantity, Unit = "m" };
            f.Remember(template);
            Equal(Result.Succeeded, f.Execute());
            Equal(true, flag.HasValue);
            Equal(0, flag.AsInteger());
            Equal(1, flag.SetCalls);
            Equal(0, unvisited.SetCalls);
            Equal(1, Transaction.StartCount);
            Equal(0, AvaQuantityRunStorage.SaveCount);
            Contains("keine Bedingung erfüllt", TaskDialog.ShownDialogs.Single().ExpandedContent);
        });
        Test("a shared integer formula input is set once per type, before parameter-choice UI and across instances", f =>
        {
            var template = f.Template();
            var (count, uninitialized) = AddShared(template, f.Type, "NumberCount", "INTEGER", SpecTypeId.Int.Integer, StorageType.Integer);
            var distance = new ParameterSource { Kind = ParameterKind.ByName, Name = "Distance", Spec = "LENGTH", Scope = ParameterScope.Type };
            f.Type.Parameters.Add(new("Distance", SpecTypeId.Length, 5d, StorageType.Double) { Id = new(101) });
            f.Type.Parameters.Add(new("Distance", SpecTypeId.Length, 10d, StorageType.Double) { Id = new(102) });
            f.Document.Elements.Add(new FamilyInstance { Id = new(430000), TypeId = f.Type.Id });
            template.Mappings[0].Positions[0].Quantity = new() { Kind = QuantityKind.Formula, Source = null, Expression = "N*L", Unit = "m",
                Variables = [new() { Name = "N", Source = count, Unit = "1" }, new() { Name = "L", Source = distance, Unit = "m" }] };
            f.Remember(template);
            BIMassist.Ava.Views.ParameterChoiceWindow.NextIdentity = "Id:101";
            BIMassist.Ava.Views.ParameterChoiceWindow.RememberNext = true;
            Equal(Result.Succeeded, f.Recalculate(false, _ => { }));
            Equal(1, BIMassist.Ava.Views.ParameterChoiceWindow.Shown);
            Equal(true, uninitialized.HasValue);
            Equal(0, uninitialized.AsInteger());
            Equal(1, uninitialized.SetCalls);
            Equal(2, Transaction.StartCount);
            Equal(2, AvaQuantityRunStorage.LastRun!.Records.Count);
            Check(AvaQuantityRunStorage.LastRun.Records.All(row => row.Result == 0m), "Every instance must use the committed type value");
        });
        Test("only a uniquely resolved exact same-name shared parameter may write", f =>
        {
            var template = f.Template();
            var (_, exact) = AddShared(template, f.Instance, "Exact", "LENGTH", SpecTypeId.Length, StorageType.Double);
            var (_, wrongSpec) = AddShared(template, f.Instance, "Exact", "AREA", SpecTypeId.Area, StorageType.Double);
            AddDirect(template, new() { Kind = ParameterKind.ByName, Name = "Exact", Spec = "LENGTH", Scope = ParameterScope.Instance });
            f.Remember(template);
            Equal(Result.Succeeded, f.Execute());
            Equal(1, exact.SetCalls);
            Equal(0, wrongSpec.SetCalls);
            Equal(2, AvaQuantityRunStorage.LastRun!.Records.Count);
        });
        foreach (var guard in new[] { "already zero", "already nonzero", "nonshared", "wrong spec", "wrong storage", "read-only", "different GUID", "opposite scope", "ambiguous", "foreign owner" })
        Test("a guarded parameter is not written: " + guard, f =>
        {
            var template = f.Template();
            var sourceOwner = guard == "opposite scope" ? (Element)f.Type : f.Instance;
            var (source, parameter) = AddShared(template, sourceOwner, "Guard", "LENGTH", SpecTypeId.Length, StorageType.Double);
            if (guard is "nonshared" or "ambiguous") source.Kind = ParameterKind.ByName;
            if (guard is "nonshared" or "different GUID" or "wrong spec" or "wrong storage")
            {
                sourceOwner.Parameters.Remove(parameter);
                parameter = new("Guard", guard == "wrong spec" ? SpecTypeId.PipeSize : SpecTypeId.Length, null,
                    guard == "wrong storage" ? StorageType.Integer : StorageType.Double,
                    guard == "nonshared" ? Guid.Empty : guard == "different GUID" ? Guid.NewGuid() : source.SharedGuid);
                sourceOwner.Parameters.Add(parameter);
            }
            if (guard == "read-only") parameter.IsReadOnly = true;
            if (guard == "foreign owner") sourceOwner.Document = new() { IsLinked = true };
            if (guard == "already nonzero") parameter.ReplaceValue(5d);
            if (guard == "already zero") parameter.ReplaceValue(0d);
            if (source.Kind == ParameterKind.ByName) source.SharedGuid = Guid.Empty;
            var other = new Parameter("Guard", SpecTypeId.Length, 3d, StorageType.Double, Guid.NewGuid());
            if (guard == "ambiguous") f.Instance.Parameters.Add(other);
            if (guard == "opposite scope") source.Scope = ParameterScope.Instance;
            AddDirect(template, source);
            f.Remember(template);
            Equal(Result.Succeeded, f.Execute());
            Equal(0, parameter.SetCalls);
            Equal(0, other.SetCalls);
            Equal(1, Transaction.StartCount);
            var valued = guard.StartsWith("already", StringComparison.Ordinal);
            Equal(valued, parameter.HasValue);
            Equal(valued ? 2 : 1, AvaQuantityRunStorage.LastRun!.Records.Count);
            if (!valued) Equal("Mengenermittlung – Teilergebnis", TaskDialog.ShownDialogs.Single().MainInstruction);
        });
        Test("linked documents and unset shared text are never written", f =>
        {
            var template = f.Template();
            var (condition, text) = AddShared(template, f.Instance, "TextFlag", "TEXT", SpecTypeId.String.Text, StorageType.String);
            template.Mappings[0].Conditions.Add(new() { Source = condition, Operand = OperandKind.Text, Text = "yes" });
            f.Remember(template);
            Equal(Result.Failed, f.Execute());
            Equal(0, text.SetCalls);
            Equal(0, Transaction.StartCount);
            f.Document.IsLinked = true;
            Equal(Result.Failed, f.Recalculate(false, _ => throw new Exception("linked run shown")));
            Contains("aktive Hauptmodell", f.Message);
            Equal(0, Transaction.StartCount);
        });
        Test("a parameter populated when the transaction starts is not overwritten", f =>
        {
            var template = f.Template();
            var (source, parameter) = AddShared(template, f.Instance, "Late value", "LENGTH", SpecTypeId.Length, StorageType.Double);
            AddDirect(template, source);
            Transaction.AfterStart = tx => { if (tx.Name.Contains("initialisieren")) parameter.ReplaceValue(5d); };
            f.Remember(template);
            Equal(Result.Succeeded, f.Execute());
            Equal(0, parameter.SetCalls);
            Equal(5d, parameter.AsDouble());
            Equal(2, AvaQuantityRunStorage.LastRun!.Records.Count);
        });
        foreach (var outcome in new[] { "rejected Set", "rolled back commit", "posted Revit failure", "bad post-commit readback" })
        Test("unverified defaults do not emit fake zero or suppress verified sibling rows: " + outcome, f =>
        {
            var template = f.Template();
            var (source, parameter) = AddShared(template, f.Type, "Unverified", "LENGTH", SpecTypeId.Length, StorageType.Double);
            AddDirect(template, source);
            f.Document.Elements.Add(new FamilyInstance { Id = new(430000), TypeId = f.Type.Id });
            if (outcome == "rejected Set") parameter.RejectSet = true;
            if (outcome == "rolled back commit") Transaction.CommitOutcome = tx => tx.Name.Contains("initialisieren") ? TransactionStatus.RolledBack : TransactionStatus.Committed;
            if (outcome == "posted Revit failure") Transaction.NextFailureMessage = "Revit model conflict";
            if (outcome == "bad post-commit readback") Transaction.AfterCommit = tx => { if (tx.Name.Contains("initialisieren")) parameter.ReplaceValue(99d); };
            f.Remember(template);
            Equal(Result.Succeeded, f.Recalculate(false, _ => { }));
            Equal(1, parameter.SetCalls);
            Equal(2, Transaction.StartCount);
            Equal(2, Transaction.DisposeCount);
            Check(AvaQuantityRunStorage.LastRun!.Records.Count == 2 && AvaQuantityRunStorage.LastRun.Records.All(row => row.Result == 2m),
                "Only independent constant rows should remain");
            var details = TaskDialog.ShownDialogs.Single().ExpandedContent;
            Contains("Initialisierung des gemeinsam genutzten Parameters", details);
            Contains("2 Fehler", TaskDialog.ShownDialogs.Single().MainContent);
            if (outcome == "posted Revit failure") Contains("Revit model conflict", details);
            if (outcome == "bad post-commit readback") Contains("nach Commit nicht zurückgelesen", details);
        });
        Test("Pending parameter commit is retained and disposed only after a terminal Idling status", f =>
        {
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            var previous = AvaQuantityRunStorage.LastRun;
            var template = f.Template();
            var (source, parameter) = AddShared(template, f.Instance, "Pending", "LENGTH", SpecTypeId.Length, StorageType.Double);
            AddDirect(template, source);
            f.Remember(template);
            Transaction.NextCommitStatus = TransactionStatus.Pending;
            Equal(Result.Failed, f.Recalculate(false, _ => throw new Exception("Unconfirmed result was shown")));
            Contains("noch nicht bestätigt", f.Message);
            Equal(previous, AvaQuantityRunStorage.LastRun);
            var app = f.Data.Application;
            Equal(1, app.IdlingSubscriberCount);
            app.RaiseIdling();
            Equal(1, app.IdlingSubscriberCount);
            Equal(0, Transaction.PendingDisposeAttempts);
            Equal(0, TaskDialog.Notices.Count);
            Transaction.Current!.Complete(TransactionStatus.RolledBack);
            app.RaiseIdling();
            Equal(0, app.IdlingSubscriberCount);
            Equal(2, Transaction.DisposeCount); // Prior run storage and now-terminal parameter transaction.
            Equal(false, parameter.HasValue);
            Contains("erneut berechnen", TaskDialog.Notices.Single());
        });
        Test("informational dialogs do not consume queued confirmation answers", _ =>
        {
            TaskDialog.Answers.Enqueue(TaskDialogResult.Yes);
            new TaskDialog("Information") { MainInstruction = "Notice" }.Show();
            var confirmation = new TaskDialog("Confirmation") { CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No };
            Equal(TaskDialogResult.Yes, confirmation.Show());
            Equal(1, TaskDialog.Confirmations.Count);
        });
        Test("recalculation diagnoses exact identification source and missing versus empty without guessing values", f =>
        {
            var template = f.Template();
            f.Type.BuiltIns.Remove(BuiltInParameter.ASSEMBLY_CODE);
            f.Type.BuiltIns[BuiltInParameter.ALL_MODEL_TYPE_COMMENTS] = new("Typ", SpecTypeId.String.Text, " ", StorageType.String);
            // A populated opposite-scope value must remain diagnostic only, never become a replacement.
            f.Instance.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("BGK", SpecTypeId.String.Text, "001", StorageType.String);
            f.Instance.Category!.Name = "Skelettbau";
            f.Remember(template);
            Equal(Result.Cancelled, f.Recalculate(false, _ => throw new Exception("Unmarked element was measured")));
            var notice = TaskDialog.ShownDialogs.Single().ExpandedContent;
            Contains("Klasse: FamilyInstance", notice);
            Contains("Kategorie: Skelettbau", notice);
            Contains("Familie: Sample family", notice);
            Contains("Revit-Typ: Sample type", notice);
            Contains("ASSEMBLY_CODE", notice);
            Contains("ALL_MODEL_TYPE_COMMENTS", notice);
            Contains("BGK-Quelle: Baugruppenkennzeichen | TEXT | Type", notice);
            Contains("nicht vorhanden", notice);
            Contains("vorhanden, aber leer", notice);
            Equal(0, Transaction.StartCount);
        });
        Test("empty same-name identification candidates count as unmarked, not as a read failure", f =>
        {
            var template = f.Template();
            template.BgkIdentification = new() { Kind = ParameterKind.ByName, Name = "Projekt-BGK", Spec = "TEXT", Scope = ParameterScope.Instance };
            f.Instance.Parameters.Add(new("Projekt-BGK", SpecTypeId.String.Text, "001", StorageType.String));
            var absent = new FamilyInstance { Id = new(101), TypeId = f.Type.Id };
            var blank = new FamilyInstance { Id = new(102), TypeId = f.Type.Id };
            blank.Parameters.Add(new("Projekt-BGK", SpecTypeId.String.Text, null, StorageType.String) { Id = new(71) });
            blank.Parameters.Add(new("Projekt-BGK", SpecTypeId.String.Text, " ", StorageType.String) { Id = new(72) });
            var unmatched = new FamilyInstance { Id = new(103), TypeId = f.Type.Id };
            unmatched.Parameters.Add(new("Projekt-BGK", SpecTypeId.String.Text, "999", StorageType.String));
            f.Document.Elements.AddRange([absent, blank, unmatched]);
            f.Remember(template);

            Equal(Result.Succeeded, f.Recalculate(false, _ => { }));
            var run = AvaQuantityRunStorage.LastRun!;
            Equal("429496", run.Records.Single().RevitElementId);
            Equal(2m, run.Records.Single().Result);
            Check(!run.ScopeDescription.Contains("Teilergebnis"), "Skipped identifications turned a successful measurement into a partial result");
            var diagnostic = TaskDialog.ShownDialogs.Single();
            Equal("Berechnungsstatistik", diagnostic.MainInstruction);
            Check(diagnostic.CommandLinks.Count == 0, "Informational identification skips offered an error report");
            Contains("2 ohne vollständige BGK-/Typkennzeichnung", f.Message);
            Contains("1 ohne passende BGK-/Typzuordnung", f.Message);
            Contains("Ohne vollständige BGK-/Typkennzeichnung: 2", diagnostic.ExpandedContent);
            Contains("Ohne passende BGK-/Typzuordnung: 1", diagnostic.ExpandedContent);
            Contains("HasValue=false", diagnostic.ExpandedContent);
            Contains("vorhanden, aber leer", diagnostic.ExpandedContent);
            Equal(0, BIMassist.Ava.Views.ParameterChoiceWindow.Shown);
        });
        foreach (var otherValue in new[] { "999", null })
        Test("a populated same-name BGK is not silently selected over a conflicting or unset candidate: " + otherValue, f =>
        {
            var template = f.Template();
            template.BgkIdentification = new() { Kind = ParameterKind.ByName, Name = "Projekt-BGK", Spec = "TEXT", Scope = ParameterScope.Instance };
            f.Instance.Parameters.Add(new("Projekt-BGK", SpecTypeId.String.Text, "001", StorageType.String));
            var ambiguous = new FamilyInstance { Id = new(101), TypeId = f.Type.Id };
            ambiguous.Parameters.Add(new("Projekt-BGK", SpecTypeId.String.Text, "001", StorageType.String) { Id = new(71) });
            ambiguous.Parameters.Add(new("Projekt-BGK", SpecTypeId.String.Text, otherValue, StorageType.String) { Id = new(72) });
            f.Document.Elements.Add(ambiguous);

            // Without a choice callback the real reader cannot resolve the conflicting values.
            var result = QuantityTakeoff.Calculate(template, RevitQuantityReader.Elements(f.Document, template));
            Equal("429496", result.Rows.Single().ElementId);
            Equal("101", result.Errors.Single().ElementId);
            Contains(otherValue == null ? "nicht zuverlässig verglichen" : "unterschiedliche Werte", result.Errors.Single().Message);
            Equal(0, result.Unmarked);
            Equal(0, result.Unmapped);
        });
        Test("an unbound shared BGK counts as unmarked even if a different GUID supplies the same name", f =>
        {
            var template = f.Template();
            var (source, bgk) = AddShared(template, f.Instance, "Projekt-BGK", "TEXT", SpecTypeId.String.Text, StorageType.String);
            template.BgkIdentification = source;
            bgk.ReplaceValue("001");
            var unbound = new FamilyInstance { Id = new(101), TypeId = f.Type.Id };
            unbound.Parameters.Add(new("Projekt-BGK", SpecTypeId.String.Text, "001", StorageType.String, Guid.NewGuid()));
            f.Document.Elements.Add(unbound);

            var result = QuantityTakeoff.Calculate(template, RevitQuantityReader.Elements(f.Document, template));
            Equal("429496", result.Rows.Single().ElementId);
            Equal(0, result.Errors.Count);
            Equal(1, result.Unmarked);
            Equal(0, result.Unmapped);
            Contains("Parameter im gewählten Geltungsbereich nicht vorhanden", result.Skipped.Single().Message);
        });
        Test("successful diagnostics reconcile distinct elements versus rows and disclose capped skips", f =>
        {
            var template = f.Template();
            template.Mappings[0].Positions.Add(new() { LvItemId = "FirstItem", Quantity = new()
                { Kind = QuantityKind.Constant, Source = null, ConstantValue = 3, Unit = "m" } });
            template.Mappings[0].Conditions.Add(new() { Source = new() { Kind = ParameterKind.ByName,
                Name = "Include", Spec = "TEXT", Scope = ParameterScope.Instance }, Operand = OperandKind.Text, Text = "yes" });
            f.Instance.Parameters.Add(new("Include", SpecTypeId.String.Text, "yes", StorageType.String));
            var excluded = new FamilyInstance { Id = new(430000), TypeId = f.Type.Id };
            excluded.Parameters.Add(new("Include", SpecTypeId.String.Text, "no", StorageType.String));
            f.Document.Elements.Add(excluded);
            for (var i = 0; i < 101; i++) f.Document.Elements.Add(new FamilyInstance { Id = new(500000 + i), TypeId = new(999999) });
            f.Remember(template);
            Equal(Result.Succeeded, f.Recalculate(false, _ => { }));
            var notice = TaskDialog.ShownDialogs.Single().ExpandedContent;
            Contains("Untersuchte Modellelemente: 103 (verschiedene ElementIDs)", notice);
            Contains("Mit passender BGK-/Typzuordnung: 2", notice);
            Contains("Elemente mit Mengenzeile: 1 (verschiedene ElementIDs)", notice);
            Contains("Ermittelte Mengenzeilen: 2", notice);
            Contains("Elemente ohne Mengenzeile: 102", notice);
            Contains("Ohne vollständige BGK-/Typkennzeichnung: 101", notice);
            Contains("Ohne erfüllte Bedingung: 1", notice);
            Contains("Diagnosedetails: 100 von 102", notice);
            Contains("2 weitere Elemente ohne Mengenzeile nicht angezeigt", notice);
            Contains("Ein Element kann mehrere Mengenzeilen erzeugen", notice);
            Contains("benutzerweit zuletzt gewählt, nicht projektgebunden", notice);
            Contains(f.TemplatePath, notice);
            Contains("Umfang: alle Modellelement-Instanzen", notice);
        });
        Test("three physical beams plus cameras HVAC zone and model line report only the genuinely unmarked beam", f =>
        {
            var template = f.Template();
            template.Mappings[0].Positions.Add(new() { LvItemId = "FirstItem", Quantity = new()
                { Kind = QuantityKind.Constant, Source = null, ConstantValue = 3, Unit = "m" } });
            f.Instance.Id = new(19100416);
            var emptyType = new FamilySymbol { Id = new(14549342), Name = "Bohrpfahlwandverbau Aussteifung HEB 300",
                Family = new() { Name = "HEB Träger" } };
            emptyType.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("Baugruppenkennzeichen", SpecTypeId.String.Text, "", StorageType.String);
            emptyType.BuiltIns[BuiltInParameter.ALL_MODEL_TYPE_COMMENTS] = new("Typenkommentare", SpecTypeId.String.Text, "", StorageType.String);
            f.Document.Elements.AddRange([emptyType,
                new FamilyInstance { Id = new(19101376), TypeId = emptyType.Id, Category = new() { Name = "Skelettbau" } },
                new FamilyInstance { Id = new(19101312), TypeId = f.Type.Id },
                new Autodesk.Revit.DB.Mechanical.Zone { Id = new(570537), Name = "Standard" },
                new ModelLine { Id = new(6247427), Name = "Modelllinien" }]);
            foreach (var id in new[] { 13032132, 17810710 })
                f.Document.Elements.Add(new Element { Id = new(id), Category = new() { Name = "Kameras", CanAddSubcategory = false } });
            foreach (var element in f.Document.Elements) element.VisibleInViews.Add(700);
            f.Remember(template);
            foreach (var visibleOnly in new[] { false, true })
            {
                TaskDialog.Notices.Clear(); TaskDialog.ShownDialogs.Clear();
                Equal(Result.Succeeded, f.Recalculate(visibleOnly, _ => { }));
                var notice = TaskDialog.ShownDialogs.Single().ExpandedContent;
                Contains("Untersuchte Modellelemente: 3", notice);
                Contains("Ohne vollständige BGK-/Typkennzeichnung: 1", notice);
                Contains("Elemente mit Mengenzeile: 2", notice);
                Contains("Ermittelte Mengenzeilen: 4", notice);
                Contains("Element 19101376: BGK '' / Typ '' unvollständig", notice);
                Contains("BGK: vorhanden, aber leer; Typ: vorhanden, aber leer", notice);
                Check(new[] { "13032132", "17810710", "570537", "6247427" }.All(id => !notice.Contains(id)),
                    "Camera/zone/model-line resources were diagnosed as physical model instances");
                Equal(4, AvaQuantityRunStorage.LastRun!.Records.Count);
                var collected = RevitQuantityReader.Elements(f.Document, template, viewId: visibleOnly ? new ElementId(700) : null);
                Check(collected.Select(element => element.Id).OrderBy(id => id).SequenceEqual(new[] { "19100416", "19101312", "19101376" }),
                    "Physical candidate IDs differ from the three actual placed beams");
            }
        });
        Test("project run captures multiple grouping parameters before the modeless window opens", f =>
        {
            f.Instance.Parameters.Add(new("Teilbereich", SpecTypeId.String.Text, "Raum A", StorageType.String));
            f.Type.Parameters.Add(new("Gewerk", SpecTypeId.String.Text, "Rohbau", StorageType.String));
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            var record = AvaQuantityRunStorage.LastRun!.Records.Single();
            Check(record.GroupingValues.TryGetValue("Teilbereich (Instanz)", out var area) && area == "Raum A",
                "The instance grouping snapshot was not persisted");
            Check(record.GroupingValues.TryGetValue("Gewerk (Typ)", out var trade) && trade == "Rohbau",
                "The independent type grouping snapshot was not persisted");
            f.Instance.Parameters.Clear();
            f.Type.Parameters.Clear();
            Equal(Result.Succeeded, f.Execute());
            Equal("Raum A", AvaQuantityRunWindowHost.LastRun!.Records.Single().GroupingValues["Teilbereich (Instanz)"]);
        });
        Test("first ribbon run calculates the whole model without waiting for any grouping choice", f =>
        {
            f.Document.Elements.Add(new FamilyInstance { Id = new(430000), TypeId = f.Type.Id });
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            Equal(0, CommonDialog.Shown.Count);
            var run = AvaQuantityRunWindowHost.LastRun!;
            Equal(false, run.VisibleOnly);
            Equal(2, run.Records.Count);
            Check(run.Records.All(row => row.GroupingParameter == ""), "No grouping should be selected by the command");
        });
        Test("first ribbon run respects the existing project scope preference", f =>
        {
            f.Instance.VisibleInViews.Add(700);
            f.Document.Elements.Add(new FamilyInstance { Id = new(430000), TypeId = f.Type.Id });
            AvaQuantityViewSettingsStorage.Settings = new() { VisibleOnly = true };
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            Equal(1, AvaQuantityViewSettingsStorage.ReadCount);
            var run = AvaQuantityRunWindowHost.LastRun!;
            Equal(true, run.VisibleOnly);
            Equal("429496", run.Records.Single().RevitElementId);
        });
        Test("last successful takeoff is saved as the only current run in the active document", f =>
        {
            f.Remember(f.Template()); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute());
            var run = AvaQuantityRunStorage.LastRun ?? throw new Exception("No current run was written to project storage");
            Equal(1, AvaQuantityRunStorage.SaveCount);
            Equal("Testprojekt", run.ProjectTitle);
            Equal(Path.GetFullPath(f.Document.PathName), run.ProjectPath);
            Equal("B0000001", run.Records.Single().BimassistId);
            Equal("429496", run.Records.Single().RevitElementId);
            Equal("", run.Records.Single().GroupingParameter);
            Equal("", run.Records.Single().GroupingValue);
            Equal("Sample family", run.Records.Single().FamilyName);
            Equal("Sample type", run.Records.Single().TypeName);
            Equal(1, BIMassist.Ava.Revit.AvaQuantityRunWindowHost.ShowCount);
            Check(ReferenceEquals(run, BIMassist.Ava.Revit.AvaQuantityRunWindowHost.LastRun),
                "The run window must display the exact project-persisted snapshot");
            Check(f.Document.IsModifiable == false, "Project storage transaction remained open");
        });
        Test("second Execute reopens the persisted run before looking up the current template or scope preference", f =>
        {
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            var run = AvaQuantityRunStorage.LastRun!;
            File.Delete(f.TemplatePath);
            f.Document.Elements.Clear(); // A fresh calculation cannot reproduce the saved result.

            Equal(Result.Succeeded, f.Execute());
            Equal(1, AvaQuantityRunStorage.SaveCount);
            Equal(1, AvaQuantityViewSettingsStorage.ReadCount);
            Equal(0, CommonDialog.Shown.Count);
            Equal(0, TaskDialog.Notices.Count);
            Equal(2, AvaQuantityRunWindowHost.ShowCount);
            Check(ReferenceEquals(run, AvaQuantityRunWindowHost.LastRun), "Reopening replaced the persisted snapshot");
            Equal(1, run.Records.Count);
        });
        foreach (var visibleOnly in new[] { true, false })
        Test("recalculation replaces the saved run through its callback using supplied visibleOnly=" + visibleOnly, f =>
        {
            f.Instance.VisibleInViews.Add(700);
            f.Document.Elements.Add(new FamilyInstance { Id = new(430000), TypeId = f.Type.Id });
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            var previous = AvaQuantityRunStorage.LastRun!;
            Equal(2, previous.Records.Count);
            var changedTemplate = f.Template();
            changedTemplate.Mappings[0].Positions[0].Quantity!.ConstantValue = 7;
            f.Remember(changedTemplate);
            AvaQuantityViewSettingsStorage.Settings = new() { VisibleOnly = !visibleOnly };
            AvaQuantityRun? presented = null;
            var callbackCount = 0;

            Equal(Result.Succeeded, f.Recalculate(visibleOnly, run =>
            {
                presented = run;
                callbackCount++;
                Check(!f.Document.IsModifiable, "Presentation ran inside the storage transaction");
                Check(ReferenceEquals(AvaQuantityRunStorage.Load(f.Document), run), "Callback did not receive the persisted run");
            }));
            Equal("", f.Message);
            Equal(1, callbackCount);
            Check(presented != null && presented.RunId != previous.RunId, "Recalculation just reopened the old run");
            Equal(2, AvaQuantityRunStorage.SaveCount);
            Check(Transaction.LastCommitForcedModal, "Recalculation committed without modal failure handling");
            Equal(visibleOnly ? 1 : 2, presented!.Records.Count);
            Equal(visibleOnly, (bool?)typeof(AvaQuantityRun).GetProperty("VisibleOnly")?.GetValue(presented));
            Check(presented.Records.All(record => record.Result == 7m && record.Unit == "m"), "New quantities or LV units were not persisted");
            Equal("", presented.Records[0].GroupingParameter);
            Contains(visibleOnly ? "Revit-Ansichtssichtbarkeit" : "alle Modellelement-Instanzen", presented.ScopeDescription);
            Equal(1, AvaQuantityViewSettingsStorage.ReadCount);
            Equal(1, AvaQuantityRunWindowHost.ShowCount);
            Equal(0, CommonDialog.Shown.Count);
        });

        Test("storage commit forces modal failure handling and reopening starts no transaction", f =>
        {
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            Check(Transaction.LastCommitForcedModal, "Storage commit did not force modal handling; Pending remains possible");
            Equal(1, Transaction.StartCount);
            Equal(Result.Succeeded, f.Execute());
            Equal(1, Transaction.StartCount);
        });
        Test("mixed recalculation with storage rollback stays fatal and includes calculation errors in its report", f =>
        {
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            var previous = AvaQuantityRunStorage.LastRun!;
            var mixed = f.Template(); AddMissingQuantity(mixed, "Fehlende Länge"); f.Remember(mixed);
            Transaction.NextCommitStatus = TransactionStatus.RolledBack;
            var path = Path.Combine(f.Directory, "rollback.txt");
            TaskDialog.CommandAnswers.Enqueue(TaskDialogResult.CommandLink1);
            CommonDialog.SaveChoices.Enqueue(path);
            var callbacks = 0;
            Equal(Result.Failed, f.Recalculate(false, _ => callbacks++));
            Contains("nicht im Revit-Projekt bestätigt", f.Message);
            var report = File.ReadAllText(path, Encoding.UTF8);
            Contains("nicht im Revit-Projekt bestätigt", report);
            Contains("Fehlende Länge", report);
            Equal(0, callbacks);
            Equal(1, AvaQuantityRunWindowHost.ShowCount);
            Check(ReferenceEquals(previous, AvaQuantityRunStorage.Load(f.Document)), "Rollback lost the last confirmed snapshot");
            Check(!f.Document.IsModifiable, "Rollback left the storage transaction open");
        });
        Test("recalculation never presents a run when exact readback returns the previous identity", f =>
        {
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            var previous = AvaQuantityRunStorage.LastRun!;
            AvaQuantityRunStorage.OnLoad = _ => previous;
            var callbacks = 0;
            Equal(Result.Failed, f.Recalculate(false, _ => callbacks++));
            Equal(0, callbacks);
            Contains("nicht zurückgelesen", f.Message);
        });
        Test("failed recalculation shows a concise cause and retains technical details as expandable content", f =>
        {
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            var previous = AvaQuantityRunStorage.LastRun!;
            var invalid = f.Template();
            invalid.Mappings[0].Positions[0].Quantity = new() { Unit = "m", Source = new()
                { Kind = ParameterKind.LocalFamily, Name = "Missing", Spec = "LENGTH", Scope = ParameterScope.Instance } };
            f.Remember(invalid);
            var callbacks = 0;
            Equal(Result.Failed, f.Recalculate(false, _ => callbacks++));
            Contains("Mengenermittlung abgebrochen", f.Message);
            Check(f.Message.Length < 240, "failure message should stay concise");
            var dialog = TaskDialog.ShownDialogs.Single();
            Contains("fehlt im gewählten Geltungsbereich", dialog.MainContent);
            Check(dialog.MainContent.Length < 240, "failure dialog should stay concise");
            Contains("Missing", dialog.ExpandedContent);
            Contains("429496", dialog.ExpandedContent);
            Equal(0, callbacks);
            Equal(1, Transaction.StartCount);
            Equal(1, AvaQuantityRunStorage.SaveCount);
            Check(ReferenceEquals(previous, AvaQuantityRunStorage.Load(f.Document)), "Calculation error replaced the last run");
        });
        Test("empty recalculation cancels without discarding the saved run", f =>
        {
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            var previous = AvaQuantityRunStorage.LastRun!;
            var callbacks = 0;
            Equal(Result.Cancelled, f.Recalculate(true, _ => callbacks++)); // No element is visible in this view.
            Equal(0, callbacks);
            Equal(1, Transaction.StartCount);
            Equal(1, AvaQuantityRunStorage.SaveCount);
            Check(ReferenceEquals(previous, AvaQuantityRunStorage.Load(f.Document)), "Empty recalculation discarded the last run");
            Contains("Keine Mengen ermittelt", TaskDialog.ShownDialogs.Single().MainInstruction);
        });
        Test("visible-only scope passes the active view to collection and persists only its visible instances", f =>
        {
            f.Instance.VisibleInViews.Add(700);
            var hidden = new FamilyInstance { Id = new(430000), TypeId = f.Type.Id };
            f.Document.Elements.Add(hidden);
            AvaQuantityViewSettingsStorage.Settings = new() { VisibleOnly = true };
            f.Remember(f.Template()); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute());
            var run = AvaQuantityRunStorage.LastRun!;
            Contains("Revit-Ansichtssichtbarkeit in „Grundriss EG“", run.ScopeDescription);
            Equal(true, (bool?)typeof(AvaQuantityRun).GetProperty("VisibleOnly")?.GetValue(run));
            Contains("Elemente außerhalb des Zuschneidebereichs können dennoch enthalten sein", run.ScopeDescription);
            Equal(1, run.Records.Count);
        });
        Test("last-run snapshot embeds all source LV positions for later complete X82 export", f =>
        {

            f.Remember(f.Template()); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute());
            var run = AvaQuantityRunStorage.LastRun!;
            Equal(1, TemplateJson.Deserialize(run.TemplateJson).LvCatalog.Entries.Count);
            Equal("FirstItem", run.Records.Single().LvItemId);
            Equal(0, CommonDialog.Shown.Count);
        });
        Test("successful takeoff reveals per-element identification and mapping skips", f =>
        {
            var unmatchedType = new FamilySymbol { Id = new(701) };
            unmatchedType.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("BGK", SpecTypeId.String.Text, "999", StorageType.String);
            unmatchedType.BuiltIns[BuiltInParameter.ALL_MODEL_TYPE_COMMENTS] = new("Typ", SpecTypeId.String.Text, "99", StorageType.String);
            f.Document.Elements.Add(unmatchedType);
            var unmarkedType = new FamilySymbol { Id = new(702) };
            f.Document.Elements.Add(unmarkedType);
            for (var id = 500; id <= 520; id++) f.Document.Elements.Add(new FamilyInstance { Id = new(id), TypeId = unmarkedType.Id });
            for (var id = 600; id <= 609; id++) f.Document.Elements.Add(new FamilyInstance { Id = new(id), TypeId = unmatchedType.Id });
            f.Remember(f.Template()); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute());
            var details = TaskDialog.ShownDialogs.Single().ExpandedContent;
            Contains("Elemente ohne Mengenzeile", details);
            Contains("Element 520: BGK '' / Typ '' unvollständig", details);
            Contains("Element 609: BGK '999' / Typ '99': keine exakte Zuordnung.", details);
        });
        Test("visible-only scope rejects a template active view without producing output", f =>
        {
            f.Data.Application.ActiveUIDocument!.ActiveView.IsTemplate = true;
            AvaQuantityViewSettingsStorage.Settings = new() { VisibleOnly = true };
            f.Remember(f.Template());
            Equal(Result.Failed, f.Execute()); Equal("", f.Message); f.NoOutput();
            var dialog = TaskDialog.ShownDialogs.Single();
            Check(dialog.MainContent.Length < 200, "Unexpected calculation error should stay concise");
            Contains("Ansichtsvorlage", dialog.MainContent);
            Contains("Ansichtsvorlage", dialog.ExpandedContent);
            Equal(0, TaskDialog.Confirmations.Count);
        });
        Test("actual Execute stores converted real model-parameter results in the project run", f =>
        {
            var template = f.Template();
            template.Mappings[0].Positions[0].Quantity = new() { Source = new() { Kind = ParameterKind.LocalFamily,
                Scope = ParameterScope.Instance, Name = "Length", Spec = "LENGTH" }, Unit = "m" };
            f.Instance.Parameters.Add(new("Length", SpecTypeId.Length, 10d, StorageType.Double));
            f.Remember(template); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute()); Equal("", f.Message);
            var record = AvaQuantityRunStorage.LastRun!.Records.Single();
            Equal("FirstItem", record.LvItemId);
            Equal("m", record.Unit);
            Equal(3.048m, record.Result);
            Equal(0, CommonDialog.Shown.Count);
            Check(File.ReadAllText(f.TemplatePath) == TemplateJson.Serialize(template), "Template mutated");
        });
        Test("actual Execute carries the stored formula and substituted values into the project run", f =>
        {
            var template = f.Template();
            template.Mappings[0].Positions[0].Quantity = new() { Kind = QuantityKind.Formula, Source = null,
                Expression = "Length*2", Unit = "m", Variables = [new() { Name = "Length", Unit = "cm",
                    Source = new() { Kind = ParameterKind.LocalFamily, Scope = ParameterScope.Instance, Name = "Length", Spec = "LENGTH" } }] };
            f.Instance.Parameters.Add(new("Length", SpecTypeId.Length, 10d, StorageType.Double));
            f.Remember(template); f.ApproveAndSave(); Equal(Result.Succeeded, f.Execute());
            var record = AvaQuantityRunStorage.LastRun!.Records.Single();
            Check(record.FormulaWithParameters.StartsWith("Length*2", StringComparison.Ordinal), "Symbolic formula was not persisted.");
            Contains("304,8", record.FormulaWithValues);
            Equal(6.096m, record.Result);
            Equal(File.ReadAllText(f.TemplatePath), TemplateJson.Serialize(template));
        });
        foreach (var (expression, spec, unit, expected) in new (string, string, string, decimal?)[]
        {
            ("44,0[kg/m]*L", "LENGTH", "cm", 134.112m),
            ("44,0*L", "LENGTH", "m", null),
            ("44,0[kg/m]*L", "NUMBER", "1", null),
            ("44,0[kg/m]*L", "LENGTH", "m", null), // Saved LENGTH, actual source is NUMBER.
            ("3[kg] + 1[kg]", "", "", 4m)
        })
        Test($"pipe mass takeoff: {expression}, {spec}/{unit}, expected {expected}", f =>
        {
            var template = f.Template();
            template.LvCatalog = CatalogReaders.ReadX82(new MemoryStream(Encoding.UTF8.GetBytes(X82.Replace("<QU>m</QU>", "<QU>kg</QU>"))), "missing-source.x82");
            bool specMismatch = expression == "44,0[kg/m]*L" && unit == "m";
            template.Mappings[0].Positions[0].Quantity = new() { Kind = QuantityKind.Formula, Source = null,
                Expression = expression, Unit = "kg", Variables = spec == "" ? [] : [new() { Name = "L", Unit = unit,
                    Source = new() { Kind = ParameterKind.ByName, Scope = ParameterScope.Instance, Name = "Länge", Spec = spec } }] };
            var length = new Parameter("Länge", specMismatch || spec == "NUMBER" ? SpecTypeId.Number : SpecTypeId.Length,
                10d, StorageType.Double) { Id = new(101) };
            f.Instance.Parameters.Add(length);
            Equal(UnitTypeId.Feet, f.Document.ProjectUnits.ProjectUnits["LENGTH"]);
            bool expectsDimError = expected == null && !specMismatch;
            if (expectsDimError)
            {
                // Remember() models an editor save and correctly rejects invalid dimensions. Store a
                // legacy/on-disk invalid template only after remembering a valid path, then exercise takeoff.
                f.Remember(f.Template());
                File.WriteAllText(f.TemplatePath, TemplateJson.Serialize(template));
            }
            else f.Remember(template);
            var diagnostic = TemplateValidator.Validate(TemplateJson.Load(f.TemplatePath));
            if (diagnostic.Any(d => d.Code == "FORMULA_DIMENSION") != expectsDimError)
                throw new Exception($"Expected FORMULA_DIMENSION={expectsDimError}; got [{string.Join(", ", diagnostic.Select(d => d.Code + ":" + d.Message))}]");
            if (expected is { } result)
            {
                Equal(Result.Succeeded, f.Execute());
                var row = AvaQuantityRunStorage.LastRun!.Records.Single();
                Equal(result, row.Result);
                Equal("kg", row.Unit);
                Equal(expression, row.FormulaWithParameters);
                Contains(spec == "" ? "[kg]" : "[kg/m]", row.FormulaWithValues);
                if (spec != "") Contains("304,8[cm]", row.FormulaWithValues);
            }
            else
            {
                f.Execute();
                Equal(0, AvaQuantityRunStorage.SaveCount);
                var displayed = specMismatch
                    ? TaskDialog.ShownDialogs.Single().ExpandedContent
                    : TaskDialog.Notices.Single();
                Contains(specMismatch ? "NUMBER" : "FORMULA_DIMENSION", displayed);
            }
            Equal(0, length.SetCalls);
            Equal(TemplateJson.Serialize(template), File.ReadAllText(f.TemplatePath));
        });
        Test("differing named parameter values prompt once and the opt-in remembered choice is reused", f =>
        {
            var template = f.Template();
            template.Mappings[0].Positions[0].Quantity = new() { Source = new() { Kind = ParameterKind.ByName,
                Scope = ParameterScope.Instance, Name = "Länge", Spec = "LENGTH" }, Unit = "m" };
            f.Instance.Parameters.Add(new("Länge", SpecTypeId.Length, 1d, StorageType.Double) { Id = new(10) });
            f.Instance.Parameters.Add(new("Länge", SpecTypeId.Length, 2d, StorageType.Double) { Id = new(11) });
            var source = template.Mappings[0].Positions[0].Quantity!.Source!;
            var key = AvaParameterChoiceStore.Key(Path.GetFullPath(f.Document.PathName), template.ProfileId, f.Type.UniqueId, source);
            new AvaParameterChoiceStore(f.ChoiceSettings).Remember(key, "Id:stale-choice");
            f.Remember(template);
            BIMassist.Ava.Views.ParameterChoiceWindow.NextIdentity = "Id:10";
            BIMassist.Ava.Views.ParameterChoiceWindow.RememberNext = true;
            f.ApproveAndSave(); Equal(Result.Succeeded, f.Execute());
            Equal(1, BIMassist.Ava.Views.ParameterChoiceWindow.Shown);
            Check(File.Exists(f.ChoiceSettings), "Opt-in parameter choice was not persisted");

            BIMassist.Ava.Views.ParameterChoiceWindow.NextIdentity = null;
            BIMassist.Ava.Views.ParameterChoiceWindow.RememberNext = false;
            Equal(Result.Succeeded, f.Recalculate(false, _ => { }));
            Equal(1, BIMassist.Ava.Views.ParameterChoiceWindow.Shown);
            Equal(2, AvaQuantityRunStorage.SaveCount);
            Equal(1, AvaQuantityRunWindowHost.ShowCount);
        });
        Test("cancelling a differing-parameter choice cancels takeoff without producing an X31", f =>
        {
            var template = f.Template();
            template.Mappings[0].Positions[0].Quantity = new() { Source = new() { Kind = ParameterKind.ByName,
                Scope = ParameterScope.Instance, Name = "Volumen", Spec = "VOLUME" }, Unit = "m3" };
            f.Instance.BuiltIns[BuiltInParameter.HOST_VOLUME_COMPUTED] = new("Volumen", SpecTypeId.Volume, 100d, StorageType.Double)
                { Id = new((long)BuiltInParameter.HOST_VOLUME_COMPUTED) };
            f.Instance.Parameters.Add(new("Volumen", SpecTypeId.Volume, 200d, StorageType.Double) { Id = new(10) });
            f.Remember(template);
            Equal(Result.Cancelled, f.Execute());
            Equal(1, BIMassist.Ava.Views.ParameterChoiceWindow.Shown);
            Equal(0, TaskDialog.Confirmations.Count); f.NoOutput();
        });
        Test("grouping parameter values keep their exact labels for selection in the main window", f =>
        {
            f.Instance.Parameters.Add(new("Teilbereich", SpecTypeId.String.Text, "Erdgeschoss Nord", StorageType.String));

            f.Remember(f.Template()); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute());
            var record = AvaQuantityRunStorage.LastRun!.Records.Single();
            Equal("", record.GroupingParameter);
            Equal("Erdgeschoss Nord", record.GroupingValues["Teilbereich (Instanz)"]);
        });
        Test("family and type names stay available for grouping in the main window", f =>
        {
            f.Type.Family.Name = "Rohrfamilie"; f.Type.Name = "DN 20";
            f.Remember(f.Template()); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute());
            var record = AvaQuantityRunStorage.LastRun!.Records.Single();
            Equal("Rohrfamilie", record.FamilyName);
            Equal("DN 20", record.TypeName);
        });
        Test("persisted run preserves the full 64-bit Revit ElementID for later X31 export", f =>
        {
            f.Instance.Id = new(4294967296); f.Remember(f.Template()); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute());
            Equal("4294967296", AvaQuantityRunStorage.LastRun!.Records.Single().RevitElementId);
        });

        Test("missing project fails before template or save dialogs", f =>
        {
            f.Data.Application.ActiveUIDocument = null;
            Equal(Result.Failed, f.Execute()); Equal("", f.Message); f.NoOutput(); Equal(0, CommonDialog.Shown.Count);
            Contains("Revit-Projekt", TaskDialog.ShownDialogs.Single().MainContent);
        });
        Test("family document fails with one diagnostic and no file picker", f =>
        {
            f.Document.IsFamilyDocument = true;
            Equal(Result.Failed, f.Execute()); Equal("", f.Message); f.NoOutput(); Equal(0, CommonDialog.Shown.Count);
            Contains("Familieneditor", TaskDialog.ShownDialogs.Single().MainContent);
        });
        Test("initial template selection can be cancelled", f =>
        {
            Equal(Result.Cancelled, f.Execute()); f.NoOutput(); Equal(0, TaskDialog.Confirmations.Count);
            Check(CommonDialog.Shown.Single().Dialog is OpenFileDialog, "Expected template picker");
        });
        Test("initial valid template selection is remembered and opens the unified run window", f =>
        {
            File.WriteAllText(f.TemplatePath, TemplateJson.Serialize(f.Template()));
            CommonDialog.OpenChoices.Enqueue(f.TemplatePath); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute()); Equal(f.TemplatePath, new AvaWorkspace().LastTemplatePath!);
            Equal(1, CommonDialog.Shown.Count); Equal(1, AvaQuantityRunStorage.SaveCount);
            Equal(1, AvaQuantityRunWindowHost.ShowCount);
        });
        Test("successful takeoff opens the run window without a separate export confirmation", f =>
        {
            f.Remember(f.Template()); TaskDialog.Answers.Enqueue(TaskDialogResult.No);
            Equal(Result.Succeeded, f.Execute());
            Equal(1, AvaQuantityRunStorage.SaveCount); Equal(1, AvaQuantityRunWindowHost.ShowCount);
            Equal(0, CommonDialog.Shown.Count); Equal(0, TaskDialog.Confirmations.Count);
        });
        Test("stale export-dialog choices cannot suppress the persisted main window", f =>
        {
            f.Remember(f.Template()); TaskDialog.Answers.Enqueue(TaskDialogResult.Yes); CommonDialog.SaveChoices.Enqueue(null);
            Equal(Result.Succeeded, f.Execute()); Equal(0, CommonDialog.Shown.Count);
            Equal(1, AvaQuantityRunStorage.SaveCount); Check(AvaQuantityRunStorage.LastRun != null, "Export cancellation discarded the valid last run");
            Equal(1, AvaQuantityRunWindowHost.ShowCount);
            Check(ReferenceEquals(AvaQuantityRunStorage.LastRun, AvaQuantityRunWindowHost.LastRun),
                "Cancelling the optional export must leave the persisted takeoff available in its main window.");
        });
        Test("failed DN condition identifies the active template, BGK, type, LV and expected dimension", f =>
        {
            var template = f.Template();
            template.Mappings[0].Conditions.Add(new() { Source = new() { Kind = ParameterKind.LocalFamily,
                Name = "AVA_DN", Spec = "LENGTH", Scope = ParameterScope.Type },
                Operator = ConditionOperator.Equal, Operand = OperandKind.Numeric, Number = 625, Unit = "mm" });
            f.Remember(template);
            Equal(Result.Failed, f.Execute()); f.NoOutput();
            var details = TaskDialog.ShownDialogs.Single().ExpandedContent;
            Contains(f.TemplatePath, details); Contains("BGK 001 / Typ 02", details);
            Contains("LV 0010", details); Contains("AVA_DN (Typ) Equal 625 mm", details);
            Contains(template.Mappings[0].Id.ToString(), details);
            Check(!details.Contains("Element 429496: Element 429496"), "Element prefix is duplicated");
            Equal(0, CommonDialog.Shown.Count); Equal(0, TaskDialog.Confirmations.Count);
        });
        foreach (var recalculate in new[] { false, true })
        Test("one failed quantity leaves its valid sibling in the persisted partial run; recalculation=" + recalculate, f =>
        {
            var template = f.Template();
            AvaQuantityRun? presented = null;
            if (recalculate)
            {
                f.Remember(template);
                Equal(Result.Succeeded, f.Execute());
                template.Mappings[0].Positions[0].Quantity!.ConstantValue = 7;
            }
            AddMissingQuantity(template, "Missing");
            f.Remember(template);
            var outcome = recalculate ? f.Recalculate(false, run => presented = run) : f.Execute();
            Equal(Result.Succeeded, outcome);
            Equal("", f.Message);
            var run = AvaQuantityRunStorage.Load(f.Document)!;
            Check(ReferenceEquals(run, recalculate ? presented : AvaQuantityRunWindowHost.LastRun), "Did not present the persisted partial snapshot");
            Equal(recalculate ? 7m : 2m, run.Records.Single().Result);
            Equal("429496", run.Records.Single().RevitElementId);
            Contains("Teilergebnis", AvaQuantityRunCodec.Deserialize(AvaQuantityRunCodec.Serialize(run)).ScopeDescription);
            var dialog = TaskDialog.ShownDialogs.Single();
            Contains("Teilergebnis", dialog.MainInstruction);
            Contains("1 gültige Mengenzeile", dialog.MainContent);
            Contains("1 Fehler", dialog.MainContent);
            Contains("Missing", dialog.ExpandedContent);
            Contains("429496", dialog.ExpandedContent);
            f.NoOutput(); Equal(0, CommonDialog.Shown.Count); Equal(0, TaskDialog.Confirmations.Count);
            Equal(recalculate ? 2 : 1, AvaQuantityRunStorage.SaveCount);
        });
        Test("register 8 recalculates the captured editor draft, never the older remembered file", f =>
        {
            var template = f.Template();
            f.Remember(template);
            var savedBytes = File.ReadAllBytes(f.TemplatePath);
            template.Name = "Aktuelle Bearbeitung";
            template.Mappings[0].Positions[0].Quantity!.ConstantValue = 17m;
            var snapshot = new AvaTakeoffTemplateSnapshot(TemplateJson.Serialize(template), f.TemplatePath, true);
            template.Mappings[0].Positions[0].Quantity!.ConstantValue = 99m;

            Equal(Result.Succeeded, AvaQuantityTakeoffCommand.Recalculate(f.Data.Application, false, _ => { },
                out _, out var report, snapshot));
            var run = AvaQuantityRunStorage.LastRun!;
            Equal(17m, run.Records.Single().Result);
            Equal("Aktuelle Bearbeitung", TemplateJson.Deserialize(run.TemplateJson).Name);
            Check(savedBytes.SequenceEqual(File.ReadAllBytes(f.TemplatePath)), "Recalculation changed the on-disk editing template");
            Contains("ungespeicherter Bearbeitungsstand in LV/AVA", string.Join("\n", report.Lines()));
            Equal(0, CommonDialog.Shown.Count);

            template.Mappings[0].BgkKey = "NEVER-MATCH";
            var invalid = new AvaTakeoffTemplateSnapshot(TemplateJson.Serialize(template), f.TemplatePath, true);
            Equal(Result.Failed, AvaQuantityTakeoffCommand.Recalculate(f.Data.Application, false, _ => throw new Exception("Published an invalid draft"),
                out _, out var blocked, invalid));
            Check(ReferenceEquals(run, AvaQuantityRunStorage.LastRun), "Invalid draft replaced the committed run or fell back to the older file");
            Contains("NEVER-MATCH", string.Join("\n", blocked.Lines()));
            Equal(0, CommonDialog.Shown.Count);
        });
        Test("a clean recalculation makes a separate report available without writing a file", f =>
        {
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            var oldRun = AvaQuantityRunStorage.LastRun;
            var template = f.Template();
            template.Mappings[0].Positions[0].Quantity!.ConstantValue = 7;
            template.Mappings[0].Positions.Add(new() { LvItemId = "FirstItem", Quantity = new()
                { Kind = QuantityKind.Constant, ConstantValue = 8m, Source = null, Unit = "m" } });
            f.Remember(template);
            var exportsBefore = Directory.GetFiles(f.Directory);
            AvaComputedElementStorage.Stored = [429496];

            var result = AvaQuantityTakeoffCommand.Recalculate(f.Data.Application, false, _ => { },
                out _, out var report);

            Equal(Result.Succeeded, result);
            Check(oldRun!.RunId != AvaQuantityRunStorage.LastRun!.RunId, "Expected the newly committed quantities");
            Check(exportsBefore.Order().SequenceEqual(Directory.GetFiles(f.Directory).Order()), "The report must not auto-write a file");
            Equal(0, CommonDialog.Shown.Count);
            var path = Path.Combine(f.Directory, "Ergebnis.txt");
            report.Save(path);
            var text = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(path));
            Contains("Erfolgreich berechnete LV-Positionen (2 Mengenzeilen; 1 Element)", text);
            Contains("2 Mengenzeilen / 1 Element (ElementIDs: 429496)", text);
            Contains("In der Mengenermittlung enthalten und geprüft (1 Element)", text);
            Contains("ElementIDs: 429496", text);
            Contains("In der Mengenermittlung enthalten, aber nicht geprüft (0 Elemente)", text);
            Contains("0010", text);
            Contains("Fehler (0)", text);
            Contains(f.TemplatePath, text);
            Contains("Umfang: alle Modellelement-Instanzen", text);
            Contains("im Revit-Projekt bestätigt", text);
        });
        Test("a condition exclusion lists only an element for which no rule condition matches", f =>
        {
            var template = f.Template();
            f.Instance.Parameters.Add(new("Gate", SpecTypeId.Length, 1d, StorageType.Double));
            template.Mappings[0].Conditions = [new RuleCondition
            {
                Source = new() { Kind = ParameterKind.LocalFamily, Name = "Gate", Spec = "LENGTH", Scope = ParameterScope.Instance },
                Operator = ConditionOperator.Equal, Operand = OperandKind.Numeric, Number = 900, Unit = "m"
            }];
            f.Remember(template);

            Equal(Result.Cancelled, AvaQuantityTakeoffCommand.Recalculate(f.Data.Application, false, _ => { },
                out _, out var report));
            var text = string.Join("\n", report.Lines());
            var unmetSectionStart = text.IndexOf("Nicht erfüllte Bedingungen (1, kein Fehler)", StringComparison.Ordinal);
            Check(unmetSectionStart >= 0 && text[unmetSectionStart..].Contains("Element 429496", StringComparison.Ordinal),
                "A genuinely unmatched element must remain in the unmet-conditions group.");
        });
        Test("a mixed recalculation exports all grouped diagnostics including failed rules of measured elements", f =>
        {
            var template = f.Template();
            for (var index = 1; index <= 22; index++) AddMissingQuantity(template, "Mengenquelle " + index);
            for (var index = 0; index < 101; index++) f.Document.Elements.Add(new FamilyInstance { Id = new(600000 + index) });
            var unassignedType = new FamilySymbol { Id = new(201) };
            unassignedType.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("BGK", SpecTypeId.String.Text, "999", StorageType.String);
            unassignedType.BuiltIns[BuiltInParameter.ALL_MODEL_TYPE_COMMENTS] = new("Typ", SpecTypeId.String.Text, "03", StorageType.String);
            var badType = new FamilySymbol { Id = new(202) };
            badType.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("BGK", SpecTypeId.Length, 0d, StorageType.Double);
            f.Document.Elements.AddRange([unassignedType, new FamilyInstance { Id = new(601000), TypeId = unassignedType.Id },
                badType, new FamilyInstance { Id = new(601001), TypeId = badType.Id }]);

            MappingRule Rule(params string[] inputs) => new()
            {
                BgkKey = "001", TypeNumber = "02",
                Positions = [new() { LvItemId = "FirstItem", Quantity = new() { Kind = QuantityKind.Constant,
                    ConstantValue = 2m, Source = null, Unit = "m" } }],
                Conditions = inputs.Select(name => new RuleCondition { Source = new() { Kind = ParameterKind.LocalFamily,
                    Name = name, Spec = "LENGTH", Scope = ParameterScope.Instance },
                    Operator = ConditionOperator.Equal, Operand = OperandKind.Numeric, Number = 900, Unit = "m" }).ToList()
            };
            var falseInputs = Enumerable.Range(1, 5).Select(i => "Falscher Grenzwert " + i).ToArray();
            foreach (var name in falseInputs) f.Instance.Parameters.Add(new(name, SpecTypeId.Length, 1d, StorageType.Double));
            template.Mappings.Add(Rule(falseInputs));
            template.Mappings.Add(Rule("Bedingung fehlt"));
            f.Remember(template);

            Equal(Result.Succeeded, AvaQuantityTakeoffCommand.Recalculate(f.Data.Application, false, _ => { },
                out _, out var report));
            var path = Path.Combine(f.Directory, "Gemischtes-Ergebnis.txt");
            report.Save(path);
            var text = File.ReadAllText(path, Encoding.UTF8);
            Contains("Erfolgreich berechnete LV-Positionen", text);
            Contains("1 Mengenzeile / 1 Element (ElementIDs: 429496)", text);
            Contains("In der Mengenermittlung enthalten und geprüft", text);
            Contains("In der Mengenermittlung enthalten, aber nicht geprüft", text);
            Contains("ElementIDs: 429496", text);
            Contains("Fehlende BGK-/Typkennzeichnung (101, kein Fehler)", text);
            Contains("Keine passende BGK-/Typzuordnung (1, kein Fehler)", text);
            Contains("Nicht erfüllte Bedingungen (0, kein Fehler)", text);
            var unmetSectionStart = text.IndexOf("Nicht erfüllte Bedingungen", StringComparison.Ordinal);
            var errorSectionStart = text.IndexOf("Fehler (", unmetSectionStart, StringComparison.Ordinal);
            Check(unmetSectionStart >= 0 && errorSectionStart > unmetSectionStart
                && !text[unmetSectionStart..errorSectionStart].Contains("429496", StringComparison.Ordinal),
                "A successfully included element must not appear in the unmet-conditions group just because another rule did not match.");
            Contains("Falscher Grenzwert 5", text);
            Contains("Fehler (24)", text);
            Contains("Eingabefehler (1)", text);
            Contains("Bedingungsfehler (1)", text);
            Contains("Mengenfehler (22)", text);
            Contains("Mengenquelle 22 |", text);
            Equal(0, TaskDialog.ShownDialogs.Count);
            Equal(0, CommonDialog.Shown.Count);
        });
        foreach (var mode in new[] { "zero", "preflight", "cancel", "storage" })
        Test("recalculation records " + mode + " independently from the confirmed table", f =>
        {
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            var previous = AvaQuantityRunStorage.LastRun;
            switch (mode)
            {
                case "zero": f.Document.Elements.Remove(f.Instance); break;
                case "preflight": var empty = f.Template(); empty.Mappings.Clear(); f.Remember(empty); break;
                case "cancel": File.Delete(f.Settings); CommonDialog.OpenChoices.Enqueue(null); break;
                case "storage": Transaction.NextCommitStatus = TransactionStatus.RolledBack; break;
            }
            var refreshed = false;
            var outcome = AvaQuantityTakeoffCommand.Recalculate(f.Data.Application, false, _ => refreshed = true,
                out _, out var report);
            Equal(mode is "preflight" or "storage" ? Result.Failed : Result.Cancelled, outcome);
            Check(!refreshed && ReferenceEquals(previous, AvaQuantityRunStorage.LastRun), "An unconfirmed attempt must not replace the table");
            var text = string.Join("\n", report.Lines());
            Contains(mode switch
            {
                "preflight" => "At least one mapping is required",
                "cancel" => "Vorlagenauswahl abgebrochen",
                "storage" => "Speicherung des neuen Mengenlaufs nicht durch Rücklesen bestätigt",
                _ => "Keine Mengen ermittelt"
            }, text);
            if (mode == "zero") Check(!report.Summary.Contains("abgebrochen"), "No quantity is not a cancellation");
            Contains(mode is "preflight" or "storage" ? "Fehler (1)" : "Fehler (0)", text);
            var path = Path.Combine(f.Directory, "Versuch.txt");
            report.Save(path);
            Contains(report.Summary, File.ReadAllText(path, Encoding.UTF8));
        });
        Test("report publication never overwrites a file or creates a report at a configured settings path", f =>
        {
            f.Remember(f.Template());
            Equal(Result.Succeeded, AvaQuantityTakeoffCommand.Recalculate(f.Data.Application, false, _ => { },
                out _, out var report));
            var source = Path.Combine(f.Directory, "beliebige-Quelle.txt");
            byte[] original = [0, 3, 5, 255];
            File.WriteAllBytes(source, original);
            var absent = Path.Combine(f.Directory, "Parameterwahl.txt");
            Environment.SetEnvironmentVariable("BIMASSIST_AVA_PARAMETER_CHOICES", absent);
            foreach (var path in new[] { source, absent })
            {
                try { report.Save(path); throw new Exception("Unexpected report publication at " + path); }
                catch (Exception ex) when (ex is IOException or InvalidDataException) { }
            }
            Check(File.ReadAllBytes(source).SequenceEqual(original) && !File.Exists(absent), "Existing or reserved bytes were changed");

            var target = Path.Combine(f.Directory, "existing-report.txt");
            byte[] previous = [4, 8, 15, 16, 23, 42];
            File.WriteAllBytes(target, previous);
            Check(!report.Save(target, approvedPath => { Equal(target, approvedPath); return false; })
                && previous.SequenceEqual(File.ReadAllBytes(target)), "Declined report replacement changed the existing file");
            Check(report.Save(target, approvedPath => approvedPath == target), "Explicitly confirmed report replacement did not publish");
            Contains(report.Summary, File.ReadAllText(target, Encoding.UTF8));
        });
        foreach (var saveReport in new[] { false, true })
        Test("error report picker cancellation or confirmed full UTF-8 content; confirmed=" + saveReport, f =>
        {
            var template = f.Template();
            for (var index = 1; index <= 22; index++) AddMissingQuantity(template, "Fehlende Länge " + index);
            for (var index = 0; index < 101; index++) f.Document.Elements.Add(new FamilyInstance { Id = new(600000 + index) });
            f.Remember(template);
            var path = Path.Combine(f.Directory, "diagnostic.txt");
            TaskDialog.CommandAnswers.Enqueue(TaskDialogResult.CommandLink1);
            CommonDialog.SaveChoices.Enqueue(saveReport ? path : null);
            Equal(Result.Succeeded, f.Execute());
            var dialog = TaskDialog.ShownDialogs.Single();
            Equal("Fehlerdetails speichern …", dialog.CommandLinks[TaskDialogCommandLinkId.CommandLink1]);
            Contains("erste 15 von 22", dialog.ExpandedContent);
            Contains("Fehlende Länge 15", dialog.ExpandedContent);
            Check(!dialog.ExpandedContent.Contains("Fehlende Länge 16") && !dialog.ExpandedContent.Contains("600100"), "Dialog exceeded the detail cap");
            var picker = CommonDialog.Shown.Single();
            Equal(f.Data.Application.MainWindowHandle, picker.Owner);
            Check(picker.Dialog is SaveFileDialog { DefaultExt: ".txt", AddExtension: true, CheckPathExists: true,
                OverwritePrompt: false, CreateTestFile: false }, "Expected a non-creating text save picker");
            Equal(saveReport, File.Exists(path));
            if (!saveReport) return;
            var report = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(path));
            Contains("Teilergebnis", report);
            Contains(f.TemplatePath, report);
            Contains("Umfang: alle Modellelement-Instanzen", report);
            Contains("Element 600100", report);
            foreach (var index in Enumerable.Range(1, 22)) Contains($"Fehlende Länge {index} |", report);
            Check(!report.Contains("weitere Fehler nicht angezeigt"), "The saved report must not include the display cap");
        });
        foreach (bool confirm in new[] { false, true })
        Test("a diagnostic target is replaced only after explicit consent; confirmed=" + confirm, f =>
        {
            var template = f.Template(); AddMissingQuantity(template, "Fehlende Länge"); f.Remember(template);
            var path = Path.Combine(f.Directory, "diagnostic.txt");
            byte[] original = [0, 255, 7]; File.WriteAllBytes(path, original);
            TaskDialog.CommandAnswers.Enqueue(TaskDialogResult.CommandLink1);
            CommonDialog.SaveChoices.Enqueue(path);
            TaskDialog.Answers.Enqueue(confirm ? TaskDialogResult.Yes : TaskDialogResult.No);
            Equal(Result.Succeeded, f.Execute());
            var prompt = TaskDialog.Confirmations.Single();
            Equal(TaskDialogResult.No, prompt.DefaultButton);
            Contains(path, prompt.MainContent);
            if (confirm) Contains("Fehlende Länge", File.ReadAllText(path, Encoding.UTF8));
            else Check(original.SequenceEqual(File.ReadAllBytes(path)), "Declined diagnostic overwrite changed bytes");
            Equal(1, AvaQuantityRunStorage.SaveCount);
        });
        Test("fatal first run with a report uses only its own dialog and keeps Result.Failed", f =>
        {
            var template = f.Template(); template.Mappings.Clear(); f.Remember(template);
            f.Message = "a stale host message";
            var path = Path.Combine(f.Directory, "diagnostic.txt");
            TaskDialog.CommandAnswers.Enqueue(TaskDialogResult.CommandLink1);
            CommonDialog.SaveChoices.Enqueue(path);
            Equal(Result.Failed, f.Execute());
            Equal("", f.Message);
            Equal(0, AvaQuantityRunStorage.SaveCount);
            Equal(0, AvaQuantityRunWindowHost.ShowCount);
            Contains("Berechnung fehlgeschlagen", TaskDialog.ShownDialogs.Single().MainInstruction);
            Contains("At least one mapping is required", File.ReadAllText(path, Encoding.UTF8));
            Contains("System.IO.InvalidDataException", File.ReadAllText(path, Encoding.UTF8));
        });
        foreach (var defect in new[] { "spec", "storage" })
        Test("actual Execute omits a valueless wrong-" + defect + " identification but retains valid sibling elements", f =>
        {
            var template = f.Template();
            var badType = new FamilySymbol { Id = new(201) };
            badType.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("BGK",
                defect == "spec" ? SpecTypeId.Length : SpecTypeId.String.Text, 0d, StorageType.Double) { HasValue = false };
            badType.BuiltIns[BuiltInParameter.ALL_MODEL_TYPE_COMMENTS] = new("Typ", SpecTypeId.String.Text, "02", StorageType.String);
            f.Document.Elements.AddRange([badType, new FamilyInstance { Id = new(101), TypeId = badType.Id }]);
            f.Remember(template); f.ApproveAndSave();
            var outcome = f.Execute();
            f.NoOutput(); Equal(Result.Succeeded, outcome);
            Equal("429496", AvaQuantityRunStorage.LastRun!.Records.Single().RevitElementId);
            var details = TaskDialog.ShownDialogs.Single().ExpandedContent;
            Contains("Identification", details);
            Contains("Element 101", details);
            Contains(defect == "spec" ? "Parameterspezifikation" : "Zeichenfolge", details);
            Equal(0, CommonDialog.Shown.Count); Equal(0, TaskDialog.Confirmations.Count);
        });
        Test("partial result reports scope counts without writing quantities to any file", f =>
        {
            AvaQuantityViewSettingsStorage.Settings = new() { VisibleOnly = true };
            var template = f.Template();
            template.Mappings[0].Positions.Add(new() { LvItemId = "FirstItem", Quantity = new()
                { Source = new() { Kind = ParameterKind.LocalFamily, Name = "Absent", Spec = "LENGTH", Scope = ParameterScope.Instance }, Unit = "m" } });
            var unmatchedType = new FamilySymbol { Id = new(202) };
            unmatchedType.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("BGK", SpecTypeId.String.Text, "001", StorageType.String);
            unmatchedType.BuiltIns[BuiltInParameter.ALL_MODEL_TYPE_COMMENTS] = new("Typ", SpecTypeId.String.Text, "03", StorageType.String);
            f.Document.Elements.AddRange([new FamilyInstance { Id = new(101) }, unmatchedType,
                new FamilyInstance { Id = new(102), TypeId = unmatchedType.Id }]);
            foreach (var instance in f.Document.Elements.OfType<FamilyInstance>()) instance.VisibleInViews.Add(700);
            var original = new byte[] { 0, 255, 31, 128, 0 }; File.WriteAllBytes(f.Output, original);
            f.Remember(template); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute());
            Equal("429496", AvaQuantityRunStorage.LastRun!.Records.Single().RevitElementId);
            Check(original.SequenceEqual(File.ReadAllBytes(f.Output)), "Partial result replaced existing output");
            Equal(1, System.IO.Directory.GetFiles(f.Directory, "*.x31").Length);
            Equal(0, CommonDialog.Shown.Count); Equal(0, TaskDialog.Confirmations.Count);
            var dialog = TaskDialog.ShownDialogs.Single();
            Contains("Teilergebnis", dialog.MainInstruction); Check(dialog.MainContent.Length < 240, "Partial summary should stay concise");
            var details = dialog.ExpandedContent;
            Contains("Untersuchte Modellelemente: 3", details);
            Contains("Ohne vollständige BGK-/Typkennzeichnung: 1", details);
            Contains("Ohne passende BGK-/Typzuordnung: 1", details);
            Contains("Ermittelte Mengenzeilen: 1", details);
            Contains("1 Fehler", TaskDialog.ShownDialogs.Single().MainContent); Contains("Absent", details);
            Contains("Umfang: Revit-Ansichtssichtbarkeit in „Grundriss EG“", details);
            Contains("dauerhaft in Ansicht oder Kategorie sowie temporär ausgeblendete Elemente ausgeschlossen", details);
            Contains("Zoom-/Pan-Bildausschnitt nicht maßgeblich", details);
            Contains("Elemente außerhalb des Zuschneidebereichs können dennoch enthalten sein", details);
            Contains("keine pixelgenaue Sichtbarkeits- oder Verdeckungsprüfung", details);
        });
        Test("zero valid rows still report a concise failure with capped details and no native message", f =>
        {
            var template = f.Template();
            template.Mappings[0].Positions.Clear();
            for (var i = 1; i <= 22; i++) AddMissingQuantity(template, "Missing" + i);
            f.Remember(template); f.ApproveAndSave();
            Equal(Result.Failed, f.Execute()); f.NoOutput();
            Equal("", f.Message);
            var dialog = TaskDialog.ShownDialogs.Single();
            Contains("Mengenermittlung abgebrochen", dialog.MainInstruction);
            Contains("22 Fehler", dialog.MainContent); Contains("Ursache:", dialog.MainContent);
            Check(dialog.MainContent.Length < 240, "failure summary should stay concise");
            Contains("erste 15 von 22", dialog.ExpandedContent); Contains("7 weitere Fehler", dialog.ExpandedContent);
            Contains("Missing15", dialog.ExpandedContent); Check(!dialog.ExpandedContent.Contains("Missing16"), "Error detail limit ignored");
            Contains("Ermittelte Mengenzeilen: 0", dialog.ExpandedContent);
            Equal(0, AvaQuantityRunStorage.SaveCount);
            Equal(0, CommonDialog.Shown.Count);
        });
        Test("empty model returns no rows and no save dialog", f =>
        {
            f.Remember(f.Template()); f.Document.Elements.Clear();
            Equal(Result.Cancelled, f.Execute()); f.NoOutput();
            Contains("Keine Mengen ermittelt", TaskDialog.ShownDialogs.Single().MainInstruction);
            Check(TaskDialog.ShownDialogs.Single().MainContent.Length < 200, "empty-result summary should stay concise");
            Contains("Untersuchte Modellelemente: 0", TaskDialog.ShownDialogs.Single().ExpandedContent);
            Contains("Umfang: alle Modellelement-Instanzen im aktuellen Hauptmodell", TaskDialog.ShownDialogs.Single().ExpandedContent);
            Equal(0, CommonDialog.Shown.Count);
        });
        Test("empty visible-only result discloses the active view scope", f =>
        {
            f.Document.Elements.Remove(f.Instance);
            f.Document.Elements.Remove(f.Type);
            AvaQuantityViewSettingsStorage.Settings = new() { VisibleOnly = true };
            f.Remember(f.Template());
            Equal(Result.Cancelled, f.Execute());
            var details = TaskDialog.ShownDialogs.Single().ExpandedContent;
            Contains("Umfang: Revit-Ansichtssichtbarkeit in „Grundriss EG“", details);
            Contains("dauerhaft in Ansicht oder Kategorie sowie temporär ausgeblendete Elemente ausgeschlossen", details);
            Contains("Zoom-/Pan-Bildausschnitt nicht maßgeblich", details);
            Contains("Elemente außerhalb des Zuschneidebereichs können dennoch enthalten sein", details);
            Contains("keine pixelgenaue Sichtbarkeits- oder Verdeckungsprüfung", details);
            Equal(0, CommonDialog.Shown.Count);
        });
        Test("a recalculation containing only missing and unmatched marks reports neutral statistics and preserves the previous run", f =>
        {
            f.Remember(f.Template());
            Equal(Result.Succeeded, f.Execute());
            var previous = AvaQuantityRunStorage.LastRun;
            f.Type.BuiltIns[BuiltInParameter.ASSEMBLY_CODE].ReplaceValue("999");
            f.Document.Elements.Add(new FamilyInstance { Id = new(101) });

            Equal(Result.Cancelled, f.Recalculate(false, _ => throw new Exception("A zero-row run was presented")));
            Equal(previous, AvaQuantityRunStorage.LastRun);
            Equal(1, AvaQuantityRunStorage.SaveCount);
            Equal(1, Transaction.StartCount);
            var diagnostic = TaskDialog.ShownDialogs.Single();
            Equal("Keine Mengen ermittelt", diagnostic.MainInstruction);
            Equal(0, diagnostic.CommandLinks.Count);
            foreach (var summary in new[] { diagnostic.MainContent, f.Message })
            {
                Contains("Keine Mengen ermittelt", summary);
                Contains("1 ohne vollständige BGK-/Typkennzeichnung", summary);
                Contains("1 ohne passende BGK-/Typzuordnung", summary);
                Contains("Lauf bleibt unverändert", summary);
                Check(!summary.Contains("Fehler") && !summary.Contains("abgebrochen"), "No-result statistics were reported as an error or cancellation");
            }
        });
        Test("missing and unmatched marks are counted independently; types and annotations excluded", f =>
        {
            f.Remember(f.Template());
            f.Document.Elements.Remove(f.Instance);
            f.Document.Elements.Add(new FamilyInstance { Id = new(101) }); // no type/marks
            var otherType = new FamilySymbol { Id = new(202) };
            otherType.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("BGK", SpecTypeId.String.Text, "001", StorageType.String);
            otherType.BuiltIns[BuiltInParameter.ALL_MODEL_TYPE_COMMENTS] = new("Typ", SpecTypeId.String.Text, "03", StorageType.String);
            f.Document.Elements.AddRange([otherType, new FamilyInstance { Id = new(102), TypeId = otherType.Id },
                new ElementType { Id = new(900) }, new Element { Id = new(901), Category = null },
                new Element { Id = new(902), Category = new() { CategoryType = CategoryType.Annotation } }]);
            Equal(Result.Cancelled, f.Execute()); f.NoOutput(); var notice = TaskDialog.ShownDialogs.Single().ExpandedContent;
            Contains("Untersuchte Modellelemente: 2", notice); Contains("Typkennzeichnung: 1", notice); Contains("Typzuordnung: 1", notice);
        });
        foreach (var linkKind in new[] { "Revit", "CAD" })
        Test("actual Execute excludes matching " + linkKind + " link containers from host counts and saved rows", f =>
        {
            Element link = linkKind == "Revit" ? new RevitLinkInstance() : new ImportInstance { IsLinked = true };
            link.Id = new(501); link.TypeId = f.Instance.TypeId;
            f.Document.Elements.Add(link); f.Remember(f.Template()); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute());
            Equal(1, AvaQuantityRunStorage.LastRun!.Records.Count);
        });
        Test("compatible Revit quantity and LV units are converted before the persisted run", f =>
        {
            var template = f.Template(); template.Mappings[0].Positions[0].Quantity = new() { Source = new()
                { Kind = ParameterKind.ByName, Scope = ParameterScope.Instance, Name = "Länge", Spec = "LENGTH" }, Unit = "cm" };
            f.Instance.Parameters.Add(new("Länge", SpecTypeId.Length, 2d, StorageType.Double));
            f.Remember(template); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute());
            var record = AvaQuantityRunStorage.LastRun!.Records.Single();
            Equal("m", record.Unit);
            Equal(0.6096m, record.Result);
        });
        Test("incompatible quantity and LV unit blocks before confirmation", f =>
        {
            var template = f.Template(); template.Mappings[0].Positions[0].Quantity!.Unit = "St";
            f.Remember(template); TaskDialog.Answers.Enqueue(TaskDialogResult.No);
            Equal(Result.Failed, f.Execute()); f.NoOutput(); Equal(0, TaskDialog.Confirmations.Count);
            Contains("nicht umrechenbar", TaskDialog.ShownDialogs.Single().ExpandedContent);
        });
        Test("missing source LV snapshot is preserved for explicit X82 rejection, without blocking the takeoff", f =>
        {
            var template = f.Template(); template.LvCatalog = new(new("fixture", "test", ""), template.LvCatalog.Entries);
            f.Remember(template); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute());
            var run = AvaQuantityRunStorage.LastRun!;
            Check(string.IsNullOrEmpty(TemplateJson.Deserialize(run.TemplateJson).LvCatalog.Source.X82SnapshotBase64), "Missing X82 source was synthesized in the persisted template.");
            var rejected = false;
            try { AvaQuantityRunExport.SerializeX82(run); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "X82 export accepted a missing immutable source LV snapshot.");
        });
        Test("takeoff no longer opens any file writer before the unified run window", f =>
        {
            AvaQuantityViewSettingsStorage.Settings = new() { VisibleOnly = true };
            f.Instance.VisibleInViews.Add(700);
            f.Remember(f.Template()); TaskDialog.Answers.Enqueue(TaskDialogResult.Yes);
            CommonDialog.SaveChoices.Enqueue(Path.Combine(f.Directory, "missing-directory", "takeoff.x31"));
            Equal(Result.Succeeded, f.Execute());
            Equal(1, AvaQuantityRunWindowHost.ShowCount);
            Equal(0, CommonDialog.Shown.Count);
        });
        Test("invalid chosen JSON fails without file or remembered invalid path", f =>
        {
            File.WriteAllText(f.TemplatePath, "{broken"); CommonDialog.OpenChoices.Enqueue(f.TemplatePath);
            Equal(Result.Failed, f.Execute()); f.NoOutput(); Check(!File.Exists(f.Settings), "Invalid template remembered");
        });
        Test("invalid remembered template can be replaced by choosing a valid one", f =>
        {
            f.Remember(f.Template()); File.WriteAllText(f.TemplatePath, "{broken");
            var valid = Path.Combine(f.Directory, "valid.json"); File.WriteAllText(valid, TemplateJson.Serialize(f.Template()));
            CommonDialog.OpenChoices.Enqueue(valid); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute()); Check(AvaQuantityRunStorage.LastRun != null, "Recovery did not persist the run");
            Equal(valid, new AvaWorkspace().LastTemplatePath!);
        });
        Test("stale export paths cannot overwrite the active template or workspace settings during takeoff", f =>
        {
            f.Remember(f.Template()); var templateBytes = File.ReadAllBytes(f.TemplatePath); var settingsBytes = File.ReadAllBytes(f.Settings);
            foreach (var protectedPath in new[] { f.TemplatePath, f.Settings })
            {
                TaskDialog.Answers.Enqueue(TaskDialogResult.Yes); CommonDialog.SaveChoices.Enqueue(protectedPath);
                Equal(Result.Succeeded, f.Execute());
                Check(templateBytes.SequenceEqual(File.ReadAllBytes(f.TemplatePath)), "Template overwritten by X31");
                Check(settingsBytes.SequenceEqual(File.ReadAllBytes(f.Settings)), "Workspace overwritten by X31");
            }
        });
        Test("invalid remembered template selection can be cancelled without touching it", f =>
        {
            f.Remember(f.Template()); File.WriteAllText(f.TemplatePath, "{broken"); CommonDialog.OpenChoices.Enqueue(null);
            Equal(Result.Cancelled, f.Execute()); f.NoOutput(); Equal("{broken", File.ReadAllText(f.TemplatePath));
            Equal(0, TaskDialog.Confirmations.Count);
        });
        Test("template picker is Revit-owned; exports are deferred to the modeless run window", f =>
        {
            File.WriteAllText(f.TemplatePath, TemplateJson.Serialize(f.Template()));
            CommonDialog.OpenChoices.Enqueue(f.TemplatePath); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute());
            Equal(1, CommonDialog.Shown.Count);
            Check(CommonDialog.Shown.Single(s => s.Dialog is OpenFileDialog).Owner == f.Data.Application.MainWindowHandle, "Template picker Revit owner missing");
            Equal(1, System.Windows.Window.Created); Equal(System.Windows.Window.Created, System.Windows.Window.Closed);
        });
        Test("native template picker does not depend on a synthetic WPF owner", f =>
        {
            f.Data.Application.MainWindowHandle = IntPtr.Zero;
            File.WriteAllText(f.TemplatePath, TemplateJson.Serialize(f.Template()));
            CommonDialog.OpenChoices.Enqueue(f.TemplatePath); f.ApproveAndSave();
            Equal(Result.Succeeded, f.Execute()); Equal(IntPtr.Zero, CommonDialog.Shown.Single().Owner);
            Equal(0, System.Windows.Window.Created);
        });
        Test("persisted calculation retains full Revit ID for later export", f =>
        {
            f.Remember(f.Template()); f.ApproveAndSave(); Equal(Result.Succeeded, f.Execute());
            Equal("429496", AvaQuantityRunStorage.LastRun!.Records.Single().RevitElementId);
        });
        Console.WriteLine($"Execute integration with Revit/UI/Win32 doubles and real core/writer: {passed} passed; {failed} failed (not a Revit-host test)");
        if (failed != 0) Environment.ExitCode = 1;
    }

    private static (ParameterSource Source, Parameter Parameter) AddShared(AvaTemplate template, Element owner,
        string name, string spec, ForgeTypeId modelSpec, StorageType storage)
    {
        var guid = Guid.NewGuid();
        template.ParameterCatalog.Entries.Add(new(guid, name, spec, "Test"));
        var parameter = new Parameter(name, modelSpec, null, storage, guid);
        owner.Parameters.Add(parameter);
        return (new() { Kind = ParameterKind.SharedGuid, SharedGuid = guid, Name = name, Spec = spec,
            Scope = owner is ElementType ? ParameterScope.Type : ParameterScope.Instance }, parameter);
    }

    private static void AddDirect(AvaTemplate template, ParameterSource source) =>
        template.Mappings[0].Positions.Add(new() { LvItemId = "FirstItem", Quantity = new() { Source = source, Unit = "m" } });

    private static void AddMissingQuantity(AvaTemplate template, string name) =>
        template.Mappings[0].Positions.Add(new() { LvItemId = "FirstItem", Quantity = new()
            { Source = new() { Kind = ParameterKind.LocalFamily, Name = name, Spec = "LENGTH", Scope = ParameterScope.Instance }, Unit = "m" } });

    private sealed class Fixture : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "hermes", "cache", "scratch"), "bimassist-command-" + Guid.NewGuid().ToString("N"));
        public string Settings => Path.Combine(Directory, "workspace.json");
        public string ChoiceSettings => Path.Combine(Directory, "parameter-choices.json");
        public string TemplatePath => Path.Combine(Directory, "template.json");
        public string Output => Path.Combine(Directory, "takeoff.x31");
        public Document Document { get; } = new() { Title = "Testprojekt", PathName = @"C:\model\project.rvt" };
        public FamilyInstance Instance { get; } = new() { Id = new(429496), TypeId = new(200), UniqueId = "actual-element-unique-identity" };
        public FamilySymbol Type { get; } = new() { Id = new(200), Family = new() { Name = "Sample family" }, Name = "Sample type" };
        public ExternalCommandData Data { get; } = new();
        public string Message = "";
        private readonly string? previousSettings;
        private readonly string? previousChoiceSettings;
        public Fixture()
        {
            System.IO.Directory.CreateDirectory(Directory);
            previousSettings = Environment.GetEnvironmentVariable("BIMASSIST_AVA_WORKSPACE_SETTINGS");
            previousChoiceSettings = Environment.GetEnvironmentVariable("BIMASSIST_AVA_PARAMETER_CHOICES");
            Environment.SetEnvironmentVariable("BIMASSIST_AVA_WORKSPACE_SETTINGS", Settings);
            Environment.SetEnvironmentVariable("BIMASSIST_AVA_PARAMETER_CHOICES", ChoiceSettings);
            TaskDialog.Reset(); CommonDialog.Reset(); AvaQuantityRunStorage.Reset(); AvaQuantityViewSettingsStorage.Reset();
            AvaComputedElementStorage.Stored = []; AvaComputedElementStorage.SaveCount = 0; AvaComputedElementStorage.RejectSave = false;
            BIMassist.Ava.Views.ParameterChoiceWindow.Reset();
            System.Windows.Window.Created = System.Windows.Window.Closed = 0;
            Transaction.Reset();
            BIMassist.Ava.Revit.AvaQuantityRunWindowHost.Reset();
            var symbol = Type;
            symbol.BuiltIns[BuiltInParameter.ASSEMBLY_CODE] = new("BGK", SpecTypeId.String.Text, "001", StorageType.String);
            symbol.BuiltIns[BuiltInParameter.ALL_MODEL_TYPE_COMMENTS] = new("Typ", SpecTypeId.String.Text, "02", StorageType.String);
            var activeView = new Autodesk.Revit.DB.View { Id = new(700), Name = "Grundriss EG", Category = null };
            Document.Elements.AddRange([Instance, symbol, activeView]); Data.Application.ActiveUIDocument = new(Document) { ActiveView = activeView };
        }
        public AvaTemplate Template()
        {
            var stamp = new SourceStamp("fixture", "test", "");
            return new() { Name = "Ausführungstest", ReviewScope = "alle Hauptmodellinstanzen",
                BgkCatalog = new(stamp, [new("001", "Group", "Category", [new("02", "Type")])]),
                LvCatalog = CatalogReaders.ReadX82(new MemoryStream(Encoding.UTF8.GetBytes(X82)), "missing-source.x82"),
                Mappings = [new() { BgkKey = "001", TypeNumber = "02", Positions = [new() { LvItemId = "FirstItem",
                    Quantity = new() { Kind = QuantityKind.Constant, Source = null, ConstantValue = 2, Unit = "m" } }] }] };
        }
        public void Remember(AvaTemplate template) { File.WriteAllText(TemplatePath, TemplateJson.Serialize(template)); new AvaWorkspace().Remember(TemplatePath); }
        public void ApproveAndSave() { TaskDialog.Answers.Enqueue(TaskDialogResult.Yes); CommonDialog.SaveChoices.Enqueue(Output); }
        public Result Execute() => new AvaQuantityTakeoffCommand().Execute(Data, ref Message, new ElementSet());
        public Result Recalculate(bool visibleOnly, Action<AvaQuantityRun> present)
        {
            var method = typeof(AvaQuantityTakeoffCommand).GetMethod("Recalculate",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic,
                [typeof(UIApplication), typeof(bool), typeof(Action<AvaQuantityRun>), typeof(string).MakeByRefType()]);
            Check(method != null && method.IsAssembly && method.GetParameters()[3].IsOut,
                "Missing exact internal static Recalculate callback interface");
            return AvaQuantityTakeoffCommand.Recalculate(Data.Application, visibleOnly, present, out Message);
        }
        public void NoOutput() { Check(!System.IO.Directory.EnumerateFiles(Directory, "*.x31", SearchOption.AllDirectories).Any(), "Unexpected output on failure/cancellation"); }
        public void Dispose()
        {
            Environment.SetEnvironmentVariable("BIMASSIST_AVA_WORKSPACE_SETTINGS", previousSettings);
            Environment.SetEnvironmentVariable("BIMASSIST_AVA_PARAMETER_CHOICES", previousChoiceSettings);
            System.IO.Directory.Delete(Directory, true);
        }
    }
    private static void Test(string name, Action<Fixture> action)
    {
        using var f = new Fixture();
        try { action(f); passed++; Console.WriteLine("PASS " + name); }
        catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message + "; command message: " + f.Message); }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Equal<T>(T expected, T actual) { if (!Equals(expected, actual)) throw new Exception($"Expected {expected}; got {actual}"); }
    private static void Contains(string expected, string actual) => Check(actual.Contains(expected, StringComparison.Ordinal), "Missing " + expected + " in " + actual);
}
