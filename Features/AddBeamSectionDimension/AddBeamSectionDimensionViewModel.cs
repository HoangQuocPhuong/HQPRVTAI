using HQPRVTAI.Infrastructure;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;

namespace HQPRVTAI.Features.AddBeamSectionDimension;

public class AddBeamSectionDimensionViewModel : BaseViewModel, IDataErrorInfo
{
    private readonly AddBeamSectionDimensionService _service;

    private bool _dimChain = true;
    private bool _dimOverall = true;
    private bool _dimHeight = true;
    private string _offsetMmText = "10";
    private double _offsetMm = 10.0;

    public bool DimChain
    {
        get => _dimChain;
        set { _dimChain = value; OnPropertyChanged(nameof(DimChain)); }
    }

    public bool DimOverall
    {
        get => _dimOverall;
        set { _dimOverall = value; OnPropertyChanged(nameof(DimOverall)); }
    }

    public bool DimHeight
    {
        get => _dimHeight;
        set { _dimHeight = value; OnPropertyChanged(nameof(DimHeight)); }
    }

    /// <summary>Khoảng cách từ đáy dầm tới hàng dim đầu tiên, mm trên giấy. Bind chuỗi để chặn nút khi nhập sai.</summary>
    public string OffsetMmText
    {
        get => _offsetMmText;
        set
        {
            _offsetMmText = value;
            _offsetMm = TryParse(value, out double v) ? v : double.NaN;
            OnPropertyChanged(nameof(OffsetMmText));
        }
    }

    public string Error => string.Empty;

    public string this[string columnName] => columnName switch
    {
        nameof(OffsetMmText) when !IsValidOffset() => "Nhập một số ≥ 0.",
        _ => string.Empty
    };

    public ICommand AddDimensionCommand { get; }

    public AddBeamSectionDimensionViewModel(AddBeamSectionDimensionService service)
    {
        _service = service;
        AddDimensionCommand = new RelayCommand(Run, _ => CanRun());
    }

    private bool IsValidOffset() => double.IsFinite(_offsetMm) && _offsetMm >= 0;

    private bool CanRun() => IsValidOffset() && (DimChain || DimOverall || DimHeight);

    private void Run(object? _)
    {
        if (!CanRun()) return;
        _service.Raise(new AddBeamSectionDimensionRequest(DimChain, DimOverall, DimHeight, _offsetMm));
    }

    private static bool TryParse(string? text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
