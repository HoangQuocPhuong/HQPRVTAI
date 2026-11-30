using System.Windows;

namespace HQPRVTAI.Features.BeamRebarTag;

public partial class BeamRebarTagView : Window
{
    private readonly BeamRebarTagViewModel _viewModel;
    public BeamRebarTagView(BeamRebarTagViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;
    }
}
