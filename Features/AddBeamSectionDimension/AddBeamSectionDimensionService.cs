using Autodesk.Revit.UI;
using Autodesk.Revit.DB;
using HQPRVTAI.Infrastructure;

namespace HQPRVTAI.Features.AddBeamSectionDimension;

public class AddBeamSectionDimensionService : IExternalEventHandler
{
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

            TaskDialog.Show(
                "Add Beam Section Dimension",
                $"Step 2 OK.{Environment.NewLine}" +
                $"Beam length: {beamLine.Length:0.###} ft{Environment.NewLine}" +
                $"Top dim Z: {beamBox.Max.Z:0.###}{Environment.NewLine}" +
                $"Bottom dim Z: {beamBox.Min.Z:0.###}");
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

    public string GetName() => "Add Beam Section Dimension";

    private static ViewSection? GetActiveSectionView(Document doc)
    {
        return doc.ActiveView is ViewSection sectionView && !sectionView.IsTemplate
            ? sectionView
            : null;
    }
}
