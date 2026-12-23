using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using WpfPath = System.Windows.Shapes.Path;

namespace DeskSpace;

internal enum FluentBackdropMode
{
    Mica,
    MicaAlt,
    Acrylic,
    Solid
}

internal static class DeskSpaceFluentBackdropV380
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_MAINWINDOW = 2;
    private const int DWMSBT_TRANSIENTWINDOW = 3;
    private const int DWMSBT_TABBEDWINDOW = 4;

    private sealed class BackdropPrefsDto
    {
        public string Mode { get; set; } = "Mica";
    }

    private sealed class WindowHookState
    {
        public bool HookAttached;
        public bool Transient;
    }

    private static readonly object PrefLock = new();
    private static readonly object WindowTrackLock = new();
    private static readonly ConditionalWeakTable<Window, WindowHookState> HookedWindows = new();
    private static readonly List<WeakReference<Window>> TrackedWindows = new();
    private static string? _cachedMode;

    private const string HeroBannerTag = "DeskSpaceHeroBannerV380";
    private const string BentoContainerTag = "DeskSpaceBentoDashboardV380";
    private const string RemindersWrappedTag = "WrappedRemindersTopV380";

    internal static readonly DependencyProperty PlaceholderTextProperty =
        DependencyProperty.RegisterAttached(
            "PlaceholderText",
            typeof(string),
            typeof(DeskSpaceFluentBackdropV380),
            new FrameworkPropertyMetadata(string.Empty));

    internal static void SetPlaceholderText(DependencyObject obj, string value) =>
        obj?.SetValue(PlaceholderTextProperty, value ?? string.Empty);

    internal static string GetPlaceholderText(DependencyObject obj) =>
        obj?.GetValue(PlaceholderTextProperty) as string ?? string.Empty;

    internal static event Action? BackdropChanged;
    internal static event Action? ThemeChanged;

    private static string PrefsPath => System.IO.Path.Combine(WorkspaceStore.Root, "fluent-v380.json");

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    internal static string GetBackdropPreference()
    {
        lock (PrefLock)
        {
            if (_cachedMode != null)
                return _cachedMode;

            try
            {
                if (File.Exists(PrefsPath))
                {
                    var dto = JsonSerializer.Deserialize<BackdropPrefsDto>(File.ReadAllText(PrefsPath));
                    _cachedMode = NormalizeModeName(dto?.Mode);
                    return _cachedMode;
                }
            }
            catch
            {
                // Fall back cleanly to Mica when preferences cannot be read.
            }

            _cachedMode = "Mica";
            return _cachedMode;
        }
    }

    internal static void SetBackdropPreference(string mode)
    {
        string normalized = NormalizeModeName(mode);
        lock (PrefLock)
        {
            Directory.CreateDirectory(WorkspaceStore.Root);
            string tmp = PrefsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string json = JsonSerializer.Serialize(new BackdropPrefsDto { Mode = normalized });
                File.WriteAllText(tmp, json);
                File.Move(tmp, PrefsPath, true);
                _cachedMode = normalized;
            }
            finally
            {
                try
                {
                    if (File.Exists(tmp))
                        File.Delete(tmp);
                }
                catch
                {
                }
            }
        }

        BackdropChanged?.Invoke();
        ReapplyLiveTheme();
    }

    internal static FluentBackdropMode ParseMode(string? mode) => NormalizeModeName(mode) switch
    {
        "MicaAlt" => FluentBackdropMode.MicaAlt,
        "Acrylic" => FluentBackdropMode.Acrylic,
        "Solid" => FluentBackdropMode.Solid,
        _ => FluentBackdropMode.Mica
    };

    private static string NormalizeModeName(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
            return "Mica";

        return mode.Trim().ToLowerInvariant() switch
        {
            "micaalt" or "mica alt" or "tabbed" => "MicaAlt",
            "acrylic" => "Acrylic",
            "solid" or "none" => "Solid",
            _ => "Mica"
        };
    }

    internal static void ApplyToWindow(Window window, bool transient = false)
    {
        if (window == null)
            return;

        var palette = DeskSpaceDesignV283.Current;
        if (!window.AllowsTransparency)
        {
            // Keep clean readable contrast across Light, Dark, and High Contrast.
            DeskSpaceDesignV283.ApplyWindow(window, palette);
        }
        else
        {
            window.Foreground = DeskSpaceDesignV283.Solid(palette.Text);
            window.FontFamily = new FontFamily("Segoe UI Variable, Segoe UI");
            window.UseLayoutRounding = true;
            window.SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(window, TextRenderingMode.ClearType);
        }

        ApplyControlResourceStyles(window, palette);
        TrackWindow(window, transient);

        var state = HookedWindows.GetOrCreateValue(window);
        state.Transient = transient;

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            ApplyDwmAttributes(window, hwnd, state.Transient);
            return;
        }

        if (!state.HookAttached)
        {
            state.HookAttached = true;
            window.SourceInitialized += OnTrackedWindowSourceInitialized;
        }
    }

    private static void OnTrackedWindowSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is not Window window)
            return;
        window.SourceInitialized -= OnTrackedWindowSourceInitialized;

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        bool transient = HookedWindows.TryGetValue(window, out var state) && state.Transient;
        ApplyDwmAttributes(window, hwnd, transient);
    }

    private static void ApplyDwmAttributes(Window window, IntPtr hwnd, bool transient)
    {
        try
        {
            var palette = DeskSpaceDesignV283.Current;
            int build = Environment.OSVersion.Version.Build;

            int darkValue = palette.Dark ? 1 : 0;
            int darkHr = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkValue, sizeof(int));
            if (darkHr != 0 && build < 22000)
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref darkValue, sizeof(int));

            if (build >= 22000 && !window.AllowsTransparency)
            {
                int cornerPref = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
            }

            if (build >= 22621 && !window.AllowsTransparency)
            {
                int backdrop = ResolveDwmBackdropType(palette, transient);
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            }
        }
        catch
        {
            // Ignore unsupported OS builds or remote/headless DWM composition failures.
        }
    }

    private static int ResolveDwmBackdropType(DeskSpaceDesignV283.Palette palette, bool transient)
    {
        if (palette.HighContrast)
            return DWMSBT_NONE;

        return ParseMode(GetBackdropPreference()) switch
        {
            FluentBackdropMode.Solid => DWMSBT_NONE,
            FluentBackdropMode.Acrylic => DWMSBT_TRANSIENTWINDOW,
            FluentBackdropMode.MicaAlt => transient ? DWMSBT_TRANSIENTWINDOW : DWMSBT_TABBEDWINDOW,
            _ => transient ? DWMSBT_TRANSIENTWINDOW : DWMSBT_MAINWINDOW
        };
    }

    internal static void ApplyRuntimeThemeToMainWindow(MainWindow window)
    {
        if (window == null)
            return;

        ApplyToWindow(window, transient: false);
        var p = DeskSpaceDesignV283.Current;

        try
        {
            ApplyMainWindowResourceStyles(window, p);
            ApplyMainWindowChrome(window, p);
        }
        catch
        {
            // Runtime visual polish must never interrupt Workspace functionality.
        }
    }

    internal static void ReapplyLiveTheme()
    {
        var app = Application.Current;
        if (app == null)
            return;

        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(new Action(ReapplyLiveTheme));
            return;
        }

        foreach (Window win in app.Windows)
        {
            if (win is MainWindow main)
                ApplyRuntimeThemeToMainWindow(main);
        }

        List<(Window Window, bool Transient)> snapshot;
        lock (WindowTrackLock)
        {
            snapshot = new List<(Window, bool)>();
            for (int i = TrackedWindows.Count - 1; i >= 0; i--)
            {
                if (TrackedWindows[i].TryGetTarget(out var w))
                {
                    if (w is not MainWindow)
                    {
                        bool transient = HookedWindows.TryGetValue(w, out var st) && st.Transient;
                        snapshot.Add((w, transient));
                    }
                }
                else
                {
                    TrackedWindows.RemoveAt(i);
                }
            }
        }

        foreach (var (win, transient) in snapshot)
        {
            try
            {
                if (win.IsLoaded)
                    ApplyToWindow(win, transient);
            }
            catch
            {
            }
        }

        ThemeChanged?.Invoke();
    }

    private static void TrackWindow(Window window, bool transient)
    {
        lock (WindowTrackLock)
        {
            for (int i = TrackedWindows.Count - 1; i >= 0; i--)
            {
                if (!TrackedWindows[i].TryGetTarget(out var existing))
                {
                    TrackedWindows.RemoveAt(i);
                    continue;
                }
                if (ReferenceEquals(existing, window))
                    return;
            }

            TrackedWindows.Add(new WeakReference<Window>(window));
        }

        var state = HookedWindows.GetOrCreateValue(window);
        state.Transient = transient;
    }

    private static void ApplyMainWindowResourceStyles(MainWindow window, DeskSpaceDesignV283.Palette p)
    {
        // Button style matching MainWindow.xaml structure with live palette tokens
        var btnStyle = new Style(typeof(Button));
        btnStyle.Setters.Add(new Setter(Control.BackgroundProperty, DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.SecondaryButtonBg(p))));
        btnStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        btnStyle.Setters.Add(new Setter(Control.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Border)));
        btnStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(p.HighContrast ? 2 : 1)));
        btnStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(13, 9, 13, 9)));
        btnStyle.Setters.Add(new Setter(Control.FontSizeProperty, 13.0));
        btnStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 33.0));
        btnStyle.Setters.Add(new Setter(FrameworkElement.CursorProperty, System.Windows.Input.Cursors.Hand));

        var btnBorder = new FrameworkElementFactory(typeof(Border)) { Name = "chrome" };
        btnBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        btnBorder.SetBinding(Border.BackgroundProperty, new Binding(nameof(Control.Background))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        btnBorder.SetBinding(Border.BorderBrushProperty, new Binding(nameof(Control.BorderBrush))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        btnBorder.SetBinding(Border.BorderThicknessProperty, new Binding(nameof(Control.BorderThickness))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        btnBorder.SetBinding(Border.PaddingProperty, new Binding(nameof(Control.Padding))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });

        var btnCp = new FrameworkElementFactory(typeof(ContentPresenter));
        btnCp.SetBinding(ContentPresenter.HorizontalAlignmentProperty, new Binding(nameof(Control.HorizontalContentAlignment))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        btnCp.SetBinding(ContentPresenter.VerticalAlignmentProperty, new Binding(nameof(Control.VerticalContentAlignment))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        btnCp.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        btnBorder.AppendChild(btnCp);

        var btnTemplate = new ControlTemplate(typeof(Button)) { VisualTree = btnBorder };
        var btnHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        btnHover.Setters.Add(new Setter(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Hover), "chrome"));
        btnHover.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "chrome"));
        btnTemplate.Triggers.Add(btnHover);

        var btnFocus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        btnFocus.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "chrome"));
        btnFocus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2), "chrome"));
        btnTemplate.Triggers.Add(btnFocus);

        var btnDisabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        btnDisabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.48, "chrome"));
        btnTemplate.Triggers.Add(btnDisabled);

        btnStyle.Setters.Add(new Setter(Control.TemplateProperty, btnTemplate));
        window.Resources[typeof(Button)] = btnStyle;

        ApplyControlResourceStyles(window, p);

        // Theme Calendar, DatePicker, and DataGrid cells/rows cleanly in MainWindow
        var calStyle = new Style(typeof(System.Windows.Controls.Calendar));
        calStyle.Setters.Add(new Setter(Control.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Raised)));
        calStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        calStyle.Setters.Add(new Setter(Control.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Border)));
        window.Resources[typeof(System.Windows.Controls.Calendar)] = calStyle;

        var dpStyle = new Style(typeof(DatePicker));
        dpStyle.Setters.Add(new Setter(Control.BackgroundProperty, DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.InputBg(p))));
        dpStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        dpStyle.Setters.Add(new Setter(Control.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Border)));
        dpStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 34.0));
        window.Resources[typeof(DatePicker)] = dpStyle;

        var dgRowStyle = new Style(typeof(DataGridRow));
        dgRowStyle.Setters.Add(new Setter(Control.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Surface)));
        dgRowStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        window.Resources[typeof(DataGridRow)] = dgRowStyle;

        var dgCellStyle = new Style(typeof(DataGridCell));
        dgCellStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        dgCellStyle.Setters.Add(new Setter(Control.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Border)));
        var cellSelected = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
        cellSelected.Setters.Add(new Setter(Control.BackgroundProperty, DeskSpaceDesignV283.Solid(p.AccentSoft)));
        cellSelected.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        cellSelected.Setters.Add(new Setter(Control.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent)));
        dgCellStyle.Triggers.Add(cellSelected);
        window.Resources[typeof(DataGridCell)] = dgCellStyle;
    }

    private static Binding TemplatedBinding(string propertyName) =>
        new(propertyName) { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) };

    private static string ColorToArgbHex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    private static ControlTemplate BuildFluentScrollBarTemplate(Orientation orientation, DeskSpaceDesignV283.Palette p)
    {
        string thumbNormal = ColorToArgbHex(Color.FromArgb(p.Dark ? (byte)96 : (byte)88, p.Muted.R, p.Muted.G, p.Muted.B));
        string thumbHover = ColorToArgbHex(Color.FromArgb(p.Dark ? (byte)168 : (byte)155, p.Muted.R, p.Muted.G, p.Muted.B));
        string thumbDrag = ColorToArgbHex(p.Accent);
        bool vert = orientation == Orientation.Vertical;
        string rev = vert ? "True" : "False";
        string pageDec = vert ? "ScrollBar.PageUpCommand" : "ScrollBar.PageLeftCommand";
        string pageInc = vert ? "ScrollBar.PageDownCommand" : "ScrollBar.PageRightCommand";

        string xaml =
            $@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
                TargetType='ScrollBar'>
                <Grid Background='Transparent' SnapsToDevicePixels='True'>
                    <Track x:Name='PART_Track' IsDirectionReversed='{rev}'>
                        <Track.DecreaseRepeatButton>
                            <RepeatButton Command='{pageDec}' Focusable='False' IsTabStop='False'>
                                <RepeatButton.Template>
                                    <ControlTemplate TargetType='RepeatButton'>
                                        <Border Background='Transparent'/>
                                    </ControlTemplate>
                                </RepeatButton.Template>
                            </RepeatButton>
                        </Track.DecreaseRepeatButton>
                        <Track.IncreaseRepeatButton>
                            <RepeatButton Command='{pageInc}' Focusable='False' IsTabStop='False'>
                                <RepeatButton.Template>
                                    <ControlTemplate TargetType='RepeatButton'>
                                        <Border Background='Transparent'/>
                                    </ControlTemplate>
                                </RepeatButton.Template>
                            </RepeatButton>
                        </Track.IncreaseRepeatButton>
                        <Track.Thumb>
                            <Thumb Focusable='False' IsTabStop='False'>
                                <Thumb.Template>
                                    <ControlTemplate TargetType='Thumb'>
                                        <Border x:Name='ThumbChrome' CornerRadius='4' Margin='2' Background='{thumbNormal}'/>
                                        <ControlTemplate.Triggers>
                                            <Trigger Property='IsMouseOver' Value='True'>
                                                <Setter TargetName='ThumbChrome' Property='Background' Value='{thumbHover}'/>
                                            </Trigger>
                                            <Trigger Property='IsDragging' Value='True'>
                                                <Setter TargetName='ThumbChrome' Property='Background' Value='{thumbDrag}'/>
                                            </Trigger>
                                        </ControlTemplate.Triggers>
                                    </ControlTemplate>
                                </Thumb.Template>
                            </Thumb>
                        </Track.Thumb>
                    </Track>
                </Grid>
            </ControlTemplate>";
        return (ControlTemplate)XamlReader.Parse(xaml);
    }

    internal static void ApplyControlResourceStyles(Window window, DeskSpaceDesignV283.Palette? palette = null)
    {
        if (window == null)
            return;
        var p = palette ?? DeskSpaceDesignV283.Current;
        var selectedBorderColor = p.HighContrast ? p.Accent : DeskSpaceAppearanceV148.Mix(p.Accent, p.Border, 0.45);
        var accentTextColor = DeskSpaceDesignV283.AccentText(p);

        // 1. ComboBoxItem (rounded theme item in dropdown popup)
        var cbiStyle = new Style(typeof(ComboBoxItem));
        cbiStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        cbiStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        cbiStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 7, 10, 7)));
        cbiStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(4, 2, 4, 2)));
        cbiStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
        cbiStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        cbiStyle.Setters.Add(new Setter(FrameworkElement.CursorProperty, System.Windows.Input.Cursors.Hand));

        var cbiBorder = new FrameworkElementFactory(typeof(Border)) { Name = "ItemBg" };
        cbiBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        cbiBorder.SetBinding(Border.BackgroundProperty, TemplatedBinding(nameof(Control.Background)));
        cbiBorder.SetBinding(Border.PaddingProperty, TemplatedBinding(nameof(Control.Padding)));
        var cbiCp = new FrameworkElementFactory(typeof(ContentPresenter));
        cbiCp.SetBinding(ContentPresenter.HorizontalAlignmentProperty, TemplatedBinding(nameof(Control.HorizontalContentAlignment)));
        cbiCp.SetBinding(ContentPresenter.VerticalAlignmentProperty, TemplatedBinding(nameof(Control.VerticalContentAlignment)));
        cbiBorder.AppendChild(cbiCp);
        var cbiTpl = new ControlTemplate(typeof(ComboBoxItem)) { VisualTree = cbiBorder };

        var cbiHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        cbiHover.Setters.Add(new Setter(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Hover), "ItemBg"));
        cbiTpl.Triggers.Add(cbiHover);
        var cbiSelected = new Trigger { Property = ComboBoxItem.IsSelectedProperty, Value = true };
        cbiSelected.Setters.Add(new Setter(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(p.AccentSoft), "ItemBg"));
        cbiSelected.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(accentTextColor)));
        cbiTpl.Triggers.Add(cbiSelected);
        cbiStyle.Setters.Add(new Setter(Control.TemplateProperty, cbiTpl));
        window.Resources[typeof(ComboBoxItem)] = cbiStyle;

        // 2. Fluent ComboBox (uniform 36px height, non-editable + editable PART_EditableTextBox)
        var toggleBg = new FrameworkElementFactory(typeof(Border));
        toggleBg.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        toggleBg.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        var toggleGrid = new FrameworkElementFactory(typeof(Grid));
        var tgCol0 = new FrameworkElementFactory(typeof(ColumnDefinition));
        tgCol0.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
        var tgCol1 = new FrameworkElementFactory(typeof(ColumnDefinition));
        tgCol1.SetValue(ColumnDefinition.WidthProperty, new GridLength(28));
        toggleGrid.AppendChild(tgCol0);
        toggleGrid.AppendChild(tgCol1);

        var chevron = new FrameworkElementFactory(typeof(WpfPath));
        chevron.SetValue(Grid.ColumnProperty, 1);
        chevron.SetValue(WpfPath.DataProperty, Geometry.Parse("M 0 0 L 4 4 L 8 0"));
        chevron.SetValue(Shape.StrokeProperty, DeskSpaceDesignV283.Solid(p.Muted));
        chevron.SetValue(Shape.StrokeThicknessProperty, 1.7);
        chevron.SetValue(Shape.StrokeStartLineCapProperty, PenLineCap.Round);
        chevron.SetValue(Shape.StrokeEndLineCapProperty, PenLineCap.Round);
        chevron.SetValue(Shape.StrokeLineJoinProperty, PenLineJoin.Round);
        chevron.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        chevron.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        chevron.SetValue(UIElement.IsHitTestVisibleProperty, false);
        toggleGrid.AppendChild(chevron);
        toggleBg.AppendChild(toggleGrid);
        var toggleTemplate = new ControlTemplate(typeof(ToggleButton)) { VisualTree = toggleBg };

        var cbChrome = new FrameworkElementFactory(typeof(Border)) { Name = "ComboChrome" };
        cbChrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        cbChrome.SetBinding(Border.BackgroundProperty, TemplatedBinding(nameof(Control.Background)));
        cbChrome.SetBinding(Border.BorderBrushProperty, TemplatedBinding(nameof(Control.BorderBrush)));
        cbChrome.SetBinding(Border.BorderThicknessProperty, TemplatedBinding(nameof(Control.BorderThickness)));
        cbChrome.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

        var cbGrid = new FrameworkElementFactory(typeof(Grid));
        var cbCol0 = new FrameworkElementFactory(typeof(ColumnDefinition));
        cbCol0.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
        var cbCol1 = new FrameworkElementFactory(typeof(ColumnDefinition));
        cbCol1.SetValue(ColumnDefinition.WidthProperty, new GridLength(28));
        cbGrid.AppendChild(cbCol0);
        cbGrid.AppendChild(cbCol1);

        var toggleBtn = new FrameworkElementFactory(typeof(ToggleButton)) { Name = "ToggleButton" };
        toggleBtn.SetValue(Grid.ColumnSpanProperty, 2);
        toggleBtn.SetValue(UIElement.FocusableProperty, false);
        toggleBtn.SetValue(ButtonBase.ClickModeProperty, ClickMode.Press);
        toggleBtn.SetValue(Control.TemplateProperty, toggleTemplate);
        toggleBtn.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(ComboBox.IsDropDownOpen))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent),
            Mode = BindingMode.TwoWay
        });
        cbGrid.AppendChild(toggleBtn);

        var contentSite = new FrameworkElementFactory(typeof(ContentPresenter)) { Name = "ContentSite" };
        contentSite.SetValue(Grid.ColumnProperty, 0);
        contentSite.SetValue(UIElement.IsHitTestVisibleProperty, false);
        contentSite.SetBinding(ContentPresenter.ContentProperty, TemplatedBinding(nameof(ComboBox.SelectionBoxItem)));
        contentSite.SetBinding(ContentPresenter.ContentTemplateProperty, TemplatedBinding(nameof(ComboBox.SelectionBoxItemTemplate)));
        contentSite.SetBinding(ContentPresenter.ContentTemplateSelectorProperty, TemplatedBinding(nameof(ComboBox.ItemTemplateSelector)));
        contentSite.SetBinding(FrameworkElement.MarginProperty, TemplatedBinding(nameof(Control.Padding)));
        contentSite.SetBinding(FrameworkElement.VerticalAlignmentProperty, TemplatedBinding(nameof(Control.VerticalContentAlignment)));
        contentSite.SetBinding(FrameworkElement.HorizontalAlignmentProperty, TemplatedBinding(nameof(Control.HorizontalContentAlignment)));
        cbGrid.AppendChild(contentSite);

        var editableBox = new FrameworkElementFactory(typeof(TextBox)) { Name = "PART_EditableTextBox" };
        editableBox.SetValue(Grid.ColumnProperty, 0);
        editableBox.SetValue(FrameworkElement.StyleProperty, null);
        editableBox.SetValue(Control.BackgroundProperty, Brushes.Transparent);
        editableBox.SetValue(Control.BorderThicknessProperty, new Thickness(0));
        editableBox.SetValue(Control.PaddingProperty, new Thickness(0));
        editableBox.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 4, 4, 4));
        editableBox.SetValue(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center);
        editableBox.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        editableBox.SetValue(UIElement.FocusableProperty, true);
        editableBox.SetBinding(Control.ForegroundProperty, TemplatedBinding(nameof(Control.Foreground)));
        editableBox.SetValue(TextBoxBase.CaretBrushProperty, DeskSpaceDesignV283.Solid(accentTextColor));
        editableBox.SetValue(TextBoxBase.SelectionBrushProperty, DeskSpaceDesignV283.Solid(p.AccentSoft));
        editableBox.SetBinding(TextBoxBase.IsReadOnlyProperty, TemplatedBinding(nameof(ComboBox.IsReadOnly)));
        cbGrid.AppendChild(editableBox);

        var popup = new FrameworkElementFactory(typeof(Popup)) { Name = "PART_Popup" };
        popup.SetValue(Popup.AllowsTransparencyProperty, true);
        popup.SetValue(Popup.PlacementProperty, PlacementMode.Bottom);
        popup.SetValue(Popup.PopupAnimationProperty, PopupAnimation.Slide);
        popup.SetValue(UIElement.FocusableProperty, false);
        popup.SetBinding(Popup.IsOpenProperty, TemplatedBinding(nameof(ComboBox.IsDropDownOpen)));

        var dropBorder = new FrameworkElementFactory(typeof(Border)) { Name = "DropDownBorder" };
        dropBorder.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 4));
        dropBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        dropBorder.SetValue(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Raised));
        dropBorder.SetValue(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Border));
        dropBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        dropBorder.SetValue(Border.PaddingProperty, new Thickness(2));
        dropBorder.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        dropBorder.SetBinding(FrameworkElement.MinWidthProperty, new Binding(nameof(FrameworkElement.ActualWidth))
        {
            ElementName = "ComboChrome"
        });
        dropBorder.SetBinding(FrameworkElement.MaxHeightProperty, TemplatedBinding(nameof(ComboBox.MaxDropDownHeight)));

        var dropScroll = new FrameworkElementFactory(typeof(ScrollViewer));
        dropScroll.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        var itemsPresenter = new FrameworkElementFactory(typeof(ItemsPresenter));
        itemsPresenter.SetValue(KeyboardNavigation.DirectionalNavigationProperty, KeyboardNavigationMode.Contained);
        dropScroll.AppendChild(itemsPresenter);
        dropBorder.AppendChild(dropScroll);
        popup.AppendChild(dropBorder);
        cbGrid.AppendChild(popup);
        cbChrome.AppendChild(cbGrid);

        var cbTpl = new ControlTemplate(typeof(ComboBox)) { VisualTree = cbChrome };
        var cbEditable = new Trigger { Property = ComboBox.IsEditableProperty, Value = true };
        cbEditable.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "PART_EditableTextBox"));
        cbEditable.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Hidden, "ContentSite"));
        cbTpl.Triggers.Add(cbEditable);
        var cbHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        cbHover.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "ComboChrome"));
        cbTpl.Triggers.Add(cbHover);
        var cbOpen = new Trigger { Property = ComboBox.IsDropDownOpenProperty, Value = true };
        cbOpen.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "ComboChrome"));
        cbTpl.Triggers.Add(cbOpen);
        var cbDisabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        cbDisabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.48, "ComboChrome"));
        cbTpl.Triggers.Add(cbDisabled);

        var cbStyle = new Style(typeof(ComboBox));
        cbStyle.Setters.Add(new Setter(Control.BackgroundProperty, DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.InputBg(p))));
        cbStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        cbStyle.Setters.Add(new Setter(Control.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Border)));
        cbStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        cbStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 6, 4, 6)));
        cbStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 36.0));
        cbStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        cbStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
        cbStyle.Setters.Add(new Setter(FrameworkElement.CursorProperty, System.Windows.Input.Cursors.Hand));
        cbStyle.Setters.Add(new Setter(Control.TemplateProperty, cbTpl));
        window.Resources[typeof(ComboBox)] = cbStyle;

        // 3. Fluent TextBox with rounded chrome + template-integrated PlaceholderText
        var tbBorder = new FrameworkElementFactory(typeof(Border)) { Name = "TbBorder" };
        tbBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        tbBorder.SetBinding(Border.BackgroundProperty, TemplatedBinding(nameof(Control.Background)));
        tbBorder.SetBinding(Border.BorderBrushProperty, TemplatedBinding(nameof(Control.BorderBrush)));
        tbBorder.SetBinding(Border.BorderThicknessProperty, TemplatedBinding(nameof(Control.BorderThickness)));
        tbBorder.SetBinding(Border.PaddingProperty, TemplatedBinding(nameof(Control.Padding)));
        tbBorder.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

        var tbGrid = new FrameworkElementFactory(typeof(Grid));
        var tbHost = new FrameworkElementFactory(typeof(ScrollViewer)) { Name = "PART_ContentHost" };
        tbHost.SetValue(FrameworkElement.MarginProperty, new Thickness(0));
        tbHost.SetValue(UIElement.FocusableProperty, false);
        tbHost.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        tbHost.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        tbGrid.AppendChild(tbHost);

        var tbHint = new FrameworkElementFactory(typeof(TextBlock)) { Name = "Watermark" };
        tbHint.SetValue(UIElement.IsHitTestVisibleProperty, false);
        tbHint.SetValue(TextBlock.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Muted));
        tbHint.SetValue(UIElement.OpacityProperty, 0.72);
        tbHint.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        tbHint.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 0, 2, 0));
        tbHint.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        tbHint.SetBinding(FrameworkElement.VerticalAlignmentProperty, TemplatedBinding(nameof(Control.VerticalContentAlignment)));
        tbHint.SetBinding(TextBlock.TextProperty, new Binding
        {
            Path = new PropertyPath("(0)", PlaceholderTextProperty),
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        tbGrid.AppendChild(tbHint);
        tbBorder.AppendChild(tbGrid);

        var tbTpl = new ControlTemplate(typeof(TextBox)) { VisualTree = tbBorder };
        var tbEmpty = new Trigger { Property = TextBox.TextProperty, Value = string.Empty };
        tbEmpty.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "Watermark"));
        tbTpl.Triggers.Add(tbEmpty);
        var tbMulti = new Trigger { Property = TextBoxBase.AcceptsReturnProperty, Value = true };
        tbMulti.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap, "Watermark"));
        tbMulti.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(2, 1, 2, 0), "Watermark"));
        tbTpl.Triggers.Add(tbMulti);
        var tbHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        tbHover.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "TbBorder"));
        tbTpl.Triggers.Add(tbHover);
        var tbFocused = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        tbFocused.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "TbBorder"));
        tbTpl.Triggers.Add(tbFocused);
        var tbDisabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        tbDisabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.55, "TbBorder"));
        tbTpl.Triggers.Add(tbDisabled);

        var tbStyle = new Style(typeof(TextBox));
        tbStyle.Setters.Add(new Setter(Control.BackgroundProperty, DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.InputBg(p))));
        tbStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        tbStyle.Setters.Add(new Setter(Control.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Border)));
        tbStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        tbStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 7, 10, 7)));
        tbStyle.Setters.Add(new Setter(TextBoxBase.CaretBrushProperty, DeskSpaceDesignV283.Solid(accentTextColor)));
        tbStyle.Setters.Add(new Setter(TextBoxBase.SelectionBrushProperty, DeskSpaceDesignV283.Solid(p.AccentSoft)));
        tbStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 36.0));
        var tbSingleLine = new Trigger { Property = TextBoxBase.AcceptsReturnProperty, Value = false };
        tbSingleLine.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        tbStyle.Triggers.Add(tbSingleLine);
        tbStyle.Setters.Add(new Setter(Control.TemplateProperty, tbTpl));
        window.Resources[typeof(TextBox)] = tbStyle;

        // 4. Fluent PasswordBox (preserving PasswordBox.CaretBrushProperty and SelectionBrushProperty setters)
        var pbBorder = new FrameworkElementFactory(typeof(Border)) { Name = "PbBorder" };
        pbBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        pbBorder.SetBinding(Border.BackgroundProperty, TemplatedBinding(nameof(Control.Background)));
        pbBorder.SetBinding(Border.BorderBrushProperty, TemplatedBinding(nameof(Control.BorderBrush)));
        pbBorder.SetBinding(Border.BorderThicknessProperty, TemplatedBinding(nameof(Control.BorderThickness)));
        pbBorder.SetBinding(Border.PaddingProperty, TemplatedBinding(nameof(Control.Padding)));
        pbBorder.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        var pbHost = new FrameworkElementFactory(typeof(ScrollViewer)) { Name = "PART_ContentHost" };
        pbHost.SetValue(FrameworkElement.MarginProperty, new Thickness(0));
        pbHost.SetValue(UIElement.FocusableProperty, false);
        pbHost.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        pbHost.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        pbHost.SetBinding(FrameworkElement.VerticalAlignmentProperty, TemplatedBinding(nameof(Control.VerticalContentAlignment)));
        pbBorder.AppendChild(pbHost);

        var pbTpl = new ControlTemplate(typeof(PasswordBox)) { VisualTree = pbBorder };
        var pbHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        pbHover.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "PbBorder"));
        pbTpl.Triggers.Add(pbHover);
        var pbFocused = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        pbFocused.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "PbBorder"));
        pbTpl.Triggers.Add(pbFocused);
        var pbDisabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        pbDisabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.55, "PbBorder"));
        pbTpl.Triggers.Add(pbDisabled);

        var pbStyle = new Style(typeof(PasswordBox));
        pbStyle.Setters.Add(new Setter(Control.BackgroundProperty, DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.InputBg(p))));
        pbStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        pbStyle.Setters.Add(new Setter(Control.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Border)));
        pbStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        pbStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 7, 10, 7)));
        pbStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 36.0));
        pbStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        pbStyle.Setters.Add(new Setter(PasswordBox.CaretBrushProperty, DeskSpaceDesignV283.Solid(accentTextColor)));
        pbStyle.Setters.Add(new Setter(PasswordBox.SelectionBrushProperty, DeskSpaceDesignV283.Solid(p.AccentSoft)));
        pbStyle.Setters.Add(new Setter(Control.TemplateProperty, pbTpl));
        window.Resources[typeof(PasswordBox)] = pbStyle;

        // 5. Fluent CheckBox
        var ckRoot = new FrameworkElementFactory(typeof(StackPanel)) { Name = "CkRoot" };
        ckRoot.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        ckRoot.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var ckBox = new FrameworkElementFactory(typeof(Border)) { Name = "CkChrome" };
        ckBox.SetValue(FrameworkElement.WidthProperty, 18.0);
        ckBox.SetValue(FrameworkElement.HeightProperty, 18.0);
        ckBox.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        ckBox.SetValue(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.InputBg(p)));
        ckBox.SetValue(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Border));
        ckBox.SetValue(Border.BorderThicknessProperty, new Thickness(1.2));
        ckBox.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
        ckBox.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        ckBox.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

        var ckMark = new FrameworkElementFactory(typeof(WpfPath)) { Name = "CkMark" };
        ckMark.SetValue(WpfPath.DataProperty, Geometry.Parse("M 3 8 L 6.5 11.5 L 12.5 4"));
        ckMark.SetValue(Shape.StrokeProperty, DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.OnAccent(p.Accent, p.HighContrast)));
        ckMark.SetValue(Shape.StrokeThicknessProperty, 2.0);
        ckMark.SetValue(Shape.StrokeStartLineCapProperty, PenLineCap.Round);
        ckMark.SetValue(Shape.StrokeEndLineCapProperty, PenLineCap.Round);
        ckMark.SetValue(Shape.StrokeLineJoinProperty, PenLineJoin.Round);
        ckMark.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        ckBox.AppendChild(ckMark);
        ckRoot.AppendChild(ckBox);

        var ckCp = new FrameworkElementFactory(typeof(ContentPresenter));
        ckCp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        ckCp.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        ckRoot.AppendChild(ckCp);

        var ckTpl = new ControlTemplate(typeof(CheckBox)) { VisualTree = ckRoot };
        var ckChecked = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        ckChecked.Setters.Add(new Setter(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Accent), "CkChrome"));
        ckChecked.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "CkChrome"));
        ckChecked.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "CkMark"));
        ckTpl.Triggers.Add(ckChecked);
        var ckHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        ckHover.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "CkChrome"));
        ckTpl.Triggers.Add(ckHover);
        var ckDisabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        ckDisabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "CkRoot"));
        ckTpl.Triggers.Add(ckDisabled);

        var ckStyle = new Style(typeof(CheckBox));
        ckStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        ckStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        ckStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 24.0));
        ckStyle.Setters.Add(new Setter(FrameworkElement.CursorProperty, System.Windows.Input.Cursors.Hand));
        ckStyle.Setters.Add(new Setter(Control.TemplateProperty, ckTpl));
        window.Resources[typeof(CheckBox)] = ckStyle;

        // 6. Fluent ListBox & ListBoxItem
        var lbiBorder = new FrameworkElementFactory(typeof(Border)) { Name = "LbiChrome" };
        lbiBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        lbiBorder.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 2, 2, 2));
        lbiBorder.SetBinding(Border.BackgroundProperty, TemplatedBinding(nameof(Control.Background)));
        lbiBorder.SetBinding(Border.BorderBrushProperty, TemplatedBinding(nameof(Control.BorderBrush)));
        lbiBorder.SetBinding(Border.BorderThicknessProperty, TemplatedBinding(nameof(Control.BorderThickness)));
        lbiBorder.SetBinding(Border.PaddingProperty, TemplatedBinding(nameof(Control.Padding)));
        var lbiCp = new FrameworkElementFactory(typeof(ContentPresenter));
        lbiCp.SetBinding(FrameworkElement.HorizontalAlignmentProperty, TemplatedBinding(nameof(Control.HorizontalContentAlignment)));
        lbiCp.SetBinding(FrameworkElement.VerticalAlignmentProperty, TemplatedBinding(nameof(Control.VerticalContentAlignment)));
        lbiBorder.AppendChild(lbiCp);

        var lbiTpl = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = lbiBorder };
        var lbiHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        lbiHover.Setters.Add(new Setter(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Hover), "LbiChrome"));
        lbiTpl.Triggers.Add(lbiHover);
        var lbiSel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        lbiSel.Setters.Add(new Setter(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(p.AccentSoft), "LbiChrome"));
        lbiSel.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(selectedBorderColor), "LbiChrome"));
        lbiSel.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        lbiTpl.Triggers.Add(lbiSel);

        var lbiStyle = new Style(typeof(ListBoxItem));
        lbiStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        lbiStyle.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        lbiStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        lbiStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 7, 10, 7)));
        lbiStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        lbiStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        lbiStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        lbiStyle.Setters.Add(new Setter(Control.TemplateProperty, lbiTpl));
        window.Resources[typeof(ListBoxItem)] = lbiStyle;

        var lbChrome = new FrameworkElementFactory(typeof(Border));
        lbChrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        lbChrome.SetBinding(Border.BackgroundProperty, TemplatedBinding(nameof(Control.Background)));
        lbChrome.SetBinding(Border.BorderBrushProperty, TemplatedBinding(nameof(Control.BorderBrush)));
        lbChrome.SetBinding(Border.BorderThicknessProperty, TemplatedBinding(nameof(Control.BorderThickness)));
        lbChrome.SetBinding(Border.PaddingProperty, TemplatedBinding(nameof(Control.Padding)));
        lbChrome.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        var lbScroll = new FrameworkElementFactory(typeof(ScrollViewer));
        lbScroll.SetValue(UIElement.FocusableProperty, false);
        lbScroll.SetBinding(ScrollViewer.HorizontalScrollBarVisibilityProperty, new Binding
        {
            Path = new PropertyPath(ScrollViewer.HorizontalScrollBarVisibilityProperty),
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        lbScroll.SetBinding(ScrollViewer.VerticalScrollBarVisibilityProperty, new Binding
        {
            Path = new PropertyPath(ScrollViewer.VerticalScrollBarVisibilityProperty),
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        var lbItems = new FrameworkElementFactory(typeof(ItemsPresenter));
        lbItems.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        lbScroll.AppendChild(lbItems);
        lbChrome.AppendChild(lbScroll);

        var lbStyle = new Style(typeof(ListBox));
        lbStyle.Setters.Add(new Setter(Control.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Surface)));
        lbStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        lbStyle.Setters.Add(new Setter(Control.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Border)));
        lbStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        lbStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4)));
        lbStyle.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBox)) { VisualTree = lbChrome }));
        window.Resources[typeof(ListBox)] = lbStyle;

        // 7. Fluent Top TabItem & TabControl (MainWindow.MainTabs overrides with left rail)
        var tiChrome = new FrameworkElementFactory(typeof(Border)) { Name = "TiChrome" };
        tiChrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        tiChrome.SetBinding(Border.BackgroundProperty, TemplatedBinding(nameof(Control.Background)));
        tiChrome.SetBinding(Border.BorderBrushProperty, TemplatedBinding(nameof(Control.BorderBrush)));
        tiChrome.SetBinding(Border.BorderThicknessProperty, TemplatedBinding(nameof(Control.BorderThickness)));
        tiChrome.SetBinding(Border.PaddingProperty, TemplatedBinding(nameof(Control.Padding)));
        var tiStack = new FrameworkElementFactory(typeof(StackPanel));
        tiStack.SetValue(StackPanel.OrientationProperty, Orientation.Vertical);
        var tiCp = new FrameworkElementFactory(typeof(ContentPresenter));
        tiCp.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        tiCp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        tiCp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        tiCp.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        var tiBar = new FrameworkElementFactory(typeof(Border)) { Name = "TiBar" };
        tiBar.SetValue(FrameworkElement.HeightProperty, 2.5);
        tiBar.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
        tiBar.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 4, 2, 0));
        tiBar.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        tiStack.AppendChild(tiCp);
        tiStack.AppendChild(tiBar);
        tiChrome.AppendChild(tiStack);

        var tiTpl = new ControlTemplate(typeof(TabItem)) { VisualTree = tiChrome };
        var tiHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        tiHover.Setters.Add(new Setter(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Hover), "TiChrome"));
        tiHover.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        tiTpl.Triggers.Add(tiHover);
        var tiSelected = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
        tiSelected.Setters.Add(new Setter(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Raised), "TiChrome"));
        tiSelected.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(selectedBorderColor), "TiChrome"));
        tiSelected.Setters.Add(new Setter(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Accent), "TiBar"));
        tiSelected.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(accentTextColor)));
        tiTpl.Triggers.Add(tiSelected);
        var tiFocus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        tiFocus.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "TiChrome"));
        tiTpl.Triggers.Add(tiFocus);

        var tiStyle = new Style(typeof(TabItem));
        tiStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        tiStyle.Setters.Add(new Setter(Control.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Border)));
        tiStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        tiStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Muted)));
        tiStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(14, 7, 14, 5)));
        tiStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0)));
        tiStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        tiStyle.Setters.Add(new Setter(Control.FontSizeProperty, 13.0));
        tiStyle.Setters.Add(new Setter(FrameworkElement.CursorProperty, System.Windows.Input.Cursors.Hand));
        tiStyle.Setters.Add(new Setter(Control.TemplateProperty, tiTpl));
        window.Resources[typeof(TabItem)] = tiStyle;

        var tcDock = new FrameworkElementFactory(typeof(DockPanel));
        tcDock.SetValue(KeyboardNavigation.TabNavigationProperty, KeyboardNavigationMode.Local);
        var tcHdr = new FrameworkElementFactory(typeof(TabPanel)) { Name = "HeaderPanel" };
        tcHdr.SetValue(DockPanel.DockProperty, Dock.Top);
        tcHdr.SetValue(Panel.IsItemsHostProperty, true);
        tcHdr.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 10));
        tcHdr.SetValue(KeyboardNavigation.TabIndexProperty, 1);
        tcDock.AppendChild(tcHdr);
        var tcHost = new FrameworkElementFactory(typeof(ContentPresenter)) { Name = "PART_SelectedContentHost" };
        tcHost.SetValue(ContentPresenter.ContentSourceProperty, "SelectedContent");
        tcHost.SetBinding(FrameworkElement.MarginProperty, TemplatedBinding(nameof(Control.Padding)));
        tcDock.AppendChild(tcHost);

        var tcStyle = new Style(typeof(TabControl));
        tcStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        tcStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        tcStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        tcStyle.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(TabControl)) { VisualTree = tcDock }));
        window.Resources[typeof(TabControl)] = tcStyle;

        // 8. Slim Fluent ScrollBar
        var sbStyle = new Style(typeof(ScrollBar));
        sbStyle.Setters.Add(new Setter(FrameworkElement.OverridesDefaultStyleProperty, true));
        sbStyle.Setters.Add(new Setter(UIElement.SnapsToDevicePixelsProperty, true));
        sbStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        var sbVert = new Trigger { Property = ScrollBar.OrientationProperty, Value = Orientation.Vertical };
        sbVert.Setters.Add(new Setter(FrameworkElement.WidthProperty, 10.0));
        sbVert.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 10.0));
        sbVert.Setters.Add(new Setter(Control.TemplateProperty, BuildFluentScrollBarTemplate(Orientation.Vertical, p)));
        sbStyle.Triggers.Add(sbVert);
        var sbHoriz = new Trigger { Property = ScrollBar.OrientationProperty, Value = Orientation.Horizontal };
        sbHoriz.Setters.Add(new Setter(FrameworkElement.HeightProperty, 10.0));
        sbHoriz.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 10.0));
        sbHoriz.Setters.Add(new Setter(Control.TemplateProperty, BuildFluentScrollBarTemplate(Orientation.Horizontal, p)));
        sbStyle.Triggers.Add(sbHoriz);
        window.Resources[typeof(ScrollBar)] = sbStyle;
    }

    private static ControlTemplate CreateLeftRailTabControlTemplate()
    {
        var grid = new FrameworkElementFactory(typeof(Grid));
        grid.SetValue(KeyboardNavigation.TabNavigationProperty, KeyboardNavigationMode.Local);
        var colRail = new FrameworkElementFactory(typeof(ColumnDefinition));
        colRail.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
        var colBody = new FrameworkElementFactory(typeof(ColumnDefinition));
        colBody.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
        grid.AppendChild(colRail);
        grid.AppendChild(colBody);

        var railScroll = new FrameworkElementFactory(typeof(ScrollViewer));
        railScroll.SetValue(Grid.ColumnProperty, 0);
        railScroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        railScroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        railScroll.SetValue(UIElement.FocusableProperty, false);
        railScroll.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 6, 4, 6));

        var railStack = new FrameworkElementFactory(typeof(StackPanel));
        railStack.SetValue(StackPanel.OrientationProperty, Orientation.Vertical);
        railStack.SetValue(Panel.IsItemsHostProperty, true);
        railStack.SetValue(FrameworkElement.WidthProperty, 194.0);
        railStack.SetValue(KeyboardNavigation.TabNavigationProperty, KeyboardNavigationMode.Local);
        railScroll.AppendChild(railStack);
        grid.AppendChild(railScroll);

        var contentBorder = new FrameworkElementFactory(typeof(Border));
        contentBorder.SetValue(Grid.ColumnProperty, 1);
        contentBorder.SetBinding(Border.BackgroundProperty, TemplatedBinding(nameof(Control.Background)));
        contentBorder.SetBinding(Border.BorderBrushProperty, TemplatedBinding(nameof(Control.BorderBrush)));
        contentBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1, 0, 0, 0));

        var host = new FrameworkElementFactory(typeof(ContentPresenter)) { Name = "PART_SelectedContentHost" };
        host.SetValue(ContentPresenter.ContentSourceProperty, "SelectedContent");
        contentBorder.AppendChild(host);
        grid.AppendChild(contentBorder);

        return new ControlTemplate(typeof(TabControl)) { VisualTree = grid };
    }

    private static void ApplyMainWindowChrome(MainWindow window, DeskSpaceDesignV283.Palette p)
    {
        window.Background = DeskSpaceDesignV283.Solid(p.Navigation);

        if (window.Content is DockPanel rootDock)
        {
            foreach (UIElement child in rootDock.Children)
            {
                if (child is Border header && DockPanel.GetDock(header) == Dock.Top)
                {
                    header.Background = DeskSpaceDesignV283.Solid(
                        p.HighContrast ? p.Navigation : (p.Dark ? p.Navigation : p.Raised));
                    header.BorderBrush = DeskSpaceDesignV283.Solid(p.Border);
                    header.BorderThickness = new Thickness(0, 0, 0, 1);

                    if (header.Child is DockPanel headerDock)
                    {
                        foreach (UIElement hChild in headerDock.Children)
                        {
                            if (hChild is StackPanel leftStack)
                            {
                                foreach (UIElement sItem in leftStack.Children)
                                {
                                    if (sItem is TextBlock titleTb)
                                        titleTb.Foreground = DeskSpaceDesignV283.Solid(p.Text);
                                }
                            }
                            else if (hChild is TextBlock rightTb)
                            {
                                rightTb.Foreground = DeskSpaceDesignV283.Solid(p.Muted);
                            }
                        }
                    }
                }
                else if (child is StatusBar statusBar)
                {
                    statusBar.Background = DeskSpaceDesignV283.Solid(p.Navigation);
                    statusBar.Foreground = DeskSpaceDesignV283.Solid(p.Muted);
                    statusBar.BorderBrush = DeskSpaceDesignV283.Solid(p.Border);
                }
            }
        }

        if (window.VersionButton != null)
        {
            window.VersionButton.Background = DeskSpaceDesignV283.Solid(p.AccentSoft);
            window.VersionButton.Foreground = DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.AccentText(p));
            window.VersionButton.BorderBrush = DeskSpaceDesignV283.Solid(
                p.HighContrast ? p.Border : DeskSpaceAppearanceV148.Mix(p.Accent, p.Border, 0.50));
            window.VersionButton.BorderThickness = new Thickness(1);
        }

        if (window.StatusText != null)
            window.StatusText.Foreground = DeskSpaceDesignV283.Solid(p.Muted);

        if (window.MainTabs != null)
        {
            window.MainTabs.Background = DeskSpaceDesignV283.Solid(p.Surface);
            window.MainTabs.Foreground = DeskSpaceDesignV283.Solid(p.Text);
            window.MainTabs.BorderBrush = DeskSpaceDesignV283.Solid(p.Border);
            window.MainTabs.Template = CreateLeftRailTabControlTemplate();
            window.MainTabs.ItemContainerStyle = CreateFluentTabItemStyle(p);

            HarmonizeStaticMainWindowSurfaces(window, p);

            foreach (var tab in window.MainTabs.Items.OfType<TabItem>())
            {
                string? tag = tab.Tag as string;
                if (string.Equals(tag, "Excel", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(tag, "Information", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (tab.Content is DependencyObject contentRoot)
                    RetintMainTabTextBlocks(contentRoot, p);
            }

            // Protect Reminders tab list height on shorter windows by wrapping tall Dock.Top header form
            var remTab = window.MainTabs.Items.OfType<TabItem>()
                .FirstOrDefault(t => string.Equals(t.Tag as string, "Reminders", StringComparison.OrdinalIgnoreCase));
            if (remTab?.Content is DockPanel remDock)
            {
                if (window.RemindersList != null)
                    window.RemindersList.MinHeight = Math.Max(window.RemindersList.MinHeight, 150);

                var topChild = remDock.Children.Cast<UIElement>()
                    .FirstOrDefault(el => DockPanel.GetDock(el) == Dock.Top);
                if (topChild is StackPanel remTopStack && !Equals(remTopStack.Tag, RemindersWrappedTag))
                {
                    remTopStack.Tag = RemindersWrappedTag;
                    remDock.Children.Remove(remTopStack);
                    var remTopScroll = new ScrollViewer
                    {
                        MaxHeight = 310,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        Margin = new Thickness(0, 0, 0, 8),
                        Content = remTopStack
                    };
                    DockPanel.SetDock(remTopScroll, Dock.Top);
                    remDock.Children.Insert(0, remTopScroll);
                }
            }

            if (window.FindName("EventTitle") is TextBox eventTitleBox)
                AttachPlaceholder(eventTitleBox, "Event title…");
            if (window.FindName("ReminderTitle") is TextBox remTitleBox)
                AttachPlaceholder(remTitleBox, "Reminder or task title…");
            if (window.NoteTitle != null)
                AttachPlaceholder(window.NoteTitle, "Note title…");
            if (window.SnippetName != null)
                AttachPlaceholder(window.SnippetName, "Snippet name…");
        }

        if (window.GridEditor != null)
        {
            window.GridEditor.Background = DeskSpaceDesignV283.Solid(p.Surface);
            window.GridEditor.Foreground = DeskSpaceDesignV283.Solid(p.Text);
            window.GridEditor.RowBackground = DeskSpaceDesignV283.Solid(p.Surface);
            window.GridEditor.AlternatingRowBackground = DeskSpaceDesignV283.Solid(p.Raised);
            window.GridEditor.BorderBrush = DeskSpaceDesignV283.Solid(p.Border);
            window.GridEditor.HorizontalGridLinesBrush = DeskSpaceDesignV283.Solid(p.Border);
            window.GridEditor.VerticalGridLinesBrush = DeskSpaceDesignV283.Solid(p.Border);

            var hdrStyle = new Style(typeof(DataGridColumnHeader));
            hdrStyle.Setters.Add(new Setter(Control.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Navigation)));
            hdrStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
            hdrStyle.Setters.Add(new Setter(Control.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Border)));
            hdrStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            hdrStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
            window.GridEditor.ColumnHeaderStyle = hdrStyle;

            var rowHdrStyle = new Style(typeof(DataGridRowHeader));
            rowHdrStyle.Setters.Add(new Setter(Control.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Navigation)));
            rowHdrStyle.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Muted)));
            rowHdrStyle.Setters.Add(new Setter(Control.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Border)));
            rowHdrStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            window.GridEditor.RowHeaderStyle = rowHdrStyle;
        }

        if (window.GridWarning != null)
            window.GridWarning.Foreground = DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.Danger(p));
    }

    private static void HarmonizeStaticMainWindowSurfaces(MainWindow window, DeskSpaceDesignV283.Palette p)
    {
        if (window.MainTabs == null)
            return;

        // 1. Harmonize R349 Hero Banner and Launch Pad card inside the Home tab
        var homeTab = window.MainTabs.Items.OfType<TabItem>()
            .FirstOrDefault(t => string.Equals(t.Tag as string, "Home", StringComparison.OrdinalIgnoreCase));
        if (homeTab?.Content is ScrollViewer homeScroll && homeScroll.Content is StackPanel homeStack)
        {
            homeScroll.Background = DeskSpaceDesignV283.Solid(p.Surface);
            foreach (UIElement child in homeStack.Children)
            {
                if (child is Border border &&
                    !Equals(border.Tag, BentoContainerTag))
                {
                    if (border.CornerRadius.TopLeft >= 18 && border.Child is StackPanel heroStack)
                    {
                        border.Tag = HeroBannerTag;
                        if (p.HighContrast)
                        {
                            border.Background = DeskSpaceDesignV283.Solid(p.Navigation);
                            border.BorderBrush = DeskSpaceDesignV283.Solid(p.Text);
                        }
                        else
                        {
                            Color g0 = p.Dark
                                ? DeskSpaceAppearanceV148.Mix(p.Accent, Color.FromRgb(25, 32, 48), 0.72)
                                : DeskSpaceAppearanceV148.Mix(p.Accent, Color.FromRgb(22, 28, 45), 0.72);
                            Color g1 = p.Dark
                                ? Color.FromRgb(22, 28, 42)
                                : DeskSpaceAppearanceV148.Mix(p.Accent, Color.FromRgb(15, 23, 42), 0.84);
                            Color g2 = p.Dark
                                ? DeskSpaceAppearanceV148.Mix(p.Accent, Color.FromRgb(32, 40, 60), 0.78)
                                : DeskSpaceAppearanceV148.Mix(p.Accent, Color.FromRgb(36, 44, 68), 0.66);
                            var grad = new LinearGradientBrush(
                                new GradientStopCollection
                                {
                                    new GradientStop(g0, 0),
                                    new GradientStop(g1, 0.55),
                                    new GradientStop(g2, 1)
                                },
                                new Point(0, 0),
                                new Point(1, 0));
                            grad.Freeze();
                            border.Background = grad;
                            border.BorderBrush = DeskSpaceDesignV283.Solid(
                                DeskSpaceAppearanceV148.Mix(p.Accent, p.Dark ? p.Border : Color.FromRgb(51, 65, 85), 0.5));
                        }

                        var heroTexts = heroStack.Children.OfType<TextBlock>().ToList();
                        if (heroTexts.Count > 0)
                        {
                            heroTexts[0].Foreground = DeskSpaceDesignV283.Solid(
                                p.HighContrast ? p.Text : DeskSpaceAppearanceV148.Mix(p.Accent, Colors.White, 0.68));
                        }
                        if (heroTexts.Count > 1)
                        {
                            heroTexts[1].Foreground = DeskSpaceDesignV283.Solid(
                                p.HighContrast ? p.Text : Colors.White);
                        }
                        for (int i = 2; i < heroTexts.Count; i++)
                        {
                            heroTexts[i].Foreground = DeskSpaceDesignV283.Solid(
                                p.HighContrast ? p.Text : Color.FromRgb(215, 224, 238));
                        }
                    }
                    else if (border.CornerRadius.TopLeft >= 15 && border.Child is WrapPanel)
                    {
                        border.Background = DeskSpaceDesignV283.Solid(p.Raised);
                        border.BorderBrush = DeskSpaceDesignV283.Solid(p.Border);
                    }
                }
            }
        }

        // 2. Harmonize R351 Settings tab surface and inherited text foreground
        var settingsTab = window.MainTabs.Items.OfType<TabItem>()
            .FirstOrDefault(t => string.Equals(t.Tag as string, "Settings", StringComparison.OrdinalIgnoreCase));
        if (settingsTab?.Content is ScrollViewer settingsScroll)
        {
            settingsScroll.Background = DeskSpaceDesignV283.Solid(p.Surface);
            if (settingsScroll.Content is StackPanel settingsStack)
                TextElement.SetForeground(settingsStack, DeskSpaceDesignV283.Solid(p.Text));
        }

        if (window.FindName("UpdateChannelPickerV104") is ComboBox channelPicker)
        {
            channelPicker.ClearValue(Control.BackgroundProperty);
            channelPicker.ClearValue(Control.ForegroundProperty);
            channelPicker.ClearValue(Control.BorderBrushProperty);
        }
    }

    private static Style CreateFluentTabItemStyle(DeskSpaceDesignV283.Palette p)
    {
        var style = new Style(typeof(TabItem));
        style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 178.0));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 8, 12, 8)));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(2, 2, 4, 2)));
        style.Setters.Add(new Setter(Control.FontSizeProperty, 13.5));
        style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        style.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Muted)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty, System.Windows.Input.Cursors.Hand));

        var border = new FrameworkElementFactory(typeof(Border)) { Name = "TabChrome" };
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        border.SetBinding(Border.BackgroundProperty, new Binding(nameof(Control.Background))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        border.SetBinding(Border.BorderBrushProperty, new Binding(nameof(Control.BorderBrush))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        border.SetBinding(Border.BorderThicknessProperty, new Binding(nameof(Control.BorderThickness))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        border.SetBinding(Border.PaddingProperty, new Binding(nameof(Control.Padding))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });

        var row = new FrameworkElementFactory(typeof(DockPanel));
        var pill = new FrameworkElementFactory(typeof(Border)) { Name = "ActivePill" };
        pill.SetValue(FrameworkElement.WidthProperty, 3.5);
        pill.SetValue(FrameworkElement.HeightProperty, 18.0);
        pill.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
        pill.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 9, 0));
        pill.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        pill.SetValue(DockPanel.DockProperty, Dock.Left);
        row.AppendChild(pill);

        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        cp.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        row.AppendChild(cp);

        border.AppendChild(row);

        var template = new ControlTemplate(typeof(TabItem)) { VisualTree = border };

        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(p.Text)));
        hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Hover), "TabChrome"));
        template.Triggers.Add(hoverTrigger);

        var selectedBorder = p.HighContrast
            ? p.Accent
            : DeskSpaceAppearanceV148.Mix(p.Accent, p.Border, 0.45);
        var selectedTrigger = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
        selectedTrigger.Setters.Add(new Setter(Control.ForegroundProperty, DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.AccentText(p))));
        selectedTrigger.Setters.Add(new Setter(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(p.AccentSoft), "TabChrome"));
        selectedTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(selectedBorder), "TabChrome"));
        selectedTrigger.Setters.Add(new Setter(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(p.Accent), "ActivePill"));
        template.Triggers.Add(selectedTrigger);

        var focusTrigger = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focusTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "TabChrome"));
        focusTrigger.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2), "TabChrome"));
        template.Triggers.Add(focusTrigger);

        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        return style;
    }

    private static void RetintMainTabTextBlocks(DependencyObject node, DeskSpaceDesignV283.Palette p)
    {
        if (node is FrameworkElement fe &&
            (Equals(fe.Tag, HeroBannerTag) || Equals(fe.Tag, BentoContainerTag)))
            return;

        if (node is TextBlock tb)
        {
            var src = DependencyPropertyHelper.GetValueSource(tb, TextBlock.ForegroundProperty);
            if (src.BaseValueSource == BaseValueSource.Local)
            {
                if (tb.Foreground is SolidColorBrush scb)
                {
                    Color c = scb.Color;
                    // Preserve danger/warning semantic intent while keeping contrast readable
                    if (c == Color.FromRgb(0xA4, 0x3E, 0x1C) ||
                        c == Color.FromRgb(0xFC, 0xA5, 0xA5) ||
                        c == Color.FromRgb(0xB9, 0x1C, 0x1C) ||
                        c == Color.FromRgb(0xF8, 0x71, 0x71) ||
                        c == Color.FromRgb(0xDC, 0x26, 0x26))
                    {
                        tb.Foreground = DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.Danger(p));
                    }
                    else if (c == Color.FromRgb(0xE3, 0xBD, 0x81) ||
                             c == Color.FromRgb(0x92, 0x40, 0x0E) ||
                             c == Color.FromRgb(0xFB, 0xBF, 0x24) ||
                             c == Color.FromRgb(0xB4, 0x53, 0x09))
                    {
                        tb.Foreground = DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.Warning(p));
                    }
                    else if (tb.FontSize >= 16 || tb.FontWeight >= FontWeights.SemiBold)
                    {
                        tb.Foreground = DeskSpaceDesignV283.Solid(p.Text);
                    }
                    else
                    {
                        tb.Foreground = DeskSpaceDesignV283.Solid(p.Muted);
                    }
                }
            }
        }

        foreach (object child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject dep)
                RetintMainTabTextBlocks(dep, p);
        }
    }

    internal static Window CreateModernWindow(string title, double width, double height, Window? owner = null, bool transient = false)
    {
        var wa = SystemParameters.WorkArea;
        double clampedW = Math.Min(width, Math.Max(480, wa.Width * 0.94));
        double clampedH = Math.Min(height, Math.Max(420, wa.Height * 0.92));
        bool hasValidOwner = owner != null && owner.IsLoaded && owner.IsVisible;
        var win = new Window
        {
            Title = title,
            Width = clampedW,
            Height = clampedH,
            MinWidth = Math.Min(clampedW, 640),
            MinHeight = Math.Min(clampedH, 440),
            ShowInTaskbar = !transient,
            WindowStartupLocation = hasValidOwner ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
        };
        if (hasValidOwner)
            win.Owner = owner;

        ApplyToWindow(win, transient);
        return win;
    }

    internal static Border CreateCard(UIElement child, DeskSpaceDesignV283.Palette? palette = null)
    {
        return DeskSpaceDesignV283.Card(child, palette);
    }

    internal static Button CreatePillButton(string text, Action onClick, bool primary = false, string? tooltip = null)
    {
        var p = DeskSpaceDesignV283.Current;
        var btn = new Button
        {
            Content = text,
            Padding = new Thickness(15, 7, 15, 7),
            MinHeight = 32,
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = DeskSpaceDesignV283.Solid(primary ? p.Accent : DeskSpaceDesignV283.SecondaryButtonBg(p)),
            Foreground = DeskSpaceDesignV283.Solid(primary ? DeskSpaceDesignV283.OnAccent(p.Accent, p.HighContrast) : p.Text),
            BorderBrush = DeskSpaceDesignV283.Solid(primary ? p.Accent : p.Border),
            BorderThickness = new Thickness(p.HighContrast ? 2 : 1),
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Medium,
            ToolTip = string.IsNullOrWhiteSpace(tooltip) ? null : tooltip
        };

        var chrome = new FrameworkElementFactory(typeof(Border)) { Name = "PillChrome" };
        chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(16));
        chrome.SetBinding(Border.BackgroundProperty, new Binding(nameof(Control.Background))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        chrome.SetBinding(Border.BorderBrushProperty, new Binding(nameof(Control.BorderBrush))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        chrome.SetBinding(Border.BorderThicknessProperty, new Binding(nameof(Control.BorderThickness))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        chrome.SetBinding(Border.PaddingProperty, new Binding(nameof(Control.Padding))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });

        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        chrome.AppendChild(cp);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = chrome };

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, DeskSpaceDesignV283.Solid(
            primary ? DeskSpaceDesignV283.AccentHover(p) : p.Hover), "PillChrome"));
        hover.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "PillChrome"));
        template.Triggers.Add(hover);

        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "PillChrome"));
        focus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2), "PillChrome"));
        template.Triggers.Add(focus);

        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "PillChrome"));
        template.Triggers.Add(disabled);

        btn.Template = template;
        AutomationProperties.SetName(btn, text);
        btn.Click += (_, _) => onClick?.Invoke();
        return btn;
    }

    internal static TextBlock CreateSectionHeader(string text, DeskSpaceDesignV283.Palette? palette = null)
    {
        var p = palette ?? DeskSpaceDesignV283.Current;
        return new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.AccentText(p)),
            Margin = new Thickness(0, 8, 0, 6)
        };
    }

    internal static void ApplyFadeEntrance(FrameworkElement element)
    {
        if (element == null)
            return;

        if (!DeskSpaceReducedMotionV209.Enabled())
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
            return;
        }

        element.Opacity = 0;
        var anim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        element.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    private sealed class PlaceholderAdorner : Adorner
    {
        private string _placeholder;

        public PlaceholderAdorner(TextBox adornedBox, string placeholder) : base(adornedBox)
        {
            _placeholder = placeholder ?? "";
            IsHitTestVisible = false;
        }

        public void SetText(string placeholder)
        {
            _placeholder = placeholder ?? "";
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            if (AdornedElement is not TextBox tb || !tb.IsVisible || !string.IsNullOrEmpty(tb.Text) || string.IsNullOrEmpty(_placeholder))
                return;
            if (HasTemplateWatermark(tb))
                return;

            var p = DeskSpaceDesignV283.Current;
            var typeface = new Typeface(tb.FontFamily, tb.FontStyle, FontWeights.Normal, tb.FontStretch);
            double fontSize = tb.FontSize > 0 ? tb.FontSize : 12.5;
            double dpi = VisualTreeHelper.GetDpi(tb).PixelsPerDip;
            var formatted = new FormattedText(
                _placeholder,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                fontSize,
                DeskSpaceDesignV283.Solid(p.Muted),
                dpi)
            {
                Trimming = TextTrimming.CharacterEllipsis,
                MaxTextWidth = Math.Max(16, tb.ActualWidth - tb.Padding.Left - tb.Padding.Right - 6),
                MaxTextHeight = Math.Max(22, tb.ActualHeight - 4)
            };

            double x = tb.Padding.Left + 2;
            double y = tb.AcceptsReturn
                ? tb.Padding.Top + 1
                : Math.Max(2, (tb.ActualHeight - formatted.Height) * 0.5);
            if (!tb.IsEnabled)
                drawingContext.PushOpacity(0.55);
            drawingContext.DrawText(formatted, new Point(x, y));
            if (!tb.IsEnabled)
                drawingContext.Pop();
        }
    }

    private static readonly ConditionalWeakTable<TextBox, PlaceholderAdorner> AttachedPlaceholders = new();

    internal static bool HasTemplateWatermark(TextBox? box)
    {
        if (box == null)
            return false;
        try
        {
            box.ApplyTemplate();
            return box.Template?.FindName("Watermark", box) != null;
        }
        catch
        {
            return false;
        }
    }

    internal static void AttachPlaceholder(TextBox box, string placeholder)
    {
        if (box == null)
            return;

        string clean = placeholder ?? "";
        SetPlaceholderText(box, clean);

        if (AttachedPlaceholders.TryGetValue(box, out var existing))
        {
            existing.SetText(clean);
            return;
        }

        var adorner = new PlaceholderAdorner(box, clean);
        AttachedPlaceholders.Add(box, adorner);
        bool hooksAttached = false;

        void TryAttachToLayer()
        {
            if (!box.IsLoaded)
                return;

            var layer = AdornerLayer.GetAdornerLayer(box);

            // When Fluent TextBox template provides its built-in Watermark, never attach Window AdornerLayer
            if (HasTemplateWatermark(box))
            {
                if (layer != null)
                {
                    var existingAdorners = layer.GetAdorners(box);
                    if (existingAdorners != null && existingAdorners.Contains(adorner))
                        layer.Remove(adorner);
                }
                return;
            }

            if (layer == null)
                return;
            var current = layer.GetAdorners(box);
            if (current == null || !current.Contains(adorner))
                layer.Add(adorner);
            adorner.InvalidateVisual();
        }

        void OnThemeChanged() => box.Dispatcher.BeginInvoke(new Action(() => adorner.InvalidateVisual()));

        box.Loaded += (_, _) =>
        {
            TryAttachToLayer();
            if (!hooksAttached)
            {
                hooksAttached = true;
                ThemeChanged += OnThemeChanged;
            }
        };
        box.Unloaded += (_, _) =>
        {
            if (hooksAttached)
            {
                hooksAttached = false;
                ThemeChanged -= OnThemeChanged;
            }
        };
        box.TextChanged += (_, _) => adorner.InvalidateVisual();
        box.IsEnabledChanged += (_, _) => adorner.InvalidateVisual();
        box.IsVisibleChanged += (_, _) =>
        {
            if (box.IsVisible)
                TryAttachToLayer();
            adorner.InvalidateVisual();
        };
        box.SizeChanged += (_, _) => adorner.InvalidateVisual();

        if (box.IsLoaded)
        {
            TryAttachToLayer();
            hooksAttached = true;
            ThemeChanged += OnThemeChanged;
        }
    }

    internal static Grid CreateFormGrid(
        params (string Label, UIElement Control, GridLength Width)[] fields) =>
        CreateFormGrid(12, 8, fields);

    internal static Grid CreateFormGrid(
        double columnGap,
        double bottomMargin,
        params (string Label, UIElement Control, GridLength Width)[] fields)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, bottomMargin) };
        if (fields == null || fields.Length == 0)
            return grid;

        for (int i = 0; i < fields.Length; i++)
        {
            if (i > 0)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(columnGap) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = fields[i].Width });
            int col = i * 2;
            UIElement cell = string.IsNullOrWhiteSpace(fields[i].Label)
                ? fields[i].Control
                : CreateLabeledField(fields[i].Label, fields[i].Control, null, 0);
            if (cell is FrameworkElement fe)
                fe.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetColumn(cell, col);
            grid.Children.Add(cell);
        }
        return grid;
    }

    internal static Border CreateDockedActionBar(
        UIElement? leftContent,
        IEnumerable<UIElement> rightButtons,
        DeskSpaceDesignV283.Palette? palette = null)
    {
        var p = palette ?? DeskSpaceDesignV283.Current;
        var dock = new DockPanel { LastChildFill = true };

        var rightPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (rightButtons != null)
        {
            bool first = true;
            foreach (var btn in rightButtons)
            {
                if (!first && btn is FrameworkElement fe)
                    fe.Margin = new Thickness(8, 0, fe.Margin.Right, 0);
                rightPanel.Children.Add(btn);
                first = false;
            }
        }
        DockPanel.SetDock(rightPanel, Dock.Right);
        dock.Children.Add(rightPanel);

        if (leftContent != null)
        {
            if (leftContent is FrameworkElement lfe)
            {
                lfe.VerticalAlignment = VerticalAlignment.Center;
                lfe.Margin = new Thickness(lfe.Margin.Left, lfe.Margin.Top, Math.Max(12, lfe.Margin.Right), lfe.Margin.Bottom);
            }
            dock.Children.Add(leftContent);
        }

        return new Border
        {
            BorderBrush = DeskSpaceDesignV283.Solid(p.Border),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 10, 0, 0),
            Margin = new Thickness(0, 10, 0, 0),
            Child = dock
        };
    }

    internal static Border CreateListPanel(
        string title,
        ListBox list,
        string emptyMessage,
        out TextBlock countBadge,
        out Border emptyOverlay,
        DeskSpaceDesignV283.Palette? palette = null,
        UIElement? headerRight = null)
    {
        var p = palette ?? DeskSpaceDesignV283.Current;
        var panelDock = new DockPanel { LastChildFill = true };

        var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
        if (headerRight != null)
        {
            DockPanel.SetDock(headerRight, Dock.Right);
            headerDock.Children.Add(headerRight);
        }

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.AccentText(p)),
            VerticalAlignment = VerticalAlignment.Center
        });
        countBadge = new TextBlock
        {
            Text = "0",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = DeskSpaceDesignV283.Solid(p.Muted),
            VerticalAlignment = VerticalAlignment.Center
        };
        titleStack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = DeskSpaceDesignV283.Solid(p.Surface),
            BorderBrush = DeskSpaceDesignV283.Solid(p.Border),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 1, 7, 1),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = countBadge
        });
        headerDock.Children.Add(titleStack);
        DockPanel.SetDock(headerDock, Dock.Top);
        panelDock.Children.Add(headerDock);

        emptyOverlay = new Border
        {
            IsHitTestVisible = false,
            Padding = new Thickness(16),
            Visibility = Visibility.Visible,
            Child = new TextBlock
            {
                Text = emptyMessage,
                FontSize = 12.5,
                Foreground = DeskSpaceDesignV283.Solid(p.Muted),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var hostGrid = new Grid();
        hostGrid.Children.Add(list);
        hostGrid.Children.Add(emptyOverlay);
        panelDock.Children.Add(hostGrid);

        return CreateCard(panelDock, p);
    }

    internal static ScrollViewer CreateCardScrollViewer(UIElement content)
    {
        return new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new Border
            {
                Padding = new Thickness(4, 2, 10, 14),
                Child = content
            }
        };
    }

    internal static Button CreateSwatchButton(Color swatchColor, bool isSelected, Action onClick, string tooltip)
    {
        var p = DeskSpaceDesignV283.Current;
        var btn = new Button
        {
            Width = 26,
            Height = 26,
            Margin = new Thickness(0, 0, 6, 4),
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = DeskSpaceDesignV283.Solid(swatchColor),
            BorderBrush = DeskSpaceDesignV283.Solid(isSelected ? p.Text : p.Border),
            BorderThickness = new Thickness(isSelected ? 2.2 : 1),
            Foreground = DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.OnAccent(swatchColor)),
            Content = isSelected ? "✓" : "",
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            ToolTip = tooltip
        };

        var circle = new FrameworkElementFactory(typeof(Border)) { Name = "SwatchChrome" };
        circle.SetValue(Border.CornerRadiusProperty, new CornerRadius(13));
        circle.SetBinding(Border.BackgroundProperty, TemplatedBinding(nameof(Control.Background)));
        circle.SetBinding(Border.BorderBrushProperty, TemplatedBinding(nameof(Control.BorderBrush)));
        circle.SetBinding(Border.BorderThicknessProperty, TemplatedBinding(nameof(Control.BorderThickness)));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        circle.AppendChild(cp);

        var tpl = new ControlTemplate(typeof(Button)) { VisualTree = circle };
        var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        over.Setters.Add(new Setter(Border.BorderBrushProperty, DeskSpaceDesignV283.Solid(p.Accent), "SwatchChrome"));
        over.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2.2), "SwatchChrome"));
        tpl.Triggers.Add(over);

        btn.Template = tpl;
        AutomationProperties.SetName(btn, tooltip);
        btn.Click += (_, _) => onClick?.Invoke();
        return btn;
    }

    internal static StackPanel CreateLabeledField(
        string label,
        UIElement control,
        DeskSpaceDesignV283.Palette? palette = null,
        double bottomMargin = 6)
    {
        var p = palette ?? DeskSpaceDesignV283.Current;
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, bottomMargin) };
        stack.Children.Add(new TextBlock
        {
            Text = label ?? "",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = DeskSpaceDesignV283.Solid(p.Muted),
            Margin = new Thickness(0, 0, 0, 3)
        });
        stack.Children.Add(control);
        return stack;
    }
}
