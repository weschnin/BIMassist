using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Revit;
using BIMassist.Ava.Views;
using BIMassist.Views;
using System;

namespace BIMassist.Commands
{
    // The editor is file-only; an explicit return to Mengenermittlung may start its first saved run.
    [Transaction(TransactionMode.Manual)]
    public sealed class AvaTemplateCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            message = "";
            try
            {
                return Open(commandData.Application);
            }
            catch (Exception ex)
            {
                message = "Der AVA-Vorlageneditor konnte nicht geöffnet werden.\n\n" + ex.Message;
                return Result.Failed;
            }
        }

        // Called only by the ribbon command or the document-validated ExternalEvent.
        internal static Result Open(UIApplication application, AvaQuantityRunWindow? owner = null)
        {
            if (AvaQuantityRunWindowHost.IsShuttingDown) return Result.Cancelled;
            var sourceDocument = application.ActiveUIDocument?.Document;
            var window = new AvaTemplateWindow(RevitUnitCatalog.GetManualUnitChoices())
            {
                BgkManagerCatalogPathProvider = () => BIMassist.Properties.Settings.Default.PfadBGKDatei,
                TakeoffNavigationEnabled = sourceDocument is { IsValidObject: true, IsFamilyDocument: false }
            };
            if (owner == null) WpfOwner.ShowDialog(window, application);
            else
            {
                window.Owner = owner;
                window.ShowDialog();
            }

            if (!window.TakeoffNavigationRequested) return Result.Succeeded;
            // The modal dialog has closed (and completed its dirty-state checks). Never
            // route to a different project, a closed owner, or a shutting-down host.
            if (AvaQuantityRunWindowHost.IsShuttingDown || owner?.IsVisible == false) return Result.Cancelled;
            var activeDocument = application.ActiveUIDocument?.Document;
            if (sourceDocument?.IsValidObject != true || activeDocument?.IsValidObject != true || !sourceDocument.Equals(activeDocument))
            {
                const string warning = "Das ursprüngliche Revit-Projekt ist nicht aktiv. Öffnen Sie die Mengenermittlung im gewünschten Projekt erneut.";
                if (owner != null) owner.ShowStatus(warning);
                else TaskDialog.Show("AVA – Mengenermittlung", warning);
                return Result.Cancelled;
            }
            return AvaQuantityTakeoffCommand.Open(application);
        }
    }
}
