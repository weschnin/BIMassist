using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Services;

namespace BIMassist.Commands;

[Transaction(TransactionMode.Manual)]
public sealed class RestoreTemporaryViewCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        => TemporaryViewHost.Open(commandData.Application, saving: false, ref message);
}
