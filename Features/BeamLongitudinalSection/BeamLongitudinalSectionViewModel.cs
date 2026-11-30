using HQPRVTAI.Infrastructure;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;

namespace HQPRVTAI.Features.BeamLongitudinalSection;

public class BeamLongitudinalSectionViewModel : BaseViewModel
{
    private readonly BeamLongitudinalSectionService _service;

    private double _extendMm = 1000.0;
    private double _minDepthMm = 600.0;

    public ObservableCollection<BeamRow> BeamRows { get; } = new();

    public int BeamCount => BeamRows.Count;

    /// <summary>Mở rộng mỗi phía (mm). Must be 0 or more.</summary>
    public double ExtendMm
    {
        get => _extendMm;
        set
        {
            if (_extendMm.Equals(value)) return;
            _extendMm = value;
            OnPropertyChanged(nameof(ExtendMm));
        }
    }

    /// <summary>Chiều sâu tối thiểu (mm). Must be greater than 0.</summary>
    public double MinDepthMm
    {
        get => _minDepthMm;
        set
        {
            if (_minDepthMm.Equals(value)) return;
            _minDepthMm = value;
            OnPropertyChanged(nameof(MinDepthMm));
        }
    }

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
