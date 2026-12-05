using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using BIMassist.Core;

namespace BIMassist.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class SolidsToNewFamilyCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;
            Document doc = uiapp.ActiveUIDocument.Document;
            UIDocument uidoc = uiapp.ActiveUIDocument;

            try
            {
                ICollection<ElementId> selectedIds = uidoc.Selection.GetElementIds();
                IEnumerable<ElementId> ids = selectedIds.Count > 0
                    ? selectedIds
                    : uidoc.Selection.PickObjects(ObjectType.Element, "Auswählen von Geometrien").Select(x => x.ElementId);

                var parts = FamilyGeometryTools.ReadSeparateGeometryForNewFamily(doc, ids);
                if (parts.Count == 0)
                {
                    TaskDialog.Show("Neue Familie aus Geometrien", "Es wurden keine (gültigen) Geometrien erkannt.");
                    return Result.Cancelled;
                }

                string familyName = BIMassist.UI.LegacyDialogs.LegacyPrompt.Show(
                    "Bitte einen neuen Familiennamen eingeben:", "Texteingabe", "", uiapp.MainWindowHandle).Trim();
                if (familyName.Length == 0)
                    return Result.Cancelled;

                return FamilyGeometryTools.CreateNewFamilyFromSelectedGeometry(uiapp, doc, parts, familyName)
                    ? Result.Succeeded : Result.Cancelled;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
        
    }
}
