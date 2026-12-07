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
    private Window? prompt;
    private bool closed;

    private sealed record TransferReference(Document Source) : BgkRevitRequest;

    internal void Execute(UIApplication application, BgkRevitRequest request, Func<bool> isCurrent,
        Action<BgkRevitRequest> enqueue)
    {
        if (closed || !isCurrent()) return;
        if (clear?.IsBusy == true || reference?.IsBusy == true)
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
        if (document.IsReadOnly || document.IsModifiable)
            throw new InvalidOperationException("Die BGK-Modellaktion benötigt ein beschreibbares Revit-Projekt ohne laufende Transaktion.");
        var settings = Properties.Settings.Default;
        switch (request)
        {
            case BgkRevitRequest.Assign assign:
                var ids = uiDocument.Selection.GetElementIds().ToList();
                var assignment = new BgkAssignExternalEventHandler { Report = Status, CanContinue = isCurrent };
                assignment.TrySetRequest(new BgkAssignRequest
                {
                    Mode = AssignMode.ProjectSelection, TargetDocument = document, ElementIds = ids,
                    BgkKey = assign.Type.Key, BgkDescription = assign.Type.Description,
                    TypNummer = assign.Type.Number, Typbeschreibung = assign.Type.TypeDescription,
                    FamilyAutoSave = settings.FamilyAutoSave
                });
                Status(ids.Count == 0 ? "Bitte Elemente im Modell auswählen und mit ENTER bestätigen …" : "BGK-Daten werden zugewiesen …");
                assignment.Execute(application);
                break;
            case BgkRevitRequest.Clear:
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
                CreateBatch(text.Type); // Validate before exposing the options window.
                var height = EditorUi.Input(); height.Text = settings.Bgk3DTextHeightMm;
                var depth = EditorUi.Input(); depth.Text = settings.Bgk3DTextDepthMm;
                var sizePanel = new W.StackPanel();
                sizePanel.Children.Add(EditorUi.Text($"{text.Type.Key} {text.Type.Description} · Typ {text.Type.Number} {text.Type.TypeDescription}"));
                EditorUi.Field(sizePanel, "Schrifthöhe [mm]", height);
                EditorUi.Field(sizePanel, "Extrusionstiefe [mm]", depth);
                ShowOptions("BGK-3DText generieren", sizePanel, "Generieren", () =>
                {
                    if (!Bgk3DTextSpec.TrySize(height.Text, depth.Text, out _, out _, out var error))
                        throw new InvalidOperationException(error);
                    return new BgkRevitRequest.GenerateText(text.Type, height.Text, depth.Text);
                }, enqueue);
                break;
            case BgkRevitRequest.GenerateText generate:
                var batch = CreateBatch(generate.Type);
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

    private static Bgk3DTextBatch CreateBatch(BgkRevitType type)
    {
        if (!Bgk3DTextSpec.TryCreate(type.Key, type.Description, type.Number, type.TypeDescription, out var spec, out var error)
            || !Bgk3DTextBatch.TryCreate([spec!], out var batch, out error))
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
        try { CancelPrompt(); }
        finally
        {
            try { clear?.Close(inApiContext); }
            finally { reference?.Close(inApiContext); }
        }
    }
}
