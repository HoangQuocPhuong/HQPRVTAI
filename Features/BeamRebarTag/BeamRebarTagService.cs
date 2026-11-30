using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using HQPRVTAI.Infrastructure;

namespace HQPRVTAI.Features.BeamRebarTag;

public class BeamRebarTagService : IExternalEventHandler
{
    private const string TagResourceName = "HQPRVTAI.Resources.M_Rebar_Tag.rfa";
    private const string TagFamilyName = "M_Rebar_Tag";

    // Khoảng cách trên giấy (mm), nhân với tỉ lệ view để ra khoảng cách thực.
    private const double PaperOffsetMm = 8.0;
    private const double PaperStepMm = 6.0;

    private readonly ExternalEvent _event;
    private readonly IRevitRepositoryQuery _revitRepositoryQuery;

    public bool TagLongitudinal { get; set; } = true;
    public bool TagStirrups { get; set; } = true;

    public BeamRebarTagService(IRevitRepositoryQuery revitRepositoryQuery)
    {
        _revitRepositoryQuery = revitRepositoryQuery;
        _event = ExternalEvent.Create(this);
    }

    public void Raise()
    {
        _event.Raise();
    }

    public string GetName() => "Beam Rebar Tag";

    public void Execute(UIApplication app)
    {
        var uidoc = app.ActiveUIDocument;
        var doc = uidoc.Document;

        try
        {
            if (!TagLongitudinal && !TagStirrups)
            {
                TaskDialog.Show("Tag thép dầm", "Chọn ít nhất một loại thép cần tag.");
                return;
            }

            View view = doc.ActiveView;
            if (view.IsTemplate || view is ViewSheet || view is View3D || view is ViewSchedule)
            {
                TaskDialog.Show("Tag thép dầm", "View hiện hành phải là mặt bằng, mặt cắt hoặc mặt đứng.");
                return;
            }

            var beam = _revitRepositoryQuery.PickBeam(uidoc);
            if (beam == null) return;

            BoundingBoxXYZ? beamBox = beam.get_BoundingBox(view) ?? beam.get_BoundingBox(null);
            if (beamBox == null)
            {
                TaskDialog.Show("Tag thép dầm", "Không đọc được bounding box của dầm.");
                return;
            }

            List<Rebar> rebars = GetRebarsToTag(doc, view, beam);
            if (rebars.Count == 0)
            {
                TaskDialog.Show("Tag thép dầm", "Không có thanh thép nào (chưa tag) của dầm hiển thị trong view này.");
                return;
            }

            using Transaction trans = new(doc, "Tag thép dầm");
            trans.Start();

            // 1. Load M_Rebar_Tag từ resource (nếu project chưa có) trước khi tag.
            Family? tagFamily = FamilyResourceLoader.GetOrLoad(doc, TagResourceName, TagFamilyName, out string? loadError);
            if (tagFamily == null)
            {
                trans.RollBack();
                TaskDialog.Show("Tag thép dầm", loadError ?? "Không load được family tag.");
                return;
            }

            if (tagFamily.FamilyCategory?.Id.Value != (long)BuiltInCategory.OST_RebarTags)
            {
                trans.RollBack();
                TaskDialog.Show("Tag thép dầm", $"Family {tagFamily.Name} không phải là Rebar Tag.");
                return;
            }

            ElementId? tagTypeId = tagFamily.GetFamilySymbolIds().FirstOrDefault();
            if (tagTypeId == null || doc.GetElement(tagTypeId) is not FamilySymbol tagType)
            {
                trans.RollBack();
                TaskDialog.Show("Tag thép dầm", $"Family {tagFamily.Name} không có type nào.");
                return;
            }

            if (!tagType.IsActive)
            {
                tagType.Activate();
                doc.Regenerate();
            }

            // 2. Đặt tag.
            int created = PlaceTags(doc, view, beamBox, rebars, tagType.Id);

            trans.Commit();
            TaskDialog.Show("Tag thép dầm", $"Đã tag {created}/{rebars.Count} thanh thép.");
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
        {
            // Người dùng huỷ chọn.
        }
        catch (Exception ex)
        {
            TaskDialog.Show("Tag thép dầm", $"Lỗi không mong muốn: {ex.Message}");
        }
    }

    /// <summary>Thép thuộc dầm, hiển thị trong view, chưa có tag, đúng loại người dùng chọn.</summary>
    private List<Rebar> GetRebarsToTag(Document doc, View view, FamilyInstance beam)
    {
        RebarHostData? hostData = RebarHostData.GetRebarHostData(beam);
        if (hostData == null) return new List<Rebar>();

        var visibleIds = new FilteredElementCollector(doc, view.Id)
            .OfCategory(BuiltInCategory.OST_Rebar)
            .WhereElementIsNotElementType()
            .ToElementIds()
            .ToHashSet();

        var taggedIds = new FilteredElementCollector(doc, view.Id)
            .OfClass(typeof(IndependentTag))
            .Cast<IndependentTag>()
            .SelectMany(t => t.GetTaggedLocalElementIds())
            .ToHashSet();

        return hostData.GetRebarsInHost()
            .Where(r => visibleIds.Contains(r.Id) && !taggedIds.Contains(r.Id))
            .Where(r => IsStirrup(doc, r) ? TagStirrups : TagLongitudinal)
            .ToList();
    }

    private static bool IsStirrup(Document doc, Rebar rebar)
    {
        try
        {
            return doc.GetElement(rebar.GetShapeId()) is RebarShape shape
                && shape.RebarStyle == RebarStyle.StirrupTie;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Thép dọc trên → tag phía trên dầm. Thép dọc dưới và thép đai → tag phía dưới dầm.
    /// Các tag cùng phía được xếp so le để không chồng lên nhau.
    /// </summary>
    private static int PlaceTags(Document doc, View view, BoundingBoxXYZ beamBox, List<Rebar> rebars, ElementId tagTypeId)
    {
        XYZ up = view.UpDirection;
        double scale = Math.Max(view.Scale, 1);
        double offset = PaperOffsetMm / 304.8 * scale;
        double step = PaperStepMm / 304.8 * scale;

        var corners = GetCorners(beamBox);
        double beamTop = corners.Max(p => p.DotProduct(up));
        double beamBottom = corners.Min(p => p.DotProduct(up));
        double beamMid = (beamTop + beamBottom) * 0.5;

        var top = new List<(Rebar Rebar, XYZ Center)>();
        var bottom = new List<(Rebar Rebar, XYZ Center)>();

        foreach (Rebar rebar in rebars)
        {
            XYZ? center = GetCenter(rebar, view);
            if (center == null) continue;

            if (!IsStirrup(doc, rebar) && center.DotProduct(up) >= beamMid)
                top.Add((rebar, center));
            else
                bottom.Add((rebar, center));
        }

        // Thép đai xếp sau cùng (xa dầm nhất) ở phía dưới.
        bottom = bottom.OrderBy(x => IsStirrup(doc, x.Rebar) ? 1 : 0).ToList();

        int created = 0;
        for (int i = 0; i < top.Count; i++)
        {
            var (rebar, center) = top[i];
            double d = beamTop - center.DotProduct(up) + offset + i * step;
            if (CreateTag(doc, view, rebar, tagTypeId, center + up * d)) created++;
        }

        for (int i = 0; i < bottom.Count; i++)
        {
            var (rebar, center) = bottom[i];
            double d = center.DotProduct(up) - beamBottom + offset + i * step;
            if (CreateTag(doc, view, rebar, tagTypeId, center - up * d)) created++;
        }

        return created;
    }

    private static bool CreateTag(Document doc, View view, Rebar rebar, ElementId tagTypeId, XYZ headPosition)
    {
        try
        {
            IndependentTag tag = IndependentTag.Create(
                doc, tagTypeId, view.Id, new Reference(rebar),
                true, TagOrientation.Horizontal, headPosition);
            return tag != null;
        }
        catch
        {
            // Một số thanh không tag được trong view này (ví dụ bị khuất) → bỏ qua.
            return false;
        }
    }

    private static XYZ? GetCenter(Rebar rebar, View view)
    {
        BoundingBoxXYZ? box = rebar.get_BoundingBox(view) ?? rebar.get_BoundingBox(null);
        return box == null ? null : (box.Min + box.Max) * 0.5;
    }

    private static List<XYZ> GetCorners(BoundingBoxXYZ box)
    {
        Transform t = box.Transform;
        var list = new List<XYZ>(8);
        foreach (double x in new[] { box.Min.X, box.Max.X })
        foreach (double y in new[] { box.Min.Y, box.Max.Y })
        foreach (double z in new[] { box.Min.Z, box.Max.Z })
            list.Add(t.OfPoint(new XYZ(x, y, z)));
        return list;
    }
}
