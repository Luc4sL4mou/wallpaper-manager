using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using WallpaperManager.Models;
using WallpaperManager.Services;

namespace WallpaperManager.ViewModels;

/// <summary>Uma opção de "Copiar para": um monitor específico ou todos os outros (Monitor = null).</summary>
public sealed record ColorCopyTarget(string Name, MonitorItemViewModel? Monitor);

/// <summary>
/// Aba Cor e brilho: sliders do monitor selecionado, cópia entre monitores e perfis.
/// Os ajustes valem enquanto o app está aberto; ao sair, as cores originais voltam.
/// </summary>
public sealed class ColorViewModel : ViewModelBase
{
    private readonly SettingsService _settings;
    private readonly ObservableCollection<MonitorItemViewModel> _monitors;
    private readonly Action<string> _report;
    private readonly GammaRampService _gamma = new();
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _reapplyTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private HashSet<string> _hdrDisplays = new();
    private MonitorItemViewModel? _monitor;
    private ColorCopyTarget? _selectedCopyTarget;
    private string? _selectedPreset;
    private string _newPresetName = "";
    private bool _isNightLightOn;
    private bool _isShutDown;

    public ColorViewModel(SettingsService settings, ObservableCollection<MonitorItemViewModel> monitors, Action<string> report)
    {
        _settings = settings;
        _monitors = monitors;
        _report = report;

        // Arrastar um slider gera dezenas de mudanças: grava só quando ele para
        _saveTimer.Tick += (_, _) => Save();
        _reapplyTimer.Tick += (_, _) =>
        {
            _reapplyTimer.Stop();
            ApplyAll();
        };

        ResetCommand = new RelayCommand(() => Change(_monitor, new ColorSettings()), () => _monitor is not null);
        ResetAllCommand = new RelayCommand(ResetAll);
        CopyCommand = new RelayCommand(Copy, () => _monitor is not null && SelectedCopyTarget is not null);
        SavePresetCommand = new RelayCommand(SavePreset);
        LoadPresetCommand = new RelayCommand(() => LoadPreset(SelectedPreset), () => SelectedPreset is not null);
        DeletePresetCommand = new RelayCommand(DeletePreset, () => SelectedPreset is not null);
        RefreshPresetNames(null);
    }

    public RelayCommand ResetCommand { get; }
    public RelayCommand ResetAllCommand { get; }
    public RelayCommand CopyCommand { get; }
    public RelayCommand SavePresetCommand { get; }
    public RelayCommand LoadPresetCommand { get; }
    public RelayCommand DeletePresetCommand { get; }

    public bool HasMonitor => _monitor is not null;
    public string MonitorTitle => _monitor?.ToString() ?? "Nenhum monitor";
    public bool IsHdr => _monitor is not null && _hdrDisplays.Contains(_monitor.Info.DisplayName);

    public bool IsNightLightOn
    {
        get => _isNightLightOn;
        set => SetProperty(ref _isNightLightOn, value);
    }

    public double Brightness { get => Current.Brightness; set => Edit(s => s.Brightness = value); }
    public double Contrast { get => Current.Contrast; set => Edit(s => s.Contrast = value); }
    public double Gamma { get => Current.Gamma; set => Edit(s => s.Gamma = value); }
    public double Red { get => Current.Red; set => Edit(s => s.Red = value); }
    public double Green { get => Current.Green; set => Edit(s => s.Green = value); }
    public double Blue { get => Current.Blue; set => Edit(s => s.Blue = value); }
    public double Temperature { get => Current.Temperature; set => Edit(s => s.Temperature = (int)Math.Round(value)); }

    public ObservableCollection<ColorCopyTarget> CopyTargets { get; } = new();

    public ColorCopyTarget? SelectedCopyTarget
    {
        get => _selectedCopyTarget;
        set => SetProperty(ref _selectedCopyTarget, value);
    }

    public ObservableCollection<string> PresetNames { get; } = new();

    public string? SelectedPreset
    {
        get => _selectedPreset;
        set => SetProperty(ref _selectedPreset, value);
    }

    public string NewPresetName
    {
        get => _newPresetName;
        set => SetProperty(ref _newPresetName, value);
    }

    private ColorSettings Current => SettingsOf(_monitor);

    private ColorSettings SettingsOf(MonitorItemViewModel? monitor)
    {
        ColorSettings result = monitor is not null
                               && _settings.Current.Colors.TryGetValue(monitor.Info.DeviceId, out ColorSettings? saved)
                               && saved is not null
            ? saved.Clone()
            : new ColorSettings();
        result.Clamp(); // o arquivo pode ter sido editado à mão
        return result;
    }

    public void SetMonitor(MonitorItemViewModel? monitor)
    {
        _monitor = monitor;

        CopyTargets.Clear();
        if (monitor is not null)
        {
            CopyTargets.Add(new ColorCopyTarget("Todos os outros", null));
            foreach (MonitorItemViewModel other in _monitors.Where(m => m != monitor))
            {
                CopyTargets.Add(new ColorCopyTarget(other.ToString(), other));
            }
        }

        SelectedCopyTarget = CopyTargets.FirstOrDefault();

        RefreshWarnings();
        OnPropertyChanged(string.Empty); // atualiza todos os sliders de uma vez
        RelayCommand.RaiseCanExecuteChanged();
    }

    public void RefreshWarnings() => IsNightLightOn = NightLightService.IsEnabled();

    /// <summary>Reenvia os ajustes salvos a todos os monitores (ao abrir e quando as telas mudam).</summary>
    public void ApplyAll()
    {
        _hdrDisplays = HdrService.GetHdrDisplays();
        OnPropertyChanged(nameof(IsHdr));
        foreach (MonitorItemViewModel monitor in _monitors)
        {
            Apply(monitor);
        }
    }

    public void ReapplySoon()
    {
        _reapplyTimer.Stop();
        _reapplyTimer.Start();
    }

    // No padrão, devolve a rampa ORIGINAL (assim não apaga uma calibração ou a Luz noturna à toa)
    private void Apply(MonitorItemViewModel monitor)
    {
        if (_isShutDown)
        {
            return;
        }

        ColorSettings settings = SettingsOf(monitor);
        ApplyResult result = settings.IsDefault ? _gamma.Restore(monitor.Info) : _gamma.Apply(monitor.Info, settings);
        if (!result.Success)
        {
            _report($"Não foi possível ajustar o monitor {monitor.Number}: {result.Message}");
        }
    }

    private void Edit(Action<ColorSettings> edit, [CallerMemberName] string? property = null)
    {
        if (_monitor is null)
        {
            return;
        }

        ColorSettings settings = Current;
        edit(settings);
        Store(_monitor, settings);
        OnPropertyChanged(property);
    }

    private void Store(MonitorItemViewModel monitor, ColorSettings settings)
    {
        ColorSettings safe = settings.Clone();
        safe.Clamp();
        if (safe.IsDefault)
        {
            _settings.Current.Colors.Remove(monitor.Info.DeviceId);
        }
        else
        {
            _settings.Current.Colors[monitor.Info.DeviceId] = safe;
        }

        Apply(monitor);
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Change(MonitorItemViewModel? monitor, ColorSettings settings)
    {
        if (monitor is null)
        {
            return;
        }

        Store(monitor, settings);
        OnPropertyChanged(string.Empty);
    }

    public void ResetAll()
    {
        foreach (MonitorItemViewModel monitor in _monitors)
        {
            Change(monitor, new ColorSettings());
        }

        _report("As cores de todos os monitores voltaram ao padrão.");
    }

    private void Copy()
    {
        if (_monitor is null || SelectedCopyTarget is null)
        {
            return;
        }

        ColorSettings source = Current;
        List<MonitorItemViewModel> targets = SelectedCopyTarget.Monitor is { } one
            ? new List<MonitorItemViewModel> { one }
            : _monitors.Where(m => m != _monitor).ToList();
        foreach (MonitorItemViewModel target in targets)
        {
            Change(target, source);
        }

        _report($"Ajustes do monitor {_monitor.Number} copiados para: {string.Join(", ", targets.Select(t => $"monitor {t.Number}"))}.");
    }

    private void SavePreset()
    {
        string? name = string.IsNullOrWhiteSpace(NewPresetName) ? SelectedPreset : NewPresetName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            _report("Dê um nome ao perfil, como \"Jogo\", \"Leitura\" ou \"Noite\".");
            return;
        }

        var preset = new ColorPreset
        {
            Name = name,
            Monitors = _monitors.Select(m => new ColorPresetMonitor
            {
                DeviceId = m.Info.DeviceId,
                DisplayName = m.ToString(),
                Settings = SettingsOf(m),
            }).ToList(),
        };

        List<ColorPreset> presets = _settings.Current.ColorPresets;
        presets.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); // mesmo nome substitui
        presets.Add(preset);
        presets.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

        RefreshPresetNames(name);
        NewPresetName = "";
        _report($"Perfil \"{name}\" salvo com {preset.Monitors.Count} monitor(es).");
        Save();
    }

    public void LoadPreset(string? name)
    {
        ColorPreset? preset = _settings.Current.ColorPresets.FirstOrDefault(p => p.Name == name);
        if (preset is null)
        {
            return;
        }

        var missing = new List<string>();
        foreach (ColorPresetMonitor entry in preset.Monitors)
        {
            MonitorItemViewModel? monitor = _monitors.FirstOrDefault(m =>
                string.Equals(m.Info.DeviceId, entry.DeviceId, StringComparison.OrdinalIgnoreCase));
            if (monitor is null)
            {
                missing.Add(entry.DisplayName);
            }
            else
            {
                Change(monitor, entry.Settings);
            }
        }

        _report(missing.Count == 0
            ? $"Perfil \"{preset.Name}\" aplicado."
            : $"Perfil \"{preset.Name}\" aplicado parcialmente. Não conectado(s): {string.Join(", ", missing)}.");
    }

    private void DeletePreset()
    {
        string? name = SelectedPreset;
        if (name is null)
        {
            return;
        }

        _settings.Current.ColorPresets.RemoveAll(p => p.Name == name);
        RefreshPresetNames(null);
        _report($"Perfil \"{name}\" excluído.");
        Save();
    }

    private void RefreshPresetNames(string? select)
    {
        PresetNames.Clear();
        foreach (ColorPreset preset in _settings.Current.ColorPresets)
        {
            PresetNames.Add(preset.Name);
        }

        SelectedPreset = select ?? PresetNames.FirstOrDefault();
    }

    private void Save()
    {
        _saveTimer.Stop();
        if (_settings.Save() is { } error)
        {
            _report(error);
        }
    }

    /// <summary>Grava o que estiver pendente e devolve todos os monitores à rampa original. Só roda uma vez.</summary>
    public void Shutdown()
    {
        if (_isShutDown)
        {
            return;
        }

        _isShutDown = true;
        if (_saveTimer.IsEnabled)
        {
            Save();
        }

        _reapplyTimer.Stop();
        _gamma.RestoreAll(_monitors.Select(m => m.Info).ToList());
    }
}
