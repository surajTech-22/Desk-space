using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace DeskSpace;

// Owned by the actual donut window. A Popup is anchored to the parent widget:
// no taskbar entry, no independent application and no Clipboard-module dependency.
internal sealed class DeskSpaceDropShelfV15 : IDisposable
{
    // Auto-discovered files remain ORIGINAL references until explicitly
    // dragged onto the circle; manual/copied entries remain staged copies.
    private sealed record Held(string Name,string StagedPath,bool AutoDetected=false);
    private readonly Window host;
    private readonly Popup popup;
    // A choice is owned by the widget that received the drag. Only the
    // completed staged result is shared with other monitor Deck views.
    private System.Windows.Documents.AdornerLayer? folderLayer;
    private DeskSpaceFolderDragAdornerV160? folderAdorner;
    private UIElement? folderAdorned;
    private System.Windows.Documents.AdornerLayer? smartLayerV178;
    private DeskSpaceSmartTextAdornerV178? smartAdornerV178;
    private string? pendingSmartTextV178;
    private bool pendingSmartUrlV178;
    private string[]? pendingFolderDrop;
    private DeskSpaceFolderPreDropV256.Choice hoverChoiceV256;
    private readonly Border panel;
    private readonly StackPanel list;
    private static readonly List<Held> held=new();
    // Source-path deduplication applies only to staged copies, not external
    // recent-file discovery. Paths are never persisted or exported.
    private static readonly Dictionary<string,string> originalByStaged=
        new(StringComparer.OrdinalIgnoreCase);
    internal static bool AlreadyHeldSource(string source)
    {
        var canonical=Path.GetFullPath(source);
        return originalByStaged.Values.Any(original=>
            string.Equals(original,canonical,StringComparison.OrdinalIgnoreCase));
    }
    private static readonly HashSet<DeskSpaceDropShelfV15> Views=new();
    // Application matches are session-only shared Deck suggestions.
    // No folder contents are copied to this state, and no app is launched
    // during a drag, hover, ZIP, Copy or automatic update.
    private static IReadOnlyList<DeskSpaceFolderAppRecognitionV363.Suggestion>
        recognizedFolderV363=Array.Empty<DeskSpaceFolderAppRecognitionV363.Suggestion>();
    private static string? recognizedFolderErrorV363;
    private static int recognizedFolderEpochV363;
    private static void RefreshViews()
    {
        foreach(var view in Views.ToArray())
            if(!view.disposed)view.Render();
    }
    private readonly List<Held> detected=new();
    // A successfully held original must not reappear as another new suggestion.
    private readonly HashSet<string> pinnedSourcePaths=new(StringComparer.OrdinalIgnoreCase);
    private DeskSpaceNewFileWatchV53? newFiles;
    private static readonly string staging=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DeskSpace","TemporaryShelf","Retained");
    private static bool busy;
    // A content match is a question, never permission to replace files.
    // The pending decision is shared between Deck views on all monitors.
    private sealed class DuplicateChoiceV211
    {
        internal readonly string SourceName;
        internal readonly string ExistingName;
        internal readonly TaskCompletionSource<bool> Decision=
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal DuplicateChoiceV211(string source,string existing)
        { SourceName=source;ExistingName=existing; }
    }
    private static DuplicateChoiceV211? pendingDuplicateV211;
    private static bool zipInProgress;
    // A single shared copy transaction is visible and cancellable from
    // either monitor's Deck. Closing a widget does not discard shared data.
    private static bool copyInProgress;
    // Keep copy failures visible inside the shared Deck. Do not show a
    // modal MessageBox while a WPF drag-drop transaction is unwinding.
    private static string? lastCopyError;
    private static CancellationTokenSource? copyCancellation;
    private static long copyBytesWritten,copyBytesTotal;
    private static int copyFilesWritten,copyFilesTotal;
    private static int zipFilesWritten;
    private static CancellationTokenSource? zipCancellation;
    // A temporary archive has a different path from the ORIGINAL folder.
    // The origin must be shared across Copy and ZIP dedup paths.
    private static readonly Dictionary<string,string> pendingZipSources=
        new(StringComparer.OrdinalIgnoreCase);
    private bool disposed;
    private bool heldExpanded=true,recentExpanded=true;
    // Standard view is ALWAYS expanded on startup and when reopened.
    // The minimize button may collapse only on explicit user click.
    private bool deckMinimized,deckDismissed,appRenderPending;
    private bool searchActiveV225;
    // Foreground Search hides ONLY this widget's Deck HWND; source data,
    // retained staged files and other displays stay untouched.
    internal void SetSearchActiveV225(bool active)
    {
        if(disposed||searchActiveV225==active)return;
        searchActiveV225=active;
        if(active)
        {
            deckPreview?.Close();
            DeskSpaceStableHoverV93.CloseAll();
            popup.IsOpen=false;
        }
        else Render();
    }
    private bool previewOnHover=true;
    private DeskSpaceDeckPreviewV99? deckPreview;
    private string dismissedNonAppSignature="";
    private IReadOnlyList<DeskSpaceRunningAppsV88.Entry> runningWindows=
        Array.Empty<DeskSpaceRunningAppsV88.Entry>();
    private string NonAppSignature()=>string.Join("\u001e",
        held.Concat(detected).Select(x=>x.StagedPath)
            .Concat(excelMatchesV122.Select(x=>x.Id.ToString()))
            .Concat(DeskSpaceExcelClipboardV39.SharedClips.Select(x=>x.SourceSheet+":"+x.SourceAddress))
            .Concat(recognizedFolderV363.Select(x=>
                x.Folder+"|"+x.AppId+"|"+recognizedFolderEpochV363))
            .Concat(new[]{DeskSpaceDeckCoordinatorV380.UrgentSignature(host)}));
    private IReadOnlyList<DeskSpaceRunningAppsV88.Entry> runningApps=
        Array.Empty<DeskSpaceRunningAppsV88.Entry>();
    private readonly DispatcherTimer runningAppsTimer=new(){
        Interval=TimeSpan.FromSeconds(5)
    };
    private bool runningAppsTimerConnected,refreshingRunningApps;
    // R373: the live throughput readout stays INSIDE the existing Deck.
    // Its one-second UI timer runs only while this monitor's Deck is actually
    // visible and expanded; no extra Popup or background polling when hidden.
    private readonly DispatcherTimer networkSpeedTimerV373=new(
        DispatcherPriority.Background){
            Interval=TimeSpan.FromSeconds(1)};
    private readonly DeskSpaceDeckNetworkSpeedV372 networkSpeedV372=new();
    private void SyncNetworkSpeedTimerV373()
    {
        bool active=!disposed && host.IsVisible &&
            DeskSpaceDeckVisibilityV89.Visible && popup.IsOpen &&
            !searchActiveV225 && !deckMinimized;
        if(active)
        {
            if(networkSpeedTimerV373.IsEnabled)return;
            networkSpeedV372.Reset();
            networkSpeedV372.Sample(); // initialize baseline without spike
            networkSpeedTimerV373.Start();
        }
        else if(networkSpeedTimerV373.IsEnabled)
        {
            networkSpeedTimerV373.Stop();
            networkSpeedV372.Reset();
        }
    }
    private TextBlock? networkSpeedLabelV372;
    private void RefreshNetworkSpeedV372()
    {
        if(disposed || searchActiveV225 || deckMinimized || !popup.IsOpen)
            return;
        networkSpeedV372.Sample();
        if(networkSpeedLabelV372!=null &&
           networkSpeedLabelV372.Text!=networkSpeedV372.Display)
            networkSpeedLabelV372.Text=networkSpeedV372.Display;
        DeskSpaceDeskTouchBridgeV378.PollIfDueAsync();
    }
    // Compatibility pointer for older Deck UI hooks only; files, clipboard,
    // lifecycle and refresh always use the shared store and Views.
    private static DeskSpaceDropShelfV15? active;
    public static bool IsActive=>Views.Count>0;
    public static IReadOnlyList<string> ActivePaths=>
        held.Select(x=>x.StagedPath).ToArray();
    public static void ImportClipboardFiles()=>Views.FirstOrDefault()?.ImportFromClipboard();
    public static void ClearActive()=>Views.FirstOrDefault()?.ClearAll();
    public static void SelectWatchedFolder()
    {
        var self=active;
        if(self==null||self.disposed)return;
        using var dialog=new System.Windows.Forms.FolderBrowserDialog{
            Description="Select an ordinary work folder for recent saved files",
            ShowNewFolderButton=false
        };
        if(dialog.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
        try
        {
            string folder=Path.GetFullPath(dialog.SelectedPath);
            if(!DeskSpaceNewFileWatchV53.IsAllowedWatchFolder(folder))
            {
                MessageBox.Show("Only ordinary work folders can be monitored. " +
                    "Hidden, system, application and cache folders are excluded.",
                    "DeskSpace saved files",MessageBoxButton.OK,MessageBoxImage.Information);
                return;
            }
            var store=Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
                "DeskSpace","RecentFileFolders.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(store)!);
            var entries=File.Exists(store)?File.ReadAllLines(store):Array.Empty<string>();
            if(!entries.Contains(folder,StringComparer.OrdinalIgnoreCase))
                File.AppendAllLines(store,new[]{folder});
            self.newFiles?.Dispose();
            self.newFiles=new DeskSpaceNewFileWatchV53(self.host,
                self.OfferNewFile,onRemoved:self.RemoveRecentFile);
            self.newFiles.Start();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Cannot monitor that folder: "+ex.Message,
                "DeskSpace saved files",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
    private int placementNudge;
    static DeskSpaceDropShelfV15()
    {
        // Only prune app-owned GUID temporary ZIP directories older than one
        // day, never active ZIPs, user files or the held-file staging path.
        _=Task.Run(()=>{
            try
            {
                // Recover only app-marked unfinished staged copies. Never
                // delete complete held files, source files, or another live
                // DeskSpace process's exclusive copy lock.
                DeskSpaceInterruptedCopyV165.PruneAbandoned(
                    Path.Combine(Environment.GetFolderPath(
                        Environment.SpecialFolder.LocalApplicationData),
                        "DeskSpace","TemporaryShelf"),
                    TimeSpan.FromHours(24));
            }
            catch(Exception error){System.Diagnostics.Debug.WriteLine(
                "Copy temporary recovery skipped: "+error.GetType().Name);}
            try{DeskSpaceFolderZipV162.PruneAbandoned(
                Path.Combine(Path.GetTempPath(),"DeskSpaceFolderZip"),
                TimeSpan.FromHours(24));}
            catch(Exception error){System.Diagnostics.Debug.WriteLine(
                "ZIP temporary cleanup skipped: "+error.GetType().Name);}
        });
        // Display disconnect must not delete files used by the other widget.
        AppDomain.CurrentDomain.ProcessExit+=(_,_)=>{
            try{if(Directory.Exists(staging))Directory.Delete(staging,true);}
            catch(IOException){}catch(UnauthorizedAccessException){}
        };
    }
    public DeskSpaceDropShelfV15(Window window)
    {
        host=window;
        Views.Add(this);
        active ??= this;
        // One opt-in session feeds both monitor-local Deck views; display
        // positions and UI state remain independent of shared context.
        DeskSpaceSmartContextDeckV280.Changed+=ContextChangedV280;
        DeskSpaceExcelClipboardV39.ClipsChanged+=OnClipsChangedV376;
        DeskSpaceExcelClipboardV39.BeforeModalDialog+=OnBeforeModalDialogV377;
        DeskSpaceDeskTouchBridgeV378.Changed+=OnDeskTouchChangedV378;
        DeskSpaceDeskTouchBridgeV378.PollIfDueAsync(force:true);
        host.AllowDrop=true;
        host.PreviewDragOver+=DragOver;
        host.PreviewDrop+=Receive;
        host.LocationChanged+=Position;
        host.SizeChanged+=Position;
        host.IsVisibleChanged+=Visible;
        host.Closed+=Closed;
        list=new StackPanel {Margin=new Thickness(9,8,9,8)};
        panel=new Border{
            CornerRadius=new CornerRadius(18),
            Background=DeskSpaceDesignV283.Gradient(
                DeskSpaceDesignV283.Current.Raised,
                DeskSpaceDesignV283.Current.Navigation),
            BorderBrush=DeskSpaceDesignV283.Solid(
                DeskSpaceDesignV283.Current.Border),
            BorderThickness=new Thickness(1),
            MinWidth=180,MaxWidth=310,
            Child=new ScrollViewer{
                Content=list,MaxHeight=295,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled
            },AllowDrop=true
        };
        DeskSpaceDesignV283.ApplyDeck(panel);
        panel.PreviewDragOver+=DragOver;
        panel.PreviewDrop+=Receive;
        DeskSpaceDeckVisibilityV89.Changed+=DeckVisibilityChanged;
        popup=new Popup {
            PlacementTarget=host,Placement=PlacementMode.Custom,
            HorizontalOffset=0,VerticalOffset=0,StaysOpen=true,
            AllowsTransparency=true,PopupAnimation=PopupAnimation.Fade,
            Child=panel
        };
        // Popup events also catch all host hide, dismiss and monitor moves.
        // One timer per visible Deck; always stop it on closed/minimized.
        networkSpeedTimerV373.Tick+=(_,_)=>RefreshNetworkSpeedV372();
        popup.Opened+=(_,_)=>SyncNetworkSpeedTimerV373();
        popup.Closed+=(_,_)=>SyncNetworkSpeedTimerV373();
        popup.Closed+=(_,_)=>{
            deckPreview?.Close();
            DeskSpaceStableHoverV93.CloseAll();
            DeskSpaceDeckCoordinatorV380.NotifyDeckClosed(host);
        };
        popup.CustomPopupPlacementCallback=(size,target,offset)=>{
            var widget=new Rect(host.Left,host.Top,
                host.ActualWidth>0?host.ActualWidth:host.Width,
                host.ActualHeight>0?host.ActualHeight:host.Height);
            var chosen=DeskSpaceRecentPlacementV82.Choose(
                widget,SystemParameters.WorkArea,size);
            return new[]{new CustomPopupPlacement(
                chosen,PopupPrimaryAxis.None)};
        };
        // Held-file popup belongs to the physical display hosting this widget.
        // The previous bottom placement was relative to the virtual desktop
        // and WPF could flip/clip the dock onto the adjacent monitor.
        // Keep independent dock HWNDs on their OWN monitor, with a scrollable
        // viewport. Staged content remains shared across all dock views.
        DeskSpaceMonitorDockV190.RegisterMinimizedV314(panel,()=>deckMinimized);
        DeskSpaceMonitorDockV190.Attach(host,popup,panel);
        DeskSpaceMonitorFenceV153.TrackPopup(host,popup,
            (proposed,work)=>DeskSpaceMonitorDockV190.ConstrainBeforePaintV298(
                host,proposed,work));
        DeskSpaceDeckVisibilityV304.Attach(host,popup,panel);
        DeskSpaceDeckCoordinatorV380.RegisterDeck(
            host,popup,panel,WakeDeckV380,CloseHoverPopupsV380,
            ShowFilePreviewFromCoordinatorV380);
        // Folder actions are drawn inside this widget's actual WPF window,
        // before the user releases a dragged folder. Never use a Popup.
        host.PreviewDragEnter+=FolderDragEnter;
        host.PreviewDragLeave+=SmartDragLeaveV178;
        host.PreviewDragLeave+=FolderDragLeave;
        host.IsVisibleChanged+=FolderChoiceVisible;
        host.Closed+=(_,_)=>{HideFolderChoice();HideSmartDropV178();};
    }
    private bool restoredHeldFiles;
    public void Enable()
    {
        if(disposed)return;
        if(!restoredHeldFiles)
        {
            restoredHeldFiles=true;
            RestoreHeldFiles();
        }
        if(!runningAppsTimerConnected)
        {
            runningAppsTimerConnected=true;
            runningAppsTimer.Tick+=(_,_)=>RefreshRunningApps();
        }
        if(DeskSpaceDeckVisibilityV89.Visible)
        {
            runningAppsTimer.Start();
            RefreshRunningApps();
        }
        newFiles ??= new DeskSpaceNewFileWatchV53(host,OfferNewFile,onRemoved:RemoveRecentFile);
        newFiles.Start();
        Render();
        SyncNetworkSpeedTimerV373();
    }
    // Reconstruct retained copies after restart without touching originals.
    // Each GUID staging folder holds exactly one copied file or directory.
    private void RestoreHeldFiles()
    {
        try
        {
            if(!Directory.Exists(staging))return;
            foreach(var slot in Directory.EnumerateDirectories(staging)
                .OrderByDescending(Directory.GetLastWriteTimeUtc))
            {
                if(held.Count>=25)break;
                try
                {
                    if((File.GetAttributes(slot)&FileAttributes.ReparsePoint)!=0)continue;
                    var items=Directory.EnumerateFileSystemEntries(slot).Take(2).ToArray();
                    if(items.Length!=1)continue;
                    if((File.GetAttributes(items[0])&FileAttributes.ReparsePoint)!=0)continue;
                    held.Add(new Held(Path.GetFileName(items[0]),items[0]));
                }
                catch(IOException){}
                catch(UnauthorizedAccessException){}
            }
        }
        catch(IOException){}
        catch(UnauthorizedAccessException){}
    }
    private void RemoveRecentFile(string path)
    {
        if(disposed)return;
        DeskSpaceSearchIndexV13.UnregisterLivePath(path);
        if(detected.RemoveAll(x=>string.Equals(x.StagedPath,path,
            StringComparison.OrdinalIgnoreCase))>0)Render();
    }
    private void OfferNewFile(string path)
    {
        if(disposed||!File.Exists(path))return;
        // Previously dismissed version stays dismissed across app restarts.
        // A newly saved version with a different timestamp/size is eligible.
        if(DeskSpaceRecentFileStateV99.IsDismissed(path))return;
        // Register the name/path with Search before any Search window opens.
        DeskSpaceSearchIndexV13.RegisterLivePath(path);
        if(pinnedSourcePaths.Contains(Path.GetFullPath(path)))return;
        if(held.Any(x=>string.Equals(x.StagedPath,path,
            StringComparison.OrdinalIgnoreCase)))return;
        // Saving an existing Excel/Word/PDF should bring it to the top as
        // recently saved, not get discarded as already discovered.
        detected.RemoveAll(x=>string.Equals(x.StagedPath,path,
            StringComparison.OrdinalIgnoreCase));
        detected.Insert(0,new Held(Path.GetFileName(path),path,true));
        while(detected.Count>30)detected.RemoveAt(detected.Count-1);
        ScheduleRecentRender();
    }
    private readonly System.Windows.Threading.DispatcherTimer recentRenderTimer=
        new(){Interval=TimeSpan.FromMilliseconds(180)};
    private bool recentTimerAttached;
    private void ScheduleRecentRender()
    {
        if(disposed)return;
        if(!recentTimerAttached)
        {
            recentTimerAttached=true;
            recentRenderTimer.Tick+=(_,_)=>{
                recentRenderTimer.Stop();
                if(!disposed)Render();
            };
        }
        recentRenderTimer.Stop();
        recentRenderTimer.Start();
    }
    public void SetMediaOffset(double offset)
    {
        if(disposed)return;
        // Media controls share the same Deck and must NEVER displace its
        // physical Popup upward or into the circular widget. Ignore legacy
        // vertical popup offsets; native placement owns Y.
        if(popup.VerticalOffset!=0)popup.VerticalOffset=0;
    }
    private void DeckVisibilityChanged(bool visible)
    {
        if(disposed)return;
        if(!host.Dispatcher.CheckAccess())
        {
            host.Dispatcher.BeginInvoke(new Action(()=>DeckVisibilityChanged(visible)));
            return;
        }
        if(!visible)
        {
            deckPreview?.Close();
            DeskSpaceStableHoverV93.CloseAll();
            popup.IsOpen=false;
            runningAppsTimer.Stop();
            SyncNetworkSpeedTimerV373();
        }
        else
        {
            deckMinimized=false; // New show action resets to standard expanded view.
            deckDismissed=false;
            runningAppsTimer.Start();
            RefreshRunningApps();
            Render();
            SyncNetworkSpeedTimerV373();
        }
    }
    private void Position(object? sender,EventArgs e)
    {
        // A placement update is required on some WPF builds after moving a Window.

        if(!popup.IsOpen)return;
        popup.HorizontalOffset=(++placementNudge%2==0)?0:0.01;
        DeskSpaceDeckCoordinatorV380.NotifyDeckMoved(host);
    }
    private void Visible(object sender,DependencyPropertyChangedEventArgs e)
    {
        if(disposed)return;
        // Parentheses matter: Media presence must not reopen the Deck
        // while Search owns input or while the source widget is hidden.
        bool contents=held.Count+detected.Count+runningApps.Count+
            excelMatchesV122.Count+DeskSpaceExcelClipboardV39.SharedClips.Count>0 ||
            DeskSpaceMediaV18.ActiveV123?.DeckVisibleV123==true ||
            DeskSpaceDeckCoordinatorV380.HasUrgentDeckContent(host);
        if((bool)e.NewValue)deckMinimized=false;
        popup.IsOpen=!deckDismissed &&
            DeskSpaceSearchDeckLayoutV225.ShowDeck(
                DeskSpaceDeckVisibilityV89.Visible,(bool)e.NewValue,
                searchActiveV225,contents);
    }
    private void Closed(object? sender,EventArgs e)=>Dispose();
    private static bool IsOwnPath(string path,string basePath)
    {
        try{return Path.GetFullPath(path).StartsWith(
            Path.GetFullPath(basePath)+Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);}
        catch{return false;}
    }
    private void DragOver(object sender,DragEventArgs e)
    {
        // A user-initiated text or URL drag has its own choices.
        // Ordinary files and the folder ZIP/Copy arc remain unchanged.
        if(DeskSpaceSmartTextDropV178.TryExtract(e.Data,
            out var smartText,out var smartUrl))
        {
            HideFolderChoice();
            if(!busy)
                ShowSmartDropV178(smartText,smartUrl);
            var point=e.GetPosition(host);
            smartAdornerV178?.Hover(point);
            e.Effects=busy||
                DeskSpaceFolderDragAdornerV160.ChoiceAt(
                    new Size(host.ActualWidth,host.ActualHeight),point)==null
                ?DragDropEffects.None:DragDropEffects.Copy;
            e.Handled=true;
            return;
        }
        HideSmartDropV178();
        // DragEnter/DragOver, not Drop, must reveal the two choice wedges.
        if(e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var paths=e.Data.GetData(DataFormats.FileDrop) as string[];
            if(paths?.Any(Directory.Exists)==true)
            {
                if(!busy)
                    ShowFolderChoice(paths);
                var point=e.GetPosition(host);
                folderAdorner?.Hover(point);
                var hovered=DeskSpaceFolderDragAdornerV160.ChoiceAt(
                    new Size(host.ActualWidth,host.ActualHeight),point);
                hoverChoiceV256=hovered.HasValue?
                    (hovered.Value?DeskSpaceFolderPreDropV256.Choice.Zip:
                        DeskSpaceFolderPreDropV256.Choice.Copy):
                    DeskSpaceFolderPreDropV256.Choice.None;
                e.Effects=busy||
                    DeskSpaceFolderDragAdornerV160.ChoiceAt(
                        new Size(host.ActualWidth,host.ActualHeight),point)==null
                        ?DragDropEffects.None:DragDropEffects.Copy;
                e.Handled=true;
                return;
            }
        }
        if(!e.Data.GetDataPresent(DataFormats.FileDrop))return;
        var direct=e.Data.GetData(DataFormats.FileDrop) as string[];
        // A file OPEN does not consume shelf capacity or need a copy slot.
        e.Effects=!disposed && direct?.Length==1 && File.Exists(direct[0])
            ?DragDropEffects.Link:DragDropEffects.None;
        e.Handled=true;
    }
    private void Receive(object sender,DragEventArgs e)
    {
        if(DeskSpaceSmartTextDropV178.TryExtract(e.Data,
            out var smartText,out var smartUrl))
        {
            var target=DeskSpaceFolderDragAdornerV160.ChoiceAt(
                new Size(host.ActualWidth,host.ActualHeight),e.GetPosition(host));
            HideSmartDropV178();
            e.Effects=target.HasValue?DragDropEffects.Copy:DragDropEffects.None;
            e.Handled=true;
            if(!busy && !disposed && target is bool left)
                host.Dispatcher.BeginInvoke(new Action(()=>
                    DeskSpaceSmartTextDropV178.Commit(host,smartText,smartUrl,left)),
                    System.Windows.Threading.DispatcherPriority.Background);
            return;
        }
        HideSmartDropV178();
        // DragOver already showed the two halves of the circle.
        // Releasing over ZIP (left) or Copy (right) immediately performs
        // the corresponding action; there is NO after-drop confirmation.
        if(e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var dropped=e.Data.GetData(DataFormats.FileDrop) as string[];
            if(dropped?.Any(Directory.Exists)==true)
            {
                var selected=DeskSpaceFolderDragAdornerV160.ChoiceAt(
                    new Size(host.ActualWidth,host.ActualHeight),e.GetPosition(host));
                // ZIP/Copy requires the same sources and same selected
                // half during BOTH DragOver and Drop. No late prompt.
                bool approved=DeskSpaceFolderPreDropV256.Authorized(
                    hoverChoiceV256,pendingFolderDrop,dropped) &&
                    selected.HasValue &&
                    (selected.Value?
                        hoverChoiceV256==DeskSpaceFolderPreDropV256.Choice.Zip:
                        hoverChoiceV256==DeskSpaceFolderPreDropV256.Choice.Copy);
                bool zip=hoverChoiceV256==DeskSpaceFolderPreDropV256.Choice.Zip;
                HideFolderChoice();
                e.Effects=approved?DragDropEffects.Copy:DragDropEffects.None;
                e.Handled=true;
                if(!busy && approved)
                {
                    // Opening a recognized vendor/project folder is a
                    // separate direct-open action. When a folder has no
                    // unambiguous file target, keep legacy ZIP/Copy exactly
                    // as before rather than guessing or importing data.
                    var opened=TryDirectOpenDroppedPathV365(dropped[0]);
                    if(opened==DirectOpenV365.NotRecognized)
                        _=CommitFolderDropAsync(dropped,zip);
                    else e.Effects=opened==DirectOpenV365.Opened
                        ?DragDropEffects.Link:DragDropEffects.None;
                }
                return;
            }
        }
        if(!e.Data.GetDataPresent(DataFormats.FileDrop))return;
        // File OPEN is independent of ZIP/Copy shelf capacity. The drop
        // never writes to the shelf, so do not block at 25 saved items.
        if(disposed)
        {
            e.Effects=DragDropEffects.None;
            e.Handled=true;
            return;
        }
        e.Effects=DragDropEffects.None;
        e.Handled=true;
        var files=e.Data.GetData(DataFormats.FileDrop) as string[];
        if(files?.Length==1 && File.Exists(files[0]))
        {
            // A file drop means OPEN with its recognized Windows app.
            // No copying, queuing, ZIP, indexing or import side effect.
            e.Effects=TryDirectOpenDroppedPathV365(files[0])==
                DirectOpenV365.Opened?DragDropEffects.Link:DragDropEffects.None;
            return;
        }
        // Multiple unrelated files have no unambiguous single document
        // to open; do not fall through to clipboard/storage staging.
        e.Effects=DragDropEffects.None;
    }
    private enum DirectOpenV365{NotRecognized,Opened,Blocked}
    private DirectOpenV365 TryDirectOpenDroppedPathV365(string path)
    {
        try
        {
            var choices=DeskSpaceFolderAppRecognitionV363.RecognizePath(path);
            var folder=Directory.Exists(path);
            if(folder)
            {
                // For a folder containing exactly one Winman document,
                // open that actual file through its registered handler.
                // A directory with several accounts/companies is
                // ambiguous: never arbitrarily choose a client file.
                var vendor=choices.Where(x=>
                    DeskSpaceAccountingFileRecognitionV364.IsVendor(x.AppId))
                    .ToArray();
                if(vendor.Length>0)
                {
                    if(vendor.Any(x=>x.AppId is "TallyPrime" or "TallyERP"))
                    {
                        System.Diagnostics.Debug.WriteLine(
                            "R365: Tally company data is not a directly "+
                            "openable Windows file; no command executed.");
                        return DirectOpenV365.Blocked;
                    }
                    var supported=Directory.EnumerateFiles(path)
                        .Take(257)
                        .Where(x=>!DeskSpaceAccountingFileRecognitionV364
                            .IsVendorBackup(x))
                        .Select(x=>new{Path=x,Matches=
                            DeskSpaceAccountingFileRecognitionV364
                                .RecognizeVendorFile(x)})
                        .Where(x=>x.Matches.Count>0).ToArray();
                    if(supported.Length!=1)return DirectOpenV365.Blocked;
                    choices=DeskSpaceFolderAppRecognitionV363
                        .RecognizePath(supported[0].Path);
                }
                else if(choices.Count==1 ||
                        choices.All(x=>x.AppId=="Explorer"))
                {
                    // A generic folder is not a file. It retains the
                    // existing ZIP/Copy behavior of the widget.
                    return DirectOpenV365.NotRecognized;
                }
            }
            var selection=choices.FirstOrDefault(x=>
                x.AppId!="Explorer" &&
                DeskSpaceFolderAppRecognitionV363.IsAvailable(x));
            if(selection==null)
            {
                System.Diagnostics.Debug.WriteLine(
                    "R365: No installed safe file opener for this drop.");
                return DirectOpenV365.Blocked;
            }
            if(DeskSpaceFolderAppRecognitionV363.TryOpen(
                selection,out var message))
                return DirectOpenV365.Opened;
            System.Diagnostics.Debug.WriteLine(
                "R365: Direct file open unavailable: "+message);
            return DirectOpenV365.Blocked;
        }
        catch(Exception ex) when(ex is IOException or
            UnauthorizedAccessException or ArgumentException or
            NotSupportedException)
        {
            System.Diagnostics.Debug.WriteLine(
                "R365: Direct open did not proceed: "+ex.GetType().Name);
            return DirectOpenV365.Blocked;
        }
    }
    private void SuggestFolderAppsV363(string[] dropped)
    {
        int epoch=Interlocked.Increment(ref recognizedFolderEpochV363);
        recognizedFolderV363=
            Array.Empty<DeskSpaceFolderAppRecognitionV363.Suggestion>();
        recognizedFolderErrorV363=null;
        if(dropped.Length!=1 ||
           (!Directory.Exists(dropped[0]) && !File.Exists(dropped[0])))
        {
            RefreshViews();
            return;
        }
        string source=dropped[0];
        _=Task.Run(()=>DeskSpaceFolderAppRecognitionV363.RecognizePath(source))
            .ContinueWith(task=>{
                if(task.IsCanceled || task.IsFaulted)return;
                try
                {
                    host.Dispatcher.BeginInvoke(new Action(()=>{
                        if(disposed || epoch!=Volatile.Read(ref recognizedFolderEpochV363))
                            return;
                        recognizedFolderV363=task.Result.ToArray();
                        RefreshViews();
                    }),DispatcherPriority.Background);
                }
                catch(InvalidOperationException){}
            },TaskScheduler.Default);
    }
    private void OpenRecognizedFolderV363(
        DeskSpaceFolderAppRecognitionV363.Suggestion choice)
    {
        if(DeskSpaceFolderAppRecognitionV363.TryOpen(choice,out var error))
        {
            // A choice remains visible for another app or explicit dismiss.
            recognizedFolderErrorV363=null;
        }
        else recognizedFolderErrorV363=
            error??"Application could not open this folder.";
        RefreshViews();
    }
    private void FolderDragEnter(object sender,DragEventArgs e)=>DragOver(sender,e);

    private void FolderDragLeave(object sender,DragEventArgs e)
    {
        if(pendingFolderDrop==null)return;
        // Nested WPF elements can generate a DragLeave without leaving
        // the host; do not flicker when crossing internal donut graphics.
        var p=e.GetPosition(host);
        if(p.X>=0&&p.Y>=0&&p.X<=host.ActualWidth&&p.Y<=host.ActualHeight)
            return;
        HideFolderChoice();
    }

    private void FolderChoiceVisible(object sender,DependencyPropertyChangedEventArgs e)
    {
        if(!(bool)e.NewValue){HideFolderChoice();HideSmartDropV178();}
    }
    private void SmartDragLeaveV178(object sender,DragEventArgs e)
    {
        if(pendingSmartTextV178==null)return;
        var p=e.GetPosition(host);
        if(p.X>=0&&p.Y>=0&&p.X<=host.ActualWidth&&p.Y<=host.ActualHeight)
            return;
        HideSmartDropV178();
    }
    private void ShowSmartDropV178(string text,bool web)
    {
        if(disposed||busy)return;
        if(smartAdornerV178!=null &&
           pendingSmartUrlV178==web)
        {
            pendingSmartTextV178=text;
            return;
        }
        HideSmartDropV178();
        if(host.Content is not UIElement decorated)return;
        System.Windows.Documents.AdornerLayer? layer=null;
        if(decorated is System.Windows.Documents.AdornerDecorator existing &&
           existing.Child is UIElement inner)
        {
            layer=existing.AdornerLayer;
            decorated=inner;
        }
        layer??=System.Windows.Documents.AdornerLayer.GetAdornerLayer(decorated);
        if(layer==null)
        {
            host.Content=null;
            var wrapper=new System.Windows.Documents.AdornerDecorator{
                Child=decorated};
            host.Content=wrapper;
            layer=wrapper.AdornerLayer;
        }
        pendingSmartTextV178=text;
        pendingSmartUrlV178=web;
        smartAdornerV178=new DeskSpaceSmartTextAdornerV178(decorated,web);
        smartLayerV178=layer;
        layer.Add(smartAdornerV178);
    }
    private void HideSmartDropV178()
    {
        pendingSmartTextV178=null;
        if(smartAdornerV178!=null && smartLayerV178!=null)
        {
            try{smartLayerV178.Remove(smartAdornerV178);}
            catch(InvalidOperationException){}
        }
        smartAdornerV178=null;
        smartLayerV178=null;
    }

    private void ShowFolderChoice(string[] incoming)
    {
        if(disposed||busy)return;
        var valid=incoming.Where(path=>
            (File.Exists(path)||Directory.Exists(path))&&
            !IsOwnPath(path,staging)).ToArray();
        if(valid.Length==0)return;
        // The only shared state is the *completed* Deck item. This drag
        // choice belongs exclusively to the widget under the pointer.
        pendingFolderDrop=valid;
        if(folderAdorner!=null)return;
        if(host.Content is not UIElement content)return;
        System.Windows.Documents.AdornerLayer? layer=null;
        if(content is System.Windows.Documents.AdornerDecorator priorDecorator &&
           priorDecorator.Child is UIElement inner)
        {
            layer=priorDecorator.AdornerLayer;
            content=inner;
        }
        layer??=System.Windows.Documents.AdornerLayer.GetAdornerLayer(content);
        if(layer==null)
        {
            // Default WPF Window template normally has an AdornerLayer.
            // Provide one locally if a customized host template omits it.
            // Detach before reparenting; otherwise WPF throws because the
            // existing content already has a logical/visual parent.
            host.Content=null;
            var decorator=new System.Windows.Documents.AdornerDecorator{Child=content};
            host.Content=decorator;
            layer=decorator.AdornerLayer;
        }
        folderAdorned=content;
        folderLayer=layer;
        folderAdorner=new DeskSpaceFolderDragAdornerV160(content);
        layer.Add(folderAdorner);
    }

    private void HideFolderChoice()
    {
        pendingFolderDrop=null;
        hoverChoiceV256=DeskSpaceFolderPreDropV256.Choice.None;
        if(folderAdorner!=null&&folderLayer!=null)
        {
            try{folderLayer.Remove(folderAdorner);}
            catch(InvalidOperationException){}
        }
        folderAdorner=null;
        folderLayer=null;
        folderAdorned=null;
    }

    private void CommitFolderDrop(bool zipFolders)
    {
        // Only called by tests/compatibility; the actual interaction commits
        // the hovered half directly in Receive when the folder is dropped.
        var paths=pendingFolderDrop;
        HideFolderChoice();
        if(disposed||paths==null||paths.Length==0)return;
        host.Dispatcher.BeginInvoke(new Action(()=>
            _=CommitFolderDropAsync(paths,zipFolders)),
            System.Windows.Threading.DispatcherPriority.Background);
    }
    private async Task CommitFolderDropAsync(string[] paths,bool zipFolders)
    {
        // PreviewDrop must finish before any disk activity or Deck rendering.
        await Task.Yield();
        if(!zipFolders)
        {
            // Copy keeps the existing folder staging path unchanged.
            await StageFilesAsync(paths);
            return;
        }
        foreach(var source in paths)
        {
            if(!Directory.Exists(source))
            {
                await StageFilesAsync(new[]{source});
                continue;
            }
            // Both ZIP and Copy count as holding the same original source.
            if(AlreadyHeldSource(source))continue;
            if(busy)return;
            var temporary=Path.Combine(Path.GetTempPath(),
                "DeskSpaceFolderZip",Guid.NewGuid().ToString("N"));
            var zipPath=Path.Combine(temporary,DeskSpaceFolderZipV159.ZipName(source));
            using var cancellation=new CancellationTokenSource();
            try
            {
                zipCancellation=cancellation;
                zipFilesWritten=0;
                zipInProgress=true;
                busy=true;
                RefreshViews();
                // Keep R162's existing donut cancellation and file count.
                // Add bounded ZIP creation, byte progress and explicit Cancel UI.
                var progressWindow=DeskSpaceZipProgressWindowV206.Show(host,cancellation);
                try
                {
                    var reporter=new Progress<DeskSpaceFolderZipV206.Progress>(item=>{
                        progressWindow.Report(item);
                        if(item.Files==1||item.Files%5==0)
                        {
                            if(zipInProgress&&ReferenceEquals(zipCancellation,cancellation))
                            {
                                zipFilesWritten=item.Files;
                                RefreshViews();
                            }
                        }
                    });
                    await Task.Run(()=>DeskSpaceFolderZipV206.Create(
                        source,zipPath,reporter,cancellation.Token));
                }
                finally{progressWindow.Close();}
                cancellation.Token.ThrowIfCancellationRequested();
                zipInProgress=false;
                zipCancellation=null;
                busy=false;
                RefreshViews();
                pendingZipSources[zipPath]=source;
                try{await StageFilesAsync(new[]{zipPath});}
                finally{pendingZipSources.Remove(zipPath);}
            }
            catch(OperationCanceledException)
            {
                // A cancellation is normal; R162's writer removes .partial.
                System.Diagnostics.Debug.WriteLine("DeskSpace ZIP cancelled");
            }
            catch(Exception ex)
            {
                MessageBox.Show("Could not ZIP the folder: "+ex.Message,
                    "DeskSpace folder ZIP",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            finally
            {
                if(ReferenceEquals(zipCancellation,cancellation))
                    zipCancellation=null;
                if(zipInProgress){zipInProgress=false;busy=false;RefreshViews();}
                try{if(Directory.Exists(temporary))Directory.Delete(temporary,true);}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
    private void ImportFromClipboard()
    {
        try{
            if(!Clipboard.ContainsFileDropList())return;
            _=StageFilesAsync(Clipboard.GetFileDropList().Cast<string>().ToArray());
        }catch(Exception){}
    }
    private async Task StageFilesAsync(string[] files)
    {
        if(busy||disposed||files.Length==0)return;
        lastCopyError=null;
        System.Diagnostics.Debug.WriteLine("R173 stage: StageFilesAsync entry");
        Console.WriteLine("R173 stage: StageFilesAsync entry");
        busy=true;
        Console.WriteLine("R173 stage: before initial RefreshViews");
        RefreshViews();
        Console.WriteLine("R173 stage: after initial RefreshViews");
        try
        {
            foreach(var source in files)
            {
                if(held.Count>=25)break;
                if(!File.Exists(source)&&!Directory.Exists(source))continue;
                if(IsOwnPath(source,staging))continue;
                // The shared Deck is one queue across widgets: another monitor
                // must not duplicate files already held from the same source.
                var originalSource=pendingZipSources.TryGetValue(source,
                    out var remembered)?remembered:source;
                if(AlreadyHeldSource(originalSource))continue;
                // File content checks run only after a user-initiated drop.
                // No filesystem work is performed on the WPF UI thread.
                if(File.Exists(source) && DeskSpaceDeckVisibilityV89.Visible &&
                    Views.Count>0)
                {
                    var currentlyHeld=held.Where(x=>File.Exists(x.StagedPath))
                        .Select(x=>x.StagedPath).ToArray();
                    var duplicate=await Task.Run(()=>
                        DeskSpaceContentDuplicateV211.FindMatching(
                            source,currentlyHeld,CancellationToken.None));
                    if(duplicate!=null)
                    {
                        var decision=new DuplicateChoiceV211(
                            Path.GetFileName(source),Path.GetFileName(duplicate));
                        pendingDuplicateV211=decision;
                        RefreshViews();
                        bool keepBoth=false;
                        try
                        {
                            // Never wait forever after an abandoned drop.
                            var completed=await Task.WhenAny(decision.Decision.Task,
                                Task.Delay(TimeSpan.FromMinutes(3)));
                            keepBoth=ReferenceEquals(completed,decision.Decision.Task)
                                && await decision.Decision.Task;
                        }
                        finally
                        {
                            if(ReferenceEquals(pendingDuplicateV211,decision))
                                pendingDuplicateV211=null;
                            RefreshViews();
                        }
                        if(!keepBoth)continue;
                    }
                }
                var id=Guid.NewGuid().ToString("N");
                var destination=Path.Combine(staging,id,Path.GetFileName(source.TrimEnd(
                    Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)));
                                using var cancellation=new CancellationTokenSource();
                copyCancellation=cancellation;
                copyInProgress=true;
                copyBytesWritten=0;copyBytesTotal=0;
                copyFilesWritten=0;copyFilesTotal=0;
                RefreshViews();
                try
                {
                    // A tiny exclusive marker lets next startup distinguish
                    // a crashed copy from a real file named *.partial.
                    // Dispose always removes it on success or cancellation.
                    // The entire exclusive-file marker and copy lifetime is
                    // background work, never synchronous disk IO on WPF UI.
                    // The copy worker writes only to a GUID-owned *.partial
                    // path and atomically renames it when completely copied.
                    Console.WriteLine("R173 stage: before starting background Copy");
                    await Task.Run(()=>{
                        Console.WriteLine("R173 stage: worker before marker lease");
                        using var copyLease=DeskSpaceInterruptedCopyV165.Begin(destination);
                        Console.WriteLine("R173 stage: worker lease acquired");
                        DeskSpaceFolderCopyV164.Copy(
                        source,destination,cancellation.Token,
                        (written,total,filesCopied,filesTotal)=>{
                            host.Dispatcher.BeginInvoke(new Action(()=>{
                                if(copyInProgress&&ReferenceEquals(
                                    copyCancellation,cancellation))
                                {
                                    copyBytesWritten=written;copyBytesTotal=total;
                                    copyFilesWritten=filesCopied;
                                    copyFilesTotal=filesTotal;
                                    RefreshViews();
                                }
                            }));
                        });
                    });
                    Console.WriteLine("R173 stage: worker Copy complete");
                    cancellation.Token.ThrowIfCancellationRequested();
                }
                catch
                {
                    // A cancellation can arrive after atomic rename but
                    // before the Deck adopts the item. Remove only that copy.
                    DeletePath(destination);
                    throw;
                }
                finally
                {
                    if(ReferenceEquals(copyCancellation,cancellation))
                    {
                        copyCancellation=null;
                        copyInProgress=false;
                        RefreshViews();
                    }
                }
                // Detached monitor views do not own these shared copies.
                // The user deliberately dragged this newly detected source
                // ONTO the circle: convert the discovery row into the same
                // durable, staged copy already used for manually dropped files.
                int removed=detected.RemoveAll(x=>string.Equals(x.StagedPath,source,
                    StringComparison.OrdinalIgnoreCase));
                if(removed>0)pinnedSourcePaths.Add(Path.GetFullPath(source));
                held.Add(new Held(Path.GetFileName(destination),destination));
                originalByStaged[destination]=Path.GetFullPath(originalSource);
                RefreshViews();
            }
        }
        catch(OperationCanceledException)
        {
            // An explicit cancellation is not an error dialog.
            System.Diagnostics.Debug.WriteLine("DeskSpace Deck copy cancelled");
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine("R173 COPY FAILED: "+ex.GetType().Name+
                ": "+ex.Message);
            System.Diagnostics.Debug.WriteLine("DeskSpace Deck Copy error: "+ex);
            lastCopyError=ex.GetType().Name;
            RefreshViews();
            // A modal warning in PreviewDrop freezes desktop automation and
            // can permanently trap a hidden widget after the Explorer switch.
            _=Task.Delay(TimeSpan.FromSeconds(12)).ContinueWith(_=>
            {
                try{host.Dispatcher.BeginInvoke(new Action(()=>{
                    lastCopyError=null;
                    RefreshViews();
                }));}
                catch(TaskCanceledException){}
                catch(InvalidOperationException){}
            });
        }
        finally{busy=false;RefreshViews();}
    }
    private void ClearAll()
    {
        foreach(var item in held.ToArray())Remove(item);
    }
    // FileSystemWatcher.Created can arrive before Save As / browser writes
    // finish. An exclusive read prevents retaining an incomplete copy.
    // Only the background Task.Run worker waits; WPF remains responsive.
    private static void CopyFileWhenReady(string source,string destination)
    {
        IOException? last=null;
        for(int attempt=0;attempt<20;attempt++)
        {
            try
            {
                using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.None);
                using var output=new FileStream(destination,FileMode.Create,FileAccess.Write,FileShare.None);
                input.CopyTo(output);
                output.Flush(true);
                return;
            }
            catch(IOException ex)
            {
                last=ex;
                try{if(File.Exists(destination))File.Delete(destination);}
                catch(IOException){}
                catch(UnauthorizedAccessException){}
                if(attempt<19)System.Threading.Thread.Sleep(200);
            }
        }
        throw new IOException("File is still being saved. Finish saving and drag it again.",last);
    }
    private static void CopyFolder(string source,string destination)
    {
        // Never traverse junctions or symbolic links into unrelated trees.
        Directory.CreateDirectory(destination);
        var pending=new Stack<(string Source,string Destination)>();
        pending.Push((source,destination));
        while(pending.Count>0)
        {
            var (folder,target)=pending.Pop();
            foreach(var file in Directory.EnumerateFiles(folder))
            {
                if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)continue;
                File.Copy(file,Path.Combine(target,Path.GetFileName(file)),false);
            }
            foreach(var dir in Directory.EnumerateDirectories(folder))
            {
                if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)continue;
                var child=Path.Combine(target,Path.GetFileName(dir));
                Directory.CreateDirectory(child);
                pending.Push((dir,child));
            }
        }
    }
    private static void DeletePath(string path)
    {
        try {
            if(File.Exists(path))File.Delete(path);
            else if(Directory.Exists(path))Directory.Delete(path,true);
            var parent=Path.GetDirectoryName(path);
            if(parent!=null&&Directory.Exists(parent)&&!Directory.EnumerateFileSystemEntries(parent).Any())
                Directory.Delete(parent);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    private void Remove(Held item)
    {
        if(item.AutoDetected)
        {
            DeskSpaceRecentFileStateV99.Dismiss(item.StagedPath);
            detected.Remove(item); // Never delete the user's original file
            if(string.Equals(deckPreview?.CurrentPath,item.StagedPath,
                StringComparison.OrdinalIgnoreCase))deckPreview?.Close();
        }
        else
        {
            if(!held.Remove(item))return;
            originalByStaged.Remove(item.StagedPath);
            DeletePath(item.StagedPath);
            RefreshViews();
        }
        Render();
    }
    private void CopyToClipboard(Held item)
    {
        try{
            var paths=new StringCollection();paths.Add(item.StagedPath);
            Clipboard.SetFileDropList(paths);
            // Windows gives no reliable confirmation of a Ctrl+V into another app.
            // Leave the temporary copy until manually cleared or dragged successfully.
        }catch(Exception ex){MessageBox.Show(ex.Message,"DeskSpace temporary shelf");}
    }
    private static TextBlock Text(string text,int size,Brush foreground)=>new(){
        Text=text,FontSize=size,Foreground=foreground,
        TextTrimming=TextTrimming.CharacterEllipsis,
        VerticalAlignment=VerticalAlignment.Center
    };
    // Excel suggestion state is independent of Running Apps expansion.
    private bool excelClipsExpandedV376=true;
    private static void OnClipsChangedV376(){RefreshViews();}
    private static void OnDeskTouchChangedV378()
    {
        foreach(var view in Views.ToArray())
        {
            if(view.disposed)continue;
            try
            {
                view.host.Dispatcher.BeginInvoke(new Action(()=>
                {
                    if(!view.disposed)view.Render();
                }));
            }
            catch{}
        }
    }
    private bool excelExpandedV122=true,excelRefreshingV122,reviewingExcelV122;
    private readonly List<(Guid Id,string Name,int Writable)> excelMatchesV122=new();
    private readonly DispatcherTimer excelSuggestTimerV122=new(){
        Interval=TimeSpan.FromSeconds(18)
    };
    private bool excelSuggestTimerConnectedV122;
    private void OnBeforeModalDialogV377()
    {
        if(disposed)return;
        if(!host.Dispatcher.CheckAccess())
        {
            host.Dispatcher.BeginInvoke(new Action(OnBeforeModalDialogV377));
            return;
        }
        deckPreview?.Close();
        DeskSpaceStableHoverV93.CloseAll();
    }
    private void WakeDeckV380()
    {
        if(disposed)return;
        if(!host.Dispatcher.CheckAccess())
        {
            host.Dispatcher.BeginInvoke(new Action(WakeDeckV380));
            return;
        }
        deckDismissed=false;
        deckMinimized=false;
        Render();
    }
    private void CloseHoverPopupsV380()
    {
        deckPreview?.Close();
        DeskSpaceStableHoverV93.CloseAll();
    }
    private bool ShowFilePreviewFromCoordinatorV380(string path)
    {
        if(disposed)return false;
        deckDismissed=false;
        deckMinimized=false;
        Render();
        if(!popup.IsOpen)return false;
        deckPreview ??= new DeskSpaceDeckPreviewV99(panel);
        return deckPreview.ShowExplicitFromCoordinator(path);
    }
    // Read-only previews only. Requires an ACTUAL foreground Excel window,
    // a unique saved reference-label signature and at least one safe value.
    // Never silently change a workbook.
    private async void RefreshExcelSuggestionsV122()
    {
        if(disposed||excelRefreshingV122||reviewingExcelV122)return;
        excelRefreshingV122=true;
        try
        {
            var found=new List<(Guid Id,string Name,int Writable)>();
            if(DeskSpaceExcelActiveV122.ForegroundExcel())
            {
                var templates=DeskSpaceExcelStoreV16.Load().Where(x=>
                    x.CoordinatesVerified &&
                    x.Cells.Any(c=>c.Role=="Value" && c.ValueKind!="blank") &&
                    (x.Anchors.Count>0 || x.Cells.Any(c=>c.Role=="Reference")))
                    .Take(8).ToArray();
                foreach(var item in templates)
                {
                    if(disposed||!DeskSpaceExcelActiveV122.ForegroundExcel())break;
                    try {
                        var proposed=await DeskSpaceExcelWorkerV41.PreviewAsync(
                            item,false,false);
                        if(DeskSpaceExcelActiveV122.SafeToSuggest(
                            DeskSpaceExcelActiveV122.ForegroundExcel(),
                            proposed.Verified,proposed.Writable))
                            found.Add((item.Id,item.Name,proposed.Writable));
                    }catch(Exception){} // No match never changes Excel.
                }
            }
            if(disposed)return;
            var prior=excelMatchesV122.ToArray();
            excelMatchesV122.Clear();excelMatchesV122.AddRange(found);
            if(!prior.SequenceEqual(found))Render();
        }
        catch(Exception ex){
            System.Diagnostics.Debug.WriteLine("DeskSpace Excel suggestions: "+ex);
        }
        finally{excelRefreshingV122=false;}
    }
    private async void ReviewExcelSuggestionV122(Guid id)
    {
        if(reviewingExcelV122)return;
        reviewingExcelV122=true;
        try
        {
            OnBeforeModalDialogV377();
            var saved=DeskSpaceExcelStoreV16.Load();
            var item=saved.FirstOrDefault(x=>x.Id==id);
            if(item==null)throw new InvalidOperationException(
                "The saved mapping changed. Refresh suggestions.");
            bool useOverwrite=false;
            var proposal=await DeskSpaceExcelWorkerV41.PreviewAsync(
                item,false,false);
            if(!proposal.Verified || proposal.Writable<1)
            {
                var overwriteProposal=await DeskSpaceExcelWorkerV41.PreviewAsync(
                    item,false,true);
                if(overwriteProposal.Verified && overwriteProposal.Writable>0)
                {
                    proposal=overwriteProposal;
                    useOverwrite=true;
                }
            }
            if(!proposal.Verified || proposal.Writable<1)
                throw new InvalidOperationException(
                    string.IsNullOrWhiteSpace(proposal.Reason)
                        ? "The Excel headers or destination changed. No values pasted."
                        : proposal.Reason);
            string promptBody=
                "Match: "+item.Name+"\n"+proposal.Reason+
                "\n\nPaste "+proposal.Writable+
                " values into "+proposal.SheetName+"?\n"+
                (useOverwrite
                    ? "Matched destination cells already have values and will be replaced (existing formulas stay protected). "
                    : "Existing values and formulas stay protected. ")+
                "A workbook backup is made first; Excel is not auto-saved.";
            if(!DeskSpaceExcelClipboardV39.ConfirmModal(
                "DeskSpace · Review header/value paste",
                promptBody,true))return;
            // The user approved a particular mapping and destination.
            // Excel or the saved mapping may change during the dialog.
            // A second, read-only COM preview MUST match every cell before
            // any write or backup workflow is entered.
            var currentMappingV263=DeskSpaceExcelStoreV16.Load()
                .FirstOrDefault(x=>x.Id==id);
            if(currentMappingV263==null)
                throw new InvalidOperationException(
                    "The mapping changed after review. Refresh suggestions.");
            var currentProposalV263=await DeskSpaceExcelWorkerV41.PreviewAsync(
                currentMappingV263,false,useOverwrite);
            if(!DeskSpaceExcelSuggestionReviewV263.SameTarget(
                proposal,currentProposalV263))
                throw new InvalidOperationException(
                    "Excel or the destination changed during review. Preview again.");
            var backup=await DeskSpaceExcelWorkerV41.ApplyAsync(
                currentProposalV263,currentMappingV263,useOverwrite);
            DeskSpaceExcelClipboardV39.ConfirmModal(
                "DeskSpace Excel",
                "Value mapping applied ("+currentProposalV263.Writable+" values pasted).\n"+
                "Review Excel and save manually.\nSafety backup: "+backup,false);
            RefreshExcelSuggestionsV122();
        }
        catch(Exception ex)
        {
            DeskSpaceExcelClipboardV39.ConfirmModal(
                "DeskSpace Excel",
                "Excel suggestion could not be pasted:\n"+ex.Message,false);
        }
        finally{reviewingExcelV122=false;}
    }
    // Scan in the background. Do not block circle hover, dragging, or file drops.
    private async void RefreshRunningApps()
    {
        if(!disposed && !excelSuggestTimerConnectedV122)
        {
            excelSuggestTimerConnectedV122=true;
            excelSuggestTimerV122.Tick+=(_,_)=>RefreshExcelSuggestionsV122();
            excelSuggestTimerV122.Start();
            RefreshExcelSuggestionsV122();
        }
        if(disposed||refreshingRunningApps)return;
        refreshingRunningApps=true;
        try
        {
            var windows=await Task.Run(DeskSpaceRunningAppsV88.SnapshotWindows);
            if(disposed)return;
            var snapshot=DeskSpaceRunningAppsV88.GroupVisible(windows);
            var previous=runningWindows.Select(x=>x.Name+"|"+x.Handle+
                "|"+x.WindowTitle).ToArray();
            var current=windows.Select(x=>x.Name+"|"+x.Handle+
                "|"+x.WindowTitle).ToArray();
            if(!previous.SequenceEqual(current))
            {
                if(DeskSpaceStableHoverV93.IsHoverActive)
                    appRenderPending=true;
                else
                {
                    runningWindows=windows;
                    runningApps=snapshot;
                    Render();
                }
            }
        }
        catch(Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("DeskSpace running apps refresh: "+ex);
        }
        finally{refreshingRunningApps=false;}
    }
    private static Button DeckHeaderButton(string symbol,string tooltip,Action click)
    {
        var button=new Button{
            Content=symbol,ToolTip=tooltip,
            Width=22,Height=22,MinWidth=22,MinHeight=22,
            FontSize=13,FontWeight=FontWeights.Medium,
            Foreground=Brushes.LightSteelBlue,
            BorderThickness=new Thickness(0),
            Background=Brushes.Transparent,
            Padding=new Thickness(0),Margin=new Thickness(0,0,1,0),
            VerticalAlignment=VerticalAlignment.Center,
            HorizontalContentAlignment=HorizontalAlignment.Center,
            VerticalContentAlignment=VerticalAlignment.Center,
            Cursor=Cursors.Hand
        };
        var chrome=new FrameworkElementFactory(typeof(Border));
        chrome.Name="Chrome";
        chrome.SetValue(Border.CornerRadiusProperty,new CornerRadius(5));
        chrome.SetValue(Border.BackgroundProperty,
            new System.Windows.TemplateBindingExtension(
                System.Windows.Controls.Control.BackgroundProperty));
        var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty,
            HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty,
            VerticalAlignment.Center);
        chrome.AppendChild(presenter);
        button.Template=new ControlTemplate(typeof(Button)){VisualTree=chrome};
        button.MouseEnter+=(_,_)=>button.Background=new SolidColorBrush(
            Color.FromArgb(115,101,126,167));
        button.MouseLeave+=(_,_)=>button.Background=Brushes.Transparent;
        button.Click+=(_,_)=>click();
        return button;
    }
    // Only refresh the deck when the media title/playback state actually
    // changes. The transport controls never auto-start or interrupt playback.
    private readonly DispatcherTimer mediaDeckTimerV123=new(){
        Interval=TimeSpan.FromSeconds(1.8)
    };
    private string mediaDeckStampV123="";
    private bool mediaDeckTimerConnectedV123;
    private void RefreshMediaDeckV123()
    {
        if(disposed)return;
        var player=DeskSpaceMediaV18.ActiveV123;
        var stamp=player?.DeckStampV123??"";
        if(stamp==mediaDeckStampV123)return;
        mediaDeckStampV123=stamp;
        Render();
    }
    private void ContextChangedV280()
    {
        if(!disposed)Render();
    }

    private void Render()
    {
        if(disposed)return;
        if(searchActiveV225)
        {
            // Two-second running-app refresh and shared Deck updates must
            // not resurrect the Popup in front of the Search field.
            deckPreview?.Close();
            popup.IsOpen=false;
            return;
        }
        DeskSpaceMediaV18.DeckIntegrationV123=true;
        if(!mediaDeckTimerConnectedV123)
        {
            mediaDeckTimerConnectedV123=true;
            mediaDeckTimerV123.Tick+=(_,_)=>RefreshMediaDeckV123();
            mediaDeckTimerV123.Start();
        }
        deckPreview ??= new DeskSpaceDeckPreviewV99(panel);
        deckPreview.CloseIfMissing();
        list.Children.Clear();
        networkSpeedLabelV372=null;
        if(pendingDuplicateV211 is { } duplicateV211)
        {
            var row=new StackPanel{Margin=new Thickness(5,3,5,6)};
            row.Children.Add(new TextBlock{
                Text="Identical file already held: "+duplicateV211.SourceName+
                    " matches "+duplicateV211.ExistingName,
                FontSize=11,TextWrapping=TextWrapping.Wrap,
                Foreground=Brushes.White
            });
            var choices=new StackPanel{Orientation=Orientation.Horizontal};
            var keep=new Button{Content="Keep both",FontSize=10,
                ToolTip="Retain an additional copy; original and existing held file remain intact",
                Padding=new Thickness(7,2,7,2),Margin=new Thickness(0,3,5,0)};
            keep.Click+=(_,_)=>duplicateV211.Decision.TrySetResult(true);
            var skip=new Button{Content="Skip",FontSize=10,
                ToolTip="Do not stage another copy; leave both original and existing held item unchanged",
                Padding=new Thickness(7,2,7,2),Margin=new Thickness(0,3,0,0)};
            skip.Click+=(_,_)=>duplicateV211.Decision.TrySetResult(false);
            choices.Children.Add(keep);choices.Children.Add(skip);
            row.Children.Add(choices);
            list.Children.Add(row);
            // A prior dismissed Deck must not silently hide the user's
            // explicit keep/skip decision.
            deckDismissed=false;
        }
        if(lastCopyError!=null)
        {
            list.Children.Add(new TextBlock{
                Text="Copy could not finish ("+lastCopyError+"). Original preserved.",
                Foreground=Brushes.Orange,FontSize=11,TextWrapping=TextWrapping.Wrap,
                Margin=new Thickness(5,2,5,6)});
            popup.IsOpen=host.IsVisible;
            return; // error row remains visible even with an empty shelf
        }
        if(copyInProgress)
        {
            var copyRow=new DockPanel{
                Margin=new Thickness(5,2,5,4),LastChildFill=true};
            var cancelCopy=new Button{Content="Cancel Copy",FontSize=10,
                ToolTip="Cancel staging; source files and existing Deck items remain unchanged",
                Padding=new Thickness(6,2,6,2),MinWidth=80};
            cancelCopy.Click+=(_,_)=>copyCancellation?.Cancel();
            DockPanel.SetDock(cancelCopy,Dock.Right);
            copyRow.Children.Add(cancelCopy);
            var copiedMiB=copyBytesWritten/(1024.0*1024.0);
            var totalMiB=copyBytesTotal/(1024.0*1024.0);
            copyRow.Children.Add(new TextBlock{
                Text=$"Copy: {copyFilesWritten}/{copyFilesTotal} files · "+
                    $"{copiedMiB:F1}/{totalMiB:F1} MiB",
                Foreground=Brushes.White,FontSize=11,
                TextTrimming=TextTrimming.CharacterEllipsis,
                VerticalAlignment=VerticalAlignment.Center
            });
            list.Children.Add(copyRow);
        }
        if(zipInProgress)
        {
            // Display this transaction in the existing shared Deck, never
            // as a floating popup outside the circle.
            var progressRow=new DockPanel{
                Margin=new Thickness(5,2,5,4),LastChildFill=true};
            var cancel=new Button{Content="Cancel ZIP",FontSize=10,
                ToolTip="Cancel ZIP safely; the original folder is unchanged",
                Padding=new Thickness(6,2,6,2),MinWidth=75};
            cancel.Click+=(_,_)=>zipCancellation?.Cancel();
            DockPanel.SetDock(cancel,Dock.Right);progressRow.Children.Add(cancel);
            progressRow.Children.Add(new TextBlock{
                Text="ZIP: "+zipFilesWritten+" files",
                Foreground=Brushes.White,FontSize=11,
                VerticalAlignment=VerticalAlignment.Center
            });
            list.Children.Add(progressRow);
        }
        if(!DeskSpaceDeckVisibilityV89.Visible)
        {
            deckPreview?.Close();
            DeskSpaceStableHoverV93.CloseAll();
            popup.IsOpen=false;
            return;
        }
        // Opening new apps never resurrects a dismissed deck. A new
        // held or recently created file does.
        if(deckDismissed)
        {
            string currentNonApp=NonAppSignature();
            if((held.Count+detected.Count>0 ||
                recognizedFolderV363.Count>0 ||
                DeskSpaceDeckCoordinatorV380.HasUrgentDeckContent(host)) &&
               !string.Equals(currentNonApp,dismissedNonAppSignature,
                   StringComparison.Ordinal))
                deckDismissed=false;
            else
            {
                popup.IsOpen=false;
                return;
            }
        }
        // Display live discovery entries AND existing manually staged files
        // on exactly the same below-circle Popup, without blocking the ring.
        detected.RemoveAll(x=>!File.Exists(x.StagedPath));
        if(held.Count+detected.Count+runningApps.Count+
            excelMatchesV122.Count==0 && recognizedFolderV363.Count==0 &&
            DeskSpaceMediaV18.ActiveV123?.DeckVisibleV123!=true &&
            !DeskSpaceDeckCoordinatorV380.HasUrgentDeckContent(host) && !busy)
        {
            popup.IsOpen=false;
            return;
        }
        // A genuine closed->open transition always restores the expanded
        // standard view. Re-render while open preserves only user minimize.
        if(!popup.IsOpen)deckMinimized=false;
        // Slim header is part of the existing floating deck. No second panel.
        var title=new DockPanel{
            Margin=new Thickness(1,0,1,3),
            Background=new SolidColorBrush(Color.FromArgb(145,34,48,79)),
            LastChildFill=true,MinHeight=26
        };
        var close=DeckHeaderButton("×",
            "Dismiss deck until a new non-app action occurs",()=>{
            dismissedNonAppSignature=NonAppSignature();
            deckDismissed=true;
            deckPreview?.Close();
            DeskSpaceStableHoverV93.CloseAll();
            popup.IsOpen=false;
        });
        DockPanel.SetDock(close,Dock.Right);
        title.Children.Add(close);
        var previewMode=DeckHeaderButton(previewOnHover?"◉":"◎",
            previewOnHover?"Disable file preview on hover":
                "Preview files on hover (or use each row's eye button)",()=>{
                previewOnHover=!previewOnHover;
                if(!previewOnHover)deckPreview?.Close();
                Render();
            });
        DockPanel.SetDock(previewMode,Dock.Right);
        title.Children.Add(previewMode);
        // Restore all three original header actions. Minimize changes state
        // only when clicked; regular opening, refresh and restart are expanded.
        var minimise=DeckHeaderButton(deckMinimized?"▢":"−",
            deckMinimized?"Expand deck":"Minimise deck to header",()=>{
                deckMinimized=!deckMinimized;
                if(deckMinimized)
                {
                    deckPreview?.Close();
                    DeskSpaceStableHoverV93.CloseAll();
                }
                Render();
                SyncNetworkSpeedTimerV373();
                if(!deckMinimized)
                    DeskSpaceMonitorDockV190.RequestReflowV314(panel,true);
            });
        DockPanel.SetDock(minimise,Dock.Right);
        title.Children.Add(minimise);
        var heading=Text(
            DeskSpaceDeckHeaderV226.Format(busy,runningApps.Count,
                held.Count,detected.Count),11,Brushes.White);
        heading.Margin=new Thickness(8,0,0,0);
        heading.FontWeight=FontWeights.SemiBold;
        heading.Foreground=DeskSpaceDesignV283.Solid(
            DeskSpaceDesignV283.Current.Text);
        // WPF ScrollViewer may measure its StackPanel with unbounded width:
        // cap header text separately from the Deck's three right buttons.
        // Ellipsis prevents the title from pushing an owned Popup across
        // the source monitor when data counts grow.
        // Three header actions: minimize/expand, preview and dismiss.
        heading.MaxWidth=Math.Max(70,panel.MaxWidth-103);
        heading.MinWidth=0;
        heading.TextTrimming=TextTrimming.CharacterEllipsis;
        heading.ToolTip="Running applications / held copies / recent files";
        title.Children.Add(heading);
        list.Children.Add(title);
        // Only an EXPLICIT user minimize click may hide Deck contents.
        // Never automatically collapse due to app changes or hover/focus.
        if(deckMinimized)
        {
            deckPreview?.Close();
            DeskSpaceStableHoverV93.CloseAll();
            popup.IsOpen=host.IsVisible;
            SyncNetworkSpeedTimerV373();
            return;
        }
        // R372: speed readout is a slim second row INSIDE the existing
        // popup Deck, below its native controls and above Running Apps.
        // No extra overlay or changes to Deck/circle anchoring geometry.
        networkSpeedLabelV372=new TextBlock{
            Text=networkSpeedV372.Display,
            FontSize=10,FontWeight=FontWeights.Medium,
            FontFamily=new FontFamily("Segoe UI"),
            Foreground=new SolidColorBrush(Color.FromRgb(161,217,249)),
            VerticalAlignment=VerticalAlignment.Center,
            HorizontalAlignment=HorizontalAlignment.Center,
            TextTrimming=TextTrimming.CharacterEllipsis,
            TextAlignment=TextAlignment.Center,
            Margin=new Thickness(5,2,5,2),
            ToolTip="Live download ↓ and upload ↑; refreshed once per second while the Deck is open"
        };
        list.Children.Add(new Border{
            CornerRadius=new CornerRadius(6),
            Background=new SolidColorBrush(Color.FromArgb(165,27,48,77)),
            BorderBrush=new SolidColorBrush(Color.FromArgb(85,109,159,207)),
            BorderThickness=new Thickness(1),
            Margin=new Thickness(5,0,5,5),
            MinHeight=21,
            Child=networkSpeedLabelV372
        });
        DeskSpaceDeskTouchBridgeV378.AddDeckSection(list);
        DeskSpaceDeckCoordinatorV380.AddPriorityDeckSections(host,list,Render);
        // Running Apps is hover-only; the full Deck is standard view.
        DeskSpaceRunningAppsV88.AddHoverGroupLive(list,runningApps,runningWindows,
            (appsNow,windowsNow)=>{
                if(disposed)return;
                runningApps=appsNow;
                runningWindows=windowsNow;
                heading.Text=DeskSpaceDeckHeaderV226.Format(
                    busy,appsNow.Count,held.Count,detected.Count);
                if(appsNow.Count==0)Render();
            },
            ()=>{
                if(disposed||!appRenderPending)return;
                appRenderPending=false;
                // Let WPF close the popup HWND before touching the deck.
                host.Dispatcher.BeginInvoke(new Action(()=>{
                    if(disposed)return;
                    Render();
                    RefreshRunningApps();
                }));
            });
        var activeMedia=DeskSpaceMediaV18.ActiveV123;
        if(activeMedia?.DeckDismissedV272==true)
        {
            // Close removes transport buttons; only an explicit click
            // restores them for the same track. Keep a compact affordance
            // instead of forcing the user to wait for a new song to begin.
            var restore=new Button{
                Content="♫  Show media controls",
                ToolTip="Restore the closed Media Player controls without playing music",
                FontSize=11,Padding=new Thickness(8,4,8,4),
                Margin=new Thickness(4,3,4,3)
            };
            System.Windows.Automation.AutomationProperties.SetName(
                restore,"Restore media Deck controls");
            restore.Click+=(_,_)=>{
                if(activeMedia.RestoreDeckV272())Render();
            };
            list.Children.Add(restore);
        }
        if(activeMedia?.DeckVisibleV123==true)
        {
            var mediaPanel=new StackPanel{Margin=new Thickness(3,3,3,5)};
            var header=new DockPanel{LastChildFill=true};
            var mediaCloseButtonV123=new Button{Content="×",FontSize=13,
                MinWidth=23,Padding=new Thickness(3,1,3,1),
                ToolTip="Close media controls without stopping playback"};
            mediaCloseButtonV123.Click+=(_,_)=>{activeMedia.DismissPanelV123();Render();};
            DockPanel.SetDock(mediaCloseButtonV123,Dock.Right);
            header.Children.Add(mediaCloseButtonV123);
            header.Children.Add(Text("♫ Media Player",12,Brushes.White));
            mediaPanel.Children.Add(header);
            var track=Text(activeMedia.DeckTitleV123,11,Brushes.White);
            track.ToolTip=activeMedia.DeckTitleV123;
            mediaPanel.Children.Add(track);
            if(!string.IsNullOrWhiteSpace(activeMedia.DeckArtistV123))
                mediaPanel.Children.Add(Text(activeMedia.DeckArtistV123,10,
                    Brushes.LightSteelBlue));
            var transport=new WrapPanel{
                HorizontalAlignment=HorizontalAlignment.Center,
                Margin=new Thickness(0,4,0,0)};
            void Action(string label,string command,string tooltip)
            {
                var b=new Button{Content=label,MinWidth=40,Height=29,
                    Padding=new Thickness(3),Margin=new Thickness(2),
                    ToolTip=tooltip};
                b.Click+=(_,_)=>activeMedia.DeckCommandV123(command);
                transport.Children.Add(b);
            }
            Action("«","previous","Previous track");
            Action(activeMedia.DeckPlayingV123?"Ⅱ":"▶","toggle","Play / Pause");
            Action("»","next","Next track");
            Action("Mute","mute","Mute or unmute system audio");
            Action("■","stop","Stop playback");
            mediaPanel.Children.Add(transport);
            list.Children.Add(new Border{
                Background=new SolidColorBrush(Color.FromRgb(39,53,83)),
                BorderBrush=new SolidColorBrush(Color.FromRgb(72,88,125)),
                BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(7),Child=mediaPanel,
                Margin=new Thickness(2,3,2,4)
            });
        }
        // Session-only Smart Context appears in THIS Deck and is shared
        // by the monitor widgets without another monitoring panel.
        list.Children.Add(DeskSpaceSmartContextDeckV280.CreatePanel(
            host,ContextChangedV280));
        if(DeskSpaceExcelActiveV122.ForegroundExcel() && excelMatchesV122.Count==0)
        {
            var pasteGroup=DeskSpaceShelfGroupsV88.Add(list,"Excel paste",1,true,()=>{});
            var pasteBtn=new Button{
                Content="Paste to Excel · Clipboard & mappings",
                ToolTip="Connect to active Microsoft Excel workbook to paste copied values or mappings",
                FontSize=11,Padding=new Thickness(6,5,6,5),
                Margin=new Thickness(1,2,1,2),
                HorizontalContentAlignment=HorizontalAlignment.Left
            };
            pasteBtn.Click+=(_,_)=>DeskSpaceExcelClipboardV39.ShowActive();
            pasteGroup.Children.Add(pasteBtn);
        }
        var excelClipGroup=DeskSpaceShelfGroupsV88.Add(list,
            "Excel clipboard",DeskSpaceExcelClipboardV39.SharedClips.Count,
            excelClipsExpandedV376,()=>{
                excelClipsExpandedV376=!excelClipsExpandedV376;Render();
            });
        if(excelClipsExpandedV376)
            foreach(var clip in DeskSpaceExcelClipboardV39.SharedClips.ToArray())
            {
                var row=new Border{
                    Background=new SolidColorBrush(Color.FromArgb(145,39,50,84)),
                    CornerRadius=new CornerRadius(6),
                    Padding=new Thickness(6,4,6,4),
                    Margin=new Thickness(1,2,1,3)
                };
                var rowContent=new StackPanel();
                var header=new DockPanel();
                var drop=new Button{
                    Content="×",FontSize=12,MinWidth=20,Padding=new Thickness(1),
                    ToolTip="Remove from Excel clipboard"
                };
                drop.Click+=(_,_)=>{
                    DeskSpaceExcelClipboardV39.SharedClips.Remove(clip);
                    DeskSpaceExcelClipboardV39.NotifyChanged();
                };
                DockPanel.SetDock(drop,Dock.Right);
                header.Children.Add(drop);
                header.Children.Add(new TextBlock{
                    Text=clip.SourceSheet+" · "+clip.SourceAddress,
                    FontWeight=FontWeights.SemiBold,FontSize=11,Foreground=Brushes.White
                });
                rowContent.Children.Add(header);
                rowContent.Children.Add(new TextBlock{
                    Text=clip.RowCount+" rows × "+clip.ColumnCount+" cols · "+clip.Cells.Count+" copied cells",
                    FontSize=10,Foreground=Brushes.LightSteelBlue,
                    Margin=new Thickness(0,2,0,4)
                });
                var actions=new WrapPanel();
                var copyBtn=new Button{
                    Content="Copy values",FontSize=11,
                    Padding=new Thickness(6,3,6,3),Margin=new Thickness(0,0,4,0),
                    ToolTip="Copy cell values to Windows clipboard"
                };
                copyBtn.Click+=(_,_)=>DeskSpaceExcelClipboardV39.CopyPlain(clip);
                actions.Children.Add(copyBtn);

                var pasteBtn=new Button{
                    Content="Paste to Excel",FontSize=11,
                    Padding=new Thickness(6,3,6,3),
                    ToolTip="Paste values directly to active Excel workbook with backup"
                };
                pasteBtn.Click+=(_,_)=>DeskSpaceExcelClipboardV39.PasteExcel(clip);
                actions.Children.Add(pasteBtn);

                rowContent.Children.Add(actions);
                row.Child=rowContent;
                excelClipGroup.Children.Add(row);
            }
        var suggestionGroup=DeskSpaceShelfGroupsV88.Add(list,
            "Excel paste suggestions",excelMatchesV122.Count,
            excelExpandedV122,()=>{
                excelExpandedV122=!excelExpandedV122;Render();
            });
        if(excelExpandedV122)
            foreach(var suggestion in excelMatchesV122.ToArray())
            {
                var id=suggestion.Id;
                var action=new Button{
                    Content="Review & paste · "+suggestion.Name+" ("+
                        suggestion.Writable+" values)",
                    ToolTip="Verified Excel header match · preview again and "+
                        "confirm before writing; never automatic",
                    FontSize=11,Padding=new Thickness(6,5,6,5),
                    Margin=new Thickness(1,2,1,2),
                    HorizontalContentAlignment=HorizontalAlignment.Left
                };
                action.Click+=(_,_)=>ReviewExcelSuggestionV122(id);
                suggestionGroup.Children.Add(action);
            }
        // The existing Deck displays a compact action after a successful
        // ZIP/Copy drop. The original two-part circle remains unchanged.
        if(recognizedFolderV363.Count>0)
        {
            var match=recognizedFolderV363[0];
            var folderActions=new StackPanel{
                Margin=new Thickness(5,4,5,5)
            };
            var top=new DockPanel{LastChildFill=true};
            var dismiss=new Button{
                Content="×",FontSize=12,MinWidth=22,
                ToolTip="Dismiss application suggestion; files are untouched",
                Padding=new Thickness(2,0,2,0)
            };
            dismiss.Click+=(_,_)=>{
                Interlocked.Increment(ref recognizedFolderEpochV363);
                recognizedFolderV363=
                    Array.Empty<DeskSpaceFolderAppRecognitionV363.Suggestion>();
                recognizedFolderErrorV363=null;
                RefreshViews();
            };
            DockPanel.SetDock(dismiss,Dock.Right);
            top.Children.Add(dismiss);
            bool targetIsFile=!string.Equals(match.Target,match.Folder,
                StringComparison.OrdinalIgnoreCase);
            var sourceName=targetIsFile?Path.GetFileName(match.Target):
                Path.GetFileName(match.Folder.TrimEnd(
                    Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar));
            top.Children.Add(Text((targetIsFile?"File · ":"Folder · ")+
                sourceName,11,Brushes.White));
            folderActions.Children.Add(top);
            folderActions.Children.Add(Text(
                match.FolderKind+" · "+match.Evidence,10,Brushes.LightSteelBlue));
            // Keep Explorer visible even for mixed Tally + Winman folders.
            foreach(var choice in recognizedFolderV363.Take(5))
            {
                bool available=DeskSpaceFolderAppRecognitionV363.IsAvailable(choice);
                var action=new Button{
                    Content=choice.AppId=="Explorer"
                        ?"Open folder in Explorer"
                        :choice.AppId=="Default"
                            ?"Open with "+choice.AppName
                            :"Open "+choice.AppName,
                    IsEnabled=available,FontSize=11,
                    HorizontalContentAlignment=HorizontalAlignment.Left,
                    Padding=new Thickness(7,4,7,4),
                    Margin=new Thickness(1,2,1,1),
                    ToolTip=available
                        ?"Open only when clicked; never executes folder contents automatically"
                        :choice.AppName+" was not found on this computer"
                };
                action.Click+=(_,_)=>OpenRecognizedFolderV363(choice);
                folderActions.Children.Add(action);
            }
            if(!string.IsNullOrWhiteSpace(recognizedFolderErrorV363))
                folderActions.Children.Add(Text(
                    recognizedFolderErrorV363,10,Brushes.OrangeRed));
            list.Children.Add(new Border{
                CornerRadius=new CornerRadius(8),
                Background=new SolidColorBrush(Color.FromArgb(150,39,53,85)),
                Padding=new Thickness(5),
                Margin=new Thickness(2,3,2,4),
                Child=folderActions
            });
        }
        DeskSpaceDeckCoordinatorV380.AddInformationDeckSection(host,list,Render);
        var heldGroup=DeskSpaceShelfGroupsV88.Add(list,"Held Files",
            held.Count,heldExpanded,()=>{
                heldExpanded=!heldExpanded;Render();
            });
        if(heldExpanded && held.Count>0)
        {
            var clearCopies=new Button{Content="Clear copies",FontSize=11,
                HorizontalAlignment=HorizontalAlignment.Right,
                Padding=new Thickness(5,2,5,2),Margin=new Thickness(2),
                ToolTip="Discard held copies only; originals remain untouched"};
            clearCopies.Click+=(_,_)=>ClearAll();
            heldGroup.Children.Add(clearCopies);
        }
        var recentGroup=DeskSpaceShelfGroupsV88.Add(list,"Recent Files",
            detected.Count,recentExpanded,()=>{
                recentExpanded=!recentExpanded;Render();
            });
        if(recentExpanded && detected.Count>0)
        {
            var dismissRecent=new Button{Content="Dismiss new",FontSize=11,
                HorizontalAlignment=HorizontalAlignment.Right,
                Padding=new Thickness(5,2,5,2),Margin=new Thickness(2),
                ToolTip="Dismiss only recent suggestions; never delete original files"};
            dismissRecent.Click+=(_,_)=>{
                DeskSpaceRecentFileStateV99.DismissMany(
                    detected.Select(x=>x.StagedPath).ToArray());
                deckPreview?.Close();
                detected.Clear();Render();
            };
            recentGroup.Children.Add(dismissRecent);
        }
        bool recentHeading=false;
        foreach(var item in
            (heldExpanded?held:Enumerable.Empty<Held>()).Concat(
             recentExpanded?detected:Enumerable.Empty<Held>()).ToArray())
        {
            if(item.AutoDetected && !recentHeading)
            {
                recentHeading=true;
                // The "Recent Files" group already identifies these rows.
            }
            var row=new Border{
                CornerRadius=new CornerRadius(8),
                Background=new SolidColorBrush(Color.FromArgb(145,39,50,84)),
                Padding=new Thickness(6,5,3,5),
                Margin=new Thickness(1,2,1,2),
                ToolTip=item.AutoDetected
                    ?"New file; drag onto DeskSpace circle to hold a copy"
                    :"Held copy; drag to another application or click Copy"
            };
            var content=new DockPanel {LastChildFill=true};
            var remove=new Button{Content="×",FontSize=13,MinWidth=22,Padding=new Thickness(1),
                ToolTip=item.AutoDetected
                    ?"Dismiss this suggestion (original file stays)"
                    :"Discard temporary copy"};
            remove.Click+=(_,_)=>Remove(item);
            DockPanel.SetDock(remove,Dock.Right);content.Children.Add(remove);
            var previewFile=new Button{Content="◉",FontSize=12,MinWidth=25,
                Padding=new Thickness(1),ToolTip="Preview this file without opening it"};
            previewFile.Foreground=Brushes.LightSteelBlue;
            previewFile.Background=Brushes.Transparent;
            previewFile.BorderThickness=new Thickness(0);
            previewFile.ToolTip="Preview file in the compact deck";
            deckPreview?.Bind(previewFile,row,item.StagedPath,()=>previewOnHover);
            DockPanel.SetDock(previewFile,Dock.Right);
            content.Children.Add(previewFile);
            // Open the original location, without importing or moving data.
            if(item.AutoDetected)
            {
                var holdCopy=new Button{Content="+",FontSize=13,MinWidth=21,
                    Foreground=Brushes.LightSteelBlue,
                    Background=Brushes.Transparent,BorderThickness=new Thickness(0),
                    Padding=new Thickness(1),
                    ToolTip="Hold a copy of this recently saved file"};
                holdCopy.Click+=(sender,args)=>{
                    _=StageFilesAsync(new[]{item.StagedPath});
                };
                DockPanel.SetDock(holdCopy,Dock.Right);
                content.Children.Add(holdCopy);
            }
            var locate=new Button{Content="⌕",FontSize=13,MinWidth=22,
                Foreground=Brushes.LightSteelBlue,
                Background=Brushes.Transparent,BorderThickness=new Thickness(0),
                Padding=new Thickness(1),
                ToolTip="Show this file in File Explorer"};
            locate.Click+=(_,_)=>DeskSpaceDeckPreviewV99.OpenContainingFolder(item.StagedPath);
            DockPanel.SetDock(locate,Dock.Right);
            content.Children.Add(locate);
            var copy=new Button{Content="⧉",FontSize=13,MinWidth=25,Padding=new Thickness(1),
                ToolTip="Copy this file for pasting"};
            copy.Click+=(_,_)=>CopyToClipboard(item);
            DockPanel.SetDock(copy,Dock.Right);content.Children.Add(copy);
            var fileInfo=new StackPanel{Orientation=Orientation.Horizontal};
            var ico=DeskSpaceShellIconV14.Get(item.StagedPath);
            if(ico!=null)fileInfo.Children.Add(new Image{Source=ico,Width=18,Height=18,
                Margin=new Thickness(0,0,6,0)});
            fileInfo.Children.Add(Text(
                (item.AutoDetected?"Recent · ":"Held · ")+item.Name,
                12,Brushes.White));
            content.Children.Add(fileInfo);row.Child=content;
            row.MouseEnter+=(_,_)=>row.Background=new SolidColorBrush(
                Color.FromArgb(217,67,82,137));
            row.MouseLeave+=(_,_)=>row.Background=new SolidColorBrush(
                Color.FromArgb(145,39,50,84));
            Point origin=new();
            row.PreviewMouseLeftButtonDown+=(_,e)=>origin=e.GetPosition(row);
            row.PreviewMouseMove+=(_,e)=>{
                if(busy||e.LeftButton!=MouseButtonState.Pressed)return;
                var point=e.GetPosition(row);
                if(Math.Abs(point.X-origin.X)<SystemParameters.MinimumHorizontalDragDistance &&
                   Math.Abs(point.Y-origin.Y)<SystemParameters.MinimumVerticalDragDistance)return;
                var child=e.OriginalSource as DependencyObject;
                while(child!=null){
                    if(child is Button)return;
                    child=VisualTreeHelper.GetParent(child);
                }
                var data=new DataObject(DataFormats.FileDrop,new[]{item.StagedPath});
                var effect=DragDrop.DoDragDrop(row,data,DragDropEffects.Copy);
                // A successful drop effect is not a completed destination read.
                // Retain the staged file until explicit Clear or Remove.
                _=effect;
            };
            (item.AutoDetected?recentGroup:heldGroup).Children.Add(row);
        }
        bool openingV314=!popup.IsOpen;
        popup.IsOpen=DeskSpaceSearchDeckLayoutV225.ShowDeck(
            DeskSpaceDeckVisibilityV89.Visible,host.IsVisible,
            searchActiveV225,true);
        // Force sizing from all rendered content; scrollbar and header were
        // previously stuck at the OLD collapsed viewport height.
        DeskSpaceMonitorDockV190.RequestReflowV314(panel,openingV314);
        SyncNetworkSpeedTimerV373();
        DeskSpaceDeckCoordinatorV380.NotifyDeckMoved(host);
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        DeskSpaceDeckCoordinatorV380.UnregisterDeck(host);
        DeskSpaceStableHoverV93.CloseAll();
        Views.Remove(this);
        if(Views.Count==0)
        {
            Interlocked.Increment(ref recognizedFolderEpochV363);
            recognizedFolderV363=
                Array.Empty<DeskSpaceFolderAppRecognitionV363.Suggestion>();
            recognizedFolderErrorV363=null;
        }
        DeskSpaceSmartContextDeckV280.Changed-=ContextChangedV280;
        DeskSpaceExcelClipboardV39.BeforeModalDialog-=OnBeforeModalDialogV377;
        if(Views.Count==0)
        {
            DeskSpaceExcelClipboardV39.ClipsChanged-=OnClipsChangedV376;
            DeskSpaceDeskTouchBridgeV378.Changed-=OnDeskTouchChangedV378;
        }
        if(Views.Count==0)DeskSpaceSmartContextDeckV280.Stop();
        // The media player stays inside the Deck until the FINAL widget
        // goes away. Closing monitor 1 must not open an extra floating
        // player over monitor 2. Preserve other teardown hooks.
        DeskSpaceMediaV18.DeckIntegrationV123=Views.Count>0;
        if(Views.Count==0)pendingDuplicateV211?.Decision.TrySetResult(false);
        if(ReferenceEquals(active,this))active=Views.FirstOrDefault();
        popup.IsOpen=false;
        networkSpeedTimerV373.Stop();
        recentRenderTimer.Stop();
        runningAppsTimer.Stop();
        excelSuggestTimerV122.Stop();
        mediaDeckTimerV123.Stop();
        // R243: no per-widget global reset here. Another monitor may
        // still have its own active Deck. Recompute after Views.Remove.
        deckPreview?.Dispose();
        deckPreview=null;
        DeskSpaceDeckVisibilityV89.Changed-=DeckVisibilityChanged;
        newFiles?.Dispose();
        newFiles=null;
        host.PreviewDragOver-=DragOver;
        host.PreviewDrop-=Receive;
        host.LocationChanged-=Position;
        host.SizeChanged-=Position;
        host.IsVisibleChanged-=Visible;
        host.Closed-=Closed;
        // Retained bytes survive restart; Remove and Clear explicitly discard
        // only the staged copy, not its original source path.
        // Keep staged bytes after app shutdown so delayed external paste reads
        // cannot unexpectedly see an empty/missing file. User can Clear.
    }
}
