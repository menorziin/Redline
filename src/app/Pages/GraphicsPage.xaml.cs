using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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

    private sealed record FeatureInfo(Feature Feature, string Title, string Description, params ParamInfo[] Params)
    {
        // A caution shown under the row, such as "may need the game reopened".
        public string? Note { get; init; }
    }

    private sealed record GroupInfo(string Title, params FeatureInfo[] Features);

    private static ParamInfo P(Param param, string key, string unit) => new(param, Loc.Get(key), unit);

    private static FeatureInfo F(Feature feature, string key, params ParamInfo[] ps) =>
        new(feature, Loc.Get($"graphics.{key}"), Loc.Get($"graphics.{key}.desc"), ps);

    // The FSR 4 card at the top.
    private static readonly FeatureInfo[] FsrFeatures =
    [
        F(Feature.FsrMlUpscaling, "fsr_upscaling"),
        F(Feature.FsrMlFrameGen, "fsr_framegen"),
    ];

    // The cards below it, two to a row.
    private static readonly GroupInfo[] Layout =
    [
        new(Loc.Get("graphics.section.latency"),
            F(Feature.AntiLag, "anti_lag"),
            F(Feature.EnhancedSync, "enhanced_sync"),
            F(Feature.Boost, "boost",
                P(Param.BoostMinRes, "graphics.param.min_res", "%"))),

        new(Loc.Get("graphics.section.framerate"),
            F(Feature.Afmf, "afmf"),
            F(Feature.Frtc, "frtc",
                P(Param.FrtcFps, "graphics.param.target", "FPS")) with { Note = Loc.Get("graphics.frtc.note") },
            F(Feature.Chill, "chill",
                P(Param.ChillMinFps, "graphics.param.min_fps", "FPS"),
                P(Param.ChillMaxFps, "graphics.param.max_fps", "FPS"))),

        new(Loc.Get("graphics.section.image"),
            F(Feature.ImageSharpening, "sharpening",
                P(Param.Sharpness, "graphics.param.sharpness", "%")),
            F(Feature.Rsr, "rsr",
                P(Param.RsrSharpness, "graphics.param.sharpness", "%"))),
    ];

    private sealed class Row
    {
        public required FeatureInfo Info;
        public required ToggleSwitch Toggle;
        public required StackPanel ParamPanel;
        // What is hidden when the feature isn't there or fails.
        public required FrameworkElement Element;
        // The hairline above the row; hidden on a card's first visible row.
        public Border? Divider;
        // Not RL_OK when the driver failed to answer (not "unsupported").
        public int ErrorStatus = RL_OK;
        public readonly List<(ParamInfo Info, Slider Slider)> Sliders = [];
        public readonly List<(ParamInfo Info, NumberBox Box)> Boxes = [];
    }

    private sealed class GroupCard
    {
        public required Border Card;
        public readonly List<Row> Rows = [];
    }

    private readonly List<Row> _rows = [];
    private readonly List<Row> _fsrRows = [];
    private readonly List<GroupCard> _groups = [];
    private Border _errorCard = null!;
    private StackPanel _errorList = null!;
    private readonly DispatcherQueueTimer _paramTimer;
    private readonly HashSet<FrameworkElement> _dirtyParams = [];
    private bool _updating;
    private bool _singleColumn;
    private bool _narrowFsr;
    private bool _narrowHeader;

    private static T Res<T>(string key) => (T)Application.Current.Resources[key];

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
            PageContent.IsHitTestVisible = false;
            PageContent.Opacity = 0.4;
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
        foreach (var info in FsrFeatures)
            FsrRows.Children.Add(BuildFsrRow(info));

        foreach (var group in Layout)
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = group.Title,
                Style = Res<Style>("SectionLabelStyle"),
                Margin = new Thickness(0, 0, 0, 6),
            });
            var card = new GroupCard
            {
                Card = new Border { Style = Res<Style>("CardBorderStyle"), Child = panel },
            };
            foreach (var feature in group.Features)
            {
                var row = BuildRow(feature);
                card.Rows.Add(row);
                panel.Children.Add(row.Element);
            }
            _groups.Add(card);
            Groups.Children.Add(card.Card);
        }

        // Features the driver failed on, listed together at the end.
        _errorList = new StackPanel { Spacing = 14 };
        var errorPanel = new StackPanel { Spacing = 10 };
        errorPanel.Children.Add(new TextBlock
        {
            Text = Loc.Get("graphics.errors.title"),
            Style = Res<Style>("SectionLabelStyle"),
        });
        errorPanel.Children.Add(_errorList);
        _errorCard = new Border
        {
            Style = Res<Style>("QuietCardBorderStyle"),
            Child = errorPanel,
            Visibility = Visibility.Collapsed,
        };
        Groups.Children.Add(_errorCard);
        LayoutCards();
    }

    private static ToggleSwitch NewToggle(string name)
    {
        var toggle = new ToggleSwitch
        {
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(toggle, name);
        return toggle;
    }

    // A row of the FSR 4 card: just the name and the switch.
    private Grid BuildFsrRow(FeatureInfo info)
    {
        var label = new TextBlock
        {
            Text = info.Title,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var toggle = NewToggle(info.Title);
        AutomationProperties.SetHelpText(toggle, info.Description);

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(label);
        grid.Children.Add(toggle);

        var row = new Row { Info = info, Toggle = toggle, ParamPanel = new StackPanel(), Element = grid };
        toggle.Toggled += (_, _) => OnToggled(row);
        _rows.Add(row);
        _fsrRows.Add(row);
        return grid;
    }

    private Row BuildRow(FeatureInfo info)
    {
        var title = new TextBlock
        {
            Text = info.Title,
            TextWrapping = TextWrapping.Wrap,
            Style = Res<Style>("BodyStrongTextBlockStyle"),
        };
        var description = new TextBlock
        {
            Text = info.Description,
            Style = Res<Style>("SecondaryCaptionStyle"),
        };
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(description);
        if (info.Note is { } note)
        {
            text.Children.Add(new TextBlock
            {
                Text = note,
                Style = Res<Style>("CautionCaptionStyle"),
            });
        }

        var toggle = NewToggle(info.Title);

        var header = new Grid { ColumnSpacing = 16 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(toggle, 1);
        header.Children.Add(text);
        header.Children.Add(toggle);

        var paramPanel = new StackPanel { Spacing = 4, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        var divider = new Border { Style = Res<Style>("RowDividerStyle") };
        var element = new StackPanel();
        var row = new Row { Info = info, Toggle = toggle, ParamPanel = paramPanel, Element = element, Divider = divider };

        // Number boxes share the row's width, so they fit a narrow card.
        var boxGrid = new Grid { ColumnSpacing = 12 };
        foreach (var p in info.Params)
        {
            if (p.Numeric)
            {
                var box = new NumberBox
                {
                    Header = $"{p.Label} ({p.Unit})",
                    Tag = p,
                    MinWidth = 0,
                    SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
                    ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
                };
                box.ValueChanged += NumberBox_ValueChanged;
                boxGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(box, boxGrid.Children.Count);
                boxGrid.Children.Add(box);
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
        if (boxGrid.Children.Count > 0)
            paramPanel.Children.Insert(0, boxGrid);

        toggle.Toggled += (_, _) => OnToggled(row);
        _rows.Add(row);

        var body = new StackPanel { Padding = new Thickness(0, 12, 0, 12) };
        body.Children.Add(header);
        body.Children.Add(paramPanel);
        element.Children.Add(divider);
        element.Children.Add(body);
        return row;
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

        FsrCard.Visibility = _fsrRows.Any(r => r.Element.Visibility == Visibility.Visible)
            ? Visibility.Visible : Visibility.Collapsed;

        // A group with nothing left goes away; the hairline goes above
        // every visible row but the first.
        foreach (var group in _groups)
        {
            bool first = true;
            foreach (var row in group.Rows)
            {
                if (row.Element.Visibility != Visibility.Visible)
                    continue;
                if (row.Divider is not null)
                    row.Divider.Visibility = first ? Visibility.Collapsed : Visibility.Visible;
                first = false;
            }
            group.Card.Visibility = first ? Visibility.Collapsed : Visibility.Visible;
        }

        _errorList.Children.Clear();
        foreach (var row in _rows.Where(r => r.ErrorStatus != RL_OK))
            _errorList.Children.Add(BuildErrorEntry(row));
        _errorCard.Visibility = _errorList.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        LayoutCards();
    }

    private static StackPanel BuildErrorEntry(Row row)
    {
        var name = new TextBlock
        {
            Text = row.Info.Title,
            TextWrapping = TextWrapping.Wrap,
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var pill = new Border
        {
            Style = Res<Style>("PillWarnBorderStyle"),
            Padding = new Thickness(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = Loc.Get("graphics.errors.pill"),
                Style = Res<Style>("PillTextStyle"),
                FontSize = 11,
                Foreground = Res<Brush>("RedlineWarnTextBrush"),
            },
        };
        var line = new Grid { ColumnSpacing = 10 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(pill, 1);
        line.Children.Add(name);
        line.Children.Add(pill);

        var entry = new StackPanel { Spacing = 4 };
        entry.Children.Add(line);
        entry.Children.Add(new TextBlock
        {
            Text = Loc.Format("graphics.unavailable", Gpu.StatusName(row.ErrorStatus)),
            Style = Res<Style>("SecondaryCaptionStyle"),
        });
        return entry;
    }

    // Places the visible cards in order, two to a row (one on a narrow
    // window), so a hidden group leaves no hole.
    private void LayoutCards()
    {
        var visible = Groups.Children.OfType<FrameworkElement>()
            .Where(c => c.Visibility == Visibility.Visible).ToList();
        int columns = _singleColumn ? 1 : 2;
        int rows = Math.Max(1, (visible.Count + columns - 1) / columns);
        Groups.RowDefinitions.Clear();
        for (int i = 0; i < rows; i++)
            Groups.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < visible.Count; i++)
        {
            Grid.SetRow(visible[i], i / columns);
            Grid.SetColumn(visible[i], i % columns);
            Grid.SetColumnSpan(visible[i], _singleColumn ? 2 : 1);
        }
    }

    // On a narrow window the cards stack, the FSR switches go under the
    // text and the Global / per-game choice goes under the title.
    private void Content_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = e.NewSize.Width;

        bool single = width < 600;
        if (single != _singleColumn)
        {
            _singleColumn = single;
            LayoutCards();
        }

        bool narrowFsr = width < 720;
        if (narrowFsr != _narrowFsr)
        {
            _narrowFsr = narrowFsr;
            Grid.SetRow(FsrRows, narrowFsr ? 1 : 0);
            Grid.SetColumn(FsrRows, narrowFsr ? 0 : 2);
            Grid.SetColumnSpan(FsrRows, narrowFsr ? 3 : 1);
            FsrRows.Width = narrowFsr ? double.NaN : 300;
            FsrGrid.RowSpacing = narrowFsr ? 16 : 0;
        }

        bool narrowHeader = width < 600;
        if (narrowHeader != _narrowHeader)
        {
            _narrowHeader = narrowHeader;
            Grid.SetRow(ScopeBar, narrowHeader ? 1 : 0);
            Grid.SetColumn(ScopeBar, narrowHeader ? 0 : 1);
            HeaderGrid.RowSpacing = narrowHeader ? 12 : 0;
        }
    }

    private static void RefreshRow(Row row)
    {
        FeatureState state = Gpu.GetFeature(row.Info.Feature);
        row.Toggle.IsEnabled = state.Supported;
        row.Toggle.IsOn = state.Enabled;

        // What this GPU or driver doesn't have isn't shown at all; a driver
        // error goes to the card at the end of the page.
        bool error = state.Status != RL_OK && state.Status != RL_E_NOT_SUPPORTED;
        row.ErrorStatus = error ? state.Status : RL_OK;
        bool hidden = error || !state.Supported;
        row.Element.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;

        bool showParams = !hidden && state.Enabled && (row.Sliders.Count > 0 || row.Boxes.Count > 0);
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
