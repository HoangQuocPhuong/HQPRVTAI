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

            ElementId typeId = beam.GetTypeId();

            Element? typeElem = doc.GetElement(typeId);

            double b = GetParamValue(typeElem, "b");

            double h = GetParamValue(typeElem, "h");

            if (beam.Location is not LocationCurve { Curve: Line line })
                return;

            var direction = (line.GetEndPoint(1) - line.GetEndPoint(0)).Normalize();
            var firstPoint = line.GetEndPoint(0);
            var lastPoint = line.GetEndPoint(1);
            var midpoint = line.Evaluate(0.5, true);

            using var t = new Transaction(doc, "Add Beam Section Dimension");
            t.Start();
                    
            t.Commit();
        }
        catch
        {
            // User cancelled.
        }
    }

    public string GetName() => "Add Beam Section Dimension";
    private static double GetParamValue(Element? elem, string paramName)
    {
        if (elem == null)
            return 0;

        Parameter? param = elem.LookupParameter(paramName);
        if (param != null && param.StorageType == StorageType.Double)
        {
            return param.AsDouble();
        }
        return 0;
    }
}
