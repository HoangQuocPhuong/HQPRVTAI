using System.Windows;

namespace HQPRVTAI.Features.BeamLongitudinalSection;

public partial class BeamLongitudinalSectionView : Window
{
    private readonly BeamLongitudinalSectionViewModel _viewModel;

    public BeamLongitudinalSectionViewModel ViewModel => _viewModel;

    public BeamLongitudinalSectionView(BeamLongitudinalSectionViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;
    }
}
