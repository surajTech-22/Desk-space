using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace DeskSpace;

// Reuses the existing V85 content preview and R377 Excel table preview.
// Anchored to the DECK's persistent Border, fenced to the active monitor,
// monitor-side-aware, and automatically dismissed when the Deck closes/moves.
internal sealed class DeskSpaceDeckPreviewV99 : IDisposable
{
    private readonly Popup preview;
    private readonly FrameworkElement deck;
    private readonly DispatcherTimer hoverOpen = new()
    {
        Interval = TimeSpan.FromMilliseconds(300)
    };
    private readonly DispatcherTimer hoverClose = new()
    {
        Interval = TimeSpan.FromMilliseconds(500)
    };
    private bool disposed;
    private string current = "";
    private DeskSpaceExcelTemplateV16? currentClip;
    private Border? pendingRow;
    private string pendingPath = "";
    private DeskSpaceExcelTemplateV16? pendingClip;
    private Func<bool>? pendingMode;
    private Point pendingPosition;
    private bool manualPreview;

    internal static bool Stationary(Point previous, Point current, double tolerance = 2) =>
        Math.Abs(previous.X - current.X) <= tolerance &&
        Math.Abs(previous.Y - current.Y) <= tolerance;

    internal bool IsOpen => preview.IsOpen;
    internal string CurrentPath => current;

    internal DeskSpaceDeckPreviewV99(FrameworkElement deck)
    {
        this.deck = deck;
        preview = new Popup
        {
            PlacementTarget = deck,
            Placement = PlacementMode.Right,
            HorizontalOffset = 6,
            StaysOpen = true,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade
        };
        DeskSpaceMonitorFenceV153.TrackPopup(deck, preview);
        deck.IsVisibleChanged += OnDeckVisibilityChanged;
        deck.Unloaded += OnDeckUnloaded;

        hoverOpen.Tick += (_, _) =>
        {
            hoverOpen.Stop();
            var row = pendingRow;
            if (row != null && row.IsLoaded && row.IsMouseOver &&
                pendingMode?.Invoke() == true &&
                Stationary(pendingPosition, Mouse.GetPosition(row)))
            {
                if (pendingClip != null) ShowExcel(pendingClip, row);
                else if (pendingPath.Length > 0) Show(pendingPath, row);
            }
        };
        hoverClose.Tick += (_, _) =>
        {
            if (preview.Child is FrameworkElement p && p.IsMouseOver)
            {
                hoverClose.Stop();
                return;
            }
            Close();
        };
    }

    private void OnDeckVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is bool visible && !visible)
            Close();
    }

    private void OnDeckUnloaded(object sender, RoutedEventArgs e) => Close();

    private void PositionPreview(FrameworkElement source, double estimatedWidthDip)
    {
        bool openRight = DeskSpaceDeckCoordinatorV380.ComputeSideForDeckElement(
            deck, estimatedWidthDip, gapDip: 6);
        preview.Placement = openRight ? PlacementMode.Right : PlacementMode.Left;
        preview.HorizontalOffset = openRight ? 6 : -6;
        try
        {
            var offset = ReferenceEquals(source, deck)
                ? 0
                : source.TranslatePoint(new Point(0, 0), deck).Y;
            preview.VerticalOffset = Math.Max(0, offset);
        }
        catch (InvalidOperationException)
        {
            preview.VerticalOffset = 0;
        }
    }

    internal bool IsExcelOpen(DeskSpaceExcelTemplateV16 clip) =>
        preview.IsOpen && ReferenceEquals(currentClip, clip);

    internal bool ShowExplicitFromCoordinator(string path)
    {
        Show(path, deck, explicitClick: true);
        return IsOpen;
    }

    internal void Close()
    {
        hoverOpen.Stop();
        pendingRow = null;
        pendingPath = "";
        pendingClip = null;
        pendingMode = null;
        manualPreview = false;
        hoverClose.Stop();
        preview.IsOpen = false;
        preview.Child = null;
        current = "";
        currentClip = null;
    }

    internal void CloseIfMissing()
    {
        if (currentClip != null)
        {
            if (!DeskSpaceExcelClipboardV39.SharedClips.Contains(currentClip))
                Close();
            return;
        }
        if (current.Length > 0 && !File.Exists(current) && !Directory.Exists(current))
            Close();
    }

    internal void Show(string path, FrameworkElement source, bool explicitClick = false)
    {
        if (disposed) return;
        if (!File.Exists(path) && !Directory.Exists(path)) { Close(); return; }
        hoverOpen.Stop();
        hoverClose.Stop();
        if (preview.IsOpen && string.Equals(current, path,
            StringComparison.OrdinalIgnoreCase)) return;
        Close();
        current = path;
        manualPreview = explicitClick;
        try
        {
            var content = Directory.Exists(path)
                ? CreateFolderPreview(path)
                : DeskSpaceFilePreviewV85.Create(path);
            content.MouseEnter += (_, _) => hoverClose.Stop();
            content.MouseLeave += (_, _) => ScheduleClose();
            preview.Child = content;
            PositionPreview(source, 345);
            preview.IsOpen = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            Debug.WriteLine("DeskSpace preview unavailable: " + ex.Message);
            Close();
        }
    }

    internal void ShowExcel(DeskSpaceExcelTemplateV16 clip, FrameworkElement source,
        bool explicitClick = false)
    {
        if (disposed || clip == null) return;
        hoverOpen.Stop();
        hoverClose.Stop();
        if (preview.IsOpen && ReferenceEquals(currentClip, clip)) return;
        Close();
        currentClip = clip;
        manualPreview = explicitClick;
        var content = CreateExcelPreview(clip);
        content.MouseEnter += (_, _) => hoverClose.Stop();
        content.MouseLeave += (_, _) => ScheduleClose();
        preview.Child = content;
        PositionPreview(source, 445);
        preview.IsOpen = true;
    }

    private void ScheduleClose()
    {
        hoverClose.Stop();
        hoverClose.Start();
    }

    internal void Bind(Button button, Border row, string path, Func<bool> hoverEnabled)
    {
        button.Click += (_, e) =>
        {
            e.Handled = true;
            if (preview.IsOpen && string.Equals(current, path,
                StringComparison.OrdinalIgnoreCase))
                Close();
            else Show(path, row, true);
        };
        row.MouseEnter += (_, _) =>
        {
            hoverClose.Stop();
            if (!hoverEnabled()) return;
            hoverOpen.Stop();
            pendingRow = row;
            pendingClip = null;
            pendingPath = path;
            pendingMode = hoverEnabled;
            pendingPosition = Mouse.GetPosition(row);
            hoverOpen.Start();
        };
        row.MouseMove += (_, e) =>
        {
            var at = e.GetPosition(row);
            if (Stationary(pendingPosition, at)) return;
            hoverOpen.Stop();
            // Automatically shown previews vanish on movement. Explicit
            // eye-button previews stay interactive until dismissed.
            if (preview.IsOpen && !manualPreview) Close();
            if (preview.IsOpen && manualPreview) return;
            if (!hoverEnabled()) return;
            pendingRow = row;
            pendingClip = null;
            pendingPath = path;
            pendingMode = hoverEnabled;
            pendingPosition = at;
            hoverOpen.Start();
        };
        row.MouseLeave += (_, _) =>
        {
            hoverOpen.Stop();
            if (preview.IsOpen && !manualPreview) Close();
            if (preview.IsOpen) ScheduleClose();
        };
        row.Unloaded += (_, _) =>
        {
            if (ReferenceEquals(pendingRow, row))
            {
                hoverOpen.Stop();
                pendingRow = null;
                pendingMode = null;
            }
        };
    }

    internal void BindExcel(Button button, Border row,
        DeskSpaceExcelTemplateV16 clip, Func<bool> hoverEnabled)
    {
        button.Click += (_, e) =>
        {
            e.Handled = true;
            if (preview.IsOpen && ReferenceEquals(currentClip, clip))
                Close();
            else ShowExcel(clip, row, true);
        };
        row.MouseEnter += (_, _) =>
        {
            hoverClose.Stop();
            if (!hoverEnabled()) return;
            hoverOpen.Stop();
            pendingRow = row;
            pendingPath = "";
            pendingClip = clip;
            pendingMode = hoverEnabled;
            pendingPosition = Mouse.GetPosition(row);
            hoverOpen.Start();
        };
        row.MouseMove += (_, e) =>
        {
            var at = e.GetPosition(row);
            if (Stationary(pendingPosition, at)) return;
            hoverOpen.Stop();
            if (preview.IsOpen && !manualPreview && !ReferenceEquals(currentClip, clip)) Close();
            if (preview.IsOpen && manualPreview) return;
            if (!hoverEnabled()) return;
            pendingRow = row;
            pendingPath = "";
            pendingClip = clip;
            pendingMode = hoverEnabled;
            pendingPosition = at;
            hoverOpen.Start();
        };
        row.MouseLeave += (_, _) =>
        {
            hoverOpen.Stop();
            if (preview.IsOpen && !manualPreview) ScheduleClose();
            else if (preview.IsOpen) ScheduleClose();
        };
        row.Unloaded += (_, _) =>
        {
            if (ReferenceEquals(pendingRow, row))
            {
                hoverOpen.Stop();
                pendingRow = null;
                pendingClip = null;
                pendingMode = null;
            }
        };
    }

    private static FrameworkElement CreateExcelPreview(DeskSpaceExcelTemplateV16 clip)
    {
        var pal = DeskSpaceDeckCoordinatorV380.DeckPalette();
        var root = new StackPanel { Margin = new Thickness(12) };
        string sheetLabel = string.IsNullOrWhiteSpace(clip.SourceSheet) ? "Excel clipboard" : clip.SourceSheet;
        string headerTitle = string.IsNullOrWhiteSpace(clip.SourceAddress) ? sheetLabel : sheetLabel + " · " + clip.SourceAddress;
        root.Children.Add(new TextBlock
        {
            Text = headerTitle,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = DeskSpaceDesignV283.Solid(pal.Text),
            MaxWidth = 420,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        int showRows = Math.Clamp(clip.RowCount, 1, 18);
        int showCols = Math.Clamp(clip.ColumnCount, 1, 8);
        string meta = (string.IsNullOrWhiteSpace(clip.SourceWorkbook) ? "" : clip.SourceWorkbook + " · ") +
            clip.RowCount + " rows × " + clip.ColumnCount + " cols · " + clip.Cells.Count + " cells";
        if (clip.RowCount > showRows || clip.ColumnCount > showCols)
            meta += " · showing top " + showRows + "×" + showCols;
        root.Children.Add(new TextBlock
        {
            Text = meta,
            FontSize = 10.5,
            Foreground = DeskSpaceDesignV283.Solid(pal.Muted),
            Margin = new Thickness(0, 2, 0, 8)
        });
        if (clip.Cells.Count == 0)
        {
            root.Children.Add(new TextBlock
            {
                Text = "No cell values captured in this snippet.",
                FontSize = 11,
                Foreground = DeskSpaceDesignV283.Solid(pal.Muted),
                Margin = new Thickness(0, 4, 0, 6)
            });
        }
        else
        {
            var matrix = DeskSpaceExcelClipboardV39.BuildCellMatrix(clip, showRows, showCols);
            var grid = new Grid { SnapsToDevicePixels = true };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int c = 0; c < showCols; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int r = 0; r < showRows; r++)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var headerBg = DeskSpaceDesignV283.Solid(pal.Navigation);
            var gridStroke = DeskSpaceDesignV283.Solid(pal.Border);
            var evenBg = DeskSpaceDesignV283.Solid(pal.Surface);
            var oddBg = DeskSpaceDesignV283.Solid(pal.Raised);
            var hdrText = DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.AccentText(pal));
            var cellText = DeskSpaceDesignV283.Solid(pal.Text);
            var rowNumText = DeskSpaceDesignV283.Solid(pal.Muted);

            int baseRow = Math.Max(1, clip.SourceRow);
            int baseCol = Math.Max(1, clip.SourceColumn);
            var corner = new Border
            {
                Background = headerBg,
                BorderBrush = gridStroke,
                BorderThickness = new Thickness(0.5),
                Padding = new Thickness(5, 3, 5, 3)
            };
            Grid.SetRow(corner, 0); Grid.SetColumn(corner, 0); grid.Children.Add(corner);
            for (int c = 0; c < showCols; c++)
            {
                var hCell = new Border
                {
                    Background = headerBg,
                    BorderBrush = gridStroke,
                    BorderThickness = new Thickness(0.5),
                    Padding = new Thickness(7, 3, 7, 3),
                    Child = new TextBlock
                    {
                        Text = DeskSpaceExcelClipboardV39.ColumnLetter(baseCol + c),
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = hdrText,
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                };
                Grid.SetRow(hCell, 0); Grid.SetColumn(hCell, c + 1); grid.Children.Add(hCell);
            }
            for (int r = 0; r < showRows; r++)
            {
                var rowHdr = new Border
                {
                    Background = headerBg,
                    BorderBrush = gridStroke,
                    BorderThickness = new Thickness(0.5),
                    Padding = new Thickness(5, 3, 5, 3),
                    Child = new TextBlock
                    {
                        Text = (baseRow + r).ToString(),
                        FontSize = 10,
                        Foreground = rowNumText,
                        HorizontalAlignment = HorizontalAlignment.Right
                    }
                };
                Grid.SetRow(rowHdr, r + 1); Grid.SetColumn(rowHdr, 0); grid.Children.Add(rowHdr);
                for (int c = 0; c < showCols; c++)
                {
                    var cellObj = matrix[r, c];
                    string val = cellObj != null ? DeskSpaceExcelClipboardV39.CellDisplayText(cellObj) : "";
                    string? tip = null;
                    if (cellObj != null)
                    {
                        tip = string.IsNullOrEmpty(cellObj.FormulaR1C1)
                            ? val
                            : val + "\nFormula: " + cellObj.FormulaR1C1;
                        if (string.IsNullOrWhiteSpace(tip)) tip = null;
                    }
                    var cellBorder = new Border
                    {
                        Background = (r % 2 == 0) ? evenBg : oddBg,
                        BorderBrush = gridStroke,
                        BorderThickness = new Thickness(0.5),
                        Padding = new Thickness(7, 3, 7, 3),
                        ToolTip = tip,
                        Child = new TextBlock
                        {
                            Text = val,
                            FontSize = 11,
                            Foreground = cellText,
                            MaxWidth = 145,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        }
                    };
                    Grid.SetRow(cellBorder, r + 1); Grid.SetColumn(cellBorder, c + 1); grid.Children.Add(cellBorder);
                }
            }
            root.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderBrush = gridStroke,
                BorderThickness = new Thickness(1),
                ClipToBounds = true,
                Child = new ScrollViewer
                {
                    Content = grid,
                    MaxWidth = 430,
                    MaxHeight = 250,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                }
            });
        }
        var bar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 9, 0, 0) };
        var copyAction = new Button
        {
            Content = "Copy values",
            FontSize = 11,
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 6, 0),
            Background = DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.SecondaryButtonBg(pal)),
            Foreground = DeskSpaceDesignV283.Solid(pal.Text),
            BorderBrush = DeskSpaceDesignV283.Solid(pal.Border),
            BorderThickness = new Thickness(1)
        };
        copyAction.Click += (_, _) => DeskSpaceExcelClipboardV39.CopyPlain(clip);
        bar.Children.Add(copyAction);
        var pasteAction = new Button
        {
            Content = "Paste to Excel",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(9, 4, 9, 4),
            Background = DeskSpaceDesignV283.Solid(pal.Accent),
            Foreground = DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.OnAccent(pal.Accent, pal.HighContrast)),
            BorderBrush = DeskSpaceDesignV283.Solid(pal.Accent),
            BorderThickness = new Thickness(1)
        };
        pasteAction.Click += (_, _) => DeskSpaceExcelClipboardV39.PasteExcel(clip);
        bar.Children.Add(pasteAction);
        root.Children.Add(bar);
        return new Border
        {
            Child = root,
            Background = pal.HighContrast
                ? DeskSpaceDesignV283.Solid(pal.Surface)
                : DeskSpaceDesignV283.Gradient(pal.Raised, pal.Navigation, 125),
            BorderBrush = DeskSpaceDesignV283.Solid(pal.Border),
            BorderThickness = new Thickness(pal.HighContrast ? 2 : 1),
            CornerRadius = new CornerRadius(14),
            Effect = pal.HighContrast
                ? null
                : new DropShadowEffect
                {
                    Color = Color.FromRgb(3, 9, 27),
                    BlurRadius = 16,
                    ShadowDepth = 4,
                    Opacity = 0.28
                }
        };
    }

    private static FrameworkElement CreateFolderPreview(string path)
    {
        var pal = DeskSpaceDeckCoordinatorV380.DeckPalette();
        var content = new StackPanel { Margin = new Thickness(12) };
        content.Children.Add(new TextBlock
        {
            Text = "Folder preview · " + Path.GetFileName(path),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = DeskSpaceDesignV283.Solid(pal.Text),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 270
        });
        content.Children.Add(new TextBlock
        {
            Text = "You can open this folder or reveal its location. " +
                "Its contents are not scanned in the background.",
            MaxWidth = 270,
            Margin = new Thickness(0, 7, 0, 9),
            TextWrapping = TextWrapping.Wrap,
            Foreground = DeskSpaceDesignV283.Solid(pal.Muted)
        });
        var open = new Button
        {
            Content = "Open folder",
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(10, 5, 10, 5),
            Background = DeskSpaceDesignV283.Solid(pal.Accent),
            Foreground = DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.OnAccent(pal.Accent, pal.HighContrast)),
            BorderBrush = DeskSpaceDesignV283.Solid(pal.Accent),
            BorderThickness = new Thickness(1)
        };
        open.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is IOException or
                System.ComponentModel.Win32Exception or
                InvalidOperationException)
            { MessageBox.Show(ex.Message, "DeskSpace preview"); }
        };
        content.Children.Add(open);
        return new Border
        {
            Child = content,
            Background = pal.HighContrast
                ? DeskSpaceDesignV283.Solid(pal.Surface)
                : DeskSpaceDesignV283.Gradient(pal.Raised, pal.Navigation, 125),
            BorderBrush = DeskSpaceDesignV283.Solid(pal.Border),
            BorderThickness = new Thickness(pal.HighContrast ? 2 : 1),
            CornerRadius = new CornerRadius(14),
            Effect = pal.HighContrast
                ? null
                : new DropShadowEffect
                {
                    Color = Color.FromRgb(3, 9, 27),
                    BlurRadius = 16,
                    ShadowDepth = 4,
                    Opacity = 0.28
                }
        };
    }

    internal static void OpenContainingFolder(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return;
            var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            info.ArgumentList.Add("/select," + path);
            Process.Start(info);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception
            or InvalidOperationException or UnauthorizedAccessException)
        { MessageBox.Show("Could not locate file: " + ex.Message, "DeskSpace"); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        deck.IsVisibleChanged -= OnDeckVisibilityChanged;
        deck.Unloaded -= OnDeckUnloaded;
        Close();
    }
}
