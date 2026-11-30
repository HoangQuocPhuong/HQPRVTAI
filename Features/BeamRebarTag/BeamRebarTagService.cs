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

    // Lỗi đầu tiên Revit trả về khi tag, để báo cho người dùng biết vì sao có thanh không tag được.
    private string? _lastTagError;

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
            _lastTagError = null;
            int created = PlaceTags(doc, view, beamBox, rebars, tagType.Id);

            trans.Commit();

            string result = $"Đã tag {created}/{rebars.Count} thanh thép.";
            if (created < rebars.Count && _lastTagError != null)
                result += $"\n\nMột số thanh không tag được trong view này. Lỗi Revit: {_lastTagError}";
            TaskDialog.Show("Tag thép dầm", result);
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
    private int PlaceTags(Document doc, View view, BoundingBoxXYZ beamBox, List<Rebar> rebars, ElementId tagTypeId)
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

    /// <summary>
    /// Tag một thanh thép. Revit báo "The reference can not be tagged" (referenceToTag) khi thanh thép
    /// bị bê tông che trong view (không bật View Unobscured) hoặc khi reference của cả bộ thép không tag được.
    /// Thử lần lượt: reference của element → bật Unobscured trong view rồi thử lại → reference hình học của thanh.
    /// Mỗi lần thử nằm trong SubTransaction để lần thất bại không để lại gì trong model.
    /// </summary>
    private bool CreateTag(Document doc, View view, Rebar rebar, ElementId tagTypeId, XYZ headPosition)
    {
        if (TryCreateTag(doc, view, new Reference(rebar), tagTypeId, headPosition))
            return true;

        if (!rebar.IsUnobscuredInView(view))
        {
            using SubTransaction st = new(doc);
            st.Start();
            try
            {
                rebar.SetUnobscuredInView(view, true);
                doc.Regenerate();
                if (TryCreateTag(doc, view, new Reference(rebar), tagTypeId, headPosition))
                {
                    st.Commit();
                    return true;
                }
            }
            catch (Exception ex)
            {
                _lastTagError ??= ex.Message;
            }
            st.RollBack();
        }

        foreach (Reference geometryRef in GetGeometryReferences(rebar, view))
        {
            if (TryCreateTag(doc, view, geometryRef, tagTypeId, headPosition))
                return true;
        }

        return false;
    }

    private bool TryCreateTag(Document doc, View view, Reference reference, ElementId tagTypeId, XYZ headPosition)
    {
        using SubTransaction st = new(doc);
        st.Start();
        try
        {
            IndependentTag tag = IndependentTag.Create(
                doc, tagTypeId, view.Id, reference,
                true, TagOrientation.Horizontal, headPosition);
            if (tag != null)
            {
                st.Commit();
                return true;
            }
        }
        catch (Exception ex)
        {
            _lastTagError ??= ex.Message;
        }

        st.RollBack();
        return false;
    }

    /// <summary>Reference của các đường tâm thanh thép trong view (dùng khi tag cả element không được).</summary>
    private static IEnumerable<Reference> GetGeometryReferences(Rebar rebar, View view)
    {
        var options = new Options { View = view, ComputeReferences = true };
        GeometryElement? geometry = rebar.get_Geometry(options);
        if (geometry == null) yield break;

        foreach (GeometryObject obj in Flatten(geometry))
        {
            if (obj is Curve { Reference: not null } curve)
                yield return curve.Reference;
        }
    }

    private static IEnumerable<GeometryObject> Flatten(GeometryElement geometry)
    {
        foreach (GeometryObject obj in geometry)
        {
            if (obj is GeometryInstance instance)
            {
                foreach (GeometryObject inner in Flatten(instance.GetInstanceGeometry()))
                    yield return inner;
            }
            else
            {
                yield return obj;
            }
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
