using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using HQPRVTAI.Infrastructure;

namespace HQPRVTAI.Features.AddBeamSectionDimension;

/// <summary>
/// Pick a beam in a longitudinal section view and create one chained dimension
/// along the beam: the two faces of every column the beam frames into, plus the
/// beam end face at any end that is not inside a column (e.g. a cantilever).
/// The dimension references the real element faces, so it stays associative.
/// </summary>
public class AddBeamSectionDimensionService : IExternalEventHandler
{
    private const double MmToFeet = 1.0 / 304.8;

    // |normal · beamDir| above this = face is perpendicular to the beam axis.
    private const double PerpendicularFaceTolerance = 0.999;

    // |viewDir · beamDir| below this = the section runs along the beam.
    private const double ViewAlongBeamTolerance = 0.01;

    // Two references closer than this along the beam are treated as one.
    private const double DuplicateReferenceTolerance = 1.0 * MmToFeet;

    // How far a beam end may sit outside a column's bounding box and still count as "in" it.
    private const double BeamEndInColumnTolerance = 30.0 * MmToFeet;

    // Distance between the beam bottom and the dimension line, in paper millimetres.
    private const double DimensionOffsetOnPaperMm = 10.0;

    private readonly ExternalEvent _event;
    private readonly IRevitRepositoryQuery _revitRepositoryQuery;

    public AddBeamSectionDimensionService(IRevitRepositoryQuery revitRepositoryQuery)
    {
        _revitRepositoryQuery = revitRepositoryQuery;
        _event = ExternalEvent.Create(this);
    }

    public void Raise()
    {
        _event.Raise();
    }

    public string GetName() => "Add Beam Section Dimension";

    public void Execute(UIApplication app)
    {
        var uidoc = app.ActiveUIDocument;
        var doc = uidoc.Document;

        try
        {
            ViewSection? sectionView = GetActiveSectionView(doc);
            if (sectionView == null)
            {
                TaskDialog.Show("Error", "Active view must be a non-template section view.");
                return;
            }

            var beam = _revitRepositoryQuery.PickBeam(uidoc);
            if (beam == null) return;

            if (beam.Location is not LocationCurve { Curve: Line beamLine })
            {
                TaskDialog.Show("Error", "Beam location is not a straight line.");
                return;
            }

            XYZ beamStart = beamLine.GetEndPoint(0);
            XYZ beamEnd = beamLine.GetEndPoint(1);
            XYZ beamDir = (beamEnd - beamStart).Normalize();

            if (Math.Abs(beamDir.DotProduct(sectionView.ViewDirection)) > ViewAlongBeamTolerance)
            {
                TaskDialog.Show("Error", "The active section view must run along the selected beam.");
                return;
            }

            var options = new Options
            {
                ComputeReferences = true,
                IncludeNonVisibleObjects = false,
                View = sectionView
            };

            // Ordered along the beam by GetIntersectingColumns.
            var columns = _revitRepositoryQuery.GetIntersectingColumns(doc, beam);

            var refs = new List<(Reference Reference, double Position)>();

            foreach (var column in columns)
            {
                var faces = GetFacesPerpendicularTo(column, beamDir, beamStart, options);
                if (faces.Count == 0) continue;

                // The near and far faces of the column along the beam.
                refs.Add(faces.MinBy(f => f.Position));
                refs.Add(faces.MaxBy(f => f.Position));
            }

            bool startInColumn = IsPointInAnyColumn(beamStart, columns);
            bool endInColumn = IsPointInAnyColumn(beamEnd, columns);

            if (!startInColumn || !endInColumn)
            {
                var beamFaces = GetFacesPerpendicularTo(beam, beamDir, beamStart, options);
                if (beamFaces.Count > 0)
                {
                    if (!startInColumn) refs.Add(beamFaces.MinBy(f => f.Position));
                    if (!endInColumn) refs.Add(beamFaces.MaxBy(f => f.Position));
                }
            }

            var ordered = RemoveDuplicates(refs.OrderBy(r => r.Position).ToList());
            if (ordered.Count < 2)
            {
                TaskDialog.Show("Error",
                    "Could not find at least two column or beam faces to dimension. " +
                    "Check that the columns are visible in this section view.");
                return;
            }

            Line dimensionLine = BuildDimensionLine(beam, beamStart, beamDir, sectionView,
                ordered[0].Position, ordered[^1].Position);

            var referenceArray = new ReferenceArray();
            foreach (var r in ordered)
                referenceArray.Append(r.Reference);

            using Transaction trans = new(doc, "Add Beam Section Dimension");
            trans.Start();

            Dimension? dimension = doc.Create.NewDimension(sectionView, dimensionLine, referenceArray);

            if (dimension == null)
            {
                trans.RollBack();
                TaskDialog.Show("Error", "Revit could not create the dimension from the detected faces.");
                return;
            }

            trans.Commit();
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
        {
            // User cancelled.
        }
        catch (Exception ex)
        {
            TaskDialog.Show("Error", $"Unexpected error: {ex.Message}");
        }
    }

    private static ViewSection? GetActiveSectionView(Document doc)
    {
        return doc.ActiveView is ViewSection sectionView && !sectionView.IsTemplate
            ? sectionView
            : null;
    }

    /// <summary>
    /// All planar faces of the element whose normal is parallel to <paramref name="axis"/>,
    /// with their position measured along the axis from <paramref name="origin"/>.
    /// Only faces that carry a reference usable for dimensioning are returned.
    /// </summary>
    private static List<(Reference Reference, double Position)> GetFacesPerpendicularTo(
        Element element, XYZ axis, XYZ origin, Options options)
    {
        var result = new List<(Reference, double)>();
        GeometryElement? geometry = element.get_Geometry(options);
        if (geometry == null) return result;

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
                // Uncut family instances: the symbol geometry carries references Revit
                // accepts for dimensions; its coordinates need the instance transform.
                case GeometryInstance instance:
                    CollectFaces(instance.GetSymbolGeometry(), transform.Multiply(instance.Transform),
                        axis, origin, result);
                    break;

                // Cut or joined elements return their solids directly.
                case Solid solid when solid.Volume > 0:
                    foreach (Face face in solid.Faces)
                    {
                        if (face is not PlanarFace planar || planar.Reference == null) continue;

                        XYZ normal = transform.OfVector(planar.FaceNormal);
                        if (Math.Abs(normal.DotProduct(axis)) < PerpendicularFaceTolerance) continue;

                        double position = (transform.OfPoint(planar.Origin) - origin).DotProduct(axis);
                        result.Add((planar.Reference, position));
                    }
                    break;
            }
        }
    }

    private static List<(Reference Reference, double Position)> RemoveDuplicates(
        List<(Reference Reference, double Position)> sorted)
    {
        var result = new List<(Reference, double)>();
        foreach (var item in sorted)
        {
            if (result.Count > 0 && item.Position - result[^1].Item2 < DuplicateReferenceTolerance)
                continue;
            result.Add(item);
        }
        return result;
    }

    private static bool IsPointInAnyColumn(XYZ point, IReadOnlyList<FamilyInstance> columns)
    {
        foreach (var column in columns)
        {
            BoundingBoxXYZ? box = column.get_BoundingBox(null);
            if (box == null) continue;

            XYZ min = box.Min;
            XYZ max = box.Max;
            double t = BeamEndInColumnTolerance;

            if (point.X >= min.X - t && point.X <= max.X + t &&
                point.Y >= min.Y - t && point.Y <= max.Y + t &&
                point.Z >= min.Z - t && point.Z <= max.Z + t)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A line parallel to the beam, just below the beam bottom in the section view,
    /// running a little past the first and last references.
    /// </summary>
    private static Line BuildDimensionLine(FamilyInstance beam, XYZ beamStart, XYZ beamDir, View view,
        double firstPosition, double lastPosition)
    {
        // "Down" in the view plane, perpendicular to the beam.
        XYZ down = view.ViewDirection.CrossProduct(beamDir).Normalize();
        if (down.Z > 0) down = down.Negate();

        double depthBelowAxis = 0;
        BoundingBoxXYZ? beamBox = beam.get_BoundingBox(null);
        if (beamBox != null)
            depthBelowAxis = Math.Max(0, beamStart.Z - beamBox.Min.Z);

        double offset = DimensionOffsetOnPaperMm * MmToFeet * view.Scale;
        XYZ basePoint = beamStart + down * (depthBelowAxis + offset);

        double overshoot = offset;
        XYZ p0 = basePoint + beamDir * (firstPosition - overshoot);
        XYZ p1 = basePoint + beamDir * (lastPosition + overshoot);
        return Line.CreateBound(p0, p1);
    }
}
