using HQPRVTAI.Features.BeamLongitudinalSection;
using HQPRVTAI.Features.AddBeamSectionDimension;
using HQPRVTAI.Features.BeamRebarTag;
using Microsoft.Extensions.DependencyInjection;

namespace HQPRVTAI.Infrastructure;

internal static class DependencyInjection
{
    public static IServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();

        RegisterInfrastructure(services);
        RegisterFeatureBeamLongitudinalSection(services);
        RegisterFeatureAddBeamSectionDimension(services);
        RegisterFeatureBeamRebarTag(services);
        // RegisterFeatureXxx(services); ← thêm feature mới tại đây

        return services.BuildServiceProvider();
    }

    // ── Infrastructure ────────────────────────────────────────────────────
    private static void RegisterInfrastructure(IServiceCollection services)
    {        
        services.AddSingleton<IRevitRepositoryQuery, RevitRepositoryQuery>();
    }

    // ── Feature: BeamLongitudinalSection ────────────────────────────────────────
    private static void RegisterFeatureBeamLongitudinalSection(IServiceCollection services)
    {       
        services.AddSingleton<BeamLongitudinalSectionService>();
        services.AddTransient<BeamLongitudinalSectionModel>();
        services.AddTransient<BeamLongitudinalSectionViewModel>();
        services.AddTransient<BeamLongitudinalSectionView>();
    }

    // ── Feature: AddBeamSectionDimension ────────────────────────────────────────
    private static void RegisterFeatureAddBeamSectionDimension(IServiceCollection services)
    {
        services.AddSingleton<AddBeamSectionDimensionService>();
        services.AddTransient<AddBeamSectionDimensionViewModel>();
        services.AddTransient<AddBeamSectionDimensionView>();
    }

    // ── Feature: BeamRebarTag ───────────────────────────────────────────────────
    private static void RegisterFeatureBeamRebarTag(IServiceCollection services)
    {
        services.AddSingleton<BeamRebarTagService>();
        services.AddTransient<BeamRebarTagViewModel>();
        services.AddTransient<BeamRebarTagView>();
    }
}
