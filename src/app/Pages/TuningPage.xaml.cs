using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Redline.Services;
using static Redline.Native.RedlineNative;

namespace Redline.Pages;

public sealed partial class TuningPage : Page
{
    private static readonly (Preset Preset, string Key, string Label)[] Presets =
    [
        (Preset.Balanced, "balanced", "Default (Balanced)"),
        (Preset.Quiet, "quiet", "Quiet"),
        (Preset.PowerSaver, "power_saver", "Power Saver"),
        (Preset.Turbo, "turbo", "Turbo"),
        (Preset.Rage, "rage", "Rage"),
    ];

    private readonly List<(Preset Preset, string Key)> _availablePresets = [];
    private readonly List<(NumberBox Temp, NumberBox Speed)> _fanRows = [];
    private bool _gfxSupported;
    private bool _powerSupported;
    private bool _fanSupported;
    private bool _zeroRpmSupported;

    public TuningPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => Load();

    private void Load()
    {
        if (!Gpu.IsReady)
        {
            ShowStatus(InfoBarSeverity.Error, "No supported AMD GPU found", Gpu.StatusName(Gpu.InitStatus));
            IsEnabled = false;
            return;
        }

        Profile? profile = ProfileStore.Load();

        // Presets
        _availablePresets.Clear();
        PresetBox.Items.Clear();
        foreach (var (preset, key, label) in Presets)
        {
            if (!Gpu.IsPresetSupported(preset))
                continue;
            _availablePresets.Add((preset, key));
            PresetBox.Items.Add(label);
        }
        Preset current = Gpu.CurrentPreset();
        int presetIndex = _availablePresets.FindIndex(p => p.Preset == current);
        PresetBox.SelectedIndex = presetIndex >= 0 ? presetIndex : 0;

        // GPU clock and voltage
        var gfxRanges = Gpu.GfxRanges();
        var gfx = Gpu.Gfx();
        _gfxSupported = gfxRanges is not null && gfx is not null;
        Show(GfxPanel, GfxUnsupported, _gfxSupported);
        if (_gfxSupported)
        {
            var (min, max, volt) = gfxRanges!.Value;
            Configure(MinClockSlider, min, gfx!.Value.MinMhz);
            Configure(MaxClockSlider, max, gfx.Value.MaxMhz);
            Configure(VoltageSlider, volt, gfx.Value.VoltageMv);
        }

        // Power
        var powerRange = Gpu.PowerLimitRange();
        var power = Gpu.PowerLimit();
        _powerSupported = powerRange is not null && power is not null;
        Show(PowerSlider, PowerUnsupported, _powerSupported);
        if (_powerSupported)
            Configure(PowerSlider, powerRange!.Value, power!.Value);

        // Fans
        var fanRanges = Gpu.FanRanges();
        var curve = Gpu.FanCurve();
        _fanSupported = fanRanges is not null && curve is { Count: > 0 };
        Show(FanPanel, FanUnsupported, _fanSupported);
        if (_fanSupported)
            BuildFanCurve(fanRanges!.Value.Temp, fanRanges.Value.Speed, curve!);
        bool? zeroRpm = Gpu.ZeroRpm();
        _zeroRpmSupported = zeroRpm is not null;
        ZeroRpmSwitch.Visibility = _zeroRpmSupported ? Visibility.Visible : Visibility.Collapsed;
        ZeroRpmSwitch.IsOn = zeroRpm ?? false;

        // Mode: the saved profile wins, then whatever the driver reports.
        bool presetMode = profile is not null
            ? profile.Tuning.Preset is not null
            : current != Preset.None && current != Preset.Balanced;
        if (_availablePresets.Count == 0)
            presetMode = false;
        ModeRadio.SelectedIndex = presetMode ? 0 : 1;
        UpdateMode();

        ApplyOnStartupSwitch.IsOn = profile?.ApplyOnStartup ?? true;
    }

    private static void Show(FrameworkElement content, FrameworkElement unsupported, bool supported)
    {
        content.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
        unsupported.Visibility = supported ? Visibility.Collapsed : Visibility.Visible;
    }

    private static void Configure(Slider slider, IntRange range, int value)
    {
        slider.Minimum = range.Min;
        slider.Maximum = range.Max;
        slider.StepFrequency = range.Step;
        slider.SmallChange = range.Step;
        slider.Value = Math.Clamp(value, range.Min, range.Max);
    }

    private void BuildFanCurve(IntRange temp, IntRange speed, IReadOnlyList<FanCurvePoint> curve)
    {
        FanCurvePanel.Children.Clear();
        _fanRows.Clear();
        for (int i = 0; i < curve.Count; i++)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var label = new TextBlock { Text = $"Point {i + 1}", VerticalAlignment = VerticalAlignment.Center };
            var tempBox = new NumberBox
            {
                Header = i == 0 ? "Temperature (°C)" : null,
                Minimum = temp.Min, Maximum = temp.Max, SmallChange = temp.Step,
                Value = curve[i].TempC,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            };
            var speedBox = new NumberBox
            {
                Header = i == 0 ? "Fan speed (%)" : null,
                Minimum = speed.Min, Maximum = speed.Max, SmallChange = speed.Step,
                Value = curve[i].SpeedPct,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            };
            label.VerticalAlignment = i == 0 ? VerticalAlignment.Bottom : VerticalAlignment.Center;
            Grid.SetColumn(tempBox, 1);
            Grid.SetColumn(speedBox, 2);
            row.Children.Add(label);
            row.Children.Add(tempBox);
            row.Children.Add(speedBox);
            FanCurvePanel.Children.Add(row);
            _fanRows.Add((tempBox, speedBox));
        }
    }

    private void ModeRadio_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateMode();

    private void UpdateMode()
    {
        bool preset = ModeRadio.SelectedIndex == 0;
        PresetBox.IsEnabled = preset;
        CustomPanel.Opacity = preset ? 0.4 : 1.0;
        CustomPanel.IsHitTestVisible = !preset;
    }

    private Profile BuildProfile()
    {
        var profile = new Profile { Gpu = Gpu.Index, ApplyOnStartup = ApplyOnStartupSwitch.IsOn };
        if (ModeRadio.SelectedIndex == 0 && PresetBox.SelectedIndex >= 0)
        {
            profile.Tuning.Preset = _availablePresets[PresetBox.SelectedIndex].Key;
            return profile;
        }

        if (_gfxSupported)
        {
            profile.Tuning.Gfx = new GfxSection
            {
                MinMhz = (int)MinClockSlider.Value,
                MaxMhz = (int)MaxClockSlider.Value,
                VoltageMv = (int)VoltageSlider.Value,
            };
        }
        if (_powerSupported)
            profile.Tuning.PowerLimit = (int)PowerSlider.Value;
        if (_fanSupported || _zeroRpmSupported)
        {
            profile.Tuning.Fan = new FanSection
            {
                ZeroRpm = _zeroRpmSupported ? ZeroRpmSwitch.IsOn : null,
                Curve = _fanSupported
                    ? _fanRows.Select(r => new FanPointEntry { Temp = (int)r.Temp.Value, Speed = (int)r.Speed.Value }).ToList()
                    : null,
            };
        }
        return profile;
    }

    private string? Validate()
    {
        if (_gfxSupported && MinClockSlider.Value > MaxClockSlider.Value)
            return "The minimum frequency must not be higher than the maximum frequency.";
        for (int i = 1; i < _fanRows.Count; i++)
        {
            if (_fanRows[i].Temp.Value <= _fanRows[i - 1].Temp.Value)
                return "Fan curve temperatures must increase from one point to the next.";
            if (_fanRows[i].Speed.Value < _fanRows[i - 1].Speed.Value)
                return "Fan curve speeds must not decrease as temperature rises.";
        }
        return null;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Validate() is { } problem)
        {
            ShowStatus(InfoBarSeverity.Warning, "Check your settings", problem);
            return;
        }
        try
        {
            ProfileStore.Save(BuildProfile());
            Gpu.ApplyProfile(ProfileStore.ProfilePath);
            ShowStatus(InfoBarSeverity.Success, "Profile applied", "");
        }
        catch (RedlineException ex)
        {
            ShowStatus(InfoBarSeverity.Error, "Some settings were not applied", ex.Message);
        }
        catch (IOException ex)
        {
            ShowStatus(InfoBarSeverity.Error, "Could not save the profile", ex.Message);
        }
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        StatusBar.IsOpen = false;
        Load();
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Reset tuning to stock?",
            Content = "This restores the factory clocks, voltage, power limit and fan settings, and deletes your saved profile.",
            PrimaryButtonText = "Reset",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        try
        {
            Gpu.ResetTuning();
            ProfileStore.Delete();
            Load();
            ShowStatus(InfoBarSeverity.Success, "Tuning reset to stock", "");
        }
        catch (Exception ex) when (ex is RedlineException or IOException)
        {
            ShowStatus(InfoBarSeverity.Error, "Reset failed", ex.Message);
        }
    }

    private void ShowStatus(InfoBarSeverity severity, string title, string message)
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }
}
