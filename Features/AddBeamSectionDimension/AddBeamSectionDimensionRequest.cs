namespace HQPRVTAI.Features.AddBeamSectionDimension;

/// <summary>
/// Options handed from the ViewModel to the Service before raising the ExternalEvent.
/// </summary>
public sealed record AddBeamSectionDimensionRequest(
    bool DimChain,
    bool DimOverall,
    bool DimHeight,
    double OffsetPaperMm);
