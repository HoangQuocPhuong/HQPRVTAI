using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using HQPRVTAI.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace HQPRVTAI.Features.BeamLongitudinalSection;

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public sealed class BeamLongitudinalSectionShow : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        try
        {
            UIDocument? uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc is null)
            {
                message = "Không có tài liệu nào đang mở.";
                return Result.Failed;
            }

            Document doc = uidoc.Document;

            // 1. Dầm đã chọn sẵn trước khi nhấn nút.
            List<FamilyInstance> beams = uidoc.Selection.GetElementIds()
                .Select(id => doc.GetElement(id))
                .OfType<FamilyInstance>()
                .Where(IsBeam)
                .ToList();

            // 2. Chưa chọn dầm nào → cho người dùng chọn.
            if (beams.Count == 0)
            {
                var repo = App.Services!.GetRequiredService<IRevitRepositoryQuery>();
                var picked = repo.PickBeams(uidoc);
                if (picked is null || picked.Count == 0)
                    return Result.Cancelled;
                beams = picked.ToList();
            }

            var view = App.Services!.GetRequiredService<BeamLongitudinalSectionView>();
            view.ViewModel.LoadBeams(beams.Select(ToRow));
            view.Show();

            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            TaskDialog.Show("Lỗi", $"Không mở được dialog tạo section dọc dầm:\n{ex.Message}");
            return Result.Failed;
        }
    }

    private static bool IsBeam(FamilyInstance fi) =>
        fi.Category?.Id.Value == (long)BuiltInCategory.OST_StructuralFraming &&
        fi.StructuralType == StructuralType.Beam;

    private static BeamRow ToRow(FamilyInstance beam) => new(
        Mark: beam.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? string.Empty,
        FamilyName: beam.Symbol?.FamilyName ?? string.Empty,
        TypeName: beam.Symbol?.Name ?? beam.Name,
        ElementId: beam.Id.Value);
}
