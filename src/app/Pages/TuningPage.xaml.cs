using Microsoft.UI.Dispatching;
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
    private GfxInfo? _gfx;
    private bool _powerSupported;
    private bool _fanSupported;
    private bool _zeroRpmSupported;

    private static readonly int[] StressMinutes = [1, 5, 10, 20, 30];
    private readonly DispatcherQueueTimer _stressTimer;
    // The test keeps running in the driver even if the user leaves the
    // page, so its timing is kept per process, not per page instance.
    private static DateTime _stressStarted;
    private static TimeSpan _stressLength;

    public TuningPage()
    {
        InitializeComponent();
        _stressTimer = DispatcherQueue.CreateTimer();
        _stressTimer.Interval = TimeSpan.FromSeconds(1);
        _stressTimer.Tick += (_, _) => UpdateStress();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        Load();
        StressCard.Visibility = Gpu.IsStressTestSupported() ? Visibility.Visible : Visibility.Collapsed;
        if (Gpu.StressTestState() == StressState.Running)
            _stressTimer.Start();
        UpdateStress();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => _stressTimer.Stop();

    private async void Stress_Click(object sender, RoutedEventArgs e)
    {
        int minutes = StressMinutes[Math.Max(StressDuration.SelectedIndex, 0)];
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Run the stress test?",
            Content = $"The GPU will run at full load for {minutes} minute{(minutes == 1 ? "" : "s")}. "
                + "The test cannot be stopped once it starts. Save your work in other apps first.",
            PrimaryButtonText = "Start",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        try
        {
            Gpu.StartStressTest(minutes * 60);
            _stressStarted = DateTime.Now;
            _stressLength = TimeSpan.FromMinutes(minutes);
            StressResult.IsOpen = false;
            _stressTimer.Start();
            UpdateStress();
        }
        catch (RedlineException ex)
        {
            ShowStressResult(InfoBarSeverity.Error, "Could not start the stress test", ex.Message);
        }
    }

    private void UpdateStress()
    {
        StressState state = Gpu.StressTestState();
        bool running = state == StressState.Running;
        StressButton.IsEnabled = !running;
        StressDuration.IsEnabled = !running;
        StressProgressPanel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;

        if (running)
        {
            TimeSpan elapsed = DateTime.Now - _stressStarted;
            double fraction = _stressLength > TimeSpan.Zero ? Math.Clamp(elapsed / _stressLength, 0, 1) : 0;
            StressProgress.Value = fraction;
            TimeSpan left = _stressLength - elapsed;
            if (left < TimeSpan.Zero)
                left = TimeSpan.Zero;
            string metrics = "";
            if (Gpu.ReadMetrics() is { } m)
                metrics = $" · {m.TempC:0} °C · hotspot {m.HotspotC:0} °C · {m.BoardPowerW:0} W · {m.ClockMhz} MHz";
            StressProgressText.Text = $"Running, {left:mm\:ss} left{metrics}";
            return;
        }

        _stressTimer.Stop();
        if (state == StressState.Passed && !StressResult.IsOpen)
            ShowStressResult(InfoBarSeverity.Success, "Stress test passed", "No errors were detected with the current settings.");
        else if (state == StressState.Failed && !StressResult.IsOpen)
            ShowStressResult(InfoBarSeverity.Error, "Stress test failed",
                "The GPU was not stable. Lower the clock offset or raise the voltage (closer to 0) and test again.");
    }

    private void ShowStressResult(InfoBarSeverity severity, string title, string message)
    {
        StressResult.Severity = severity;
        StressResult.Title = title;
        StressResult.Message = message;
        StressResult.IsOpen = true;
    }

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

        // GPU clock and voltage: each slider stands on its own.
        _gfx = Gpu.Gfx();
        GfxFlags gfxValid = _gfx?.Valid ?? 0;
        _gfxSupported = gfxValid != 0;
        Show(GfxPanel, GfxUnsupported, _gfxSupported);
        if (_gfx is { } g)
        {
            // Newer GPUs (RDNA 3/4) expose offsets instead of absolute
            // values: a range that goes below zero is an offset.
            var min = IntRange.From(g.MinFreq);
            var max = IntRange.From(g.MaxFreq);
            var volt = IntRange.From(g.Voltage);
            SetupSlider(MinClockSlider, gfxValid.HasFlag(GfxFlags.MinFreq), min, g.MinFreqValue,
                min.Min < 0 ? "Minimum frequency offset" : "Minimum frequency", "MHz", g.MinFreqDefault, signed: min.Min < 0);
            SetupSlider(MaxClockSlider, gfxValid.HasFlag(GfxFlags.MaxFreq), max, g.MaxFreqValue,
                max.Min < 0 ? "Maximum frequency offset" : "Maximum frequency", "MHz", g.MaxFreqDefault, signed: max.Min < 0);
            SetupSlider(VoltageSlider, gfxValid.HasFlag(GfxFlags.Voltage), volt, g.VoltageValue,
                volt.Min < 0 ? "Voltage offset (negative = undervolt)" : "Voltage", "mV", g.VoltageDefault, signed: volt.Min < 0);
        }

        // Power
        var powerRange = Gpu.PowerLimitRange();
        var power = Gpu.PowerLimit();
        _powerSupported = powerRange is not null && power is not null;
        Show(PowerSlider, PowerUnsupported, _powerSupported);
        if (_powerSupported)
            SetupSlider(PowerSlider, true, powerRange!.Value, power!.Value, "Power limit", "%", 0, signed: true);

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

    // Sliders show their current value in the header, plus the factory
    // default when the driver reports one.
    private void SetupSlider(Slider slider, bool available, IntRange range, int value, string label, string unit,
                             int defaultValue, bool signed = false)
    {
        slider.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        if (!available)
            return;
        slider.ValueChanged -= Slider_ValueChanged;
        slider.Minimum = range.Min;
        slider.Maximum = range.Max;
        slider.StepFrequency = range.Step;
        slider.SmallChange = range.Step;
        slider.Value = Math.Clamp(value, range.Min, range.Max);
        slider.Tag = new SliderLabel(label, unit, defaultValue, signed);
        slider.ValueChanged += Slider_ValueChanged;
        UpdateHeader(slider);
    }

    private sealed record SliderLabel(string Label, string Unit, int Default, bool Signed);

    private void Slider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (sender is Slider slider)
            UpdateHeader(slider);
    }

    private static void UpdateHeader(Slider slider)
    {
        if (slider.Tag is not SliderLabel l)
            return;
        int v = (int)slider.Value;
        string value = l.Signed && v > 0 ? $"+{v}" : v.ToString();
        string text = $"{l.Label}: {value} {l.Unit}";
        if (l.Default != 0)
            text += $"  (default {l.Default} {l.Unit})";
        slider.Header = text;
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

        if (_gfx is { } g && g.Valid != 0)
        {
            profile.Tuning.Gfx = new GfxSection
            {
                MinMhz = g.Valid.HasFlag(GfxFlags.MinFreq) ? (int)MinClockSlider.Value : null,
                MaxMhz = g.Valid.HasFlag(GfxFlags.MaxFreq) ? (int)MaxClockSlider.Value : null,
                VoltageMv = g.Valid.HasFlag(GfxFlags.Voltage) ? (int)VoltageSlider.Value : null,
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
        if (_gfx is { } g && g.Valid.HasFlag(GfxFlags.MinFreq | GfxFlags.MaxFreq)
            && g.MinFreq.Min >= 0 && g.MaxFreq.Min >= 0 && MinClockSlider.Value > MaxClockSlider.Value)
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
