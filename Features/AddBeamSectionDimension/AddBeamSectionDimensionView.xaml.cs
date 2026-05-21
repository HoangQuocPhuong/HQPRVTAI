using System.Windows;

namespace HQPRVTAI.Features.AddBeamSectionDimension;

public partial class AddBeamSectionDimensionView : Window
{
    private AddBeamSectionDimensionViewModel _viewModel;
    public AddBeamSectionDimensionView(AddBeamSectionDimensionViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;
    }
}
