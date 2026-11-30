namespace HQPRVTAI.Features.BeamLongitudinalSection;

/// <summary>
/// Plain data for one beam row in the dialog. Built from Revit elements by the
/// command (which runs in Revit API context), so the ViewModel never touches the API.
/// </summary>
public sealed record BeamRow(string Mark, string FamilyName, string TypeName, long ElementId);
