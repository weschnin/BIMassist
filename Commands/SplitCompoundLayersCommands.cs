using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using BIMassist.Core;

namespace BIMassist.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class SplitWallLayersCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
        SplitCompoundLayersCommand.Run<Wall>(commandData, ref message, "Wandschichten trennen", "Wand");
}

[Transaction(TransactionMode.Manual)]
public sealed class SplitFloorLayersCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
        SplitCompoundLayersCommand.Run<Floor>(commandData, ref message, "Deckenschichten trennen", "Geschossdecke");
}

internal static class SplitCompoundLayersCommand
{
    internal static Result Run<T>(ExternalCommandData data, ref string message, string title, string hostName)
        where T : HostObject
    {
        try
        {
            var ui = data.Application.ActiveUIDocument;
            if (ui == null) return Result.Cancelled;
            var doc = ui.Document;
            var current = ui.Selection.GetElementIds();
            T? source = current.Count == 1 ? doc.GetElement(current.Single()) as T : null;
            if (source == null)
                source = doc.GetElement(ui.Selection.PickObject(ObjectType.Element, new HostFilter<T>(),
                    $"{hostName} auswählen")) as T;
            if (source == null) return Result.Cancelled;

            var plan = CompoundLayerSeparation.Prepare(source);
            var confirmation = new TaskDialog(title)
            {
                MainInstruction = $"{plan.Count} Einzelschichten erzeugen?",
                MainContent = "Das Original bleibt unverändert. Die neuen Elemente liegen innerhalb des Originals und " +
                    "können in Ansichten und Mengenermittlungen zusätzlich erfasst werden. " +
                    "Neue Elemente werden nicht mit dem Bestand verbunden und sind nicht raumbegrenzend.",
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                DefaultButton = TaskDialogResult.No
            };
            if (confirmation.Show() != TaskDialogResult.Yes) return Result.Cancelled;

            plan.Execute(title);
            return Result.Succeeded;
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
        {
            return Result.Cancelled;
        }
        catch (LayerSeparationException ex)
        {
            TaskDialog.Show(title, ex.Message);
            return Result.Cancelled;
        }
        catch (Exception ex)
        {
            message = $"{title}: {ex.Message}";
            return Result.Failed;
        }
    }

    private sealed class HostFilter<T> : ISelectionFilter where T : HostObject
    {
        public bool AllowElement(Element element) => element is T;
        public bool AllowReference(Reference reference, XYZ position) => false;
    }
}