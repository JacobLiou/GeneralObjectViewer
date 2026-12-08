using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ObjectViewer.Demo;

public enum LiveStatus
{
    Stabilizing,
    Running,
    Hot,
    Cooling,
}

public sealed record LiveReading(int Tick, double Temperature, LiveStatus Status);

/// <summary>
/// Self-driving demo source for INPC auto-refresh (FR-103): the ticker runs on a
/// <see cref="System.Threading.Timer"/> pool thread — deliberately off the UI
/// thread, so every update exercises the core batch + dispatcher marshal path.
/// The timer starts when the first PropertyChanged subscriber attaches (i.e. the
/// viewer's notify bridge once autoRefresh is on) and stops when the last one
/// detaches, so closing/disposing the session idles the sample without plumbing.
/// </summary>
public sealed class LiveTicker : INotifyPropertyChanged
{
    private const int MaxReadings = 30;

    private readonly object _gate = new();
    private readonly Random _random = new();
    private System.Threading.Timer? _timer;
    private PropertyChangedEventHandler? _propertyChanged;

    private int _tick;
    private int _uptimeSeconds;
    private double _temperature = 36.5;
    private double _targetTemperature = 40;
    private LiveStatus _status = LiveStatus.Stabilizing;

    public event PropertyChangedEventHandler? PropertyChanged
    {
        add
        {
            lock (_gate)
            {
                _propertyChanged += value;
                _timer ??= new System.Threading.Timer(OnTick, null,
                    TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            }
        }
        remove
        {
            lock (_gate)
            {
                _propertyChanged -= value;
                if (_propertyChanged is null)
                {
                    _timer?.Dispose();
                    _timer = null;
                }
            }
        }
    }

    public int TickCount
    {
        get => _tick;
        private set => Set(ref _tick, value);
    }

    public int UptimeSeconds
    {
        get => _uptimeSeconds;
        private set => Set(ref _uptimeSeconds, value);
    }

    public double Temperature
    {
        get => _temperature;
        private set => Set(ref _temperature, value);
    }

    public double TargetTemperature
    {
        get => _targetTemperature;
        set => Set(ref _targetTemperature, value);
    }

    public LiveStatus Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public ObservableCollection<LiveReading> Readings { get; } = [];

    private void OnTick(object? _)
    {
        TickCount++;
        UptimeSeconds++;
        Temperature = Math.Round(TargetTemperature + (_random.NextDouble() * 6 - 3), 1);
        Status = Temperature switch
        {
            var t when t > TargetTemperature + 2 => LiveStatus.Hot,
            var t when t < TargetTemperature - 2 => LiveStatus.Cooling,
            _ => LiveStatus.Running,
        };

        if (TickCount % 4 == 0)
        {
            Readings.Add(new LiveReading(TickCount, Temperature, Status));
            while (Readings.Count > MaxReadings)
                Readings.RemoveAt(0);
        }
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        field = value;
        _propertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
