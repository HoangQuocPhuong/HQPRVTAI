using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using HQPRVTAI.Infrastructure;

namespace HQPRVTAI.Features.AddBeamSectionDimension;

/// <summary>
/// Dim dầm trong mặt cắt dọc. Với mỗi dầm được chọn:
/// - Dim chi tiết: chuỗi dim qua 2 mặt của mỗi cột dầm đi qua và đầu dầm tự do (consol).
/// - Dim tổng: một dim từ mặt ngoài cùng đầu này tới mặt ngoài cùng đầu kia.
/// - Dim chiều cao: mặt trên và mặt dưới dầm, đặt giữa nhịp thông thủy lớn nhất.
///
/// Mỗi mặt có hai loại reference: reference plane của family (Left/Right/Front/Back,
/// Top/Bottom) và mặt hình học của solid. Revit đôi khi từ chối một loại
/// ("The reference can not be tagged"), nên mỗi dim thử loại thứ nhất rồi tới loại thứ hai,
/// mỗi lần trong một SubTransaction riêng để lỗi không làm hỏng cả transaction.
/// </summary>
public class AddBeamSectionDimensionService : IExternalEventHandler
{
    private const string DialogTitle = "Dim dầm";
    private const double MmToFeet = 1.0 / 304.8;

    // |normal · trục| lớn hơn giá trị này = mặt vuông góc với trục.
    private const double ParallelTolerance = 0.999;

    // |viewDir · beamDir| nhỏ hơn giá trị này = mặt cắt chạy dọc dầm.
    private const double ViewAlongBeamTolerance = 0.01;

    // Hai reference cách nhau ít hơn giá trị này dọc dầm được coi là một.
    private const double DuplicateTolerance = 1.0 * MmToFeet;

    // Đầu dầm nằm ngoài bounding box cột không quá giá trị này vẫn coi là nằm trong cột.
    private const double BeamEndInColumnTolerance = 30.0 * MmToFeet;

    // Khoảng cách giữa hai hàng dim (dim chi tiết và dim tổng), mm trên giấy.
    private const double RowStepPaperMm = 7.0;

    private readonly ExternalEvent _event;
    private readonly IRevitRepositoryQuery _revitRepositoryQuery;
    private AddBeamSectionDimensionRequest _request = new(true, true, true, 10.0);

    public AddBeamSectionDimensionService(IRevitRepositoryQuery revitRepositoryQuery)
    {
        _revitRepositoryQuery = revitRepositoryQuery;
        _event = ExternalEvent.Create(this);
    }

    public void Raise(AddBeamSectionDimensionRequest request)
    {
        _request = request;
        _event.Raise();
    }

    public string GetName() => "Add Beam Section Dimension";

    public void Execute(UIApplication app)
    {
        var uidoc = app.ActiveUIDocument;
        var doc = uidoc.Document;
        var request = _request;

        try
        {
            if (!request.DimChain && !request.DimOverall && !request.DimHeight)
            {
                TaskDialog.Show(DialogTitle, "Chọn ít nhất một loại dim.");
                return;
            }

            if (doc.ActiveView is not ViewSection sectionView || sectionView.IsTemplate)
            {
                TaskDialog.Show(DialogTitle, "View hiện hành phải là mặt cắt (section) dọc theo dầm.");
                return;
            }

            var beams = _revitRepositoryQuery.PickBeams(uidoc, "Chọn các dầm cần dim, nhấn Finish khi xong");
            if (beams == null || beams.Count == 0) return;

            var report = new List<string>();
            int created = 0;

            using Transaction trans = new(doc, "Dim dầm");
            trans.Start();

            foreach (var beam in beams)
                created += DimensionBeam(doc, sectionView, beam, request, report);

            if (created == 0)
            {
                trans.RollBack();
                TaskDialog.Show(DialogTitle, "Không tạo được dim nào.\n\n" + string.Join("\n", report));
                return;
            }

            trans.Commit();

            if (report.Count > 0)
                TaskDialog.Show(DialogTitle, $"Đã tạo {created} dim.\n\n" + string.Join("\n", report));
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
        {
            // Người dùng huỷ.
        }
        catch (Exception ex)
        {
            TaskDialog.Show(DialogTitle, $"Lỗi không mong muốn: {ex.Message}");
        }
    }

    // ── Một dầm ──────────────────────────────────────────────────────────────

    private int DimensionBeam(Document doc, ViewSection view, FamilyInstance beam,
        AddBeamSectionDimensionRequest request, List<string> report)
    {
        string name = $"Dầm {beam.Id.Value}";

        if (beam.Location is not LocationCurve { Curve: Line beamLine })
        {
            report.Add($"{name}: đường định vị không phải đường thẳng, bỏ qua.");
            return 0;
        }

        XYZ beamStart = beamLine.GetEndPoint(0);
        XYZ beamEnd = beamLine.GetEndPoint(1);
        XYZ beamDir = (beamEnd - beamStart).Normalize();

        if (Math.Abs(beamDir.DotProduct(view.ViewDirection)) > ViewAlongBeamTolerance)
        {
            report.Add($"{name}: không chạy dọc theo mặt cắt hiện hành, bỏ qua.");
            return 0;
        }

        // "Xuống dưới" trong mặt phẳng view, vuông góc với dầm.
        XYZ down = view.ViewDirection.CrossProduct(beamDir).Normalize();
        if (down.Z > 0) down = down.Negate();

        var columns = _revitRepositoryQuery.GetIntersectingColumns(doc, beam);
        var stations = new List<Station>();

        foreach (var column in columns)
        {
            var (near, far) = GetColumnStations(column, beamDir, beamStart);
            if (near != null) stations.Add(near);
            if (far != null) stations.Add(far);
        }

        bool startInColumn = IsPointInAnyColumn(beamStart, columns);
        bool endInColumn = IsPointInAnyColumn(beamEnd, columns);
        if (!startInColumn || !endInColumn)
        {
            var beamFaces = GetFaces(beam, beamDir, beamStart);
            if (beamFaces.Count > 0)
            {
                if (!startInColumn) stations.Add(Station.FromFace(beamFaces.MinBy(f => f.Position)));
                if (!endInColumn) stations.Add(Station.FromFace(beamFaces.MaxBy(f => f.Position)));
            }
        }

        stations = RemoveDuplicates(stations.OrderBy(s => s.Position).ToList());

        double paper = MmToFeet * view.Scale;
        double depthBelowAxis = GetDepthBelowAxis(beam, beamStart, down);
        int created = 0;

        if (stations.Count < 2)
        {
            if (request.DimChain || request.DimOverall)
                report.Add($"{name}: không tìm thấy đủ 2 mặt cột/đầu dầm để dim.");
        }
        else
        {
            double row = depthBelowAxis + request.OffsetPaperMm * paper;
            double first = stations[0].Position;
            double last = stations[^1].Position;

            if (request.DimChain)
            {
                Line line = AlongBeamLine(beamStart, beamDir, down, row, first, last, paper);
                if (TryCreate(doc, view, line, stations, $"{name} – dim chi tiết", report))
                    created++;
                row += RowStepPaperMm * paper;
            }

            if (request.DimOverall && (stations.Count > 2 || !request.DimChain))
            {
                Line line = AlongBeamLine(beamStart, beamDir, down, row, first, last, paper);
                if (TryCreate(doc, view, line, new[] { stations[0], stations[^1] }, $"{name} – dim tổng", report))
                    created++;
            }
        }

        if (request.DimHeight)
        {
            if (TryCreateHeight(doc, view, beam, beamStart, beamDir, down, stations, report, name))
                created++;
        }

        return created;
    }

    private bool TryCreateHeight(Document doc, ViewSection view, FamilyInstance beam, XYZ beamStart,
        XYZ beamDir, XYZ down, List<Station> stations, List<string> report, string name)
    {
        // Mặt trên/dưới: hình học của dầm có normal song song với "down".
        var faces = GetFaces(beam, down, beamStart);

        if (faces.Count < 2)
        {
            report.Add($"{name} – dim chiều cao: không tìm thấy mặt trên/dưới của dầm.");
            return false;
        }

        var top = faces.MinBy(f => f.Position);
        var bottom = faces.MaxBy(f => f.Position);
        var topRef = beam.GetReferences(FamilyInstanceReferenceType.Top).FirstOrDefault();
        var bottomRef = beam.GetReferences(FamilyInstanceReferenceType.Bottom).FirstOrDefault();
        var heightStations = new[]
        {
            new Station(top.Position, topRef, top.Reference),
            new Station(bottom.Position, bottomRef, bottom.Reference)
        };

        // Đặt giữa nhịp thông thủy lớn nhất, hoặc giữa dầm nếu không có cột.
        double along = beamStart.DistanceTo(((LocationCurve)beam.Location).Curve.GetEndPoint(1)) / 2;
        double widest = -1;
        for (int i = 0; i + 1 < stations.Count; i++)
        {
            double gap = stations[i + 1].Position - stations[i].Position;
            if (gap > widest)
            {
                widest = gap;
                along = (stations[i].Position + stations[i + 1].Position) / 2;
            }
        }

        XYZ basePoint = beamStart + beamDir * along;
        double overshoot = 3.0 * MmToFeet * view.Scale;
        Line line = Line.CreateBound(
            basePoint + down * (top.Position - overshoot),
            basePoint + down * (bottom.Position + overshoot));

        // Reference plane Top/Bottom của family dầm không chắc nằm đúng mặt dầm, nên ưu tiên mặt hình học.
        return TryCreate(doc, view, line, heightStations, $"{name} – dim chiều cao", report, preferPlanes: false);
    }

    // ── Tạo dim: thử một loại reference, lỗi thì thử loại còn lại ───────────

    private static bool TryCreate(Document doc, View view, Line line, IReadOnlyList<Station> stations,
        string label, List<string> report, bool preferPlanes = true)
    {
        string? lastError = null;

        foreach (bool usePlanes in new[] { preferPlanes, !preferPlanes })
        {
            var array = new ReferenceArray();
            foreach (var s in stations)
            {
                Reference? r = usePlanes ? s.PlaneReference ?? s.FaceReference : s.FaceReference ?? s.PlaneReference;
                if (r != null) array.Append(r);
            }
            if (array.Size < 2) continue;

            using var sub = new SubTransaction(doc);
            sub.Start();
            try
            {
                Dimension? dim = doc.Create.NewDimension(view, line, array);
                if (dim != null)
                {
                    sub.Commit();
                    return true;
                }
                sub.RollBack();
            }
            catch (Exception ex)
            {
                if (sub.HasStarted() && !sub.HasEnded()) sub.RollBack();
                lastError = ex.Message;
            }
        }

        report.Add($"{label}: Revit không tạo được dim" + (lastError != null ? $" ({lastError})." : "."));
        return false;
    }

    // ── Reference của cột ────────────────────────────────────────────────────

    /// <summary>
    /// Mặt gần và mặt xa của cột theo phương dầm. Reference plane lấy từ family:
    /// Left/Right nằm trên trục X của family, Back/Front trên trục Y.
    /// Vị trí (để sắp thứ tự) lấy từ mặt hình học nếu có, nếu không thì từ bounding box.
    /// </summary>
    private static (Station? Near, Station? Far) GetColumnStations(FamilyInstance column, XYZ beamDir, XYZ origin)
    {
        var faces = GetFaces(column, beamDir, origin);
        var nearFace = faces.Count > 0 ? faces.MinBy(f => f.Position) : default;
        var farFace = faces.Count > 0 ? faces.MaxBy(f => f.Position) : default;

        Reference? nearPlane = null, farPlane = null;
        Transform t = column.GetTransform();
        double dotX = t.BasisX.DotProduct(beamDir);
        double dotY = t.BasisY.DotProduct(beamDir);

        if (Math.Abs(dotX) > ParallelTolerance)
        {
            var left = column.GetReferences(FamilyInstanceReferenceType.Left).FirstOrDefault();
            var right = column.GetReferences(FamilyInstanceReferenceType.Right).FirstOrDefault();
            (nearPlane, farPlane) = dotX > 0 ? (left, right) : (right, left);
        }
        else if (Math.Abs(dotY) > ParallelTolerance)
        {
            var front = column.GetReferences(FamilyInstanceReferenceType.Front).FirstOrDefault();
            var back = column.GetReferences(FamilyInstanceReferenceType.Back).FirstOrDefault();
            (nearPlane, farPlane) = dotY > 0 ? (front, back) : (back, front);
        }

        if (faces.Count == 0 && (nearPlane == null || farPlane == null))
            return (null, null);

        double nearPos, farPos;
        if (faces.Count > 0)
        {
            nearPos = nearFace.Position;
            farPos = farFace.Position;
        }
        else
        {
            BoundingBoxXYZ? box = column.get_BoundingBox(null);
            if (box == null) return (null, null);
            XYZ size = box.Max - box.Min;
            double half = 0.5 * (Math.Abs(size.X * beamDir.X) + Math.Abs(size.Y * beamDir.Y));
            double centre = ((box.Min + box.Max) * 0.5 - origin).DotProduct(beamDir);
            nearPos = centre - half;
            farPos = centre + half;
        }

        return (new Station(nearPos, nearPlane, nearFace.Reference),
                new Station(farPos, farPlane, farFace.Reference));
    }

    // ── Hình học ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Các mặt phẳng của phần tử có normal song song với <paramref name="axis"/>,
    /// kèm vị trí đo theo trục từ <paramref name="origin"/>.
    /// </summary>
    private static List<(Reference Reference, double Position)> GetFaces(Element element, XYZ axis, XYZ origin)
    {
        var options = new Options { ComputeReferences = true, DetailLevel = ViewDetailLevel.Fine };
        var result = new List<(Reference, double)>();
        GeometryElement? geometry = element.get_Geometry(options);
        if (geometry != null)
            CollectFaces(geometry, Transform.Identity, axis, origin, result);
        return result;
    }

    private static void CollectFaces(GeometryElement geometry, Transform transform, XYZ axis, XYZ origin,
        List<(Reference, double)> result)
    {
        foreach (GeometryObject geomObj in geometry)
        {
            switch (geomObj)
            {
                // Phần tử chưa bị cắt/join: lấy symbol geometry (có reference dùng được) + transform.
                case GeometryInstance instance:
                    CollectFaces(instance.GetSymbolGeometry(), transform.Multiply(instance.Transform),
                        axis, origin, result);
                    break;

                // Phần tử bị cắt/join: Revit trả solid trực tiếp.
                case Solid solid when solid.Volume > 0:
                    foreach (Face face in solid.Faces)
                    {
                        if (face is not PlanarFace planar || planar.Reference == null) continue;

                        XYZ normal = transform.OfVector(planar.FaceNormal);
                        if (Math.Abs(normal.DotProduct(axis)) < ParallelTolerance) continue;

                        double position = (transform.OfPoint(planar.Origin) - origin).DotProduct(axis);
                        result.Add((planar.Reference, position));
                    }
                    break;
            }
        }
    }

    private static double GetDepthBelowAxis(FamilyInstance beam, XYZ beamStart, XYZ down)
    {
        var faces = GetFaces(beam, down, beamStart);
        if (faces.Count > 0)
            return Math.Max(0, faces.Max(f => f.Position));

        BoundingBoxXYZ? box = beam.get_BoundingBox(null);
        return box != null ? Math.Max(0, beamStart.Z - box.Min.Z) : 0;
    }

    private static Line AlongBeamLine(XYZ beamStart, XYZ beamDir, XYZ down, double offset,
        double first, double last, double paper)
    {
        XYZ basePoint = beamStart + down * offset;
        double overshoot = 3.0 * paper;
        return Line.CreateBound(
            basePoint + beamDir * (first - overshoot),
            basePoint + beamDir * (last + overshoot));
    }

    private static List<Station> RemoveDuplicates(List<Station> sorted)
    {
        var result = new List<Station>();
        foreach (var s in sorted)
        {
            if (result.Count > 0 && s.Position - result[^1].Position < DuplicateTolerance)
                continue;
            result.Add(s);
        }
        return result;
    }

    private static bool IsPointInAnyColumn(XYZ point, IReadOnlyList<FamilyInstance> columns)
    {
        double t = BeamEndInColumnTolerance;
        foreach (var column in columns)
        {
            BoundingBoxXYZ? box = column.get_BoundingBox(null);
            if (box == null) continue;

            if (point.X >= box.Min.X - t && point.X <= box.Max.X + t &&
                point.Y >= box.Min.Y - t && point.Y <= box.Max.Y + t &&
                point.Z >= box.Min.Z - t && point.Z <= box.Max.Z + t)
                return true;
        }
        return false;
    }

    /// <summary>Một vị trí dim dọc theo trục, với hai loại reference có thể dùng.</summary>
    private sealed record Station(double Position, Reference? PlaneReference, Reference? FaceReference)
    {
        public static Station FromFace((Reference Reference, double Position) face) =>
            new(face.Position, null, face.Reference);
    }
}
