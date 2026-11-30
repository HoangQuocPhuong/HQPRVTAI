using HQPRVTAI.Infrastructure;
using System.Windows.Input;

namespace HQPRVTAI.Features.BeamRebarTag;

public class BeamRebarTagViewModel : BaseViewModel
{
    private readonly BeamRebarTagService _service;
    private bool _tagLongitudinal = true;
    private bool _tagStirrups = true;

    public bool TagLongitudinal
    {
        get => _tagLongitudinal;
        set { _tagLongitudinal = value; OnPropertyChanged(nameof(TagLongitudinal)); }
    }

    public bool TagStirrups
    {
        get => _tagStirrups;
        set { _tagStirrups = value; OnPropertyChanged(nameof(TagStirrups)); }
    }

    public ICommand TagCommand { get; }

    public BeamRebarTagViewModel(BeamRebarTagService service)
    {
        _service = service;
        TagCommand = new RelayCommand(() =>
        {
            _service.TagLongitudinal = TagLongitudinal;
            _service.TagStirrups = TagStirrups;
            _service.Raise();
        });
    }
}
