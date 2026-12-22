using System.Windows;
using System.Windows.Input;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Views;
using BIMassist.Commands;
using BIMassist.Core;
using W = System.Windows.Controls;

namespace BIMassist.Ava.Revit;

/// <summary>Adapter for the established model workflows. Only Execute accesses Revit.</summary>
internal sealed class AvaBgkRevitActions(AvaTemplateWindow editor)
{
    private BgkClearSelectionSession? clear;
    private BgkReferenceImportSession? reference;
    private AvaInvalidBgkIsolationSession? invalidIsolation;
    private BgkAssignExternalEventHandler? assignment;
    private Window? prompt;
    private bool closed;

    private sealed record TransferReference(Document Source) : BgkRevitRequest;

    internal void Execute(UIApplication application, BgkRevitRequest request, Func<bool> isCurrent,
        Action<BgkRevitRequest> enqueue)
    {
        if (closed || !isCurrent()) return;
        if (clear?.IsBusy == true || reference?.IsBusy == true || invalidIsolation?.IsBusy == true || assignment?.HasPendingProjectWrite == true)
        {
            Status("Die vorherige BGK-Modellaktion wird noch verarbeitet.");
            return;
        }
        if (prompt is { IsVisible: true } existing)
        {
            existing.Activate();
            Status("Bitte zuerst das geöffnete BGK-Optionsfenster abschließen.");
            return;
        }

        var uiDocument = application.ActiveUIDocument!;
        var document = uiDocument.Document;
        // Selecting elements is read-only and remains available in a read-only
        // project or while a caller-owned transaction is active.
        if (request is not (BgkRevitRequest.SelectInvalidBgk or BgkRevitRequest.SelectQuantityExcluded { Isolate: false })
            && (document.IsReadOnly || document.IsModifiable))
            throw new InvalidOperationException("Die BGK-Modellaktion benötigt ein beschreibbares Revit-Projekt ohne laufende Transaktion.");
        var settings = Properties.Settings.Default;
        switch (request)
        {
            case BgkRevitRequest.SetQuantityExclusion change:
                SetQuantityExclusion(application, document, change.Exclude, isCurrent);
                break;
            case BgkRevitRequest.SelectQuantityExcluded show:
                var excludedView = document.ActiveView;
                var excludedIds = X31ReviewViewCandidates.FindExcluded(document, excludedView);
                if (!isCurrent()) return;
                if (!show.Isolate)
                    uiDocument.Selection.SetElementIds(excludedIds.ToArray());
                else if (excludedIds.Count > 0)
                {
                    uiDocument.Selection.SetElementIds(Array.Empty<ElementId>());
                    invalidIsolation ??= new AvaInvalidBgkIsolationSession(application, Status);
                    invalidIsolation.Isolate(document, excludedView, excludedIds, isCurrent, excluded: true);
                    break;
                }
                Status(excludedIds.Count == 0 ? "Keine sichtbaren Modellelemente mit Mengenausschluss gefunden."
                    : $"{excludedIds.Count} sichtbare Modellelemente mit Mengenausschluss ausgewählt.");
                break;
            case BgkRevitRequest.IsolateInvalidBgk isolate:
                if (!IsCatalogCurrent(isolate.Catalog)) break;
                var activeView = document.ActiveView;
                var isolateIds = AvaInvalidBgkCandidates.Find(document, activeView, isolate.Catalog.TemplateJson);
                if (!isCurrent() || !IsCatalogCurrent(isolate.Catalog)) return;
                uiDocument.Selection.SetElementIds(new List<ElementId>());
                if (isolateIds.Count == 0)
                {
                    Status("Keine sichtbaren Modellelemente ohne gültige BGK-/Typzuordnung gefunden. Die temporäre Sichtbarkeit bleibt unverändert.");
                    break;
                }
                invalidIsolation ??= new AvaInvalidBgkIsolationSession(application, Status);
                invalidIsolation.RunInContext(document, activeView, isolateIds, isCurrent);
                break;
            case BgkRevitRequest.SelectInvalidBgk select:
                if (!IsCatalogCurrent(select.Catalog)) break;
                var invalidIds = AvaInvalidBgkCandidates.Find(document, document.ActiveView, select.Catalog.TemplateJson);
                if (!isCurrent()) return;
                uiDocument.Selection.SetElementIds(invalidIds.ToList());
                Status(invalidIds.Count == 0 ? "Keine sichtbaren Modellelemente ohne gültige BGK-/Typzuordnung gefunden."
                    : $"{invalidIds.Count} sichtbare Modellelemente ohne gültige BGK-/Typzuordnung ausgewählt.");
                break;
            case BgkRevitRequest.Assign assign:
                var ids = uiDocument.Selection.GetElementIds().ToList();
                EnsureNoExclusions(document, ids);
                assignment = new BgkAssignExternalEventHandler { Report = Status, CanContinue = isCurrent };
                assignment.TrySetRequest(new BgkAssignRequest
                {
                    Mode = AssignMode.ProjectSelection, TargetDocument = document, ElementIds = ids,
                    BgkKey = assign.Type.Key, BgkDescription = assign.Type.Description,
                    TypNummer = assign.Type.Number, Typbeschreibung = assign.Type.TypeDescription,
                    AvaProjectTypeOnly = true
                });
                Status(ids.Count == 0 ? "Bitte Elemente im Modell auswählen und mit ENTER bestätigen …" : "BGK-Daten werden zugewiesen …");
                assignment.Execute(application);
                break;
            case BgkRevitRequest.Clear:
                EnsureNoExclusions(document, uiDocument.Selection.GetElementIds());
                clear ??= new BgkClearSelectionSession(application, Status, ownExternalEvent: false);
                clear.RunInContext(application, document, uiDocument.Selection.GetElementIds());
                break;
            case BgkRevitRequest.ChooseReference:
                var sources = BgkReferenceImportWorkflow.References(application, document);
                if (sources.Length == 0)
                    throw new InvalidOperationException("Es ist kein weiteres geöffnetes Projekt als Referenz verfügbar.");
                var choice = new W.ComboBox { ItemsSource = sources.Select(BgkReferenceImportWorkflow.DocumentLabel).ToArray(), SelectedIndex = 0 };
                var referencePanel = new W.StackPanel();
                EditorUi.Field(referencePanel, "Geöffnetes Projekt (das aktive Projekt ist ausgeschlossen)", choice);
                ShowOptions("BGK-Referenzprojekt auswählen", referencePanel, "Auswählen",
                    () => choice.SelectedIndex >= 0 ? new TransferReference(sources[choice.SelectedIndex]) : null, enqueue);
                break;
            case TransferReference transfer:
                reference ??= new BgkReferenceImportSession(application, Status, ownExternalEvent: false);
                reference.RunInContext(application, document, out _, (_, choices) =>
                    choices.SingleOrDefault(candidate => candidate.Equals(transfer.Source))
                        ?? throw new InvalidOperationException("Das gewählte Referenzprojekt ist nicht mehr verfügbar."), isCurrent);
                break;
            case BgkRevitRequest.ChooseTextSize text:
                if (text.Types.Count == 0) throw new InvalidOperationException("Mindestens ein BGK-Typ muss verfügbar sein.");
                var typeList = new W.ListBox
                {
                    SelectionMode = W.SelectionMode.Extended,
                    MinHeight = 90,
                    MaxHeight = 190
                };
                W.ScrollViewer.SetVerticalScrollBarVisibility(typeList, W.ScrollBarVisibility.Auto);
                for (int i = 0; i < text.Types.Count; i++)
                {
                    var type = text.Types[i];
                    typeList.Items.Add(new W.ListBoxItem
                    {
                        Content = $"{type.Key} · Typ {type.Number} — {type.TypeDescription}",
                        Tag = type,
                        IsSelected = i == 0
                    });
                }
                var height = EditorUi.Input(); height.Text = settings.Bgk3DTextHeightMm;
                var depth = EditorUi.Input(); depth.Text = settings.Bgk3DTextDepthMm;
                var sizePanel = new W.StackPanel();
                EditorUi.Field(sizePanel, "BGK-Typen (Strg/Umschalt für Mehrfachauswahl)", typeList);
                EditorUi.Field(sizePanel, "Schrifthöhe [mm]", height);
                EditorUi.Field(sizePanel, "Extrusionstiefe [mm]", depth);
                ShowOptions("BGK-3DText generieren", sizePanel, "Generieren", () =>
                {
                    var selectedTypes = typeList.SelectedItems.OfType<W.ListBoxItem>()
                        .Select(item => item.Tag).OfType<BgkRevitType>().ToArray();
                    if (selectedTypes.Length == 0)
                        throw new InvalidOperationException("Bitte mindestens einen BGK-Typ auswählen.");
                    CreateBatch(selectedTypes);
                    if (!Bgk3DTextSpec.TrySize(height.Text, depth.Text, out _, out _, out var error))
                        throw new InvalidOperationException(error);
                    return new BgkRevitRequest.GenerateText(selectedTypes, height.Text, depth.Text);
                }, enqueue);
                break;
            case BgkRevitRequest.GenerateText generate:
                var batch = CreateBatch(generate.Types);
                if (!Bgk3DTextSpec.TrySize(generate.Height, generate.Depth, out var h, out var d, out var invalid))
                    throw new InvalidOperationException(invalid);
                Status($"3DText wird erstellt: {batch.PlacementTypeName} …");
                new Bgk3DTextExternalEventHandler
                {
                    TargetDocument = document, Request = batch, HeightMm = h, DepthMm = d,
                    Report = Status, CanContinue = isCurrent
                }.Execute(application);
                break;
        }
    }

    private sealed record ExclusionElement(ElementId Id, string UniqueId, ElementId TypeId);
    private sealed record ExclusionType(ElementId Id, string UniqueId, string Label, string Before, string After, int Instances);
    private sealed record ExclusionPlan(ExclusionElement[] Selection, ExclusionType[] Changes);

    private void SetQuantityExclusion(UIApplication app, Document document, bool exclude, Func<bool> isCurrent)
    {
        if (document.IsFamilyDocument || document.IsLinked)
            throw new InvalidOperationException("Der Mengenausschluss ist nur im aktiven Hauptprojekt verfügbar.");
        var plan = ReadPlan(app.ActiveUIDocument!.Selection.GetElementIds());
        if (plan.Changes.Length == 0)
        {
            Status(exclude ? "Die ausgewählten Typen sind bereits für die Mengenermittlung ausgeschlossen."
                : "Die ausgewählten Typen tragen keinen Mengenausschluss.");
            return;
        }
        string title = exclude ? "Für Mengenermittlung ausschließen" : "Mengenausschluss aufheben";
        var confirmation = new TaskDialog("AVA – Mengenausschluss")
        {
            MainInstruction = title + "?",
            MainContent = $"{plan.Changes.Sum(target => target.Instances)} ausgewählte Instanz(en) in {plan.Changes.Length} Typ(en). "
                + "Das Baugruppenkennzeichen ist ein Typparameter. Nur vollständig ausgewählte Typen werden bearbeitet. "
                + (exclude ? "Der bisherige BGK-Wert bleibt im Kennzeichen erhalten und kann über ‚Mengenausschluss aufheben‘ wiederhergestellt werden."
                    : "Der bisherige BGK-Wert wird wiederhergestellt.")
                + "\n\n" + string.Join("\n", plan.Changes.Take(12).Select(target => $"{target.Label} — {target.Instances} Instanz(en)"))
                + (plan.Changes.Length > 12 ? $"\n… und {plan.Changes.Length - 12} weitere Typen" : ""),
            CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
            DefaultButton = TaskDialogResult.No
        };
        if (confirmation.Show() != TaskDialogResult.Yes) { Status("Mengenausschluss unverändert."); return; }
        if (closed || AvaIdlingSubscription.IsStopping || !isCurrent()) return;
        if (!document.IsValidObject || !document.Equals(app.ActiveUIDocument?.Document) || document.IsReadOnly || document.IsModifiable)
            throw new InvalidOperationException("Das ursprüngliche Projekt ist nicht mehr zum Schreiben verfügbar.");
        var confirmed = ReadPlan(app.ActiveUIDocument!.Selection.GetElementIds());
        if (!plan.Selection.SequenceEqual(confirmed.Selection) || !plan.Changes.SequenceEqual(confirmed.Changes))
            throw new InvalidOperationException("Auswahl, betroffene Typen oder BGK-Werte haben sich geändert. Bitte erneut bestätigen.");

        var targets = plan.Changes;
        invalidIsolation ??= new AvaInvalidBgkIsolationSession(app, Status);
        invalidIsolation.RunWriteInContext(document, title, () =>
        {
            foreach (var target in targets)
            {
                var parameter = Resolve(target);
                if (parameter.IsReadOnly || (parameter.AsString() ?? "") != target.Before || !parameter.Set(target.After))
                    throw new InvalidOperationException($"Baugruppenkennzeichen für Typ {target.Label} konnte nicht geschrieben werden.");
            }
        }, () =>
        {
            foreach (var target in targets)
                if ((Resolve(target).AsString() ?? "") != target.After)
                    throw new InvalidOperationException($"Baugruppenkennzeichen von Typ {target.Label} stimmt beim Rücklesen nicht überein.");
        }, $"Mengenausschluss für {targets.Sum(target => target.Instances)} Instanz(en) "
            + (exclude ? "gesetzt" : "aufgehoben") + " und geprüft. Gespeicherte Mengen bei Bedarf aktualisieren.");

        Parameter Resolve(ExclusionType target)
        {
            if (!document.IsValidObject || document.GetElement(target.Id) is not ElementType type || type.UniqueId != target.UniqueId)
                throw new InvalidOperationException($"Der bestätigte Typ {target.Label} ist nicht mehr verfügbar.");
            return ReadCode(type);
        }

        ExclusionPlan ReadPlan(IEnumerable<ElementId> ids)
        {
            var selection = ids.Distinct().OrderBy(id => id.Value).Select(id =>
            {
                if (document.GetElement(id) is not { } element || !AvaPhysicalModelCandidates.IsCandidate(element)
                    || document.GetElement(element.GetTypeId()) is not ElementType)
                    throw new InvalidOperationException($"Revit-Element {id.Value} ist kein Bauteil mit einem zugeordneten Typ.");
                return new ExclusionElement(id, element.UniqueId, element.GetTypeId());
            }).ToArray();
            if (selection.Length == 0) throw new InvalidOperationException("Bitte zuerst Bauteile im Revit-Modell auswählen.");
            var selectedTypeIds = selection.Select(element => element.TypeId).ToHashSet();
            using var collector = new FilteredElementCollector(document);
            var typeMembers = collector.WhereElementIsNotElementType()
                .Where(element => selectedTypeIds.Contains(element.GetTypeId())).ToLookup(element => element.GetTypeId());
            var changes = new List<ExclusionType>();
            foreach (var group in selection.GroupBy(element => element.TypeId).OrderBy(group => group.Key.Value))
            {
                var type = (ElementType)document.GetElement(group.Key)!;
                var parameter = ReadCode(type);
                var before = parameter.AsString() ?? "";
                if (AvaPhysicalModelCandidates.IsQuantityExclusion(before) == exclude) continue;
                if (!group.Select(element => element.Id).ToHashSet().SetEquals(typeMembers[type.Id].Select(element => element.Id)))
                    throw new InvalidOperationException($"Nur {group.Count()} von {typeMembers[type.Id].Count()} Instanzen des Typs „{type.Name}“ ausgewählt. Bitte alle Instanzen des Typs im Projekt auswählen; nicht ausgewählte Instanzen werden nicht geändert.");
                if (parameter.IsReadOnly)
                    throw new InvalidOperationException($"Baugruppenkennzeichen des Typs „{type.Name}“ ist schreibgeschützt.");
                var marker = AvaPhysicalModelCandidates.QuantityExclusionPrefix;
                changes.Add(new(type.Id, type.UniqueId, type.Name, before, exclude ? marker + before : before[marker.Length..], group.Count()));
            }
            return new(selection, changes.ToArray());
        }
    }

    private static Parameter ReadCode(ElementType type)
        => type.get_Parameter(BuiltInParameter.ASSEMBLY_CODE) is { StorageType: StorageType.String } parameter
            ? parameter : throw new InvalidOperationException($"Beim Typ „{type.Name}“ ist kein textuelles Baugruppenkennzeichen verfügbar.");

    private static void EnsureNoExclusions(Document document, IEnumerable<ElementId> ids)
    {
        if (ids.Select(id => document.GetElement(id)).OfType<Element>().Any(element => AvaPhysicalModelCandidates.IsQuantityExcluded(document, element)))
            throw new InvalidOperationException("Die Auswahl enthält einen Mengenausschluss. Heben Sie ihn zuerst mit ‚Mengenausschluss aufheben‘ auf, um das ursprüngliche BGK zu erhalten.");
    }

    private bool IsCatalogCurrent(BgkCatalogSnapshot snapshot)
    {
        if (string.Equals(snapshot.Identity, editor.BgkRevitCatalogIdentity, StringComparison.Ordinal)) return true;
        Status("Der bearbeitete BGK-Katalog oder seine Identifikationsquellen wurden geändert. Bitte die Modellaktion erneut auslösen.");
        return false;
    }

    private static Bgk3DTextBatch CreateBatch(IReadOnlyList<BgkRevitType> types)
    {
        var specs = new List<Bgk3DTextSpec>();
        foreach (var type in types)
        {
            if (!Bgk3DTextSpec.TryCreate(type.Key, type.Description, type.Number, type.TypeDescription, out var spec, out var invalid))
                throw new InvalidOperationException(invalid);
            specs.Add(spec!);
        }
        if (!Bgk3DTextBatch.TryCreate(specs, out var batch, out var error))
            throw new InvalidOperationException(error);
        return batch!;
    }

    private void ShowOptions(string title, W.StackPanel panel, string acceptLabel,
        Func<BgkRevitRequest?> readResult, Action<BgkRevitRequest> enqueue)
    {
        var error = EditorUi.Text("");
        panel.Children.Add(error);
        panel.Margin = new Thickness(16);
        var buttons = new W.StackPanel { Orientation = W.Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var child = new Window
        {
            Title = title, Owner = editor, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Width = 590,
            SizeToContent = SizeToContent.Height, Content = panel
        };
        BIMassist.UI.Services.ThemeService.Apply(child);
        var accept = EditorUi.Button(acceptLabel, () =>
        {
            if (closed || !ReferenceEquals(prompt, child)) return;
            BgkRevitRequest? result;
            try { result = readResult(); }
            catch (InvalidOperationException ex) { error.Text = ex.Message; return; }
            if (result == null) return;
            prompt = null;
            child.Close();
            enqueue(result);
        });
        accept.IsDefault = true;
        buttons.Children.Add(accept);
        buttons.Children.Add(EditorUi.Button("Abbrechen", child.Close));
        panel.Children.Add(buttons);
        child.PreviewKeyDown += (_, args) => { if (args.Key == Key.Escape) { args.Handled = true; child.Close(); } };
        child.Closed += (_, _) =>
        {
            if (!ReferenceEquals(prompt, child)) return;
            prompt = null;
            Status("BGK-Modellaktion abgebrochen.");
        };
        prompt = child;
        try { child.Show(); }
        catch { prompt = null; throw; }
    }

    private void Status(string message)
    {
        if (!closed && editor.IsVisible && !editor.IsStopping) editor.ShowBgkStatus(message);
    }

    private void CancelPrompt()
    {
        var child = prompt;
        prompt = null;
        child?.Close();
    }

    internal void Close(bool inApiContext)
    {
        closed = true;
        if (assignment != null) { assignment.Report = null; assignment.CanContinue = static () => false; assignment = null; }
        try { CancelPrompt(); }
        finally
        {
            try { clear?.Close(inApiContext); }
            finally
            {
                try { reference?.Close(inApiContext); }
                finally { invalidIsolation?.Close(inApiContext); }
            }
        }
    }
}
