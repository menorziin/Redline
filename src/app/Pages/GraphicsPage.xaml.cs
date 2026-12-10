using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Redline.Services;
using static Redline.Native.RedlineNative;

namespace Redline.Pages;

public sealed partial class GraphicsPage : Page
{
    // Frame rates are typed in a number box, like Adrenalin does;
    // percentages use a slider.
    private sealed record ParamInfo(Param Param, string Label, string Unit)
    {
        public bool Numeric => Unit == "FPS";
    }

    private sealed record FeatureInfo(Feature Feature, string Title, string Description, params ParamInfo[] Params);

    private sealed record SectionInfo(string Title, string? Description, params FeatureInfo[] Features);

    private static readonly SectionInfo[] Layout =
    [
        new("AMD FSR (machine learning)",
            "Upgrades games that ship FSR 3.1 or newer on DirectX 12. FSR must also be turned on in the game's own settings.",
            new FeatureInfo(Feature.FsrMlUpscaling, "FSR 4 upscaling",
                "Replaces the game's FSR 3.1 upscaling with the ML-based model."),
            new FeatureInfo(Feature.FsrMlFrameGen, "ML frame generation",
                "Replaces FSR 3.1.4+ frame generation with the ML-based version (2x). Windows 11 and RX 9000 only.")),

        new("Latency and frame rate", null,
            new FeatureInfo(Feature.AntiLag, "Radeon Anti-Lag",
                "Reduces input lag in games limited by the GPU."),
            new FeatureInfo(Feature.Chill, "Radeon Chill",
                "Lowers the frame rate when there is little movement, to save power and heat.",
                new ParamInfo(Param.ChillMinFps, "Minimum FPS", "FPS"),
                new ParamInfo(Param.ChillMaxFps, "Maximum FPS", "FPS")),
            new FeatureInfo(Feature.Boost, "Radeon Boost",
                "Lowers the resolution during fast motion for a higher frame rate.",
                new ParamInfo(Param.BoostMinRes, "Minimum resolution", "%")),
            new FeatureInfo(Feature.Frtc, "Frame Rate Target Control",
                "Caps the frame rate in full-screen games.",
                new ParamInfo(Param.FrtcFps, "Target", "FPS")),
            new FeatureInfo(Feature.EnhancedSync, "Enhanced Sync",
                "Reduces tearing with less input lag than V-Sync."),
            new FeatureInfo(Feature.Afmf, "AMD Fluid Motion Frames",
                "Driver-level frame generation for DirectX 11 and 12 games. It may not activate without AMD Software running.")),

        new("Image quality", null,
            new FeatureInfo(Feature.ImageSharpening, "Radeon Image Sharpening",
                "Sharpens the image in games.",
                new ParamInfo(Param.Sharpness, "Sharpness", "%")),
            new FeatureInfo(Feature.Rsr, "Radeon Super Resolution",
                "Upscales games that run below native resolution in exclusive full screen.",
                new ParamInfo(Param.RsrSharpness, "Sharpness", "%"))),
    ];

    private sealed class Row
    {
        public required FeatureInfo Info;
        public required ToggleSwitch Toggle;
        public required TextBlock Status;
        public required StackPanel ParamPanel;
        public readonly List<(ParamInfo Info, Slider Slider)> Sliders = [];
        public readonly List<(ParamInfo Info, NumberBox Box)> Boxes = [];
    }

    private readonly List<Row> _rows = [];
    private readonly DispatcherQueueTimer _paramTimer;
    private readonly HashSet<Slider> _dirtySliders = [];
    private bool _updating;

    public GraphicsPage()
    {
        InitializeComponent();
        _paramTimer = DispatcherQueue.CreateTimer();
        _paramTimer.Interval = TimeSpan.FromMilliseconds(400);
        _paramTimer.IsRepeating = false;
        _paramTimer.Tick += (_, _) => CommitParams();
        Build();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (!Gpu.IsReady)
        {
            ShowStatus(InfoBarSeverity.Error, "No supported AMD GPU found", Gpu.StatusName(Gpu.InitStatus));
            Sections.IsHitTestVisible = false;
            Sections.Opacity = 0.4;
            return;
        }
        RefreshAll();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (_paramTimer.IsRunning)
        {
            _paramTimer.Stop();
            CommitParams();
        }
    }

    private void Build()
    {
        foreach (var section in Layout)
        {
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(new TextBlock
            {
                Text = section.Title,
                Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            });
            if (section.Description is { } desc)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = desc,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 4),
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                });
            }
            foreach (var feature in section.Features)
                panel.Children.Add(BuildRow(feature));
            Sections.Children.Add(panel);
        }
    }

    private Border BuildRow(FeatureInfo info)
    {
        var title = new TextBlock
        {
            Text = info.Title,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        };
        var description = new TextBlock
        {
            Text = info.Description,
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        var status = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCautionBrush"],
            Visibility = Visibility.Collapsed,
        };
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(description);
        text.Children.Add(status);

        var toggle = new ToggleSwitch
        {
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(toggle, info.Title);

        var header = new Grid { ColumnSpacing = 16 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(toggle, 1);
        header.Children.Add(text);
        header.Children.Add(toggle);

        var paramPanel = new StackPanel { Spacing = 4, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        var row = new Row { Info = info, Toggle = toggle, Status = status, ParamPanel = paramPanel };
        var boxRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var p in info.Params)
        {
            if (p.Numeric)
            {
                var box = new NumberBox
                {
                    Header = $"{p.Label} ({p.Unit})",
                    Tag = p,
                    MinWidth = 160,
                    SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
                    ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
                };
                box.ValueChanged += NumberBox_ValueChanged;
                boxRow.Children.Add(box);
                row.Boxes.Add((p, box));
            }
            else
            {
                var slider = new Slider { Header = p.Label, Tag = p };
                slider.ValueChanged += Slider_ValueChanged;
                paramPanel.Children.Add(slider);
                row.Sliders.Add((p, slider));
            }
        }
        if (boxRow.Children.Count > 0)
            paramPanel.Children.Insert(0, boxRow);

        toggle.Toggled += (_, _) => OnToggled(row);
        _rows.Add(row);

        var content = new StackPanel();
        content.Children.Add(header);
        content.Children.Add(paramPanel);
        return new Border
        {
            Style = (Style)Application.Current.Resources["CardBorderStyle"],
            Child = content,
        };
    }

    private void RefreshAll()
    {
        _updating = true;
        try
        {
            foreach (var row in _rows)
                RefreshRow(row);
        }
        finally
        {
            _updating = false;
        }
    }

    private static void RefreshRow(Row row)
    {
        FeatureState state = Gpu.GetFeature(row.Info.Feature);
        row.Toggle.IsEnabled = state.Supported;
        row.Toggle.IsOn = state.Enabled;

        string? problem = state.Status switch
        {
            RL_OK when !state.Supported => "Not supported on this GPU or driver.",
            RL_OK => null,
            RL_E_NOT_SUPPORTED => "Not supported on this GPU or driver.",
            _ => $"Unavailable: the driver returned {Gpu.StatusName(state.Status)}.",
        };
        row.Status.Text = problem ?? "";
        row.Status.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;

        bool showParams = state.Supported && state.Enabled && (row.Sliders.Count > 0 || row.Boxes.Count > 0);
        row.ParamPanel.Visibility = showParams ? Visibility.Visible : Visibility.Collapsed;
        if (!showParams)
            return;
        foreach (var (info, slider) in row.Sliders)
        {
            if (Gpu.GetParam(info.Param) is not { } p || !p.Range.IsValid)
            {
                slider.IsEnabled = false;
                continue;
            }
            slider.IsEnabled = true;
            slider.Minimum = p.Range.Min;
            slider.Maximum = p.Range.Max;
            slider.StepFrequency = p.Range.Step;
            slider.Value = Math.Clamp(p.Value, p.Range.Min, p.Range.Max);
            slider.Header = $"{info.Label}: {(int)slider.Value} {info.Unit}";
        }
        foreach (var (info, box) in row.Boxes)
        {
            if (Gpu.GetParam(info.Param) is not { } p || !p.Range.IsValid)
            {
                box.IsEnabled = false;
                continue;
            }
            box.IsEnabled = true;
            box.Minimum = p.Range.Min;
            box.Maximum = p.Range.Max;
            box.SmallChange = p.Range.Step;
            box.LargeChange = 10 * p.Range.Step;
            box.Value = Math.Clamp(p.Value, p.Range.Min, p.Range.Max);
            box.Description = $"{p.Range.Min} to {p.Range.Max}";
        }
    }

    // A number box commits when the user presses Enter, leaves the box or
    // uses the spin buttons, so it is applied right away.
    private void NumberBox_ValueChanged(NumberBox box, NumberBoxValueChangedEventArgs e)
    {
        if (_updating || box.Tag is not ParamInfo info || double.IsNaN(box.Value))
            return;
        try
        {
            Gpu.SetParam(info.Param, (int)Math.Round(box.Value));
            StatusBar.IsOpen = false;
        }
        catch (RedlineException ex)
        {
            ShowStatus(InfoBarSeverity.Error, $"Could not change {info.Label}", ex.Message);
        }
    }

    private void OnToggled(Row row)
    {
        if (_updating)
            return;
        try
        {
            Gpu.SetFeature(row.Info.Feature, row.Toggle.IsOn);
            StatusBar.IsOpen = false;
        }
        catch (RedlineException ex)
        {
            ShowStatus(InfoBarSeverity.Error, $"Could not change {row.Info.Title}", ex.Message);
        }
        // Some features turn others off (Chill, Boost and Anti-Lag do not
        // mix), so reread everything from the driver.
        RefreshAll();
    }

    private void Slider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (sender is not Slider slider)
            return;
        if (slider.Tag is ParamInfo info)
            slider.Header = $"{info.Label}: {(int)slider.Value} {info.Unit}";
        if (_updating)
            return;
        _dirtySliders.Add(slider);
        _paramTimer.Stop();
        _paramTimer.Start();
    }

    private void CommitParams()
    {
        foreach (var slider in _dirtySliders)
        {
            if (slider.Tag is not ParamInfo info)
                continue;
            try
            {
                Gpu.SetParam(info.Param, (int)slider.Value);
            }
            catch (RedlineException ex)
            {
                ShowStatus(InfoBarSeverity.Error, $"Could not change {info.Label}", ex.Message);
            }
        }
        _dirtySliders.Clear();
    }

    private void ShowStatus(InfoBarSeverity severity, string title, string message)
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }
}
