using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Redline.Localization;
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

    private static ParamInfo P(Param param, string key, string unit) => new(param, Loc.Get(key), unit);

    private static FeatureInfo F(Feature feature, string key, params ParamInfo[] ps) =>
        new(feature, Loc.Get($"graphics.{key}"), Loc.Get($"graphics.{key}.desc"), ps);

    private static readonly SectionInfo[] Layout =
    [
        new(Loc.Get("graphics.section.fsr"), null,
            F(Feature.FsrMlUpscaling, "fsr_upscaling"),
            F(Feature.FsrMlFrameGen, "fsr_framegen")),

        new(Loc.Get("graphics.section.latency"), null,
            F(Feature.AntiLag, "anti_lag"),
            F(Feature.Chill, "chill",
                P(Param.ChillMinFps, "graphics.param.min_fps", "FPS"),
                P(Param.ChillMaxFps, "graphics.param.max_fps", "FPS")),
            F(Feature.Boost, "boost",
                P(Param.BoostMinRes, "graphics.param.min_res", "%")),
            F(Feature.Frtc, "frtc",
                P(Param.FrtcFps, "graphics.param.target", "FPS")),
            F(Feature.EnhancedSync, "enhanced_sync"),
            F(Feature.Afmf, "afmf")),

        new(Loc.Get("graphics.section.image"), null,
            F(Feature.ImageSharpening, "sharpening",
                P(Param.Sharpness, "graphics.param.sharpness", "%")),
            F(Feature.Rsr, "rsr",
                P(Param.RsrSharpness, "graphics.param.sharpness", "%"))),
    ];

    private sealed class Row
    {
        public required FeatureInfo Info;
        public required ToggleSwitch Toggle;
        public required TextBlock Status;
        public required StackPanel ParamPanel;
        public Border? Card;
        public readonly List<(ParamInfo Info, Slider Slider)> Sliders = [];
        public readonly List<(ParamInfo Info, NumberBox Box)> Boxes = [];
    }

    private readonly List<Row> _rows = [];
    private readonly DispatcherQueueTimer _paramTimer;
    private readonly HashSet<FrameworkElement> _dirtyParams = [];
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
            ShowStatus(InfoBarSeverity.Error, Loc.Get("common.no_gpu"), Gpu.StatusName(Gpu.InitStatus));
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
                    Margin = new Thickness(0, 0, 0, 4),
                    Style = (Style)Application.Current.Resources["SecondaryBodyStyle"],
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
            Style = (Style)Application.Current.Resources["SecondaryCaptionStyle"],
        };
        var status = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CautionCaptionStyle"],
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
        row.Card = new Border
        {
            Style = (Style)Application.Current.Resources["CardBorderStyle"],
            Child = content,
        };
        return row.Card;
    }

    private void RefreshAll()
    {
        _updating = true;
        try
        {
            foreach (var row in _rows)
                RefreshRow(row);
            // A section whose cards are all hidden goes away with its title.
            foreach (var section in Sections.Children.OfType<StackPanel>())
            {
                bool any = section.Children.OfType<Border>().Any(c => c.Visibility == Visibility.Visible);
                section.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            }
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
            RL_OK when !state.Supported => Loc.Get("graphics.not_supported"),
            RL_OK => null,
            RL_E_NOT_SUPPORTED => Loc.Get("graphics.not_supported"),
            _ => Loc.Format("graphics.unavailable", Gpu.StatusName(state.Status)),
        };
        row.Status.Text = problem ?? "";
        row.Status.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        // What this GPU or driver doesn't have isn't shown at all; a driver
        // error still is.
        bool hidden = !state.Supported && state.Status is RL_OK or RL_E_NOT_SUPPORTED;
        if (row.Card is not null)
            row.Card.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;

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
            box.Description = Loc.Format("graphics.range", p.Range.Min, p.Range.Max);
        }
    }

    // Holding a spin button or an arrow key fires a change every ~50 ms;
    // like the sliders, wait for it to settle and write the last value only.
    private void NumberBox_ValueChanged(NumberBox box, NumberBoxValueChangedEventArgs e)
    {
        if (_updating || box.Tag is not ParamInfo || double.IsNaN(box.Value))
            return;
        _dirtyParams.Add(box);
        _paramTimer.Stop();
        _paramTimer.Start();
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
            ShowStatus(InfoBarSeverity.Error, Loc.Format("graphics.change_failed", row.Info.Title), ex.Message);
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
        _dirtyParams.Add(slider);
        _paramTimer.Stop();
        _paramTimer.Start();
    }

    private void CommitParams()
    {
        foreach (var control in _dirtyParams)
        {
            (ParamInfo? info, double value) = control switch
            {
                Slider s => (s.Tag as ParamInfo, s.Value),
                NumberBox b => (b.Tag as ParamInfo, b.Value),
                _ => (null, double.NaN),
            };
            if (info is null || double.IsNaN(value))
                continue;
            try
            {
                Gpu.SetParam(info.Param, (int)Math.Round(value));
                StatusBar.IsOpen = false;
            }
            catch (RedlineException ex)
            {
                ShowStatus(InfoBarSeverity.Error, Loc.Format("graphics.change_failed", info.Label), ex.Message);
            }
        }
        _dirtyParams.Clear();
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
