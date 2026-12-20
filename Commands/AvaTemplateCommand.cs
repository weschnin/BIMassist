using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Revit;

using System;

namespace BIMassist.Commands
{
    // Both model toolsets run in project-checked ExternalEvents.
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
                message = "LV/AVA konnte nicht geöffnet werden.\n\n" + ex.Message;
                return Result.Failed;
            }
        }

        internal static Result Open(UIApplication application) => AvaTemplateWindowHost.Show(application);
    }
}
