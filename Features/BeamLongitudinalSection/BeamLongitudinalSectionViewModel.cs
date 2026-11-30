using HQPRVTAI.Infrastructure;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;

namespace HQPRVTAI.Features.BeamLongitudinalSection;

public class BeamLongitudinalSectionViewModel : BaseViewModel, IDataErrorInfo
{
    private readonly BeamLongitudinalSectionService _service;

    private double _extendMm = 1000.0;
    private double _minDepthMm = 600.0;

    public ObservableCollection<BeamRow> BeamRows { get; } = new();

    public int BeamCount => BeamRows.Count;

    // The TextBoxes bind to these strings, not to the doubles. When text can't be parsed,
    // WPF would otherwise keep the last valid double and the Run button would stay enabled.
    private string _extendMmText = "1000";
    private string _minDepthMmText = "600";

    /// <summary>Mở rộng mỗi phía (mm). Must be 0 or more.</summary>
    public double ExtendMm => _extendMm;

    /// <summary>Chiều sâu tối thiểu (mm). Must be greater than 0.</summary>
    public double MinDepthMm => _minDepthMm;

    public string ExtendMmText
    {
        get => _extendMmText;
        set
        {
            if (_extendMmText == value) return;
            _extendMmText = value;
            _extendMm = TryParse(value, out double v) ? v : double.NaN;
            OnPropertyChanged(nameof(ExtendMmText));
            OnPropertyChanged(nameof(ExtendMm));
        }
    }

    public string MinDepthMmText
    {
        get => _minDepthMmText;
        set
        {
            if (_minDepthMmText == value) return;
            _minDepthMmText = value;
            _minDepthMm = TryParse(value, out double v) ? v : double.NaN;
            OnPropertyChanged(nameof(MinDepthMmText));
            OnPropertyChanged(nameof(MinDepthMm));
        }
    }

    public string Error => string.Empty;

    public string this[string columnName] => columnName switch
    {
        nameof(ExtendMmText) when !(IsFinite(ExtendMm) && ExtendMm >= 0) => "Nhập một số ≥ 0.",
        nameof(MinDepthMmText) when !(IsFinite(MinDepthMm) && MinDepthMm > 0) => "Nhập một số > 0.",
        _ => string.Empty
    };

    private static bool TryParse(string? text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    public ICommand RunCommand { get; }
    public ICommand CancelCommand { get; }

    public BeamLongitudinalSectionViewModel(BeamLongitudinalSectionService service)
    {
        _service = service;
        BeamRows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(BeamCount));

        RunCommand = new RelayCommand(Run, _ => CanRun());
        CancelCommand = new RelayCommand(CloseWindow);
    }

    /// <summary>Called by the command with the beams the user selected.</summary>
    public void LoadBeams(IEnumerable<BeamRow> rows)
    {
        BeamRows.Clear();
        foreach (var row in rows)
            BeamRows.Add(row);
    }

    private bool CanRun() =>
        BeamRows.Count > 0 &&
        IsFinite(ExtendMm) && ExtendMm >= 0 &&
        IsFinite(MinDepthMm) && MinDepthMm > 0;

    private void Run(object? parameter)
    {
        if (!CanRun()) return;

        var request = new BeamLongitudinalSectionRequest(
            BeamRows.Select(r => r.ElementId).ToList(),
            ExtendMm,
            MinDepthMm);

        _service.Raise(request);
        CloseWindow(parameter);
    }

    private static void CloseWindow(object? parameter)
    {
        if (parameter is Window window)
            window.Close();
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
