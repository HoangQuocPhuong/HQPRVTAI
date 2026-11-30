using Autodesk.Revit.UI;
using Autodesk.Revit.DB;
using HQPRVTAI.Infrastructure;

namespace HQPRVTAI.Features.BeamLongitudinalSection;

public class BeamLongitudinalSectionService : IExternalEventHandler
{
    private const string DialogTitle = "Tạo Section Dọc Dầm";

    private readonly ExternalEvent _event;
    private readonly IRevitRepositoryQuery _revitRepositoryQuery;
    private readonly BeamLongitudinalSectionModel _model;

    private BeamLongitudinalSectionRequest? _pendingRequest;

    public BeamLongitudinalSectionService(
        IRevitRepositoryQuery revitRepositoryQuery,
        BeamLongitudinalSectionModel model)
    {
        _revitRepositoryQuery = revitRepositoryQuery;
        _model = model;
        _event = ExternalEvent.Create(this);
    }

    /// <summary>Queue a request from the dialog and ask Revit to run Execute().</summary>
    public void Raise(BeamLongitudinalSectionRequest request)
    {
        _pendingRequest = request ?? throw new ArgumentNullException(nameof(request));
        _event.Raise();
    }

    public void Execute(UIApplication app)
    {
        var request = _pendingRequest;
        _pendingRequest = null;

        try
        {
            if (request is null || request.BeamIds.Count == 0)
            {
                TaskDialog.Show(DialogTitle, "Chưa có dầm nào được chọn.");
                return;
            }

            var uidoc = app.ActiveUIDocument;
            if (uidoc is null)
            {
                TaskDialog.Show(DialogTitle, "Không có tài liệu nào đang mở.");
                return;
            }

            var doc = uidoc.Document;

            var viewType = _revitRepositoryQuery.GetSectionViewFamilyType(doc);
            if (viewType is null)
            {
                TaskDialog.Show(DialogTitle, "Không tìm thấy View Family Type kiểu Section trong dự án.");
                return;
            }

            var skipped = new List<string>();
            int created = 0;

            using (var t = new Transaction(doc, "Create Beam Longitudinal Sections"))
            {
                t.Start();

                foreach (long id in request.BeamIds)
                {
                    if (doc.GetElement(new ElementId(id)) is not FamilyInstance beam)
                    {
                        skipped.Add($"{id}: không còn tồn tại trong mô hình");
                        continue;
                    }

                    var box = _model.Build(beam, request.ExtendMm, request.MinDepthMm);
                    if (box is null)
                    {
                        skipped.Add($"{id}: dầm không thẳng hoặc gần thẳng đứng");
                        continue;
                    }

                    try
                    {
                        ViewSection.CreateSection(doc, viewType.Id, box);
                        created++;
                    }
                    catch (Autodesk.Revit.Exceptions.ArgumentException ex)
                    {
                        skipped.Add($"{id}: {ex.Message}");
                    }
                }

                if (created > 0)
                    t.Commit();
                else
                    t.RollBack();
            }

            ShowSummary(created, skipped);
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
        {
            // Người dùng huỷ thao tác.
        }
        catch (Exception ex)
        {
            TaskDialog.Show(DialogTitle, $"Lỗi không mong muốn khi tạo section:\n{ex.Message}");
        }
    }

    public string GetName() => "Create Beam Longitudinal Section";

    private static void ShowSummary(int created, IReadOnlyList<string> skipped)
    {
        if (skipped.Count == 0) return; // Thành công hết: không làm phiền người dùng.

        var text = $"Đã tạo {created} section.\nBỏ qua {skipped.Count} dầm:\n- "
                   + string.Join("\n- ", skipped);
        TaskDialog.Show(DialogTitle, text);
    }
}
