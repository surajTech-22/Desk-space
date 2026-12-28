using System;
using System.Collections.Generic;
using Drawing = System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace DeskSpace;

/// <summary>
/// Central multi-monitor Deck coordinator connecting hover popups, sub-donut shelves,
/// due reminders, release notices, always-on-top status, clipboard file preview,
/// Information collections, and companion windows directly to each host's floating Deck.
/// </summary>
internal static class DeskSpaceDeckCoordinatorV380
{
    internal readonly record struct SidePlacementResult(
        bool OpenRight,
        double LeftPx,
        double TopPx);

    internal readonly record struct DueAlertEntry(
        Guid Id,
        string Title,
        DateTime Due,
        bool Missed);

    private sealed class InfoCollectionSummaryDto
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public DateTime UpdatedUtc { get; set; }
        public List<object>? Rows { get; set; }
    }

    private sealed class DeckRegistration
    {
        internal DeckRegistration(
            Window host,
            Popup popup,
            Border panel,
            Action wakeAndRender,
            Action closeHoverPopups,
            Func<string, bool> showFilePreview)
        {
            Host = host;
            Popup = popup;
            Panel = panel;
            WakeAndRender = wakeAndRender;
            CloseHoverPopups = closeHoverPopups;
            ShowFilePreview = showFilePreview;
        }

        internal Window Host { get; }
        internal Popup Popup { get; }
        internal Border Panel { get; }
        internal Action WakeAndRender { get; }
        internal Action CloseHoverPopups { get; }
        internal Func<string, bool> ShowFilePreview { get; }

        internal List<DueAlertEntry> DueAlerts { get; set; } = new();
        internal Action<Guid>? DueComplete { get; set; }
        internal Action<Guid>? DueDismiss { get; set; }
        internal Action<Guid, int>? DueSnooze { get; set; }

        internal bool InformationExpanded { get; set; }
        internal Action<Guid>? OpenInfoCollection { get; set; }
        internal Action? OpenInfoAppShelf { get; set; }
        internal Action? RepositionInfoShelf { get; set; }

        internal List<Action> MovedListeners { get; } = new();
        internal bool NotifyingMoves { get; set; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hwnd,
        IntPtr insertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private static readonly object SyncLock = new();
    private static readonly List<DeckRegistration> Decks = new();

    private static string _releaseChannel = "";
    private static string _releaseTag = "";
    private static DateTime _releaseExpiresUtc = DateTime.MinValue;
    private static bool _releaseDismissed;
    private static DispatcherTimer? _releaseTimer;

    private static IntPtr _pinnedHwnd = IntPtr.Zero;
    private static string _pinnedTitle = "";
    private static bool _pinnedActive;
    private static Action? _pinnedUnpinAction;
    private static DateTime _pinnedExpiresUtc = DateTime.MinValue;
    private static bool _pinnedDismissed;
    private static DispatcherTimer? _pinnedTimer;

    // -------------------------------------------------------------------------
    // Deck Dark Translucent Theme Palette (matches translucent navy Deck shelf)
    // -------------------------------------------------------------------------

    internal static DeskSpaceDesignV283.Palette DeckPalette()
    {
        var cur = DeskSpaceDesignV283.Current;
        if (cur.HighContrast) return cur;
        var accent = cur.Accent;
        return new DeskSpaceDesignV283.Palette(
            Dark: true,
            HighContrast: false,
            Canvas: Color.FromRgb(15, 22, 40),
            Surface: Color.FromArgb(185, 38, 53, 83),
            Raised: Color.FromRgb(30, 42, 69),
            Navigation: Color.FromRgb(22, 31, 52),
            Border: Color.FromArgb(145, 76, 98, 142),
            Text: Color.FromRgb(241, 245, 249),
            Muted: Color.FromRgb(165, 184, 214),
            Accent: accent,
            AccentSoft: DeskSpaceAppearanceV148.Mix(accent, Color.FromRgb(30, 42, 69), .72),
            Hover: Color.FromArgb(225, 48, 67, 106));
    }

    // -------------------------------------------------------------------------
    // Pure Multi-Monitor Geometry Helpers (testable without UI handles)
    // -------------------------------------------------------------------------

    internal static SidePlacementResult ChooseSideOfDeck(
        double deckLeftPx,
        double deckRightPx,
        double deckTopPx,
        double deckBottomPx,
        double workLeftPx,
        double workRightPx,
        double workTopPx,
        double workBottomPx,
        double popupWidthPx,
        double popupHeightPx,
        double gapPx = 8)
    {
        if (!double.IsFinite(popupWidthPx) || popupWidthPx <= 0) popupWidthPx = 300;
        if (!double.IsFinite(popupHeightPx) || popupHeightPx <= 0) popupHeightPx = 180;
        if (!double.IsFinite(gapPx) || gapPx < 0) gapPx = 8;

        double maxW = Math.Max(1, workRightPx - workLeftPx);
        double maxH = Math.Max(1, workBottomPx - workTopPx);
        double w = Math.Min(popupWidthPx, maxW);
        double h = Math.Min(popupHeightPx, maxH);

        double roomRight = workRightPx - deckRightPx - gapPx;
        double roomLeft = deckLeftPx - workLeftPx - gapPx;
        bool openRight = roomRight >= w
            ? true
            : (roomLeft >= w ? false : roomRight >= roomLeft);

        double rawX = openRight ? deckRightPx + gapPx : deckLeftPx - gapPx - w;
        double x = Math.Clamp(rawX, workLeftPx, Math.Max(workLeftPx, workRightPx - w));
        double y = Math.Clamp(deckTopPx, workTopPx, Math.Max(workTopPx, workBottomPx - h));
        return new SidePlacementResult(openRight, x, y);
    }

    internal static bool ComputeSideForDeckElement(
        FrameworkElement element,
        double estimatedWidthDip = 320,
        double gapDip = 8)
    {
        if (element == null)
            return true;

        try
        {
            var source = PresentationSource.FromVisual(element);
            if (source?.CompositionTarget != null && element.IsVisible)
            {
                var toDevice = source.CompositionTarget.TransformToDevice;
                double sx = double.IsFinite(toDevice.M11) && toDevice.M11 > 0.1 ? toDevice.M11 : 1.0;
                double sy = double.IsFinite(toDevice.M22) && toDevice.M22 > 0.1 ? toDevice.M22 : 1.0;

                double w = element.ActualWidth > 1 ? element.ActualWidth : Math.Max(element.Width > 0 ? element.Width : 240, 120);
                double h = element.ActualHeight > 1 ? element.ActualHeight : Math.Max(element.Height > 0 ? element.Height : 44, 24);

                Point tl = element.PointToScreen(new Point(0, 0));
                Point br = element.PointToScreen(new Point(w, h));
                if (br.X > tl.X && br.Y > tl.Y)
                {
                    var monitor = Forms.Screen.FromPoint(new Drawing.Point(
                        (int)Math.Round((tl.X + br.X) / 2.0),
                        (int)Math.Round((tl.Y + br.Y) / 2.0))).WorkingArea;
                    return ChooseSideOfDeck(
                        tl.X, br.X, tl.Y, br.Y,
                        monitor.Left, monitor.Right, monitor.Top, monitor.Bottom,
                        estimatedWidthDip * sx, Math.Max(140, h) * sy, gapDip * sx).OpenRight;
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Element not yet connected to a live presentation source; fall back below.
        }
        catch (Exception)
        {
        }

        return true;
    }

    internal static Rect GetActiveMonitorWorkAreaDip(Window? owner = null)
    {
        try
        {
            Drawing.Rectangle work;
            double dpiX = 1.0, dpiY = 1.0;

            if (owner != null)
            {
                var src = PresentationSource.FromVisual(owner);
                if (src?.CompositionTarget != null)
                {
                    var m = src.CompositionTarget.TransformToDevice;
                    if (double.IsFinite(m.M11) && m.M11 > 0.1) dpiX = m.M11;
                    if (double.IsFinite(m.M22) && m.M22 > 0.1) dpiY = m.M22;
                }

                IntPtr hwnd = new WindowInteropHelper(owner).Handle;
                if (dpiX == 1.0 && hwnd != IntPtr.Zero)
                {
                    try
                    {
                        uint winDpi = GetDpiForWindow(hwnd);
                        if (winDpi >= 96) dpiX = dpiY = winDpi / 96.0;
                    }
                    catch { }
                }

                Rect rawWork = DeskSpaceSubArcGeometryV48.MonitorWorkArea(owner);
                if (rawWork.Width > 0 && rawWork.Height > 0)
                    return new Rect(rawWork.Left / dpiX, rawWork.Top / dpiY, rawWork.Width / dpiX, rawWork.Height / dpiY);
            }

            var cursorScreen = Forms.Screen.FromPoint(Forms.Cursor.Position)
                ?? Forms.Screen.PrimaryScreen
                ?? (Forms.Screen.AllScreens.Length > 0 ? Forms.Screen.AllScreens[0] : null);
            if (cursorScreen != null)
            {
                work = cursorScreen.WorkingArea;
                if (work.Width > 0 && work.Height > 0)
                {
                    double primaryDpi = VisualTreeHelper.GetDpi(Application.Current?.MainWindow as Visual
                        ?? new Canvas()).DpiScaleX;
                    if (!double.IsFinite(primaryDpi) || primaryDpi <= 0.1) primaryDpi = 1.0;
                    return new Rect(work.Left / primaryDpi, work.Top / primaryDpi, work.Width / primaryDpi, work.Height / primaryDpi);
                }
            }
        }
        catch
        {
        }

        return SystemParameters.WorkArea;
    }

    // -------------------------------------------------------------------------
    // Deck Registration & Lifecycle Broadcasts
    // -------------------------------------------------------------------------

    private static DeckRegistration? FindRegistrationLocked(Window? host)
    {
        if (host == null) return null;
        for (int i = 0; i < Decks.Count; i++)
        {
            if (ReferenceEquals(Decks[i].Host, host))
                return Decks[i];
        }
        return null;
    }

    private static bool TryGetHostScreenDevice(Window? host, out string deviceName)
    {
        deviceName = "";
        if (host == null) return false;
        try
        {
            if (host is WidgetShellWindow shell)
            {
                var bound = DeskSpaceMonitorFenceV152.BoundScreen(shell);
                if (bound != null && !string.IsNullOrWhiteSpace(bound.DeviceName))
                {
                    deviceName = bound.DeviceName;
                    return true;
                }
            }
            IntPtr hwnd = new WindowInteropHelper(host).Handle;
            if (hwnd != IntPtr.Zero)
            {
                deviceName = Forms.Screen.FromHandle(hwnd).DeviceName;
                return !string.IsNullOrWhiteSpace(deviceName);
            }
        }
        catch { }
        return false;
    }

    private static DeckRegistration? ResolveBestRegistration(Window? owner, bool requireOpenPopup)
    {
        List<DeckRegistration> snapshot;
        lock (SyncLock)
        {
            if (Decks.Count == 0) return null;
            if (owner != null)
            {
                var exact = FindRegistrationLocked(owner);
                if (exact != null && (!requireOpenPopup || (exact.Popup.IsOpen && exact.Host.IsVisible)))
                    return exact;
            }
            snapshot = Decks.ToList();
        }

        string targetDevice = "";
        if (!TryGetHostScreenDevice(owner, out targetDevice))
        {
            try
            {
                targetDevice = Forms.Screen.FromPoint(Forms.Cursor.Position).DeviceName;
            }
            catch { }
        }

        DeckRegistration? fallback = null;
        foreach (var reg in snapshot)
        {
            bool eligible = !requireOpenPopup || (reg.Popup.IsOpen && reg.Host.IsVisible);
            if (!eligible) continue;

            if (!string.IsNullOrWhiteSpace(targetDevice) &&
                TryGetHostScreenDevice(reg.Host, out var regDevice) &&
                string.Equals(regDevice, targetDevice, StringComparison.OrdinalIgnoreCase))
            {
                return reg;
            }

            fallback ??= reg;
        }

        return fallback;
    }

    internal static void RegisterDeck(
        Window host,
        Popup popup,
        Border panel,
        Action wakeAndRender,
        Action closeHoverPopups,
        Func<string, bool> showFilePreview)
    {
        if (host == null || popup == null || panel == null) return;
        lock (SyncLock)
        {
            var existing = FindRegistrationLocked(host);
            if (existing != null)
                Decks.Remove(existing);
            Decks.Add(new DeckRegistration(host, popup, panel, wakeAndRender, closeHoverPopups, showFilePreview));
        }
    }

    internal static void UnregisterDeck(Window host)
    {
        if (host == null) return;
        lock (SyncLock)
        {
            var reg = FindRegistrationLocked(host);
            if (reg != null)
                Decks.Remove(reg);
        }
    }

    internal static void RegisterInformationHost(
        Window host,
        Action<Guid> openCollection,
        Action openAppShelf,
        Action repositionShelf)
    {
        if (host == null) return;
        lock (SyncLock)
        {
            var reg = FindRegistrationLocked(host);
            if (reg == null) return;
            reg.OpenInfoCollection = openCollection;
            reg.OpenInfoAppShelf = openAppShelf;
            reg.RepositionInfoShelf = repositionShelf;
        }
    }

    internal static void UnregisterInformationHost(Window host)
    {
        if (host == null) return;
        lock (SyncLock)
        {
            var reg = FindRegistrationLocked(host);
            if (reg == null) return;
            reg.OpenInfoCollection = null;
            reg.OpenInfoAppShelf = null;
            reg.RepositionInfoShelf = null;
        }
    }

    internal static void SubscribeDeckMoved(Window host, Action callback)
    {
        if (host == null || callback == null) return;
        lock (SyncLock)
        {
            var reg = FindRegistrationLocked(host);
            if (reg != null && !reg.MovedListeners.Contains(callback))
                reg.MovedListeners.Add(callback);
        }
    }

    internal static void UnsubscribeDeckMoved(Window host, Action callback)
    {
        if (host == null || callback == null) return;
        lock (SyncLock)
        {
            var reg = FindRegistrationLocked(host);
            reg?.MovedListeners.Remove(callback);
        }
    }

    internal static void NotifyDeckDragStarted(Window host)
    {
        Action? closePopups = null;
        lock (SyncLock)
        {
            closePopups = FindRegistrationLocked(host)?.CloseHoverPopups;
        }
        try { closePopups?.Invoke(); } catch { }
        try { DeskSpaceStableHoverV93.CloseAll(); } catch { }
    }

    internal static void NotifyDeckMoved(Window host)
    {
        if (host == null) return;
        Action? infoReposition = null;
        Action[] listeners;
        DeckRegistration? reg;
        lock (SyncLock)
        {
            reg = FindRegistrationLocked(host);
            if (reg == null || reg.NotifyingMoves) return;
            reg.NotifyingMoves = true;
            infoReposition = reg.RepositionInfoShelf;
            listeners = reg.MovedListeners.ToArray();
        }

        try
        {
            try { infoReposition?.Invoke(); } catch { }
            foreach (var cb in listeners)
            {
                try { cb(); } catch { }
            }
        }
        finally
        {
            lock (SyncLock)
            {
                reg.NotifyingMoves = false;
            }
        }
    }

    internal static void NotifyDeckClosed(Window host)
    {
        NotifyDeckDragStarted(host);
        NotifyDeckMoved(host);
    }

    internal static void NotifySubDonutOpened(Window host)
    {
        NotifyDeckDragStarted(host);
    }

    // -------------------------------------------------------------------------
    // Deck Bounds & Side-of-Deck Queries
    // -------------------------------------------------------------------------

    internal static bool TryGetDeckBoundsPx(
        Window? owner,
        out Drawing.Rectangle deckPx,
        out Drawing.Rectangle workPx,
        out double dpiX,
        out double dpiY)
    {
        deckPx = Drawing.Rectangle.Empty;
        workPx = Drawing.Rectangle.Empty;
        dpiX = 1.0;
        dpiY = 1.0;

        var reg = ResolveBestRegistration(owner, requireOpenPopup: true);
        if (reg == null) return false;

        try
        {
            var hostSrc = PresentationSource.FromVisual(reg.Host);
            if (hostSrc?.CompositionTarget != null)
            {
                var m = hostSrc.CompositionTarget.TransformToDevice;
                if (double.IsFinite(m.M11) && m.M11 > 0.1) dpiX = m.M11;
                if (double.IsFinite(m.M22) && m.M22 > 0.1) dpiY = m.M22;
            }

            if (PresentationSource.FromVisual(reg.Panel) is HwndSource panelSrc &&
                !panelSrc.IsDisposed &&
                GetWindowRect(panelSrc.Handle, out var nativeRect) &&
                nativeRect.Width > 2 && nativeRect.Height > 2)
            {
                deckPx = new Drawing.Rectangle(nativeRect.Left, nativeRect.Top, nativeRect.Width, nativeRect.Height);
            }
            else if (reg.Panel.IsVisible)
            {
                double pw = reg.Panel.ActualWidth > 1 ? reg.Panel.ActualWidth : 280;
                double ph = reg.Panel.ActualHeight > 1 ? reg.Panel.ActualHeight : 180;
                Point tl = reg.Panel.PointToScreen(new Point(0, 0));
                Point br = reg.Panel.PointToScreen(new Point(pw, ph));
                if (br.X > tl.X && br.Y > tl.Y)
                {
                    deckPx = new Drawing.Rectangle(
                        (int)Math.Round(tl.X),
                        (int)Math.Round(tl.Y),
                        (int)Math.Max(1, Math.Round(br.X - tl.X)),
                        (int)Math.Max(1, Math.Round(br.Y - tl.Y)));
                }
            }

            if (deckPx.IsEmpty)
                return false;

            workPx = Forms.Screen.FromPoint(new Drawing.Point(
                deckPx.Left + deckPx.Width / 2,
                deckPx.Top + deckPx.Height / 2)).WorkingArea;
            return workPx.Width > 0 && workPx.Height > 0;
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryComputeSideOfDeckOffset(
        Window owner,
        double popupWidthDip,
        double popupHeightDip,
        out double dxDip,
        out double dyDip)
    {
        dxDip = 0;
        dyDip = 0;
        if (owner == null) return false;

        DeckRegistration? reg;
        lock (SyncLock)
        {
            reg = FindRegistrationLocked(owner);
        }
        if (reg == null || !reg.Popup.IsOpen || !owner.IsVisible)
            return false;

        if (!TryGetDeckBoundsPx(owner, out var deckPx, out var workPx, out double dpiX, out double dpiY))
            return false;

        var res = ChooseSideOfDeck(
            deckPx.Left, deckPx.Right, deckPx.Top, deckPx.Bottom,
            workPx.Left, workPx.Right, workPx.Top, workPx.Bottom,
            Math.Max(180, popupWidthDip) * dpiX,
            Math.Max(100, popupHeightDip) * dpiY,
            Math.Round(8 * dpiX));

        int ownerLeftPx;
        int ownerTopPx;
        IntPtr ownerHwnd = new WindowInteropHelper(owner).Handle;
        if (ownerHwnd != IntPtr.Zero && GetWindowRect(ownerHwnd, out var ownerRect) && ownerRect.Width > 0)
        {
            ownerLeftPx = ownerRect.Left;
            ownerTopPx = ownerRect.Top;
        }
        else
        {
            ownerLeftPx = (int)Math.Round(owner.Left * dpiX);
            ownerTopPx = (int)Math.Round(owner.Top * dpiY);
        }

        dxDip = (res.LeftPx - ownerLeftPx) / dpiX;
        dyDip = (res.TopPx - ownerTopPx) / dpiY;
        return double.IsFinite(dxDip) && double.IsFinite(dyDip);
    }

    internal static bool TryGetDeckPlacementForWindowPx(
        Window? owner,
        int windowWidthPx,
        int windowHeightPx,
        out int xPx,
        out int yPx)
    {
        xPx = 0;
        yPx = 0;
        if (!TryGetDeckBoundsPx(owner, out var deckPx, out var workPx, out double dpiX, out _))
            return false;

        var res = ChooseSideOfDeck(
            deckPx.Left, deckPx.Right, deckPx.Top, deckPx.Bottom,
            workPx.Left, workPx.Right, workPx.Top, workPx.Bottom,
            Math.Max(120, windowWidthPx),
            Math.Max(80, windowHeightPx),
            Math.Round(10 * dpiX));
        xPx = (int)Math.Round(res.LeftPx);
        yPx = (int)Math.Round(res.TopPx);
        return true;
    }

    // -------------------------------------------------------------------------
    // Integrated Deck Routing: Due Alerts, Release Notice, Topmost Pin, Preview
    // -------------------------------------------------------------------------

    private static void WakeAllDecks(bool forceWake = true)
    {
        DeckRegistration[] snapshot;
        lock (SyncLock) snapshot = Decks.ToArray();
        foreach (var reg in snapshot)
        {
            try
            {
                if (forceWake)
                    reg.WakeAndRender();
                else
                    reg.Host.Dispatcher.BeginInvoke(new Action(reg.WakeAndRender));
            }
            catch { }
        }
    }

    internal static bool TryPublishDueAlerts(
        Window owner,
        IReadOnlyList<DueAlertEntry> alerts,
        Action<Guid> complete,
        Action<Guid> dismiss,
        Action<Guid, int> snooze)
    {
        if (owner == null || !DeskSpaceDeckVisibilityV89.Visible)
            return false;

        DeckRegistration? reg;
        lock (SyncLock)
        {
            reg = FindRegistrationLocked(owner);
            if (reg == null) return false;
            reg.DueAlerts = alerts?.ToList() ?? new List<DueAlertEntry>();
            reg.DueComplete = complete;
            reg.DueDismiss = dismiss;
            reg.DueSnooze = snooze;
        }

        try { reg.WakeAndRender(); } catch { }
        return true;
    }

    internal static void ClearDueAlerts(Window owner)
    {
        if (owner == null) return;
        DeckRegistration? reg;
        lock (SyncLock)
        {
            reg = FindRegistrationLocked(owner);
            if (reg == null || reg.DueAlerts.Count == 0) return;
            reg.DueAlerts.Clear();
            reg.DueComplete = null;
            reg.DueDismiss = null;
            reg.DueSnooze = null;
        }

        try { reg.Host.Dispatcher.BeginInvoke(new Action(reg.WakeAndRender)); } catch { }
    }

    internal static bool TryPublishReleaseNotice(string channel, string tag)
    {
        if (!DeskSpaceDeckVisibilityV89.Visible)
            return false;

        lock (SyncLock)
        {
            if (Decks.Count == 0)
                return false;

            _releaseChannel = channel ?? "";
            _releaseTag = tag ?? "";
            _releaseDismissed = false;
            _releaseExpiresUtc = DateTime.UtcNow.AddSeconds(22);

            if (_releaseTimer == null)
            {
                var dispatcher = Decks[0].Host.Dispatcher;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_releaseTimer != null) return;
                    _releaseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(22) };
                    _releaseTimer.Tick += (_, _) =>
                    {
                        _releaseTimer?.Stop();
                        lock (SyncLock)
                        {
                            if (DateTime.UtcNow >= _releaseExpiresUtc)
                            {
                                _releaseTag = "";
                                _releaseDismissed = true;
                            }
                        }
                        WakeAllDecks(forceWake: false);
                    };
                    _releaseTimer.Start();
                }));
            }
            else
            {
                _releaseTimer.Dispatcher.BeginInvoke(new Action(() =>
                {
                    _releaseTimer.Stop();
                    _releaseTimer.Start();
                }));
            }
        }

        WakeAllDecks(forceWake: true);
        return true;
    }

    internal static bool TryPublishPinnedWindowNotice(
        IntPtr hwnd,
        string windowTitle,
        bool pinned,
        Action? unpinAction)
    {
        if (!DeskSpaceDeckVisibilityV89.Visible)
            return false;

        lock (SyncLock)
        {
            if (Decks.Count == 0)
                return false;

            _pinnedHwnd = hwnd;
            _pinnedTitle = windowTitle ?? "";
            _pinnedActive = pinned;
            _pinnedUnpinAction = pinned ? unpinAction : null;
            _pinnedDismissed = false;
            _pinnedExpiresUtc = pinned ? DateTime.UtcNow.AddMinutes(30) : DateTime.UtcNow.AddSeconds(4);

            var hostDisp = Decks[0].Host.Dispatcher;
            hostDisp.BeginInvoke(new Action(() =>
            {
                if (_pinnedTimer == null)
                {
                    _pinnedTimer = new DispatcherTimer();
                    _pinnedTimer.Tick += (_, _) =>
                    {
                        _pinnedTimer?.Stop();
                        bool refresh = false;
                        lock (SyncLock)
                        {
                            if (!_pinnedActive || (_pinnedHwnd != IntPtr.Zero && !IsWindow(_pinnedHwnd)) ||
                                DateTime.UtcNow >= _pinnedExpiresUtc)
                            {
                                _pinnedActive = false;
                                _pinnedTitle = "";
                                _pinnedUnpinAction = null;
                                refresh = true;
                            }
                        }
                        if (refresh) WakeAllDecks(forceWake: false);
                    };
                }
                _pinnedTimer.Stop();
                _pinnedTimer.Interval = pinned ? TimeSpan.FromSeconds(15) : TimeSpan.FromSeconds(4);
                _pinnedTimer.Start();
            }));
        }

        WakeAllDecks(forceWake: false);
        return true;
    }

    internal static bool TryShowFilePreviewInDeck(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || (!File.Exists(filePath) && !Directory.Exists(filePath)))
            return false;

        var reg = ResolveBestRegistration(null, requireOpenPopup: false);
        if (reg == null)
            return false;

        try
        {
            bool shown = false;
            reg.Host.Dispatcher.Invoke(() =>
            {
                reg.WakeAndRender();
                shown = reg.ShowFilePreview(filePath);
            });
            return shown;
        }
        catch
        {
            return false;
        }
    }

    internal static bool HasUrgentDeckContent(Window host)
    {
        lock (SyncLock)
        {
            var reg = FindRegistrationLocked(host);
            if (reg != null && reg.DueAlerts.Count > 0)
                return true;

            if (!_releaseDismissed && !string.IsNullOrEmpty(_releaseTag) && DateTime.UtcNow < _releaseExpiresUtc)
                return true;

            if (!_pinnedDismissed && !string.IsNullOrEmpty(_pinnedTitle) && (_pinnedActive || DateTime.UtcNow < _pinnedExpiresUtc))
                return true;

            return false;
        }
    }

    internal static string UrgentSignature(Window host)
    {
        lock (SyncLock)
        {
            var reg = FindRegistrationLocked(host);
            string dueSig = reg == null || reg.DueAlerts.Count == 0
                ? ""
                : string.Join(",", reg.DueAlerts.Select(a => a.Id.ToString("N")));
            string relSig = !_releaseDismissed && DateTime.UtcNow < _releaseExpiresUtc ? _releaseTag : "";
            string pinSig = !_pinnedDismissed && _pinnedActive ? _pinnedHwnd.ToInt64().ToString() : "";
            return $"{dueSig}|{relSig}|{pinSig}";
        }
    }

    // -------------------------------------------------------------------------
    // Integrated Deck Sections
    // -------------------------------------------------------------------------

    internal static void AddPriorityDeckSections(Window host, StackPanel list, Action requestRender)
    {
        if (host == null || list == null) return;
        var p = DeckPalette();

        string relChannel, relTag;
        bool showRelease;
        DueAlertEntry[] due;
        Action<Guid>? dueComplete;
        Action<Guid>? dueDismiss;
        Action<Guid, int>? dueSnooze;
        string pinTitle;
        bool pinActive, showPin;
        Action? unpinAction;

        lock (SyncLock)
        {
            showRelease = !_releaseDismissed && !string.IsNullOrEmpty(_releaseTag) && DateTime.UtcNow < _releaseExpiresUtc;
            relChannel = _releaseChannel;
            relTag = _releaseTag;

            var reg = FindRegistrationLocked(host);
            due = reg?.DueAlerts.ToArray() ?? Array.Empty<DueAlertEntry>();
            dueComplete = reg?.DueComplete;
            dueDismiss = reg?.DueDismiss;
            dueSnooze = reg?.DueSnooze;

            if (_pinnedActive && _pinnedHwnd != IntPtr.Zero && !IsWindow(_pinnedHwnd))
            {
                _pinnedActive = false;
                _pinnedTitle = "";
                _pinnedUnpinAction = null;
            }
            showPin = !_pinnedDismissed && !string.IsNullOrEmpty(_pinnedTitle) && (_pinnedActive || DateTime.UtcNow < _pinnedExpiresUtc);
            pinTitle = _pinnedTitle;
            pinActive = _pinnedActive;
            unpinAction = _pinnedUnpinAction;
        }

        if (showRelease)
        {
            var banner = new DockPanel { LastChildFill = true };
            var dismissRel = new Button
            {
                Content = "×",
                FontSize = 12,
                MinWidth = 22,
                MinHeight = 22,
                Padding = new Thickness(4, 1, 4, 1),
                ToolTip = "Dismiss update notice"
            };
            dismissRel.Click += (_, _) =>
            {
                lock (SyncLock) { _releaseDismissed = true; }
                requestRender();
            };
            DockPanel.SetDock(dismissRel, Dock.Right);
            banner.Children.Add(dismissRel);

            var copy = new StackPanel();
            copy.Children.Add(new TextBlock
            {
                Text = "Update available · " + relTag,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = DeskSpaceDesignV283.Solid(p.Text),
                TextWrapping = TextWrapping.Wrap
            });
            copy.Children.Add(new TextBlock
            {
                Text = "Official " + relChannel + " release · verifying package",
                FontSize = 10,
                Foreground = DeskSpaceDesignV283.Solid(p.Muted),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
            banner.Children.Add(copy);

            list.Children.Add(new Border
            {
                Background = DeskSpaceDesignV283.Solid(p.AccentSoft),
                BorderBrush = DeskSpaceDesignV283.Solid(p.Accent),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(2, 2, 2, 5),
                Child = banner
            });
        }

        if (due.Length > 0)
        {
            list.Children.Add(BuildDeckDueCard(host, due, dueComplete, dueDismiss, dueSnooze, p));
        }

        if (showPin)
        {
            var row = new DockPanel { LastChildFill = true };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            if (pinActive && unpinAction != null)
            {
                var unpinBtn = new Button
                {
                    Content = "Unpin",
                    FontSize = 10.5,
                    MinHeight = 22,
                    Padding = new Thickness(7, 1, 7, 1),
                    Margin = new Thickness(4, 0, 2, 0),
                    ToolTip = "Remove Always-on-Top from this window"
                };
                unpinBtn.Click += (_, _) =>
                {
                    try { unpinAction(); } catch { }
                    lock (SyncLock)
                    {
                        _pinnedActive = false;
                        _pinnedExpiresUtc = DateTime.UtcNow.AddSeconds(3);
                        _pinnedUnpinAction = null;
                    }
                    WakeAllDecks(forceWake: false);
                };
                actions.Children.Add(unpinBtn);
            }
            var dismissPin = new Button
            {
                Content = "×",
                FontSize = 12,
                MinWidth = 22,
                MinHeight = 22,
                Padding = new Thickness(4, 1, 4, 1),
                ToolTip = "Dismiss Always-on-Top indicator"
            };
            dismissPin.Click += (_, _) =>
            {
                lock (SyncLock) { _pinnedDismissed = true; }
                requestRender();
            };
            actions.Children.Add(dismissPin);
            DockPanel.SetDock(actions, Dock.Right);
            row.Children.Add(actions);

            string shortTitle = pinTitle.Length > 34 ? pinTitle[..34] + "…" : pinTitle;
            row.Children.Add(new TextBlock
            {
                Text = (pinActive ? "Pinned: " : "Unpinned: ") + shortTitle,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = DeskSpaceDesignV283.Solid(p.Text),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = pinTitle
            });

            list.Children.Add(new Border
            {
                Background = DeskSpaceDesignV283.Solid(p.Surface),
                BorderBrush = DeskSpaceDesignV283.Solid(pinActive ? p.Accent : p.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(7, 5, 6, 5),
                Margin = new Thickness(2, 1, 2, 5),
                Child = row
            });
        }
    }

    private static FrameworkElement BuildDeckDueCard(
        Window host,
        IReadOnlyList<DueAlertEntry> due,
        Action<Guid>? complete,
        Action<Guid>? dismiss,
        Action<Guid, int>? snooze,
        DeskSpaceDesignV283.Palette p)
    {
        var panel = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };
        var header = new DockPanel { LastChildFill = true };
        var clock = new TextBlock
        {
            Text = DateTime.Now.ToString("hh:mm tt"),
            FontSize = 10,
            Foreground = DeskSpaceDesignV283.Solid(p.Muted),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(clock, Dock.Right);
        header.Children.Add(clock);
        header.Children.Add(new TextBlock
        {
            Text = due.Any(x => x.Missed) ? "Missed reminders" : "Due now",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = DeskSpaceDesignV283.Solid(p.Text)
        });
        panel.Children.Add(header);

        foreach (var alert in due.Take(3))
        {
            Guid alertId = alert.Id;
            var line = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = true };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            Button MakeBtn(string label, string tip, Action click)
            {
                var b = new Button
                {
                    Content = label,
                    ToolTip = tip,
                    Background = DeskSpaceDesignV283.Solid(p.Surface),
                    Foreground = DeskSpaceDesignV283.Solid(p.Text),
                    BorderBrush = DeskSpaceDesignV283.Solid(p.Border),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(6, 2, 6, 2),
                    Margin = new Thickness(3, 0, 0, 0),
                    MinWidth = 24,
                    MinHeight = 22,
                    FontSize = 10.5,
                    Cursor = Cursors.Hand
                };
                b.Click += (_, _) => click();
                return b;
            }

            if (complete != null)
                actions.Children.Add(MakeBtn("✓", "Mark completed", () => complete(alertId)));
            if (dismiss != null)
                actions.Children.Add(MakeBtn("×", "Dismiss alert", () => dismiss(alertId)));
            if (snooze != null)
            {
                var snoozeBtn = MakeBtn("Snooze", "Snooze reminder", () => { });
                var menu = new ContextMenu();
                foreach (var opt in new[]
                {
                    ("5 minutes", 5), ("10 minutes", 10),
                    ("30 minutes", 30), ("1 hour", 60),
                    ("Tomorrow", 1440)
                })
                {
                    int mins = opt.Item2;
                    var item = new MenuItem { Header = opt.Item1 };
                    item.Click += (_, _) => snooze(alertId, mins);
                    menu.Items.Add(item);
                }
                var custom = new MenuItem { Header = "Custom minutes…" };
                custom.Click += (_, _) =>
                {
                    var prompt = new Window
                    {
                        Title = "Snooze DeskSpace reminder",
                        Width = 276,
                        Height = 152,
                        ResizeMode = ResizeMode.NoResize,
                        ShowInTaskbar = false,
                        Topmost = true
                    };
                    AttachWindowToDeck(prompt, host, followDeck: false, applyTheme: true);
                    var root = new StackPanel { Margin = new Thickness(12) };
                    root.Children.Add(new TextBlock { Text = "Snooze for how many minutes?" });
                    var box = new TextBox { Text = "15", Margin = new Thickness(0, 7, 0, 8) };
                    root.Children.Add(box);
                    var okay = new Button
                    {
                        Content = "Snooze",
                        Width = 90,
                        HorizontalAlignment = HorizontalAlignment.Right
                    };
                    okay.Click += (_, _) =>
                    {
                        if (int.TryParse(box.Text, out int mins) && mins >= 1 && mins <= 1440)
                        {
                            prompt.DialogResult = true;
                            prompt.Close();
                            snooze(alertId, mins);
                        }
                    };
                    root.Children.Add(okay);
                    prompt.Content = root;
                    prompt.ShowDialog();
                };
                menu.Items.Add(custom);
                snoozeBtn.ContextMenu = menu;
                snoozeBtn.Click += (_, _) =>
                {
                    menu.PlacementTarget = snoozeBtn;
                    menu.IsOpen = true;
                };
                actions.Children.Add(snoozeBtn);
            }

            DockPanel.SetDock(actions, Dock.Right);
            line.Children.Add(actions);

            var info = new StackPanel();
            info.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(alert.Title) ? "Untitled reminder" : alert.Title,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = DeskSpaceDesignV283.Solid(p.Text),
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = alert.Title
            });
            info.Children.Add(new TextBlock
            {
                Text = (alert.Missed ? "Missed · " : "") + alert.Due.ToString("ddd dd MMM • hh:mm tt"),
                FontSize = 10,
                Foreground = DeskSpaceDesignV283.Solid(p.Muted)
            });
            line.Children.Add(info);
            panel.Children.Add(line);
        }

        if (due.Count > 3)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"+{due.Count - 3} more due",
                FontSize = 10,
                Foreground = DeskSpaceDesignV283.Solid(p.Muted),
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        foreach (var color in new[]
        {
            Color.FromRgb(255, 79, 124), Color.FromRgb(255, 190, 84),
            Color.FromRgb(247, 226, 82), Color.FromRgb(76, 205, 145),
            Color.FromRgb(62, 173, 240), Color.FromRgb(122, 106, 238),
            Color.FromRgb(241, 110, 216)
        })
        {
            rainbow.GradientStops.Add(new GradientStop(color, rainbow.GradientStops.Count / 6.0));
        }

        var rotation = new RotateTransform(0, 0.5, 0.5);
        rainbow.RelativeTransform = rotation;
        rotation.BeginAnimation(
            RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(5)) { RepeatBehavior = RepeatBehavior.Forever });

        return new Border
        {
            Background = rainbow,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(2),
            Margin = new Thickness(2, 2, 2, 5),
            Child = new Border
            {
                Background = DeskSpaceDesignV283.Solid(p.Raised),
                CornerRadius = new CornerRadius(10),
                Child = panel
            }
        };
    }

    internal static void AddInformationDeckSection(Window host, StackPanel list, Action requestRender)
    {
        if (host == null || list == null) return;

        DeckRegistration? reg;
        lock (SyncLock) reg = FindRegistrationLocked(host);
        bool expanded = reg?.InformationExpanded == true;

        var collections = LoadInfoSummariesSafe();
        List<(string Label, string Path)> apps;
        try { apps = DeskSpaceInformationTabV380.GetSelectedAppsForInformation(); }
        catch { apps = new List<(string Label, string Path)>(); }

        int totalCount = collections.Count + apps.Count;
        var group = DeskSpaceShelfGroupsV88.Add(
            list,
            "Information",
            totalCount,
            expanded,
            () =>
            {
                lock (SyncLock)
                {
                    if (reg != null) reg.InformationExpanded = !reg.InformationExpanded;
                }
                requestRender();
            });

        if (!expanded)
            return;

        var p = DeckPalette();
        var quickBar = new WrapPanel { Margin = new Thickness(1, 2, 1, 4) };

        var appInfoBtn = new Button
        {
            Content = apps.Count > 0 ? $"App Info ({apps.Count})" : "App Info",
            FontSize = 10.5,
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = "Open application Header → Value information beside the Deck"
        };
        appInfoBtn.Click += (_, _) =>
        {
            Action? openShelf = null;
            lock (SyncLock) openShelf = reg?.OpenInfoAppShelf;
            if (openShelf != null) openShelf();
            else DeskSpaceInformationTabV380.SelectOrOpen(host);
        };
        quickBar.Children.Add(appInfoBtn);

        var studioBtn = new Button
        {
            Content = "Open Studio",
            FontSize = 10.5,
            Padding = new Thickness(7, 3, 7, 3),
            ToolTip = "Open full Information Collections & App Info workspace"
        };
        studioBtn.Click += (_, _) => DeskSpaceInformationTabV380.SelectOrOpen(host);
        quickBar.Children.Add(studioBtn);
        group.Children.Add(quickBar);

        foreach (var col in collections.Take(6))
        {
            Guid colId = col.Id;
            int rowCount = col.Rows?.Count ?? 0;
            string name = string.IsNullOrWhiteSpace(col.Name) ? "Untitled" : col.Name;
            var itemBtn = new Button
            {
                Content = rowCount > 0 ? $"{name} · {rowCount}" : name,
                FontSize = 11,
                Foreground = DeskSpaceDesignV283.Solid(p.Text),
                Background = DeskSpaceDesignV283.Solid(p.Surface),
                BorderBrush = DeskSpaceDesignV283.Solid(p.Border),
                BorderThickness = new Thickness(1),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(1, 1, 1, 2),
                ToolTip = "View saved information collection beside the Deck"
            };
            itemBtn.Click += (_, _) =>
            {
                Action<Guid>? openCol = null;
                lock (SyncLock) openCol = reg?.OpenInfoCollection;
                if (openCol != null) openCol(colId);
                else DeskSpaceInformationTabV380.SelectOrOpen(host);
            };
            group.Children.Add(itemBtn);
        }
    }

    private static List<InfoCollectionSummaryDto> LoadInfoSummariesSafe()
    {
        try
        {
            string path = Path.Combine(WorkspaceStore.Root, "information-collections-v26.json");
            if (!File.Exists(path))
                return new List<InfoCollectionSummaryDto>();

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            var list = JsonSerializer.Deserialize<List<InfoCollectionSummaryDto>>(reader.ReadToEnd())
                ?? new List<InfoCollectionSummaryDto>();
            return list.OrderByDescending(x => x.UpdatedUtc).ToList();
        }
        catch
        {
            return new List<InfoCollectionSummaryDto>();
        }
    }

    // -------------------------------------------------------------------------
    // Floating Companion Window Attachment
    // -------------------------------------------------------------------------

    internal static void AttachWindowToDeck(
        Window win,
        Window? owner,
        bool followDeck = true,
        bool applyTheme = true)
    {
        if (win == null) return;

        win.WindowStartupLocation = WindowStartupLocation.Manual;
        if (applyTheme)
        {
            try { DeskSpaceFluentBackdropV380.ApplyToWindow(win, transient: false); } catch { }
        }

        bool placed = false;
        bool userMoved = false;
        Drawing.Rectangle lastPlacedRect = Drawing.Rectangle.Empty;

        void PlaceNow(bool clampSize)
        {
            if (userMoved) return;
            IntPtr winHwnd = new WindowInteropHelper(win).Handle;
            if (winHwnd == IntPtr.Zero) return;

            IntPtr ownerHwnd = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
            Forms.Screen? screen = ownerHwnd != IntPtr.Zero
                ? Forms.Screen.FromHandle(ownerHwnd)
                : Forms.Screen.FromPoint(Forms.Cursor.Position);
            screen ??= Forms.Screen.PrimaryScreen;
            if (screen == null) return;

            Drawing.Rectangle work = screen.WorkingArea;
            if (work.Width <= 0 || work.Height <= 0) return;

            if (!placed)
            {
                int roughX = work.Left + Math.Max(0, (work.Width - 400) / 2);
                int roughY = work.Top + Math.Max(0, (work.Height - 320) / 2);
                SetWindowPos(winHwnd, IntPtr.Zero, roughX, roughY, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
                placed = true;
            }

            if (clampSize)
            {
                var src = HwndSource.FromHwnd(winHwnd);
                var fromDev = src?.CompositionTarget?.TransformFromDevice;
                double sx = fromDev.HasValue && fromDev.Value.M11 > 0.1 ? fromDev.Value.M11 : 1.0;
                double sy = fromDev.HasValue && fromDev.Value.M22 > 0.1 ? fromDev.Value.M22 : 1.0;
                double maxW = Math.Max(260, (work.Width - 20) * sx);
                double maxH = Math.Max(200, (work.Height - 20) * sy);
                if (double.IsFinite(win.Width) && win.Width > maxW)
                {
                    win.MinWidth = Math.Min(win.MinWidth, maxW);
                    win.Width = maxW;
                }
                if (double.IsFinite(win.Height) && win.Height > maxH)
                {
                    win.MinHeight = Math.Min(win.MinHeight, maxH);
                    win.Height = maxH;
                }
            }

            if (!GetWindowRect(winHwnd, out var curRect) || curRect.Width <= 0 || curRect.Height <= 0)
                return;

            if (!lastPlacedRect.IsEmpty &&
                (Math.Abs(curRect.Left - lastPlacedRect.Left) > 6 ||
                 Math.Abs(curRect.Top - lastPlacedRect.Top) > 6))
            {
                userMoved = true;
                return;
            }

            int targetX;
            int targetY;
            if (TryGetDeckPlacementForWindowPx(owner, curRect.Width, curRect.Height, out int deckX, out int deckY))
            {
                targetX = deckX;
                targetY = deckY;
            }
            else if (ownerHwnd != IntPtr.Zero && owner != null && owner.IsVisible &&
                     owner.WindowState != WindowState.Minimized &&
                     GetWindowRect(ownerHwnd, out var ownerRect) && ownerRect.Width > 0)
            {
                var side = ChooseSideOfDeck(
                    ownerRect.Left, ownerRect.Right, ownerRect.Top, ownerRect.Bottom,
                    work.Left, work.Right, work.Top, work.Bottom,
                    curRect.Width, curRect.Height, 10);
                targetX = (int)Math.Round(side.LeftPx);
                targetY = (int)Math.Round(side.TopPx);
            }
            else
            {
                targetX = work.Left + Math.Max(0, (work.Width - curRect.Width) / 2);
                targetY = work.Top + Math.Max(0, (work.Height - curRect.Height) / 2);
            }

            targetX = Math.Clamp(targetX, work.Left, Math.Max(work.Left, work.Right - curRect.Width));
            targetY = Math.Clamp(targetY, work.Top, Math.Max(work.Top, work.Bottom - curRect.Height));

            if (curRect.Left != targetX || curRect.Top != targetY)
                SetWindowPos(winHwnd, IntPtr.Zero, targetX, targetY, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);

            lastPlacedRect = new Drawing.Rectangle(targetX, targetY, curRect.Width, curRect.Height);
        }

        win.SourceInitialized += (_, _) => PlaceNow(clampSize: true);
        win.ContentRendered += (_, _) => PlaceNow(clampSize: false);

        if (followDeck && owner != null)
        {
            void OnDeckMoved()
            {
                if (!win.IsVisible) return;
                PlaceNow(clampSize: false);
            }

            void OnOwnerClosed(object? _, EventArgs __)
            {
                try { if (win.IsLoaded) win.Close(); } catch { }
            }

            void OnOwnerLocationChanged(object? _, EventArgs __) => OnDeckMoved();

            SubscribeDeckMoved(owner, OnDeckMoved);
            owner.LocationChanged += OnOwnerLocationChanged;
            owner.Closed += OnOwnerClosed;
            win.Closed += (_, _) =>
            {
                UnsubscribeDeckMoved(owner, OnDeckMoved);
                owner.LocationChanged -= OnOwnerLocationChanged;
                owner.Closed -= OnOwnerClosed;
            };
        }
    }
}
