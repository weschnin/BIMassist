using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Revit;
using BIMassist.Ava.Views;
using System;

namespace BIMassist.Commands
{
    // The editor is file-only; model work is performed by its separate ExternalEvent.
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

        // Called only by the ribbon command or the document-validated quantity ExternalEvent.
        internal static Result Open(UIApplication application, AvaQuantityRunWindow? owner = null)
            => AvaTemplateWindowHost.Show(application, owner);
    }
}
