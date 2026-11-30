using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Extensions.DependencyInjection;

namespace HQPRVTAI.Features.BeamRebarTag;

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public sealed class BeamRebarTagShow : IExternalCommand
{
    private BeamRebarTagView view => App.Services!.GetRequiredService<BeamRebarTagView>();

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        view.Show();
        return Result.Succeeded;
    }
}
