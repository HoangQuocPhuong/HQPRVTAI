using HQPRVTAI.Infrastructure;
using System.Windows.Input;

namespace HQPRVTAI.Features.AddBeamSectionDimension;

public class AddBeamSectionDimensionViewModel : BaseViewModel
{
    private readonly AddBeamSectionDimensionService _service;

    public ICommand AddDimensionCommand { get; }

    public AddBeamSectionDimensionViewModel(AddBeamSectionDimensionService service)
    {
        _service = service;
        AddDimensionCommand = new RelayCommand(() => { _service.Raise(); });
    }
}
