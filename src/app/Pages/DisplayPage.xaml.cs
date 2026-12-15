using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Redline.Localization;
using Redline.Services;
using static Redline.Native.RedlineNative;

namespace Redline.Pages;

public sealed partial class DisplayPage : Page
{
    // Factory values for custom color, used by "restore colors" when they
    // fall inside the range the display reports.
    private static readonly Dictionary<DisplayColor, int> ColorDefaults = new()
    {
        [DisplayColor.Brightness] = 0,
        [DisplayColor.Contrast] = 100,
        [DisplayColor.Saturation] = 100,
        [DisplayColor.Hue] = 0,
        [DisplayColor.Temperature] = 6500,
    };

    private sealed class ToggleRow
    {
        public required DisplayToggle Toggle;
        public required ToggleSwitch Switch;
        public required TextBlock Status;
        // The row, or the line inside another row, that holds the switch.
        public FrameworkElement? Card;
        public FrameworkElement? Child;
    }

    private sealed class ChoiceRow
    {
        public required DisplayChoice Choice;
        public required ComboBox Box;
        public required FrameworkElement Card;
        public readonly List<int> Values = [];
    }

    // The rows of one card (or of the Advanced group) and the hairlines
    // between them.
    private sealed class RowGroup
    {
        public FrameworkElement? Container;
        public readonly List<(Border Divider, FrameworkElement Row)> Rows = [];
    }

    private readonly List<ToggleRow> _toggles = [];
    private readonly List<ChoiceRow> _choices = [];
    private readonly List<RowGroup> _groups = [];
    private readonly List<(DisplayColor Color, Slider Slider)> _colors = [];
    private Expander? _colorCard;
    private readonly DispatcherQueueTimer _colorTimer;
    private readonly HashSet<Slider> _dirtyColors = [];
    private readonly DispatcherQueueTimer _watchTimer;
    private List<string> _labels = [];
    private bool _confirming;
    private bool _restartDue;
    private int _display;
    private bool _updating;

    public DisplayPage()
    {
        InitializeComponent();
        _colorTimer = DispatcherQueue.CreateTimer();
        _colorTimer.Interval = TimeSpan.FromMilliseconds(300);
        _colorTimer.IsRepeating = false;
        _colorTimer.Tick += (_, _) => CommitColors();
        _watchTimer = DispatcherQueue.CreateTimer();
        _watchTimer.Interval = TimeSpan.FromSeconds(2);
        _watchTimer.Tick += (_, _) => WatchDisplays();
        AutomationProperties.SetName(DisplayBox, Loc.Get("display.monitor"));
        Build();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (!Gpu.IsReady)
        {
            ShowStatus(InfoBarSeverity.Error, Loc.Get("common.no_gpu"), Gpu.StatusName(Gpu.InitStatus));
            Sections.Visibility = Visibility.Collapsed;
            DisplayBox.Visibility = Visibility.Collapsed;
            return;
        }

        // Monitors turned on or off while away from this page.
        _restartDue = false;
        if (Gpu.MonitorsChanged && !RestartSession())
            return;
        LoadDisplays();
        _watchTimer.Start();
    }

    // Labels of the monitors as listed now; a change means one was turned
    // on, off, plugged or unplugged.
    private List<string> CurrentDisplays()
    {
        int count = Gpu.DisplayCount();
        var names = Enumerable.Range(0, count)
            .Select(i => Gpu.DisplayName(i) is { Length: > 0 } name ? name : Loc.Format("display.monitor_n", i + 1))
            .ToList();
        // Two monitors of the same model show the same name; tell them apart
        // by connector, or by resolution when that's the same too.
        var infos = Enumerable.Range(0, count).Select(Gpu.GetDisplayInfo).ToList();
        var connectors = infos.Select(info => info is { } d ? ConnectorName(d.Connector) : "").ToList();
        var labels = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            var twins = Enumerable.Range(0, count).Where(j => names[j] == names[i]).ToList();
            string label = names[i];
            if (twins.Count > 1 && infos[i] is { } info)
            {
                bool sameConnector = connectors[i].Length == 0 || twins.Count(j => connectors[j] == connectors[i]) > 1;
                label += sameConnector ? $" ({info.Width}×{info.Height})" : $" ({connectors[i]})";
            }
            labels.Add(label);
        }
        // Still the same (same model, connector and resolution): number them.
        for (int i = 0; i < count; i++)
        {
            string label = labels[i];
            var same = Enumerable.Range(0, count).Where(j => labels[j] == label).ToList();
            if (same.Count > 1)
                for (int k = 0; k < same.Count; k++)
                    labels[same[k]] = $"{label} {k + 1}";
        }
        return labels;
    }

    private void LoadDisplays() => ShowDisplays(CurrentDisplays());

    private void ShowDisplays(List<string> labels)
    {
        // Color changes still waiting go to the monitor they were made on.
        if (_colorTimer.IsRunning)
        {
            _colorTimer.Stop();
            CommitColors();
        }
        // Keep the chosen monitor selected if it's still there.
        string? chosen = _display < _labels.Count ? _labels[_display] : null;
        _labels = labels;
        int count = labels.Count;

        _updating = true;
        DisplayBox.Items.Clear();
        foreach (string label in labels)
            DisplayBox.Items.Add(label);
        DisplayBox.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        int kept = chosen is null ? -1 : labels.IndexOf(chosen);
        _display = kept >= 0 ? kept : Math.Clamp(_display, 0, Math.Max(count - 1, 0));
        DisplayBox.SelectedIndex = count > 0 ? _display : -1;
        _updating = false;

        if (count == 0)
        {
            ShowStatus(InfoBarSeverity.Warning, Loc.Get("display.none"), "");
            Sections.Visibility = Visibility.Collapsed;
            return;
        }
        StatusBar.IsOpen = false;
        Sections.Visibility = Visibility.Visible;
        RefreshAll();
    }

    // Monitors turned on or off while the page is open show up without
    // leaving it.
    private void WatchDisplays()
    {
        // A change waiting to be kept or reverted must stay on its monitor;
        // the list is checked again once it's settled.
        if (_confirming)
            return;
        // A monitor turned on or off: start a fresh driver session on the
        // next check, giving the driver a moment to set it up.
        if (Gpu.MonitorsChanged)
        {
            if (!_restartDue)
            {
                _restartDue = true;
                return;
            }
            _restartDue = false;
            if (!RestartSession())
                return;
        }
        var labels = CurrentDisplays();
        if (!labels.SequenceEqual(_labels))
            ShowDisplays(labels);
    }

    private bool RestartSession()
    {
        // Color changes still waiting go out before the monitors are
        // numbered again.
        if (_colorTimer.IsRunning)
        {
            _colorTimer.Stop();
            CommitColors();
        }
        if (Gpu.Restart())
            return true;
        _watchTimer.Stop();
        ShowStatus(InfoBarSeverity.Error, Loc.Get("common.no_gpu"), Gpu.StatusName(Gpu.InitStatus));
        Sections.Visibility = Visibility.Collapsed;
        DisplayBox.Visibility = Visibility.Collapsed;
        return false;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _watchTimer.Stop();
        if (_colorTimer.IsRunning)
        {
            _colorTimer.Stop();
            CommitColors();
        }
    }

    private void DisplayBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || DisplayBox.SelectedIndex < 0)
            return;
        _display = DisplayBox.SelectedIndex;
        StatusBar.IsOpen = false;
        RefreshAll();
    }

    // ---- Building the page ----------------------------------------------

    private void Build()
    {
        Sections.Children.Add(Section("display.section.sync",
            RowCard(
                ToggleItem(DisplayToggle.FreeSync, "freesync"),
                ToggleItem(DisplayToggle.FreeSyncColorAccuracy, "freesync_color"),
                ToggleItem(DisplayToggle.DynamicRefresh, "dynamic_refresh"))));

        // The scaling mode and integer scaling only work with GPU scaling
        // on, so they show in a well under its switch while it is.
        var gpuScalingOptions = new StackPanel { Spacing = 12 };
        gpuScalingOptions.Children.Add(ChoiceBox(DisplayChoice.ScalingMode));
        gpuScalingOptions.Children.Add(ToggleLine(DisplayToggle.IntegerScaling, "integer_scaling"));
        var gpuScalingWell = new Border
        {
            Style = (Style)Application.Current.Resources["InsetBorderStyle"],
            Padding = new Thickness(14, 12, 14, 12),
            Child = gpuScalingOptions,
        };
        Sections.Children.Add(Section("display.section.scaling",
            RowCard(
                ToggleItem(DisplayToggle.GpuScaling, "gpu_scaling", gpuScalingWell),
                ToggleItem(DisplayToggle.Vsr, "vsr"))));

        _colorCard = ColorCard();
        Sections.Children.Add(Section("display.section.color",
            RowCard(
                ChoiceItem(DisplayChoice.ColorDepth, "color_depth"),
                ChoiceItem(DisplayChoice.PixelFormat, "pixel_format")),
            _colorCard));

        // Settings few people should touch go in a collapsed group at the end.
        var advancedGroup = new RowGroup();
        var advanced = new Expander
        {
            Header = Loc.Get("display.section.advanced"),
            Content = Rows(advancedGroup, ToggleItem(DisplayToggle.Hdcp, "hdcp")),
            IsExpanded = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            // Rounded like the cards it sits with.
            CornerRadius = new CornerRadius(14),
        };
        advancedGroup.Container = advanced;
        Sections.Children.Add(advanced);
    }

    // A small label over the section's card (and the custom color group).
    private static StackPanel Section(string titleKey, params FrameworkElement[] parts)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = Loc.Get(titleKey),
            Style = (Style)Application.Current.Resources["SectionLabelStyle"],
            Margin = new Thickness(4, 0, 0, 0),
        });
        foreach (var part in parts)
            panel.Children.Add(part);
        return panel;
    }

    // One card with the section's options as rows, split by hairlines.
    private Border RowCard(params FrameworkElement[] rows)
    {
        var group = new RowGroup();
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["CardBorderStyle"],
            Padding = new Thickness(20, 4, 20, 4),
            Child = Rows(group, rows),
        };
        group.Container = card;
        return card;
    }

    private StackPanel Rows(RowGroup group, params FrameworkElement[] rows)
    {
        var panel = new StackPanel();
        foreach (var row in rows)
        {
            var divider = new Border { Style = (Style)Application.Current.Resources["RowDividerStyle"] };
            panel.Children.Add(divider);
            panel.Children.Add(row);
            group.Rows.Add((divider, row));
        }
        _groups.Add(group);
        return panel;
    }

    private static (StackPanel Text, TextBlock Status) Header(string key)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = Loc.Get($"display.{key}"),
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
        });
        text.Children.Add(new TextBlock
        {
            Text = Loc.Get($"display.{key}.desc"),
            Style = (Style)Application.Current.Resources["SecondaryCaptionStyle"],
        });
        var status = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CautionCaptionStyle"],
            Visibility = Visibility.Collapsed,
        };
        text.Children.Add(status);
        return (text, status);
    }

    private static Grid TwoColumns(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    // A row of a card: title and description on the left, the switch on
    // the right, and what depends on the switch under them.
    private StackPanel ToggleItem(DisplayToggle toggle, string key, FrameworkElement? child = null)
    {
        var (text, status) = Header(key);
        var sw = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(sw, Loc.Get($"display.{key}"));
        var row = new ToggleRow { Toggle = toggle, Switch = sw, Status = status, Child = child };
        sw.Toggled += (_, _) => OnToggled(row);
        _toggles.Add(row);

        var content = new StackPanel { Spacing = 12, Padding = new Thickness(0, 14, 0, 14) };
        content.Children.Add(TwoColumns(text, sw));
        if (child is not null)
            content.Children.Add(child);
        row.Card = content;
        return content;
    }

    // A switch on its own line inside another row, for an option that
    // depends on that row's switch.
    private FrameworkElement ToggleLine(DisplayToggle toggle, string key)
    {
        var (text, status) = Header(key);
        var sw = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(sw, Loc.Get($"display.{key}"));
        var row = new ToggleRow { Toggle = toggle, Switch = sw, Status = status };
        sw.Toggled += (_, _) => OnToggled(row);
        _toggles.Add(row);

        var line = TwoColumns(text, sw);
        row.Card = line;
        return line;
    }

    private ComboBox ChoiceBox(DisplayChoice choice)
    {
        var box = new ComboBox { MinWidth = 220, Header = Loc.Get("display.scaling_mode") };
        var row = new ChoiceRow { Choice = choice, Box = box, Card = new Border() };
        box.SelectionChanged += (_, _) => OnChoiceChanged(row);
        _choices.Add(row);
        return box;
    }

    private Grid ChoiceItem(DisplayChoice choice, string key)
    {
        var (text, _) = Header(key);
        var box = new ComboBox { MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, Loc.Get($"display.{key}"));
        var line = TwoColumns(text, box);
        line.Padding = new Thickness(0, 14, 0, 14);
        var row = new ChoiceRow { Choice = choice, Box = box, Card = line };
        box.SelectionChanged += (_, _) => OnChoiceChanged(row);
        _choices.Add(row);
        return line;
    }

    // Few people change these, so they start folded away like the advanced
    // settings.
    private Expander ColorCard()
    {
        var (text, _) = Header("custom_color");
        text.Margin = new Thickness(0, 8, 0, 8);
        var reset = new Button { Content = Loc.Get("display.custom_color.reset"), HorizontalAlignment = HorizontalAlignment.Right };
        reset.Click += (_, _) => ResetColors();

        var content = new StackPanel { Spacing = 4 };
        content.Children.Add(reset);
        foreach (DisplayColor color in Enum.GetValues<DisplayColor>())
        {
            var slider = new Slider { Tag = color };
            slider.ValueChanged += ColorSlider_ValueChanged;
            content.Children.Add(slider);
            _colors.Add((color, slider));
        }
        return new Expander
        {
            Header = text,
            Content = content,
            IsExpanded = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            // Rounded like the cards it sits with.
            CornerRadius = new CornerRadius(14),
        };
    }

    // ---- Reading state ---------------------------------------------------

    private void RefreshAll()
    {
        _updating = true;
        try
        {
            if (Gpu.GetDisplayInfo(_display) is { } info)
            {
                string connector = ConnectorName(info.Connector);
                // The name is already in the list when there's more than one
                // monitor.
                string details = $"{info.Width}×{info.Height} · {Math.Round(info.RefreshHz):0} Hz"
                    + (connector.Length > 0 ? $" · {connector}" : "");
                DisplayLine.Text = _labels.Count > 1 ? details : $"{Gpu.DisplayName(_display)} · {details}";
            }

            foreach (var row in _toggles)
                RefreshToggle(row);
            foreach (var row in _choices)
                RefreshChoice(row);
            RefreshColors();
            HideEmptySections();
        }
        finally
        {
            _updating = false;
        }
    }

    private void RefreshToggle(ToggleRow row)
    {
        FeatureState state = Gpu.GetDisplayToggle(_display, row.Toggle);
        row.Switch.IsEnabled = state.Supported;
        row.Switch.IsOn = state.Enabled;
        string? problem = state.Status switch
        {
            RL_OK when !state.Supported => Loc.Get("display.not_supported"),
            RL_OK => null,
            RL_E_NOT_SUPPORTED => Loc.Get("display.not_supported"),
            _ => Loc.Format("graphics.unavailable", Gpu.StatusName(state.Status)),
        };
        row.Status.Text = problem ?? "";
        row.Status.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        // What this monitor or driver doesn't have isn't shown at all; a
        // driver error still is.
        bool hidden = !state.Supported && state.Status is RL_OK or RL_E_NOT_SUPPORTED;
        if (row.Card is not null)
            row.Card.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        if (row.Child is not null)
            row.Child.Visibility = state.Supported && state.Enabled ? Visibility.Visible : Visibility.Collapsed;
    }

    // Hidden rows take their hairline with them, a card whose rows are all
    // hidden goes away, and so does a section with nothing left but its
    // label.
    private void HideEmptySections()
    {
        foreach (var group in _groups)
        {
            bool any = false;
            foreach (var (divider, row) in group.Rows)
            {
                bool visible = row.Visibility == Visibility.Visible;
                // The first row shown has no line above it.
                divider.Visibility = visible && any ? Visibility.Visible : Visibility.Collapsed;
                any |= visible;
            }
            if (group.Container is not null)
                group.Container.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var child in Sections.Children)
        {
            if (child is not StackPanel section)
                continue;
            // Everything but the section's label is a card or a group.
            bool any = section.Children.OfType<FrameworkElement>().Any(c => c is not TextBlock && c.Visibility == Visibility.Visible);
            section.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void RefreshChoice(ChoiceRow row)
    {
        var state = Gpu.GetDisplayChoice(_display, row.Choice);
        row.Box.Items.Clear();
        row.Values.Clear();
        bool ok = state.Status == RL_OK && state.Available != 0;
        if (row.Choice != DisplayChoice.ScalingMode)
            row.Card.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        if (!ok)
            return;
        for (int v = 0; v < 32; v++)
        {
            if ((state.Available & (1u << v)) == 0)
                continue;
            row.Values.Add(v);
            row.Box.Items.Add(ChoiceLabel(row.Choice, v));
        }
        row.Box.SelectedIndex = row.Values.IndexOf(state.Value);
    }

    private void RefreshColors()
    {
        bool any = false;
        foreach (var (color, slider) in _colors)
        {
            if (Gpu.GetDisplayColor(_display, color) is not { } c)
            {
                slider.Visibility = Visibility.Collapsed;
                continue;
            }
            any = true;
            slider.Visibility = Visibility.Visible;
            slider.Minimum = c.Range.Min;
            slider.Maximum = c.Range.Max;
            slider.StepFrequency = c.Range.Step;
            slider.Value = Math.Clamp(c.Value, c.Range.Min, c.Range.Max);
            // No tick marks: the temperature's neutral value isn't in the
            // middle, and the header already says "(original)" there.
            UpdateColorHeader(slider);
        }
        if (_colorCard is not null)
            _colorCard.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string ChoiceLabel(DisplayChoice choice, int value) => choice switch
    {
        DisplayChoice.ScalingMode => Loc.Get(value switch
        {
            0 => "display.scaling.preserve",
            1 => "display.scaling.full",
            _ => "display.scaling.centered",
        }),
        // ADLX_COLOR_DEPTH: BPC_6 = 1 ... BPC_16 = 6, in steps of 2 bits.
        DisplayChoice.ColorDepth => Loc.Format("display.bpc", 4 + 2 * value),
        DisplayChoice.PixelFormat => Loc.Get(value switch
        {
            1 => "display.format.rgb_full",
            2 => "display.format.ycbcr444",
            3 => "display.format.ycbcr422",
            4 => "display.format.rgb_limited",
            5 => "display.format.ycbcr420",
            _ => "common.na",
        }),
        _ => value.ToString(),
    };

    private static string ConnectorName(int connector) => connector switch
    {
        1 => "VGA",
        2 or 3 => "DVI",
        9 or 10 => "HDMI",
        14 => "DisplayPort",
        15 => "eDP",
        17 => "USB-C",
        _ => "",
    };

    // ---- Changing state --------------------------------------------------

    private void OnToggled(ToggleRow row)
    {
        if (_updating)
            return;
        try
        {
            Gpu.SetDisplayToggle(_display, row.Toggle, row.Switch.IsOn);
            StatusBar.IsOpen = false;
        }
        catch (RedlineException ex)
        {
            ShowStatus(InfoBarSeverity.Error, Loc.Get("display.change_failed"), ex.Message);
        }
        // GPU scaling gates integer scaling and the scaling mode, so reread
        // everything after any change.
        RefreshAll();
    }

    private async void OnChoiceChanged(ChoiceRow row)
    {
        if (_updating || row.Box.SelectedIndex < 0)
            return;
        int value = row.Values[row.Box.SelectedIndex];
        int display = _display;
        int previous = Gpu.GetDisplayChoice(display, row.Choice).Value;
        if (value == previous)
            return;
        _confirming = true;
        try
        {
            Gpu.SetDisplayChoice(display, row.Choice, value);
            StatusBar.IsOpen = false;
            // A wrong color depth or pixel format can leave the screen
            // black, so ask to keep it and go back on its own otherwise.
            if (row.Choice != DisplayChoice.ScalingMode && !await KeepChangesAsync())
                Gpu.SetDisplayChoice(display, row.Choice, previous);
        }
        catch (RedlineException ex)
        {
            ShowStatus(InfoBarSeverity.Error, Loc.Get("display.change_failed"), ex.Message);
        }
        finally
        {
            _confirming = false;
        }
        RefreshAll();
    }

    private async Task<bool> KeepChangesAsync()
    {
        const int seconds = 15;
        var dialog = Theme.Dialog(XamlRoot);
        dialog.Title = Loc.Get("display.keep.title");
        dialog.Content = Loc.Format("display.keep.message", seconds);
        dialog.PrimaryButtonText = Loc.Get("display.keep.keep");
        dialog.CloseButtonText = Loc.Get("display.keep.revert");
        dialog.DefaultButton = ContentDialogButton.Close;
        int left = seconds;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) =>
        {
            left--;
            dialog.Content = Loc.Format("display.keep.message", left);
            if (left <= 0)
            {
                timer.Stop();
                dialog.Hide();
            }
        };
        timer.Start();
        var result = await dialog.ShowAsync();
        timer.Stop();
        return result == ContentDialogResult.Primary;
    }

    private void ColorSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (sender is not Slider slider)
            return;
        UpdateColorHeader(slider);
        if (_updating)
            return;
        _dirtyColors.Add(slider);
        _colorTimer.Stop();
        _colorTimer.Start();
    }

    private static void UpdateColorHeader(Slider slider)
    {
        if (slider.Tag is not DisplayColor color)
            return;
        int v = (int)slider.Value;
        // Brightness and hue are offsets around 0, contrast and saturation are
        // percentages of the original, temperature is in kelvin. Showing them
        // that way avoids "Brightness: 0" looking like a black screen.
        string value = color switch
        {
            DisplayColor.Brightness or DisplayColor.Hue => v > 0 ? $"+{v}" : v.ToString(),
            DisplayColor.Contrast or DisplayColor.Saturation => $"{v}%",
            DisplayColor.Temperature => $"{v} K",
            _ => v.ToString(),
        };
        string header = $"{Loc.Get($"display.color.{color.ToString().ToLowerInvariant()}")}: {value}";
        if (v == NeutralColor(color))
            header += $"  ({Loc.Get("display.color.unchanged")})";
        slider.Header = header;
    }

    // The value where each control leaves the image as it is.
    private static int NeutralColor(DisplayColor color) => color switch
    {
        DisplayColor.Contrast or DisplayColor.Saturation => 100,
        DisplayColor.Temperature => 6500,
        _ => 0,
    };

    private void CommitColors()
    {
        foreach (var slider in _dirtyColors)
        {
            if (slider.Tag is not DisplayColor color)
                continue;
            try
            {
                Gpu.SetDisplayColor(_display, color, (int)slider.Value);
            }
            catch (RedlineException ex)
            {
                ShowStatus(InfoBarSeverity.Error, Loc.Get("display.change_failed"), ex.Message);
            }
        }
        _dirtyColors.Clear();
    }

    private void ResetColors()
    {
        _colorTimer.Stop();
        _dirtyColors.Clear();
        foreach (var (color, slider) in _colors)
        {
            if (slider.Visibility != Visibility.Visible || !ColorDefaults.TryGetValue(color, out int value))
                continue;
            if (value < slider.Minimum || value > slider.Maximum)
                continue;
            try
            {
                Gpu.SetDisplayColor(_display, color, value);
            }
            catch (RedlineException ex)
            {
                ShowStatus(InfoBarSeverity.Error, Loc.Get("display.change_failed"), ex.Message);
            }
        }
        RefreshAll();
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
