using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Redline.Localization;
using Redline.Native;
using Redline.Shared;
using Redline.Services;
using static Redline.Native.RedlineNative;

namespace Redline.Pages;

public sealed partial class TuningPage : Page
{
    private static readonly (Preset Preset, string Key, string Label)[] Presets =
    [
        (Preset.Balanced, "balanced", Loc.Get("preset.default_balanced")),
        (Preset.Quiet, "quiet", Loc.Get("preset.quiet")),
        (Preset.PowerSaver, "power_saver", Loc.Get("preset.power_saver")),
        (Preset.Turbo, "turbo", Loc.Get("preset.turbo")),
        (Preset.Rage, "rage", Loc.Get("preset.rage")),
    ];

    private readonly List<(Preset Preset, string Key, string Label)> _availablePresets = [];
    // The mode segments in the header: one per entry of _availablePresets,
    // in the same order, then "My tuning" (custom).
    private readonly List<RadioButton> _presetButtons = [];
    private readonly List<(NumberBox Temp, NumberBox Speed)> _fanRows = [];
    private bool _gfxSupported;
    private GfxInfo? _gfx;
    private Profile? _saved;
    private bool _powerSupported;
    private VramInfo? _vram;
    private readonly List<VramTiming> _vramTimings = [];
    private bool _fanSupported;
    private bool _zeroRpmSupported;

    private static readonly int[] StressMinutes = [1, 5, 10, 20, 30];
    private readonly DispatcherQueueTimer _stressTimer;
    // Survives leaving the page and restarting the app (see StressSession).
    private static StressSession? _stress;

    public TuningPage()
    {
        InitializeComponent();
        _stressTimer = DispatcherQueue.CreateTimer();
        _stressTimer.Interval = TimeSpan.FromSeconds(1);
        _stressTimer.Tick += (_, _) => UpdateStress();
        foreach (int m in StressMinutes)
            StressDuration.Items.Add(Loc.Format(m == 1 ? "stress.minute" : "stress.minutes", m));
        StressDuration.SelectedIndex = 2;
        AutomationProperties.SetName(ModePanel, Loc.Get("tuning.mode"));
        // The Performance tab's preview of the curve: look, don't touch.
        FanPreview.Compact = true;
        FanPreview.IsReadOnly = true;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        Load();
        bool stress = Gpu.IsStressTestSupported();
        StressCard.Visibility = stress ? Visibility.Visible : Visibility.Collapsed;
        TestTab.Visibility = stress ? Visibility.Visible : Visibility.Collapsed;
        StabilityCard.Visibility = stress ? Visibility.Visible : Visibility.Collapsed;
        ShowLastStress();
        // The fan graphs mark where the GPU is now.
        MetricsHistory.Updated -= Metrics_Updated;
        MetricsHistory.Updated += Metrics_Updated;
        UpdateLiveTemperature();
        _stress ??= StressSession.Load();
        if (_stress is { Pid: 0 })
        {
            // Left by a build that ran the test inside the app: nothing to follow.
            StressSession.Clear();
            _stress = null;
        }
        if (_stress is not null)
            _stressTimer.Start();
        UpdateStress();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _stressTimer.Stop();
        MetricsHistory.Updated -= Metrics_Updated;
    }

    private async void Stress_Click(object sender, RoutedEventArgs e)
    {
        int minutes = StressMinutes[Math.Max(StressDuration.SelectedIndex, 0)];
        var dialog = Theme.Dialog(XamlRoot);
        dialog.Title = Loc.Get("stress.confirm.title");
        dialog.Content = Loc.Format("stress.confirm.message", minutes);
        dialog.PrimaryButtonText = Loc.Get("stress.confirm.start");
        dialog.CloseButtonText = Loc.Get("common.cancel");
        dialog.DefaultButton = ContentDialogButton.Close;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        try
        {
            _stress = StressSession.Start(minutes * 60);
            StressResult.IsOpen = false;
            _stressTimer.Start();
            UpdateStress();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            ShowStressResult(InfoBarSeverity.Error, Loc.Get("stress.start_failed"), ex.Message);
        }
    }

    private void StressStop_Click(object sender, RoutedEventArgs e)
    {
        _stress?.Stop();
        UpdateStress();
    }

    private void UpdateStress()
    {
        StressOutcome outcome = _stress?.Outcome() ?? StressOutcome.Stopped;
        bool running = _stress is not null && outcome == StressOutcome.Running;
        StressButton.IsEnabled = !running;
        StressDuration.IsEnabled = !running;
        StressStopButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        StressProgressPanel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;

        if (running)
        {
            TimeSpan length = TimeSpan.FromSeconds(_stress!.Seconds);
            TimeSpan elapsed = DateTime.UtcNow - _stress.StartedUtc;
            StressProgress.Value = length > TimeSpan.Zero ? Math.Clamp(elapsed / length, 0, 1) : 0;
            TimeSpan left = length - elapsed;
            string metrics = "";
            if (Gpu.ReadMetrics() is { } m)
                metrics = $" · {m.TempC:0} °C · {Loc.Get("dashboard.hotspot")} {m.HotspotC:0} °C · {m.BoardPowerW:0} W · {m.ClockMhz} MHz";
            // The driver takes a little longer than the requested length to
            // wrap up; say so rather than sitting at 00:00.
            StressProgressText.Text = (left > TimeSpan.Zero
                ? Loc.Format("stress.running", left.ToString(@"mm\:ss"))
                : Loc.Get("stress.finishing")) + metrics;
            return;
        }

        _stressTimer.Stop();
        if (_stress is null)
            return;
        int seconds = _stress.Seconds;
        // The helper keeps the screen on itself; this one only reports.
        StressSession.Clear();
        _stress = null;
        if (outcome is StressOutcome.Passed or StressOutcome.Failed)
            SaveStressResult(outcome == StressOutcome.Passed, seconds);
        switch (outcome)
        {
            case StressOutcome.Passed:
                ShowStressResult(InfoBarSeverity.Success, Loc.Get("stress.passed"), Loc.Get("stress.passed.message"));
                break;
            case StressOutcome.Failed:
                ShowStressResult(InfoBarSeverity.Error, Loc.Get("stress.failed"), Loc.Get("stress.failed.message"));
                break;
            case StressOutcome.Stopped:
                ShowStressResult(InfoBarSeverity.Informational, Loc.Get("stress.stopped"), Loc.Get("stress.stopped.message"));
                break;
            default:
                ShowStressResult(InfoBarSeverity.Error, Loc.Get("stress.start_failed"), Loc.Get("stress.error.message"));
                break;
        }
    }

    private void ShowStressResult(InfoBarSeverity severity, string title, string message)
    {
        StressResult.Severity = severity;
        StressResult.Title = title;
        StressResult.Message = message;
        StressResult.IsOpen = true;
    }

    // Keeps how the last finished test went, with the voltage and clock
    // offsets the GPU had then, for the Stability card and the Test tab.
    private void SaveStressResult(bool passed, int seconds)
    {
        // Read again first: the quick panel may have saved settings since.
        AppSettings.Load();
        AppSettings s = AppSettings.Current;
        s.LastStressPassed = passed;
        s.LastStressMinutes = Math.Max(1, (int)Math.Round(seconds / 60.0));
        s.LastStressAt = DateTime.UtcNow;
        s.LastStressVoltageMv = null;
        s.LastStressFreqMhz = null;
        if (Gpu.Gfx() is { } g)
        {
            // Only offsets: an absolute value says little without its default.
            if (g.Valid.HasFlag(GfxFlags.Voltage) && g.Voltage.Min < 0)
                s.LastStressVoltageMv = g.VoltageValue;
            if (g.Valid.HasFlag(GfxFlags.MaxFreq) && g.MaxFreq.Min < 0)
                s.LastStressFreqMhz = g.MaxFreqValue;
        }
        AppSettings.Save();
        ShowLastStress();
    }

    private void ShowLastStress()
    {
        FillLastStress(StabilityLastText);
        FillLastStress(TestLastText);
    }

    // "Last test: passed · 10 min · −20 mV", or "No test yet".
    private static void FillLastStress(TextBlock text)
    {
        AppSettings s = AppSettings.Current;
        text.Inlines.Clear();
        ToolTipService.SetToolTip(text, null);
        if (s.LastStressPassed is not bool passed)
        {
            text.Foreground = Res("RedlineTextSecondaryBrush");
            text.Inlines.Add(new Run { Text = Loc.Get("tuning.stress_last.none") });
            return;
        }
        text.Foreground = Res("RedlineTextBrush");
        text.Inlines.Add(new Run { Text = Loc.Get("tuning.stress_last") + " " });
        text.Inlines.Add(new Run
        {
            Text = Loc.Get(passed ? "tuning.stress_last.passed" : "tuning.stress_last.failed"),
            Foreground = Res(passed ? "RedlineGoodTextBrush" : "RedlineAccentTextBrush"),
        });
        string details = "";
        if (s.LastStressMinutes is int minutes)
            details += " · " + Loc.Format("tuning.stress_last.minutes", minutes);
        if (s.LastStressVoltageMv is int mv && mv != 0)
            details += $" · {Signed(mv, true)} mV";
        if (s.LastStressFreqMhz is int mhz && mhz != 0)
            details += $" · {Signed(mhz, true)} MHz";
        if (details.Length > 0)
            text.Inlines.Add(new Run { Text = details });
        if (s.LastStressAt is DateTime at)
            ToolTipService.SetToolTip(text, at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    // −20, +100, 0: a real minus sign, and a plus on offsets.
    private static string Signed(int value, bool signed) =>
        value < 0 ? "\u2212" + (-value).ToString(CultureInfo.CurrentCulture)
        : signed && value > 0 ? "+" + value.ToString(CultureInfo.CurrentCulture)
        : value.ToString(CultureInfo.CurrentCulture);

    private void OpenTest_Click(object sender, RoutedEventArgs e) => Tabs.SelectedItem = TestTab;

    private void EditCurve_Click(object sender, RoutedEventArgs e) => Tabs.SelectedItem = FanTab;

    // Pending-changes tracking: the profile the controls describe is
    // compared with the one last loaded or applied. Next to it, the parts
    // of that state the action bar counts changes in.
    private string? _baseline;
    private string? _baselinePreset;   // preset key, null for My tuning
    private Profile? _baselineCustom;  // the manual values, whatever the mode
    private bool _baselineApplyOnStartup;
    private bool _loading;

    private string Snapshot() => JsonSerializer.Serialize(BuildProfile(), ProfileJsonContext.Default.Profile);

    private void AnyChange(object sender, object e) => UpdateDirty();

    private void UpdateDirty()
    {
        if (_loading || _baseline is null)
            return;
        bool dirty = Snapshot() != _baseline;
        ApplyButton.IsEnabled = dirty;
        DiscardButton.IsEnabled = dirty;
        ShowPending(dirty ? Math.Max(CountChanges(), 1) : 0);
    }

    private void ResetBaseline()
    {
        _baseline = Snapshot();
        _baselinePreset = SelectedPresetKey();
        _baselineCustom = BuildProfile(forceCustom: true);
        _baselineApplyOnStartup = ApplyOnStartupBox.IsChecked == true;
        ApplyButton.IsEnabled = false;
        DiscardButton.IsEnabled = false;
        ShowPending(0);
    }

    // How many groups of settings differ from the baseline: the mode, GPU
    // clock, voltage, power, memory clock, memory timing, fan curve, Zero
    // RPM, hysteresis and applying at startup. Manual values only count in
    // My tuning; a preset leaves them alone.
    private int CountChanges()
    {
        int count = 0;
        string? preset = SelectedPresetKey();
        if (preset != _baselinePreset)
            count++;
        if ((ApplyOnStartupBox.IsChecked == true) != _baselineApplyOnStartup)
            count++;
        if (preset is null && _baselineCustom is { } baseline)
        {
            TuningSection now = BuildProfile(forceCustom: true).Tuning;
            TuningSection was = baseline.Tuning;
            if (now.Gfx?.MinMhz != was.Gfx?.MinMhz || now.Gfx?.MaxMhz != was.Gfx?.MaxMhz)
                count++;
            if (now.Gfx?.VoltageMv != was.Gfx?.VoltageMv)
                count++;
            if (now.PowerLimit != was.PowerLimit)
                count++;
            if (now.Vram?.MaxMhz != was.Vram?.MaxMhz)
                count++;
            if (now.Vram?.Timing != was.Vram?.Timing)
                count++;
            if (!SameCurve(now.Fan?.Curve, was.Fan?.Curve))
                count++;
            if (now.Fan?.ZeroRpm != was.Fan?.ZeroRpm)
                count++;
            // Hysteresis comes and goes with the curve: only a change made
            // while the curve stays on counts on its own.
            if (now.Fan?.Curve is not null && was.Fan?.Curve is not null && now.Fan.Hysteresis != was.Fan.Hysteresis)
                count++;
        }
        return count;
    }

    private static bool SameCurve(List<FanPointEntry>? a, List<FanPointEntry>? b)
    {
        if (a is null || b is null)
            return a is null && b is null;
        if (a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Temp != b[i].Temp || a[i].Speed != b[i].Speed)
                return false;
        }
        return true;
    }

    private void ShowPending(int count)
    {
        PendingText.Text = count == 1 ? Loc.Get("tuning.pending.one") : Loc.Format("tuning.pending.many", count);
        PendingText.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Load()
    {
        _loading = true;
        try
        {
            LoadControls();
        }
        finally
        {
            _loading = false;
        }
        if (Gpu.IsReady)
            ResetBaseline();
        UpdateFanSummary();
        LayoutHeader();
    }

    private void LoadControls()
    {
        if (!Gpu.IsReady)
        {
            ShowStatus(InfoBarSeverity.Error, Loc.Get("common.no_gpu"), Gpu.StatusName(Gpu.InitStatus));
            IsEnabled = false;
            return;
        }

        Profile? profile = ProfileStore.Load();
        _saved = profile;

        // Presets: the header's segments are built at the end, with the mode.
        _availablePresets.Clear();
        foreach (var (preset, key, label) in Presets)
        {
            if (Gpu.IsPresetSupported(preset))
                _availablePresets.Add((preset, key, label));
        }
        Preset current = Gpu.CurrentPreset();
        int presetIndex = _availablePresets.FindIndex(p => p.Preset == current);
        if (presetIndex < 0 && profile?.Tuning.Preset is { } savedPreset)
            presetIndex = _availablePresets.FindIndex(p => p.Key == savedPreset);
        if (presetIndex < 0)
            presetIndex = 0;

        // GPU clock and voltage: each slider stands on its own.
        _gfx = Gpu.Gfx();
        GfxFlags gfxValid = _gfx?.Valid ?? 0;
        _gfxSupported = gfxValid != 0;
        GfxPanel.Visibility = _gfxSupported ? Visibility.Visible : Visibility.Collapsed;
        if (_gfx is { } g)
        {
            // Newer GPUs (RDNA 3/4) expose offsets instead of absolute
            // values: a range that goes below zero is an offset.
            var min = IntRange.From(g.MinFreq);
            var max = IntRange.From(g.MaxFreq);
            var volt = IntRange.From(g.Voltage);
            SetupSlider(MinClockSlider, gfxValid.HasFlag(GfxFlags.MinFreq), min, g.MinFreqValue,
                Loc.Get(min.Min < 0 ? "tuning.min_freq_offset" : "tuning.min_freq"), "MHz", g.MinFreqDefault, signed: min.Min < 0);
            SetupSlider(MaxClockSlider, gfxValid.HasFlag(GfxFlags.MaxFreq), max, g.MaxFreqValue,
                Loc.Get(max.Min < 0 ? "tuning.max_freq_offset" : "tuning.max_freq"), "MHz", g.MaxFreqDefault, signed: max.Min < 0);
            SetupSlider(VoltageSlider, gfxValid.HasFlag(GfxFlags.Voltage), volt, g.VoltageValue,
                Loc.Get(volt.Min < 0 ? "tuning.voltage_offset" : "tuning.voltage"), "mV", g.VoltageDefault, signed: volt.Min < 0);
        }

        // VRAM: the highest memory clock and the timing preset, each on its
        // own like the GPU sliders.
        _vram = Gpu.Vram();
        VramFlags vramValid = _vram?.Valid ?? 0;
        bool vramSupported = vramValid != 0;
        if (_vram is { } vr)
        {
            var vclock = IntRange.From(vr.MaxFreq);
            SetupSlider(VramClockSlider, vramValid.HasFlag(VramFlags.MaxFreq), vclock, vr.MaxFreqValue,
                Loc.Get(vclock.Min < 0 ? "tuning.vram.max_freq_offset" : "tuning.vram.max_freq"), "MHz",
                vr.MaxFreqDefault, signed: vclock.Min < 0);

            _vramTimings.Clear();
            VramTimingBox.Items.Clear();
            if (vramValid.HasFlag(VramFlags.Timing))
            {
                _vramTimings.AddRange(Gpu.VramTimings());
                if (!_vramTimings.Contains(vr.Timing))
                    _vramTimings.Insert(0, vr.Timing);
                foreach (var t in _vramTimings)
                    VramTimingBox.Items.Add(Loc.Get($"tuning.vram.timing.{TimingKey(t)}"));
                VramTimingBox.SelectedIndex = _vramTimings.IndexOf(vr.Timing);
            }
            VramTimingBox.Visibility = _vramTimings.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        // Clock and timing side by side; either one alone takes the width.
        bool vramClockShown = VramClockRow.Visibility == Visibility.Visible;
        bool vramTimingShown = VramTimingBox.Visibility == Visibility.Visible;
        Grid.SetColumnSpan(VramClockRow, vramTimingShown ? 1 : 2);
        Grid.SetColumn(VramTimingBox, vramClockShown ? 1 : 0);
        Grid.SetColumnSpan(VramTimingBox, vramClockShown ? 1 : 2);

        // Power
        var powerRange = Gpu.PowerLimitRange();
        var power = Gpu.PowerLimit();
        _powerSupported = powerRange is not null && power is not null;
        PowerRow.Visibility = _powerSupported ? Visibility.Visible : Visibility.Collapsed;
        if (_powerSupported)
            SetupSlider(PowerSlider, true, powerRange!.Value, power!.Value, Loc.Get("tuning.power_limit"), "%", 0, signed: true);

        // What this GPU can't change isn't shown: the section goes, and the
        // whole card when nothing in it is left.
        bool gpuSection = _gfxSupported || _powerSupported;
        GpuSection.Visibility = gpuSection ? Visibility.Visible : Visibility.Collapsed;
        VramSection.Visibility = vramSupported ? Visibility.Visible : Visibility.Collapsed;
        MemoryDivider.Visibility = gpuSection && vramSupported ? Visibility.Visible : Visibility.Collapsed;
        TuningCard.Visibility = gpuSection || vramSupported ? Visibility.Visible : Visibility.Collapsed;

        // Fans
        var fanRanges = Gpu.FanRanges();
        var curve = Gpu.FanCurve();
        _fanSupported = fanRanges is not null && curve is { Count: > 0 };
        FanPanel.Visibility = _fanSupported ? Visibility.Visible : Visibility.Collapsed;
        FanCard.Visibility = _fanSupported ? Visibility.Visible : Visibility.Collapsed;
        FanSummaryCard.Visibility = _fanSupported ? Visibility.Visible : Visibility.Collapsed;
        // Nothing to set on the fan: no tab for it either.
        FanTab.Visibility = _fanSupported ? Visibility.Visible : Visibility.Collapsed;
        // While the service holds the fan (hysteresis), the driver's curve
        // has a floor in it: show the user's own curve from the profile.
        if (profile?.Tuning.Fan?.Curve is { } savedCurve && curve is not null && savedCurve.Count == curve.Count)
            curve = savedCurve.Select(p => new FanCurvePoint(p.Temp, p.Speed)).ToList();
        if (_fanSupported)
            BuildFanCurve(fanRanges!.Value.Temp, fanRanges.Value.Speed, curve!);
        bool? zeroRpm = Gpu.ZeroRpm();
        _zeroRpmSupported = zeroRpm is not null;
        ZeroRpmSwitch.Visibility = _zeroRpmSupported ? Visibility.Visible : Visibility.Collapsed;
        ZeroRpmSwitch.IsOn = zeroRpm ?? false;
        // Fans stay on the driver's automatic control unless the user
        // explicitly asks for a custom curve.
        FanCurveSwitch.IsOn = profile?.Tuning.Fan?.Curve is { Count: > 0 };
        int? hysteresis = profile?.Tuning.Fan?.Hysteresis;
        FanHysteresisSwitch.IsOn = hysteresis is > 0;
        FanHysteresisSlider.Value = Math.Clamp(hysteresis ?? 5, (int)FanHysteresisSlider.Minimum, (int)FanHysteresisSlider.Maximum);
        UpdateFanCurveArea();
        UpdateFanHysteresis();

        // Mode: the saved profile wins, then whatever the driver reports
        // (after a reset that is the Default preset, as on the dashboard).
        bool presetMode = profile is not null
            ? profile.Tuning.Preset is not null
            : current != Preset.None;
        if (_availablePresets.Count == 0)
            presetMode = false;
        BuildModeBar(presetMode ? presetIndex : -1);
        UpdateMode();

        ApplyOnStartupBox.IsChecked = profile?.ApplyOnStartup ?? true;
    }

    // The mode in the header: a segment per preset, then My tuning.
    // selected is an index in _availablePresets, or -1 for My tuning.
    private void BuildModeBar(int selected)
    {
        ModePanel.Children.Clear();
        _presetButtons.Clear();
        foreach (var (_, _, label) in _availablePresets)
            _presetButtons.Add(AddModeButton(label));
        RadioButton custom = AddModeButton(Loc.Get("tuning.mode.custom"));
        // Checked once all of them are in the group.
        if (selected >= 0 && selected < _presetButtons.Count)
            _presetButtons[selected].IsChecked = true;
        else
            custom.IsChecked = true;
    }

    private RadioButton AddModeButton(string label)
    {
        var button = new RadioButton
        {
            Content = label,
            GroupName = "TuningMode",
            Style = (Style)Application.Current.Resources["SegmentButtonStyle"],
        };
        button.Checked += ModeButton_Checked;
        ModePanel.Children.Add(button);
        return button;
    }

    // Index in _availablePresets of the picked preset, or -1 for My tuning.
    private int SelectedPresetIndex()
    {
        for (int i = 0; i < _presetButtons.Count; i++)
        {
            if (_presetButtons[i].IsChecked == true)
                return i;
        }
        return -1;
    }

    private string? SelectedPresetKey()
    {
        int index = SelectedPresetIndex();
        return index >= 0 ? _availablePresets[index].Key : null;
    }

    private void ModeButton_Checked(object sender, RoutedEventArgs e)
    {
        UpdateMode();
        UpdateDirty();
    }

    // The mode sits right of the title, or under it when there is no room.
    private void HeaderGrid_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutHeader();

    private void LayoutHeader()
    {
        if (HeaderGrid.ActualWidth <= 0)
            return;
        ModePanel.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        double modeWidth = ModePanel.DesiredSize.Width + 10; // the bar's padding and border
        bool narrow = HeaderGrid.ActualWidth < modeWidth + 16 + 340;
        Grid.SetRow(ModeBar, narrow ? 1 : 0);
        Grid.SetColumn(ModeBar, narrow ? 0 : 1);
        ModeBar.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        ModeBar.Margin = narrow ? new Thickness(0, 14, 0, 0) : new Thickness(16, 0, 0, 0);
    }

    // Two columns on the Performance tab, one under the other when narrow.
    private void PerformanceGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 720;
        PerformanceSideColumn.Width = narrow ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
        PerformanceGrid.ColumnSpacing = narrow ? 0 : 16;
        PerformanceGrid.RowSpacing = narrow ? 16 : 0;
        Grid.SetColumn(SideColumn, narrow ? 0 : 1);
        Grid.SetRow(SideColumn, narrow ? 1 : 0);
    }

    // Each slider has a label and a caption (range and factory default) on
    // its row, and a number box for exact values (undervolting in 5 mV
    // steps by dragging is no fun). The slider and the box are kept in sync.
    private FrameworkElement RowFor(Slider slider) =>
        slider == MinClockSlider ? MinClockRow
        : slider == MaxClockSlider ? MaxClockRow
        : slider == VoltageSlider ? VoltageRow
        : slider == VramClockSlider ? VramClockRow
        : PowerRow;

    private NumberBox BoxFor(Slider slider) =>
        slider == MinClockSlider ? MinClockBox
        : slider == MaxClockSlider ? MaxClockBox
        : slider == VoltageSlider ? VoltageBox
        : slider == VramClockSlider ? VramClockBox
        : PowerBox;

    private (TextBlock Label, TextBlock Caption) TextFor(Slider slider) =>
        slider == MinClockSlider ? (MinClockLabel, MinClockCaption)
        : slider == MaxClockSlider ? (MaxClockLabel, MaxClockCaption)
        : slider == VoltageSlider ? (VoltageLabel, VoltageCaption)
        : slider == VramClockSlider ? (VramClockLabel, VramClockCaption)
        : (PowerLabel, PowerCaption);

    private bool _syncing;

    private void SetupSlider(Slider slider, bool available, IntRange range, int value, string label, string unit,
                             int defaultValue, bool signed = false)
    {
        // Rows start collapsed and only show once set up, so a control the
        // driver does not offer (minimum clock on RDNA 4) never shows empty.
        RowFor(slider).Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        if (!available)
            return;
        NumberBox box = BoxFor(slider);
        slider.ValueChanged -= Slider_ValueChanged;
        box.ValueChanged -= Box_ValueChanged;
        slider.Minimum = range.Min;
        slider.Maximum = range.Max;
        slider.StepFrequency = range.Step;
        slider.SmallChange = range.Step;
        slider.Value = Math.Clamp(value, range.Min, range.Max);
        box.Minimum = range.Min;
        box.Maximum = range.Max;
        box.SmallChange = range.Step;
        box.LargeChange = range.Step * 10;
        box.Value = slider.Value;
        box.Tag = slider;
        AutomationProperties.SetName(box, label);
        AutomationProperties.SetName(slider, label);
        slider.ValueChanged += Slider_ValueChanged;
        box.ValueChanged += Box_ValueChanged;

        // The value itself is in the number box; the row names it and says
        // how far it goes, plus the factory default when the driver has one.
        var (labelText, captionText) = TextFor(slider);
        labelText.Text = label;
        string caption = Loc.Format("tuning.range", Signed(range.Min, signed), Signed(range.Max, signed), unit);
        if (defaultValue != 0)
            caption += " · " + Loc.Format("tuning.default_value", defaultValue, unit);
        captionText.Text = caption;
    }

    private void Box_ValueChanged(NumberBox box, NumberBoxValueChangedEventArgs e)
    {
        if (_syncing || box.Tag is not Slider slider || double.IsNaN(box.Value))
            return;
        _syncing = true;
        slider.Value = Math.Clamp(Math.Round(box.Value), slider.Minimum, slider.Maximum);
        box.Value = slider.Value; // snap typed values to the slider's range and step
        _syncing = false;
    }

    private void Slider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (sender is Slider slider)
        {
            if (!_syncing)
            {
                _syncing = true;
                BoxFor(slider).Value = slider.Value;
                _syncing = false;
            }
        }
        UpdateDirty();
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

            var label = new TextBlock { Text = Loc.Format("tuning.fan_point", i + 1), VerticalAlignment = VerticalAlignment.Center };
            var tempBox = new NumberBox
            {
                Header = i == 0 ? Loc.Get("tuning.fan_temp") : null,
                Minimum = temp.Min, Maximum = temp.Max, SmallChange = temp.Step,
                Value = curve[i].TempC,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            };
            var speedBox = new NumberBox
            {
                Header = i == 0 ? Loc.Get("tuning.fan_speed") : null,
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
            int index = i;
            tempBox.ValueChanged += (_, _) => FanBoxChanged(index);
            speedBox.ValueChanged += (_, _) => FanBoxChanged(index);
            _fanRows.Add((tempBox, speedBox));
        }

        FanGraph.PointChanged -= FanGraph_PointChanged;
        FanGraph.SetCurve(curve.Select(p => (p.TempC, p.SpeedPct)), temp, speed);
        FanGraph.PointChanged += FanGraph_PointChanged;
        FanPreview.SetCurve(curve.Select(p => (p.TempC, p.SpeedPct)), temp, speed);
    }

    // The Performance tab's preview follows the editor.
    private void SyncFanPreview()
    {
        var points = FanGraph.Points;
        for (int i = 0; i < points.Count; i++)
            FanPreview.UpdatePoint(i, points[i].Temp, points[i].Speed);
    }

    private void Metrics_Updated() => UpdateLiveTemperature();

    // The driver's fan curve follows the hotspot; the edge temperature
    // stands in on GPUs that don't report one.
    private static (double? Temp, bool Hotspot) LiveTemperature()
    {
        if (MetricsHistory.Latest is not { } m)
            return (null, false);
        if (m.Valid.HasFlag(MetricFlags.Hotspot))
            return (m.HotspotC, true);
        if (m.Valid.HasFlag(MetricFlags.Temp))
            return (m.TempC, false);
        return (null, false);
    }

    private void UpdateLiveTemperature()
    {
        double? temp = LiveTemperature().Temp;
        FanGraph.LiveTemperature = temp;
        FanPreview.LiveTemperature = temp;
        UpdateFanSummary();
    }

    // "Hotspot now 78 °C · Zero RPM on · Hysteresis 5 °C" under the preview.
    private void UpdateFanSummary()
    {
        // Slider values in XAML can raise this before the rest exists.
        if (FanSummaryText is null || ZeroRpmSwitch is null || FanCurveSwitch is null
            || FanHysteresisSwitch is null || FanHysteresisSlider is null)
            return;
        FanSummaryText.Inlines.Clear();
        var (temp, hotspot) = LiveTemperature();
        string rest = "";
        if (temp is double t)
        {
            FanSummaryText.Inlines.Add(new Run
            {
                Text = Loc.Get(hotspot ? "tuning.fan_summary.hotspot" : "tuning.fan_summary.temp") + " ",
            });
            FanSummaryText.Inlines.Add(new Run
            {
                Text = $"{t.ToString("0", CultureInfo.CurrentCulture)} °C",
                Foreground = Res("RedlineInfoTextBrush"),
            });
            rest = " · ";
        }
        if (_zeroRpmSupported)
        {
            rest += Loc.Get(ZeroRpmSwitch.IsOn ? "tuning.fan_summary.zero_rpm_on" : "tuning.fan_summary.zero_rpm_off") + " · ";
        }
        // Hysteresis only runs with a custom curve (BuildProfile).
        rest += FanCurveSwitch.IsOn && FanHysteresisSwitch.IsOn
            ? Loc.Format("tuning.fan_summary.hysteresis", (int)FanHysteresisSlider.Value)
            : Loc.Get("tuning.fan_summary.hysteresis_off");
        FanSummaryText.Inlines.Add(new Run { Text = rest });
    }

    // The graph and the number boxes edit the same points.
    private bool _fanSyncing;

    private void FanBoxChanged(int index)
    {
        if (!_fanSyncing)
        {
            var (t, s) = _fanRows[index];
            if (!double.IsNaN(t.Value) && !double.IsNaN(s.Value))
                FanGraph.UpdatePoint(index, (int)t.Value, (int)s.Value);
        }
        SyncFanPreview();
        UpdateDirty();
    }

    private void FanGraph_PointChanged(object? sender, int index)
    {
        var (temp, speed) = FanGraph.Points[index];
        _fanSyncing = true;
        _fanRows[index].Temp.Value = temp;
        _fanRows[index].Speed.Value = speed;
        _fanSyncing = false;
        SyncFanPreview();
        UpdateDirty();
    }

    private void ZeroRpm_Toggled(object sender, RoutedEventArgs e)
    {
        UpdateFanSummary();
        UpdateDirty();
    }

    private void FanCurveSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        UpdateFanCurveArea();
        UpdateFanSummary();
        UpdateDirty();
    }

    private void FanHysteresis_Changed(object sender, object e)
    {
        UpdateFanHysteresis();
        UpdateFanSummary();
        UpdateDirty();
    }

    private void UpdateFanHysteresis()
    {
        // The slider's Value in XAML can raise this before the rest exists.
        if (FanHysteresisRow is null || FanHysteresisValue is null)
            return;
        FanHysteresisRow.Opacity = FanHysteresisSwitch.IsOn ? 1.0 : 0.4;
        FanHysteresisRow.IsHitTestVisible = FanHysteresisSwitch.IsOn;
        FanHysteresisValue.Text = $"{(int)FanHysteresisSlider.Value} °C";
    }

    private void UpdateFanCurveArea()
    {
        FanCurveArea.Opacity = FanCurveSwitch.IsOn ? 1.0 : 0.4;
        FanCurveArea.IsHitTestVisible = FanCurveSwitch.IsOn;
    }

    private void UpdateMode()
    {
        bool preset = SelectedPresetIndex() >= 0;
        PresetHint.Visibility = preset ? Visibility.Visible : Visibility.Collapsed;
        CustomPanel.Opacity = preset ? 0.4 : 1.0;
        CustomPanel.IsHitTestVisible = !preset;
        // The fan curve is manual tuning too, on its own tab.
        FanCard.Opacity = preset ? 0.4 : 1.0;
        FanCard.IsHitTestVisible = !preset;
        FanPresetHint.Visibility = preset ? Visibility.Visible : Visibility.Collapsed;
        FanPreviewWell.Opacity = preset ? 0.4 : 1.0;
    }

    // Performance, Fan and Test: one card group shown at a time.
    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        // The first item's IsSelected in XAML can raise this before the pages exist.
        if (PerformancePage is null || FanPage is null || TestPage is null)
            return;
        var selected = sender.SelectedItem;
        PerformancePage.Visibility = selected == PerformanceTab ? Visibility.Visible : Visibility.Collapsed;
        FanPage.Visibility = selected == FanTab ? Visibility.Visible : Visibility.Collapsed;
        TestPage.Visibility = selected == TestTab ? Visibility.Visible : Visibility.Collapsed;
    }

    // forceCustom builds the manual values even while a preset is picked
    // (for counting changes).
    private Profile BuildProfile(bool forceCustom = false)
    {
        var profile = new Profile { Gpu = Gpu.Index, ApplyOnStartup = ApplyOnStartupBox.IsChecked == true };
        int presetIndex = SelectedPresetIndex();
        if (!forceCustom && presetIndex >= 0)
        {
            profile.Tuning.Preset = _availablePresets[presetIndex].Key;
            return profile;
        }

        // Only values that differ from stock are saved, so the service never
        // fights the driver over settings the user did not change.
        if (_gfx is { } g && g.Valid != 0)
        {
            // Offsets are stock at 0. Absolute values are stock at the driver
            // default when it reports one; otherwise keep a value only if the
            // user moved it or the saved profile already had it.
            int? Changed(GfxFlags flag, Slider slider, RedlineNative.Range range, int defaultValue, int loadedValue,
                         int? savedValue)
            {
                if (!g.Valid.HasFlag(flag))
                    return null;
                int v = (int)slider.Value;
                if (range.Min < 0)
                    return v != 0 ? v : null;
                if (defaultValue != 0)
                    return v != defaultValue ? v : null;
                return v != loadedValue || savedValue is not null ? v : null;
            }
            var gfx = new GfxSection
            {
                MinMhz = Changed(GfxFlags.MinFreq, MinClockSlider, g.MinFreq, g.MinFreqDefault, g.MinFreqValue, _saved?.Tuning.Gfx?.MinMhz),
                MaxMhz = Changed(GfxFlags.MaxFreq, MaxClockSlider, g.MaxFreq, g.MaxFreqDefault, g.MaxFreqValue, _saved?.Tuning.Gfx?.MaxMhz),
                VoltageMv = Changed(GfxFlags.Voltage, VoltageSlider, g.Voltage, g.VoltageDefault, g.VoltageValue, _saved?.Tuning.Gfx?.VoltageMv),
            };
            if (gfx.MinMhz is not null || gfx.MaxMhz is not null || gfx.VoltageMv is not null)
                profile.Tuning.Gfx = gfx;
        }
        if (_vram is { } v && v.Valid != 0)
        {
            int? clock = null;
            if (v.Valid.HasFlag(VramFlags.MaxFreq))
            {
                // Same rule as the GPU clock: stock is 0 for an offset, the
                // driver default when known, otherwise what was loaded.
                int value = (int)VramClockSlider.Value;
                bool changed = v.MaxFreq.Min < 0 ? value != 0
                    : v.MaxFreqDefault != 0 ? value != v.MaxFreqDefault
                    : value != v.MaxFreqValue || _saved?.Tuning.Vram?.MaxMhz is not null;
                clock = changed ? value : null;
            }
            string? timing = null;
            if (VramTimingBox.Visibility == Visibility.Visible && VramTimingBox.SelectedIndex >= 0)
            {
                // ADLX has no "default timing" to compare with, and the stock
                // one is not always Default (it can be Automatic), so the
                // timing is kept when the user changed it or the saved
                // profile already had one, like an absolute clock without a
                // known default.
                var t = _vramTimings[VramTimingBox.SelectedIndex];
                if (t != v.Timing || _saved?.Tuning.Vram?.Timing is not null)
                    timing = TimingKey(t);
            }
            if (clock is not null || timing is not null)
                profile.Tuning.Vram = new VramSection { MaxMhz = clock, Timing = timing };
        }
        if (_powerSupported && (int)PowerSlider.Value != 0)
            profile.Tuning.PowerLimit = (int)PowerSlider.Value;

        bool customCurve = _fanSupported && FanCurveSwitch.IsOn;
        bool zeroRpmOff = _zeroRpmSupported && !ZeroRpmSwitch.IsOn;
        if (customCurve || zeroRpmOff)
        {
            profile.Tuning.Fan = new FanSection
            {
                ZeroRpm = zeroRpmOff ? false : null,
                Curve = customCurve
                    ? _fanRows.Select(r => new FanPointEntry { Temp = (int)r.Temp.Value, Speed = (int)r.Speed.Value }).ToList()
                    : null,
                Hysteresis = customCurve && FanHysteresisSwitch.IsOn ? (int)FanHysteresisSlider.Value : null,
            };
        }
        return profile;
    }

    // Names shared with profile.json and the string keys.
    private static string TimingKey(VramTiming t) => t switch
    {
        VramTiming.Fast => "fast",
        VramTiming.Fast2 => "fast_2",
        VramTiming.Automatic => "automatic",
        VramTiming.Level1 => "level_1",
        VramTiming.Level2 => "level_2",
        _ => "default",
    };

    private string? Validate()
    {
        if (_gfx is { } g && g.Valid.HasFlag(GfxFlags.MinFreq | GfxFlags.MaxFreq)
            && g.MinFreq.Min >= 0 && g.MaxFreq.Min >= 0 && MinClockSlider.Value > MaxClockSlider.Value)
            return Loc.Get("tuning.validate.min_max");
        for (int i = 1; FanCurveSwitch.IsOn && i < _fanRows.Count; i++)
        {
            if (_fanRows[i].Temp.Value <= _fanRows[i - 1].Temp.Value)
                return Loc.Get("tuning.validate.fan_temp");
            if (_fanRows[i].Speed.Value < _fanRows[i - 1].Speed.Value)
                return Loc.Get("tuning.validate.fan_speed");
        }
        return null;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Validate() is { } problem)
        {
            ShowStatus(InfoBarSeverity.Warning, Loc.Get("tuning.check_settings"), problem);
            return;
        }
        try
        {
            Profile built = BuildProfile();
            ProfileStore.Save(built);
            _saved = built;
            Log.Info($"tuning: applying {File.ReadAllText(ProfileStore.ProfilePath).ReplaceLineEndings(" ")}");
            Gpu.ApplyProfile(ProfileStore.ProfilePath);
            ResetBaseline();
            ShowStatus(InfoBarSeverity.Success, Loc.Get("tuning.applied"), "");
        }
        catch (RedlineException ex)
        {
            ShowStatus(InfoBarSeverity.Error, Loc.Get("tuning.apply_failed"), ex.Message);
        }
        catch (IOException ex)
        {
            ShowStatus(InfoBarSeverity.Error, Loc.Get("tuning.save_failed"), ex.Message);
        }
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        StatusBar.IsOpen = false;
        Load();
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        var dialog = Theme.Dialog(XamlRoot);
        dialog.Title = Loc.Get("tuning.reset.title");
        dialog.Content = Loc.Get("tuning.reset.message");
        dialog.PrimaryButtonText = Loc.Get("tuning.reset.confirm");
        dialog.CloseButtonText = Loc.Get("common.cancel");
        dialog.DefaultButton = ContentDialogButton.Close;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        try
        {
            Gpu.ResetTuning();
            ProfileStore.Delete();
            Load();
            ShowStatus(InfoBarSeverity.Success, Loc.Get("tuning.reset.done"), "");
        }
        catch (Exception ex) when (ex is RedlineException or IOException)
        {
            ShowStatus(InfoBarSeverity.Error, Loc.Get("tuning.reset.failed"), ex.Message);
        }
    }

    private void ShowStatus(InfoBarSeverity severity, string title, string message)
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
        if (severity == InfoBarSeverity.Success)
            StatusBarAutoClose(StatusBar);
    }

    // Success needs no action from the user, so it goes away on its own.
    private static async void StatusBarAutoClose(InfoBar bar)
    {
        string? title = bar.Title;
        await Task.Delay(4000);
        if (bar.IsOpen && bar.Title == title && bar.Severity == InfoBarSeverity.Success)
            bar.IsOpen = false;
    }
}
