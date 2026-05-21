using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Extensions.DependencyInjection;

namespace HQPRVTAI.Features.AddBeamSectionDimension;

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public sealed class AddBeamSectionDimensionShow : IExternalCommand
{
    private AddBeamSectionDimensionView view => App.Services!.GetRequiredService<AddBeamSectionDimensionView>();

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        view.Show();
        return Result.Succeeded;
    }
}
