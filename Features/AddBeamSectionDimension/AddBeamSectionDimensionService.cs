using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using HQPRVTAI.Infrastructure;
using System.IO;

namespace HQPRVTAI.Features.AddBeamSectionDimension;

public class AddBeamSectionDimensionService : IExternalEventHandler
{
    private const double ParallelFaceTolerance = 0.95;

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

    public void Execute(UIApplication app)
    {
        var uidoc = app.ActiveUIDocument;
        var doc = uidoc.Document;

        try
        {
            var beam = _revitRepositoryQuery.PickBeam(uidoc);
            if (beam == null) return;

            if (beam.Location is not LocationCurve { Curve: Line beamLine })
            {
                TaskDialog.Show("Error", "Beam location is not a straight line.");
                return;
            }

            ViewSection? sectionView = GetActiveSectionView(doc);
            if (sectionView == null)
            {
                TaskDialog.Show("Error", "Active view must be a non-template section view.");
                return;
            }

            BoundingBoxXYZ? beamBox = beam.get_BoundingBox(sectionView);
            if (beamBox == null)
            {
                TaskDialog.Show("Error", "Could not read beam bounding box in active section view.");
                return;
            }

            XYZ beamStart = beamLine.GetEndPoint(0);
            XYZ beamEnd = beamLine.GetEndPoint(1);
            XYZ beamDir = (beamEnd - beamStart).Normalize();
            var intersectingColumns = _revitRepositoryQuery.GetIntersectingColumns(doc, beam);
            var sortedColumns = SortColumnsByBeamDirection(beamStart, beamEnd, intersectingColumns);
            bool startInColumn = IsBeamEndInColumn(beamStart, sortedColumns);
            bool endInColumn = IsBeamEndInColumn(beamEnd, sortedColumns);
            var loadFamilyBeamRef = LoadFamiy(doc, "HQPRVTAI.Resources.M_Beam_Ref.rfa");
            if (loadFamilyBeamRef == null) return;

            using Transaction trans = new(doc, "Place Family Instances");
            trans.Start();

            var familySymbol = loadFamilyBeamRef.GetFamilySymbolIds().FirstOrDefault();
            if (familySymbol != null && doc.GetElement(familySymbol) is FamilySymbol symbol)
            {
                if (!symbol.IsActive)
                    symbol.Activate();

                for (int i = 0; i < sortedColumns.Count; i++)
                {
                    var column = sortedColumns[i];
                    XYZ? columnFace = GetColumnFaceAtPoint(column, beamDir);

                    if (columnFace != null)
                    {
                        doc.Create.NewFamilyInstance(columnFace, symbol, sectionView);
                    }
                }
            }

            trans.Commit();
            TaskDialog.Show("Success", $"Placed {sortedColumns.Count} family instances at column faces.");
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

    private Family LoadFamiy(Document doc, string resourceName)
    {
        try
        {
            var assembly = System.Reflection.Assembly.GetExecutingAssembly();
            var stream = assembly.GetManifestResourceStream(resourceName);

            if (stream == null)
            {
                TaskDialog.Show("Error", $"Resource not found: {resourceName}");
                return null;
            }
            
            string tempPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "M_Beam_Ref.rfa");
            using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write))
            {
                stream.CopyTo(fileStream);
            }

            using Transaction trans = new(doc, "Load Family");

            trans.Start();

            if (doc.LoadFamily(tempPath, out Family family))
            {
                trans.Commit();
                TaskDialog.Show("Success", $"Family loaded: {family.Name}");
                return family;
            }
            else
            {
                trans.RollBack();
                TaskDialog.Show("Error", "Failed to load family");
                return null;
            }
        }
        catch (Exception ex)
        {
            TaskDialog.Show("Error", $"Exception loading family: {ex.Message}");
            return null;
        }
    }

    public string GetName() => "Add Beam Section Dimension";

    private static ViewSection? GetActiveSectionView(Document doc)
    {
        return doc.ActiveView is ViewSection sectionView && !sectionView.IsTemplate
            ? sectionView
            : null;
    }

    private bool IsBeamEndInColumn(XYZ endPoint, IReadOnlyList<FamilyInstance> intersectingColumns)
    {
        var tolerance = new XYZ(0.1, 0.1, 0.1); // 10 cm tolerance for intersection
        foreach (var column in intersectingColumns)
        {
            BoundingBoxXYZ columnBox = column.get_BoundingBox(null);
            if (columnBox == null) continue;

            var expandedMin = columnBox.Min - tolerance;
            var expandedMax = columnBox.Max + tolerance;

            if (endPoint.X >= expandedMin.X && endPoint.X <= expandedMax.X &&
                endPoint.Y >= expandedMin.Y && endPoint.Y <= expandedMax.Y &&
                endPoint.Z >= expandedMin.Z && endPoint.Z <= expandedMax.Z)
            {
                return true;
            }
        }

        return false;
    }

    private List<FamilyInstance> SortColumnsByBeamDirection(XYZ beamStart, XYZ beamEnd, IReadOnlyList<FamilyInstance> columns)
    {
        XYZ beamDir = (beamEnd - beamStart).Normalize();
        double beamLength = beamStart.DistanceTo(beamEnd);

        return columns
            .Select(column =>
            {
                // Lấy tâm của cột
                BoundingBoxXYZ? box = column.get_BoundingBox(null);
                XYZ columnCenter = box != null
                    ? (box.Min + box.Max) * 0.5
                    : XYZ.Zero;

                // Chiếu tâm cột lên đường thẳng của dầm
                XYZ vectorToColumn = columnCenter - beamStart;
                double projection = vectorToColumn.DotProduct(beamDir);

                return new { Column = column, Projection = projection };
            })
            .OrderBy(x => x.Projection)
            .Select(x => x.Column)
            .ToList();
    }

    private XYZ? GetColumnFaceAtPoint(FamilyInstance column, XYZ beamDirection)
    {
        try
        {
            BoundingBoxXYZ? columnBox = column.get_BoundingBox(null);
            if (columnBox == null) return null;

            // Lấy tâm của cột
            XYZ columnCenter = (columnBox.Min + columnBox.Max) * 0.5;

            // Tìm mặt cột song song với beam direction
            var geometries = column.get_Geometry(new Options());
            foreach (var geomObj in geometries)
            {
                if (geomObj is Solid solid)
                {
                    foreach (Face face in solid.Faces)
                    {
                        XYZ? normal = GetFaceNormal(face);
                        if (normal == null) continue;

                        // Kiểm tra xem face có song song với beam không
                        double dotProduct = Math.Abs(normal.DotProduct(beamDirection));
                        if (dotProduct < ParallelFaceTolerance) // Face song song với beam
                        {
                            return columnCenter;
                        }
                    }
                }
            }

            return columnCenter;
        }
        catch
        {
            return null;
        }
    }
    private static XYZ? GetFaceNormal(Face face)
    {
        try
        {
            var uv = new UV(0.5, 0.5);
            return face.ComputeNormal(uv);
        }
        catch
        {
            return null;
        }
    }
}
