namespace HQPRVTAI.Features.BeamLongitudinalSection;

/// <summary>
/// Parameters handed from the ViewModel to the Service before raising the ExternalEvent.
/// </summary>
public sealed record BeamLongitudinalSectionRequest(
    IReadOnlyList<long> BeamIds,
    double ExtendMm,
    double MinDepthMm);
