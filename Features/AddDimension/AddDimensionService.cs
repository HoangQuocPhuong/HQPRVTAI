using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using HQPRVTAI.Infrastructure;

namespace HQPRVTAI.Features.AddDimension;

public class AddDimensionService : IExternalEventHandler
{
    private const string ReferenceFamilyFileName = "M_Beam Ref.rfa";
    private const string ReferenceFamilyRelativePath = @"Resources\M_Beam Ref.rfa";
    private const string ReferenceFamilyResourceName = "HQPRVTAI.Resources.M_Beam_Ref.rfa";
    private const double ParallelFaceTolerance = 0.95;
    private const double PerpendicularLineTolerance = 0.2;
    private const double OneMeterInFeet = 1000.0 / 304.8;

    private readonly ExternalEvent _event;
    private readonly IRevitRepositoryQuery _revitRepositoryQuery;

    public AddDimensionService(IRevitRepositoryQuery revitRepositoryQuery)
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

            if (beam.Location is not LocationCurve beamLoc || beamLoc.Curve is not Line beamLine)
            {
                TaskDialog.Show("Error", "Beam location is not a line");
                return;
            }

            XYZ beamStart = beamLine.GetEndPoint(0);
            XYZ beamEnd = beamLine.GetEndPoint(1);
            XYZ beamDir = (beamEnd - beamStart).Normalize();
            var intersectingColumns = _revitRepositoryQuery.GetIntersectingColumns(doc, beam);
            if (intersectingColumns.Count < 1)
            {
                TaskDialog.Show("Info", "At least one column must intersect with the beam");
                return;
            }

            var sectionView = GetActiveSectionView(doc);
            if (sectionView == null)
            {
                TaskDialog.Show("Error", "Active view must be a non-template section view");
                return;
            }

            BoundingBoxXYZ? beamBox = beam.get_BoundingBox(sectionView);
            if (beamBox == null)
            {
                TaskDialog.Show("Error", "Could not read beam bounding box in active section view");
                return;
            }

            var columnReferences = GetColumnDimensionReferences(intersectingColumns, beamDir, beamStart);
            var beamReferences = TryGetBeamEndReferences(beam, sectionView, beamDir, beamStart);

            using var transaction = new Transaction(doc, "Add Beam Dimension");
            transaction.Start();

            try
            {
                FamilySymbol referenceFamilySymbol = GetOrLoadReferenceFamilySymbol(doc);
                bool dimensionCreated = CreateContinuousDimension(doc, sectionView, columnReferences, beamReferences);
                bool topDimensionCreated = CreateTopCutDimension(
                    doc,
                    sectionView,
                    referenceFamilySymbol,
                    columnReferences,
                    beamStart,
                    beamDir,
                    beamBox.Max.Z + OneMeterInFeet);
                bool bottomDimensionCreated = CreateBottomCutDimension(
                    doc,
                    sectionView,
                    referenceFamilySymbol,
                    columnReferences,
                    beamStart,
                    beamDir,
                    beamBox.Min.Z - OneMeterInFeet);

                if (!dimensionCreated && !topDimensionCreated && !bottomDimensionCreated)
                {
                    transaction.RollBack();
                    TaskDialog.Show("Info", "No valid column faces found for dimensions");
                    return;
                }

                transaction.Commit();
                TaskDialog.Show("Success", "Added continuous and reinforcement cut dimensions");
            }
            catch (Exception ex)
            {
                transaction.RollBack();
                TaskDialog.Show("Error", $"Failed to create dimensions: {ex.Message}");
            }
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

    public string GetName() => "Add Aligned Dimension";

    private static ViewSection? GetActiveSectionView(Document doc)
    {
        return doc.ActiveView is ViewSection sectionView && !sectionView.IsTemplate
            ? sectionView
            : null;
    }

    private static ColumnDimensionReferences?[] GetColumnDimensionReferences(
        IReadOnlyList<FamilyInstance> columns,
        XYZ beamDir,
        XYZ beamStart)
    {
        var options = new Options
        {
            ComputeReferences = true,
            IncludeNonVisibleObjects = false,
            DetailLevel = ViewDetailLevel.Medium
        };

        var result = new ColumnDimensionReferences?[columns.Count];
        for (int i = 0; i < columns.Count; i++)
        {
            result[i] = TryGetColumnDimensionReferences(columns[i], options, beamDir, beamStart);
        }

        return result;
    }

    private static BeamEndReferences? TryGetBeamEndReferences(
        Element beam,
        View view,
        XYZ beamDir,
        XYZ beamStart)
    {
        var options = new Options
        {
            ComputeReferences = true,
            IncludeNonVisibleObjects = false,
            View = view
        };

        ColumnFaceReference? start = null;
        ColumnFaceReference? end = null;

        foreach (var solid in GetSolids(beam.get_Geometry(options)))
        {
            foreach (Face face in solid.Faces)
            {
                CaptureDimensionFace(face, beamDir, beamStart, ref start, ref end);
            }
        }

        return start == null || end == null
            ? null
            : new BeamEndReferences(start, end);
    }

    private static bool CreateContinuousDimension(
        Document doc,
        ViewSection view,
        IReadOnlyList<ColumnDimensionReferences?> columns,
        BeamEndReferences? beamReferences)
    {
        var references = new List<ColumnFaceReference>(columns.Count * 2);

        var orderedColumns = GetOrderedColumns(columns);
        if (orderedColumns.Count > 0 && beamReferences != null)
        {
            double tolerance = doc.Application.ShortCurveTolerance;
            if (beamReferences.Start.Projection < orderedColumns[0].Start.Projection - tolerance)
                references.Add(beamReferences.Start);

            if (beamReferences.End.Projection > orderedColumns[^1].End.Projection + tolerance)
                references.Add(beamReferences.End);
        }

        foreach (var column in columns)
        {
            if (column == null)
                continue;

            references.Add(column.Start);
            references.Add(column.End);
        }

        if (references.Count < 2)
            return false;

        references.Sort((left, right) => left.Projection.CompareTo(right.Projection));

        var refArray = new ReferenceArray();
        ColumnFaceReference? first = null;
        ColumnFaceReference? previous = null;

        foreach (var reference in references)
        {
            if (previous != null &&
                reference.Point.DistanceTo(previous.Point) <= doc.Application.ShortCurveTolerance)
            {
                continue;
            }

            first ??= reference;
            refArray.Append(reference.Reference);
            previous = reference;
        }

        if (refArray.Size < 2 || first == null || previous == null)
            return false;

        if (first.Point.DistanceTo(previous.Point) <= doc.Application.ShortCurveTolerance)
            return false;

        var dimensionLine = Line.CreateBound(first.Point, previous.Point);
        return doc.Create.NewDimension(view, dimensionLine, refArray) != null;
    }

    private static bool CreateTopCutDimension(
        Document doc,
        ViewSection view,
        FamilySymbol referenceFamilySymbol,
        IReadOnlyList<ColumnDimensionReferences?> columns,
        XYZ beamStart,
        XYZ beamDir,
        double dimensionZ)
    {
        var orderedColumns = GetOrderedColumns(columns);
        if (orderedColumns.Count < 2)
            return false;

        var references = new List<ColumnFaceReference>
        {
            orderedColumns[0].Start
        };

        for (int i = 0; i < orderedColumns.Count - 1; i++)
        {
            var left = orderedColumns[i];
            var right = orderedColumns[i + 1];

            double startProjection = left.End.Projection;
            double endProjection = right.Start.Projection;
            if (endProjection <= startProjection)
                continue;

            references.Add(left.End);
            references.AddRange(CreateReferenceFamilyLineReferences(
                doc,
                view,
                referenceFamilySymbol,
                beamStart,
                beamDir,
                startProjection,
                endProjection,
                dimensionZ));
            references.Add(right.Start);
        }

        references.Add(orderedColumns[^1].End);

        return CreateDimensionFromReferences(doc, view, references, beamStart, beamDir, dimensionZ);
    }

    private static bool CreateBottomCutDimension(
        Document doc,
        ViewSection view,
        FamilySymbol referenceFamilySymbol,
        IReadOnlyList<ColumnDimensionReferences?> columns,
        XYZ beamStart,
        XYZ beamDir,
        double dimensionZ)
    {
        var faceReferences = GetOrderedFaceReferences(columns);
        if (faceReferences.Count < 2)
            return false;

        var references = new List<ColumnFaceReference>();
        for (int i = 0; i < faceReferences.Count - 1; i++)
        {
            var left = faceReferences[i];
            var right = faceReferences[i + 1];

            if (right.Projection <= left.Projection)
                continue;

            references.Add(left);
            references.AddRange(CreateReferenceFamilyLineReferences(
                doc,
                view,
                referenceFamilySymbol,
                beamStart,
                beamDir,
                left.Projection,
                right.Projection,
                dimensionZ));
            references.Add(right);
        }

        return CreateDimensionFromReferences(doc, view, references, beamStart, beamDir, dimensionZ);
    }

    private static bool CreateDimensionFromReferences(
        Document doc,
        ViewSection view,
        IReadOnlyList<ColumnFaceReference> references,
        XYZ beamStart,
        XYZ beamDir,
        double dimensionZ)
    {
        if (references.Count < 2)
            return false;

        var orderedReferences = references
            .OrderBy(reference => reference.Projection)
            .ToList();

        var refArray = new ReferenceArray();
        ColumnFaceReference? first = null;
        ColumnFaceReference? previous = null;

        foreach (var reference in orderedReferences)
        {
            if (previous != null &&
                reference.Point.DistanceTo(previous.Point) <= doc.Application.ShortCurveTolerance)
            {
                continue;
            }

            first ??= reference;
            refArray.Append(reference.Reference);
            previous = reference;
        }

        if (refArray.Size < 2 || first == null || previous == null)
            return false;

        XYZ start = GetPointAtProjection(beamStart, beamDir, first.Projection, dimensionZ);
        XYZ end = GetPointAtProjection(beamStart, beamDir, previous.Projection, dimensionZ);

        if (start.DistanceTo(end) <= doc.Application.ShortCurveTolerance)
            return false;

        var dimensionLine = Line.CreateBound(start, end);
        return doc.Create.NewDimension(view, dimensionLine, refArray) != null;
    }

    private static IReadOnlyList<ColumnFaceReference> CreateReferenceFamilyLineReferences(
        Document doc,
        ViewSection view,
        FamilySymbol referenceFamilySymbol,
        XYZ beamStart,
        XYZ beamDir,
        double startProjection,
        double endProjection,
        double dimensionZ)
    {
        var instance = CreateReferenceFamilyInstance(
            doc,
            view,
            referenceFamilySymbol,
            beamStart,
            beamDir,
            startProjection,
            endProjection,
            dimensionZ);

        doc.Regenerate();

        var options = new Options
        {
            ComputeReferences = true,
            IncludeNonVisibleObjects = true,
            View = view
        };

        double tolerance = doc.Application.ShortCurveTolerance;
        var references = GetFamilyCurveReferences(
                instance.get_Geometry(options),
                Transform.Identity,
                beamStart,
                beamDir,
                startProjection,
                endProjection,
                dimensionZ,
                tolerance)
            .OrderBy(reference => reference.Projection)
            .ToList();

        if (references.Count == 0)
            throw new InvalidOperationException("Could not find geometric line references in the beam segment family instance.");

        return references;
    }

    private static FamilyInstance CreateReferenceFamilyInstance(
        Document doc,
        ViewSection view,
        FamilySymbol referenceFamilySymbol,
        XYZ beamStart,
        XYZ beamDir,
        double startProjection,
        double endProjection,
        double dimensionZ)
    {
        if (!referenceFamilySymbol.IsActive)
        {
            referenceFamilySymbol.Activate();
            doc.Regenerate();
        }

        XYZ start = GetPointAtProjection(beamStart, beamDir, startProjection, dimensionZ);
        XYZ end = GetPointAtProjection(beamStart, beamDir, endProjection, dimensionZ);
        var baseline = Line.CreateBound(start, end);

        return doc.Create.NewFamilyInstance(baseline, referenceFamilySymbol, view);
    }

    private static IEnumerable<ColumnFaceReference> GetFamilyCurveReferences(
        GeometryElement? geometry,
        Transform transform,
        XYZ beamStart,
        XYZ beamDir,
        double startProjection,
        double endProjection,
        double dimensionZ,
        double tolerance)
    {
        if (geometry == null)
            yield break;

        foreach (GeometryObject geometryObject in geometry)
        {
            if (geometryObject is Curve curve)
            {
                Reference? reference = curve.Reference;
                if (reference == null)
                    continue;

                Curve transformedCurve = curve.CreateTransformed(transform);
                if (!IsPerpendicularLine(transformedCurve, beamDir))
                    continue;

                XYZ point = transformedCurve.Evaluate(0.5, true);
                double projection = (point - beamStart).DotProduct(beamDir);
                if (projection < startProjection - tolerance || projection > endProjection + tolerance)
                    continue;

                XYZ dimensionPoint = GetPointAtProjection(beamStart, beamDir, projection, dimensionZ);
                yield return new ColumnFaceReference(reference, dimensionPoint, projection);
                continue;
            }

            if (geometryObject is GeometryInstance geometryInstance)
            {
                Transform nestedTransform = transform.Multiply(geometryInstance.Transform);
                foreach (var nestedReference in GetFamilyCurveReferences(
                             geometryInstance.GetSymbolGeometry(),
                             nestedTransform,
                             beamStart,
                             beamDir,
                             startProjection,
                             endProjection,
                             dimensionZ,
                             tolerance))
                {
                    yield return nestedReference;
                }
            }
        }
    }

    private static bool IsPerpendicularLine(Curve curve, XYZ beamDir)
    {
        if (curve is not Line line)
            return false;

        XYZ direction = (line.GetEndPoint(1) - line.GetEndPoint(0)).Normalize();
        return Math.Abs(direction.DotProduct(beamDir)) <= PerpendicularLineTolerance;
    }

    private static FamilySymbol GetOrLoadReferenceFamilySymbol(Document doc)
    {
        string familyName = System.IO.Path.GetFileNameWithoutExtension(ReferenceFamilyFileName);

        var symbol = new FilteredElementCollector(doc)
            .OfClass(typeof(FamilySymbol))
            .Cast<FamilySymbol>()
            .FirstOrDefault(s => string.Equals(s.Family.Name, familyName, StringComparison.OrdinalIgnoreCase));

        if (symbol != null)
            return symbol;

        string referenceFamilyPath = GetReferenceFamilyPath();
        if (string.IsNullOrWhiteSpace(referenceFamilyPath))
            throw new InvalidOperationException(
                $"Reference family was not found. Expected '{ReferenceFamilyRelativePath}' next to the add-in DLL or embedded as '{ReferenceFamilyResourceName}'.");

        if (!doc.LoadFamily(referenceFamilyPath, out Family family))
            throw new InvalidOperationException($"Could not load reference family '{referenceFamilyPath}'.");

        foreach (ElementId symbolId in family.GetFamilySymbolIds())
        {
            if (doc.GetElement(symbolId) is FamilySymbol familySymbol)
                return familySymbol;
        }

        throw new InvalidOperationException($"Reference family '{familyName}' does not contain any symbols.");
    }

    private static string GetReferenceFamilyPath()
    {
        string? assemblyDirectory = System.IO.Path.GetDirectoryName(
            typeof(AddDimensionService).Assembly.Location);

        var candidatePaths = new[]
        {
            assemblyDirectory == null
                ? null
                : System.IO.Path.Combine(assemblyDirectory, ReferenceFamilyRelativePath),
            System.IO.Path.Combine(AppContext.BaseDirectory, ReferenceFamilyRelativePath),
            System.IO.Path.Combine(Environment.CurrentDirectory, ReferenceFamilyRelativePath)
        };

        foreach (string? candidatePath in candidatePaths)
        {
            if (!string.IsNullOrWhiteSpace(candidatePath) && System.IO.File.Exists(candidatePath))
                return candidatePath;
        }

        return ExtractReferenceFamilyPath();
    }

    private static string ExtractReferenceFamilyPath()
    {
        using System.IO.Stream? resourceStream = typeof(AddDimensionService)
            .Assembly
            .GetManifestResourceStream(ReferenceFamilyResourceName);

        if (resourceStream == null)
            return string.Empty;

        string cacheDirectory = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HQPRVTAI",
            "Resources");
        System.IO.Directory.CreateDirectory(cacheDirectory);

        string targetPath = System.IO.Path.Combine(cacheDirectory, ReferenceFamilyFileName);
        using var fileStream = System.IO.File.Create(targetPath);
        resourceStream.CopyTo(fileStream);

        return targetPath;
    }

    private static List<ColumnDimensionReferences> GetOrderedColumns(
        IReadOnlyList<ColumnDimensionReferences?> columns)
    {
        var result = new List<ColumnDimensionReferences>();
        foreach (var column in columns)
        {
            if (column != null)
                result.Add(column);
        }

        result.Sort((left, right) => left.Start.Projection.CompareTo(right.Start.Projection));
        return result;
    }

    private static List<ColumnFaceReference> GetOrderedFaceReferences(
        IReadOnlyList<ColumnDimensionReferences?> columns)
    {
        var result = new List<ColumnFaceReference>(columns.Count * 2);
        foreach (var column in columns)
        {
            if (column == null)
                continue;

            result.Add(column.Start);
            result.Add(column.End);
        }

        result.Sort((left, right) => left.Projection.CompareTo(right.Projection));
        return result;
    }

    private static XYZ GetPointAtProjection(XYZ beamStart, XYZ beamDir, double projection, double z)
    {
        XYZ projectedPoint = beamStart + beamDir * projection;
        return new XYZ(projectedPoint.X, projectedPoint.Y, z);
    }

    private static ColumnDimensionReferences? TryGetColumnDimensionReferences(
        FamilyInstance column,
        Options options,
        XYZ beamDir,
        XYZ beamStart)
    {
        ColumnFaceReference? start = null;
        ColumnFaceReference? end = null;

        foreach (var solid in GetSolids(column.get_Geometry(options)))
        {
            foreach (Face face in solid.Faces)
            {
                CaptureDimensionFace(face, beamDir, beamStart, ref start, ref end);
            }
        }

        return start == null || end == null
            ? null
            : new ColumnDimensionReferences(start, end);
    }

    private static void CaptureDimensionFace(
        Face face,
        XYZ beamDir,
        XYZ beamStart,
        ref ColumnFaceReference? start,
        ref ColumnFaceReference? end)
    {
        Reference? reference = face.Reference;
        if (reference == null)
            return;

        XYZ normal = face.ComputeNormal(new UV(0.5, 0.5));
        if (Math.Abs(normal.DotProduct(beamDir)) < ParallelFaceTolerance)
            return;

        XYZ point = GetFaceCenter(face);
        double projection = (point - beamStart).DotProduct(beamDir);
        var candidate = new ColumnFaceReference(reference, point, projection);

        if (start == null || projection < start.Projection)
            start = candidate;

        if (end == null || projection > end.Projection)
            end = candidate;
    }

    private static XYZ GetFaceCenter(Face face)
    {
        BoundingBoxUV bbox = face.GetBoundingBox();
        var center = new UV(
            (bbox.Min.U + bbox.Max.U) / 2,
            (bbox.Min.V + bbox.Max.V) / 2);

        return face.Evaluate(center);
    }

    private static IEnumerable<Solid> GetSolids(GeometryElement? geometry)
    {
        if (geometry == null)
            yield break;

        foreach (GeometryObject geometryObject in geometry)
        {
            if (geometryObject is Solid solid && solid.Faces.Size > 0)
            {
                yield return solid;
                continue;
            }

            if (geometryObject is GeometryInstance geometryInstance)
            {
                foreach (var nestedSolid in GetSolids(geometryInstance.GetInstanceGeometry()))
                {
                    yield return nestedSolid;
                }
            }
        }
    }

    private sealed record ColumnFaceReference(Reference Reference, XYZ Point, double Projection);

    private sealed record ColumnDimensionReferences(ColumnFaceReference Start, ColumnFaceReference End);

    private sealed record BeamEndReferences(ColumnFaceReference Start, ColumnFaceReference End);

}
