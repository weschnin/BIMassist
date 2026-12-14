using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using BIMassist.Ava.Core;
using BIMassist.Ava.Revit;

namespace BIMassist.Core;

internal sealed class BgkClearSelectionSession : IExternalEventHandler
{
    private readonly UIApplication application;
    private readonly ExternalEvent? externalEvent;
    private Action<string>? report;
    private Request? selection, pending;
    private bool closed, executing, disposed;

    private Transaction? transaction;
    private Document? writeDocument;
    private Target[] writeTargets = [];
    private bool commitRequested;
    private string? failure, completion, lastRecoveryStatus;

    private sealed record Request(Document Document, ElementId[] Ids);
    private sealed record Selected(ElementId Id, string UniqueId, ElementId TypeId);
    private sealed record Target(ElementId Id, string UniqueId, string Label, int SelectedCount, int TotalCount,
        string? Code, string? TypeNumber, string? Description)
    {
        internal IEnumerable<(BgkTypeField Field, string? OldValue)> Values()
        {
            yield return (BgkTypeField.Code, Code);
            yield return (BgkTypeField.TypeNumber, TypeNumber);
            yield return (BgkTypeField.TypeDescription, Description);
        }
    }
    private sealed record UnmarkedType(ElementId Id, string UniqueId);
    private sealed record Plan(Selected[] Selection, Target[] Targets, UnmarkedType[] UnmarkedTypes)
    {
        internal bool Matches(Plan other) => Selection.SequenceEqual(other.Selection)
            && Targets.SequenceEqual(other.Targets) && UnmarkedTypes.SequenceEqual(other.UnmarkedTypes);
    }

    internal bool IsBusy => executing || pending != null || transaction != null;

    internal BgkClearSelectionSession(UIApplication application, Action<string> report, bool ownExternalEvent = true)
    {
        this.application = application;
        this.report = report;
        if (ownExternalEvent) externalEvent = ExternalEvent.Create(this);
        try { application.Idling += OnIdling; }
        catch { externalEvent?.Dispose(); throw; }
    }

    // Called from Revit callbacks, not WPF. Deliberately do not use the assignment
    // command's fallback selection: an empty or changed live selection must stop a clear.
    internal void CaptureSelection(Document? document, IEnumerable<ElementId> ids)
    {
        if (!closed) selection = document == null ? null : new Request(document, ids.Distinct().OrderBy(id => id.Value).ToArray());
    }

    internal void Queue()
    {
        if (closed) return;
        if (executing || pending != null || transaction != null)
        {
            Notify("Die vorherige BGK-Löschung wird noch verarbeitet.");
            return;
        }
        if (selection is not { Ids.Length: > 0 } request)
        {
            Notify("Bitte zuerst Elemente im Revit-Modell auswählen.");
            return;
        }
        pending = request;
        try
        {
            var result = externalEvent!.Raise();
            if (result is ExternalEventRequest.Accepted or ExternalEventRequest.Pending) return;
            Notify("Revit hat die BGK-Löschung nicht angenommen: " + result);
        }
        catch (Exception ex) { Notify("BGK-Löschung konnte nicht gestartet werden: " + ex.Message); }
        pending = null;
    }

    internal void RunInContext(UIApplication app, Document document, IEnumerable<ElementId> ids)
    {
        if (closed || IsBusy) return;
        CaptureSelection(document, ids);
        if (selection is not { Ids.Length: > 0 } request)
        {
            Notify("Bitte zuerst Elemente im Revit-Modell auswählen.");
            return;
        }
        pending = request;
        Execute(app);
    }

    public void Execute(UIApplication app)
    {
        if (closed || executing || pending is not { } request) return;
        pending = null;
        executing = true;
        try
        {
            var document = ValidateContext(app, request);
            var plan = ReadPlan(document, request.Ids);
            if (!Confirm(document.Title, plan))
            {
                Notify("BGK-Löschung abgebrochen. Keine Daten geändert.");
                return;
            }
            if (closed) return;
            document = ValidateContext(app, request);
            if (!plan.Matches(ReadPlan(document, request.Ids)))
                throw new InvalidOperationException("Typparameter oder betroffene Instanzen haben sich geändert. Bitte erneut bestätigen.");
            Write(document, plan.Targets);
        }
        catch (Exception ex) { Notify("BGK-Daten nicht gelöscht: " + ex.Message); }
        finally { executing = false; ReleaseIfClosed(); }
    }

    private static Document ValidateContext(UIApplication app, Request request)
    {
        var uiDoc = app.ActiveUIDocument;
        var document = uiDoc?.Document;
        if (document == null || !request.Document.IsValidObject || !request.Document.Equals(document) || !document.IsValidObject)
            throw new InvalidOperationException("Das aktive Revit-Dokument hat sich geändert.");
        if (document.IsFamilyDocument || document.IsReadOnly || document.IsModifiable)
            throw new InvalidOperationException("Die BGK-Löschung benötigt ein beschreibbares Revit-Projekt ohne laufende Transaktion.");
        if (!request.Ids.ToHashSet().SetEquals(uiDoc!.Selection.GetElementIds()))
            throw new InvalidOperationException("Die Revit-Auswahl hat sich geändert. Bitte Elemente erneut auswählen und den Button erneut auslösen.");
        return document;
    }

    private static Plan ReadPlan(Document document, ElementId[] ids)
    {
        var selected = ids.Select(id =>
        {
            var element = document.GetElement(id);
            if (element is not { IsValidObject: true, Category.CategoryType: CategoryType.Model }
                || element is ElementType or RevitLinkInstance)
                throw new InvalidOperationException($"Element {id.Value} ist keine gültige lokale Modellinstanz mit Typ.");
            var typeId = element.GetTypeId();
            if (typeId == ElementId.InvalidElementId)
                throw new InvalidOperationException($"Element {id.Value} hat keinen Revit-Typ.");
            return new Selected(id, element.UniqueId, typeId);
        }).ToArray();

        var marked = new List<Target>();
        var unmarked = new List<UnmarkedType>();
        foreach (var group in selected.GroupBy(entry => entry.TypeId).OrderBy(group => group.Key.Value))
        {
            var id = group.Key;
            if (document.GetElement(id) is not ElementType { IsValidObject: true } type)
                throw new InvalidOperationException($"Der Typ {id.Value} konnte nicht ermittelt werden.");
            var (familyName, typeName) = BgkReferenceImportWriter.Key(type);
            var label = $"{familyName} / {typeName} (Typ-ID {id.Value})";
            var codeParameter = GetText(type, BgkTypeField.Code);
            var code = codeParameter.AsString();
            if (string.IsNullOrWhiteSpace(code))
            {
                unmarked.Add(new(id, type.UniqueId));
                continue;
            }
            RequireWritable(BgkTypeField.Code, codeParameter, code);
            marked.Add(new Target(id, type.UniqueId, label, group.Count(), 0, code,
                ReadWritable(BgkTypeField.TypeNumber), ReadWritable(BgkTypeField.TypeDescription)));

            string? ReadWritable(BgkTypeField field)
            {
                var parameter = GetText(type, field);
                var oldValue = parameter.AsString();
                RequireWritable(field, parameter, oldValue);
                return oldValue;
            }

            void RequireWritable(BgkTypeField field, Parameter parameter, string? oldValue)
            {
                if (!string.IsNullOrEmpty(oldValue) && parameter.IsReadOnly)
                    throw new InvalidOperationException($"{BgkReferenceImportWriter.FieldName(field)} ist schreibgeschützt: {label}.");
            }
        }
        if (marked.Count == 0)
            throw new InvalidOperationException("Kein ausgewählter Typ hat einen Baugruppencode. Typkommentare und Beschreibungen bleiben erhalten.");
        var targets = marked.ToArray();
        var counts = targets.ToDictionary(target => target.Id, _ => 0);
        // Count across the project, including instances not selected, visible, or in this view.
        using (var collector = new FilteredElementCollector(document).WhereElementIsNotElementType())
        {
            foreach (var element in collector)
            {
                var typeId = element.GetTypeId();
                if (counts.TryGetValue(typeId, out var count)) counts[typeId] = count + 1;
            }
        }
        for (int i = 0; i < targets.Length; i++)
        {
            var target = targets[i];
            var count = counts[target.Id];
            if (count < target.SelectedCount)
                throw new InvalidOperationException($"Die Instanzen konnten nicht eindeutig ermittelt werden: {target.Label}.");
            targets[i] = target with { TotalCount = count };
        }
        return new Plan(selected, targets, unmarked.ToArray());
    }

    private static bool Confirm(string project, Plan plan)
    {
        var details = string.Join("\n", plan.Targets.Select(target =>
            $"• {target.Label}: {InstanceCount(target.TotalCount)} ({target.SelectedCount} ausgewählt)"));
        int skipped = plan.UnmarkedTypes.Length;
        if (skipped > 0)
            details += $"\n\nÜbersprungen: {skipped} {(skipped == 1 ? "Typ" : "Typen")} ohne Baugruppencode.";
        return new TaskDialog("BGK-Daten löschen")
        {
            MainInstruction = "BGK-Daten an den ausgewählten Revit-Typen löschen?",
            MainContent = $"Projekt: {project}\n\nGeleert werden Baugruppencode, Typnummer (Typkommentare) und Beschreibung. "
                + "Die Änderung wirkt auf alle Instanzen dieser Typen, auch auf nicht ausgewählte. "
                + "Modellelemente und der BGK-Katalog bleiben erhalten.\n\n" + details,
            CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
            DefaultButton = TaskDialogResult.No
        }.Show() == TaskDialogResult.Yes;
    }

    private void Write(Document document, Target[] targets)
    {
        transaction = new Transaction(document, "BGK-Daten löschen");
        writeDocument = document;
        writeTargets = targets;
        commitRequested = false;
        failure = completion = lastRecoveryStatus = null;
        try
        {
            if (transaction.Start() != TransactionStatus.Started)
                throw new InvalidOperationException("Revit konnte die Transaktion nicht starten.");
            transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions().SetForcedModalHandling(true));
            foreach (var target in targets)
            {
                var type = GetType(document, target);
                foreach (var (field, oldValue) in target.Values())
                {
                    var parameter = GetText(type, field);
                    if (!string.Equals(parameter.AsString(), oldValue, StringComparison.Ordinal))
                        throw new InvalidOperationException($"Typwerte haben sich geändert: {target.Label}.");
                    if (!string.IsNullOrEmpty(oldValue) && (parameter.IsReadOnly || !parameter.Set(string.Empty)))
                        throw new InvalidOperationException($"{BgkReferenceImportWriter.FieldName(field)} konnte nicht geleert werden: {target.Label}.");
                }
            }
            VerifyEmpty(document, targets);
            commitRequested = true;
            var status = transaction.Commit();
            if (status is not (TransactionStatus.Committed or TransactionStatus.Pending))
                failure = $"Revit hat die Transaktion nicht übernommen ({status}).";
        }
        catch (Exception ex) { failure = ex.Message; }
        finally { Resolve(); }
    }

    private static ElementType GetType(Document document, Target target) =>
        document.GetElement(target.Id) is ElementType { IsValidObject: true } type && type.UniqueId == target.UniqueId
            ? type : throw new InvalidOperationException($"Der bestätigte Typ fehlt: {target.Label}.");

    private static Parameter GetText(ElementType type, BgkTypeField field) => BgkReferenceImportWriter.TextParameter(type, field)
        ?? throw new InvalidOperationException($"{BgkReferenceImportWriter.FieldName(field)} fehlt oder ist kein Textparameter am Typ {type.Id.Value}.");

    private static void VerifyEmpty(Document document, Target[] targets)
    {
        foreach (var target in targets)
        {
            var type = GetType(document, target);
            foreach (var (field, _) in target.Values())
                if (!string.IsNullOrEmpty(GetText(type, field).AsString()))
                    throw new InvalidOperationException($"Rückleseprüfung fehlgeschlagen: {BgkReferenceImportWriter.FieldName(field)}, {target.Label}.");
        }
    }

    private void Resolve()
    {
        if (transaction is not { } current) return;
        var recovery = X31ReviewTransactionRecovery.Resolve(current.GetStatus, current.RollBack,
            TransactionStatus.Started, TransactionStatus.Pending,
            status => status is TransactionStatus.Uninitialized or TransactionStatus.Committed or TransactionStatus.RolledBack);
        if (!recovery.CanDispose)
        {
            NotifyRecovery("BGK-Löschung noch nicht bestätigt; Revit verarbeitet die Transaktion."
                + (recovery.Error == null ? "" : " " + recovery.Error.Message));
            return;
        }
        completion ??= DescribeOutcome(recovery.Status);
        try { current.Dispose(); }
        catch (Exception ex)
        {
            NotifyRecovery(completion + " Transaktionsbereinigung ausstehend: " + ex.Message);
            return;
        }
        transaction = null;
        writeDocument = null;
        writeTargets = [];
        NotifyRecovery(completion);
    }

    private string DescribeOutcome(TransactionStatus status)
    {
        if (status != TransactionStatus.Committed)
            return "BGK-Daten nicht gelöscht. " + (failure ?? "Die Transaktion wurde zurückgesetzt.");
        if (!commitRequested)
            return "Revit meldet einen Commit, die BGK-Löschung konnte jedoch nicht bestätigt werden. " + failure;
        try { VerifyEmpty(writeDocument!, writeTargets); }
        catch (Exception ex) { return "Transaktion übernommen, BGK-Löschung aber nicht bestätigt: " + ex.Message; }
        var typeCount = writeTargets.Length == 1 ? "1 Revit-Typ" : $"{writeTargets.Length} Revit-Typen";
        return $"BGK-Daten an {typeCount} gelöscht und geprüft. Betroffen: {InstanceCount(writeTargets.Sum(target => target.TotalCount))}.";
    }

    private static string InstanceCount(int count) => count == 1 ? "1 Instanz" : $"{count} Instanzen";

    private void OnIdling(object? sender, IdlingEventArgs args)
    {
        if (executing) return;
        executing = true;
        try { Resolve(); }
        finally { executing = false; ReleaseIfClosed(); }
    }

    // A WPF close clears the target immediately but lets Idling unsubscribe in API
    // context. An unfinished transaction always retains its recovery subscription.
    internal void Close(bool inApiContext = true)
    {
        closed = true;
        selection = pending = null;
        report = null;
        if (inApiContext) ReleaseIfClosed();
    }

    private void ReleaseIfClosed()
    {
        if (!closed || executing || disposed || transaction != null) return;
        application.Idling -= OnIdling;
        externalEvent?.Dispose();
        disposed = true;
    }

    private void NotifyRecovery(string message)
    {
        if (lastRecoveryStatus == message) return;
        lastRecoveryStatus = message;
        Notify(message);
    }

    private void Notify(string message) { try { report?.Invoke(message); } catch { } }

    public string GetName() => "BIMassist – BGK-Daten löschen";
}
