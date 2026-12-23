using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace DeskSpace;

// Excel cells have their OWN volatile clipboard shelf. It never adds XLS
// content to the Files shelf and never writes copied cells into the vault.
internal sealed class DeskSpaceExcelClipboardV39 : IDisposable
{
    private const int WM_CLIPBOARDUPDATE=0x031D;
    [DllImport("user32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr window);
    [DllImport("user32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr window);
    private readonly Window host;
    private readonly Popup popup;
    private readonly StackPanel list;
    internal static readonly List<DeskSpaceExcelTemplateV16> SharedClips=new();
    internal static event Action? ClipsChanged;
    internal static event Action? ShowDeckRequested;
    internal static event Action? BeforeModalDialog;
    internal static void NotifyChanged()=>ClipsChanged?.Invoke();
    private static string lastStatus="";
    private static DateTime lastStatusUntilUtc=DateTime.MinValue;
    internal static string CurrentStatus()=>DateTime.UtcNow<=lastStatusUntilUtc?lastStatus:"";
    internal static void SetStatus(string message)
    {
        lastStatus=message??"";
        lastStatusUntilUtc=string.IsNullOrEmpty(lastStatus)?DateTime.MinValue:DateTime.UtcNow.AddSeconds(7);
        NotifyChanged();
    }
    private HwndSource? source;
    private IntPtr hwnd;
    private static bool ownClipboardWrite,pasteBusy;
    private bool disposed,manualOpen,userHidden,collapsed,dragging,customPosition,captureBusy;
    private Point dragStart;
    private double dragOffsetX,dragOffsetY;
    private FrameworkElement? dragHeader;
    private static readonly List<DeskSpaceExcelClipboardV39> Instances=new();
    private static DeskSpaceExcelClipboardV39? active;
    private static DeskSpaceExcelClipboardV39? clipboardOwner;
    private int reposition;
    public static void CaptureNow()=>CaptureSelectionNow();
    internal static async void CaptureSelectionNow()
    {
        if(active!=null)
        {
            active.CaptureSelection(false);
            return;
        }
        try
        {
            var entry=await DeskSpaceExcelWorkerV41.CaptureAsync(
                "Cells · "+DateTime.Now.ToString("HH:mm:ss"),"",true);
            if(entry==null || entry.Cells.Count==0)return;
            RecordSharedClip(entry);
            SetStatus("Captured "+entry.Cells.Count+" cells from "+
                entry.SourceSheet+" ("+entry.SourceAddress+")");
        }
        catch(Exception ex)
        {
            ConfirmModal("DeskSpace Excel clipboard",ex.Message,false);
        }
    }
    private static bool SameClipSnapshot(DeskSpaceExcelTemplateV16 a,DeskSpaceExcelTemplateV16 b)=>
        a.SourceWorkbook==b.SourceWorkbook &&
        a.SourceSheet==b.SourceSheet &&
        a.SourceAddress==b.SourceAddress &&
        a.Cells.Count==b.Cells.Count &&
        a.Cells.Zip(b.Cells,(x,y)=>x.RawValue==y.RawValue).All(x=>x);
    private static bool RecordSharedClip(DeskSpaceExcelTemplateV16 entry)
    {
        if(SharedClips.Count>0 && SameClipSnapshot(SharedClips[0],entry))
            return false;
        SharedClips.Insert(0,entry);
        if(SharedClips.Count>8)SharedClips.RemoveAt(SharedClips.Count-1);
        NotifyChanged();
        return true;
    }
    public static async void ShowActive()
    {
        ShowDeckRequested?.Invoke();
        try
        {
            if(SharedClips.Count==0 && active!=null && !active.disposed && !active.captureBusy)
            {
                var entry=await DeskSpaceExcelWorkerV41.CopyEventAsync();
                if(entry==null)
                {
                    await System.Threading.Tasks.Task.Delay(180);
                    entry=await DeskSpaceExcelWorkerV41.CopyEventAsync();
                }
                if(entry!=null && entry.Cells.Count>0)
                    RecordSharedClip(entry);
                else if(Clipboard.ContainsText())
                {
                    var textClip=BuildClipFromClipboardText(
                        Clipboard.GetText(TextDataFormat.UnicodeText));
                    if(textClip!=null && textClip.Cells.Count>0)
                        RecordSharedClip(textClip);
                }
            }
        }
        catch{}
        if(active==null)return;
        active.manualOpen=true;
        active.userHidden=false;
        active.Render();
    }

    public DeskSpaceExcelClipboardV39(Window hostWindow)
    {
        host=hostWindow;Instances.Add(this);active=this;
        list=new StackPanel{Margin=new Thickness(8)};
        var panel=new Border{
            MinWidth=224,MaxWidth=304,
            CornerRadius=new CornerRadius(14),
            Background=new SolidColorBrush(Color.FromArgb(236,23,38,66)),
            BorderBrush=new SolidColorBrush(Color.FromRgb(111,169,221)),
            BorderThickness=new Thickness(1),Child=list
        };
        popup=new Popup{
            PlacementTarget=host,Placement=PlacementMode.Bottom,
            VerticalOffset=6,AllowsTransparency=true,StaysOpen=true,
            PopupAnimation=PopupAnimation.Fade,Child=panel
        };
        host.SourceInitialized+=SourceReady;
        host.LocationChanged+=Reposition;
        host.SizeChanged+=Reposition;
        host.IsVisibleChanged+=Visible;
        host.Closed+=Closed;
        if(new WindowInteropHelper(host).Handle!=IntPtr.Zero)SourceReady(host,EventArgs.Empty);
    }
    private void SourceReady(object? sender,EventArgs e)
    {
        if(disposed||source!=null)return;
        source=PresentationSource.FromVisual(host) as HwndSource;
        if(source==null)return;
        hwnd=source.Handle;
        source.AddHook(ClipboardMessage);
        if(!AddClipboardFormatListener(hwnd))
        {
            source.RemoveHook(ClipboardMessage);source=null;hwnd=IntPtr.Zero;
        }
        else if(clipboardOwner==null || clipboardOwner.disposed)
            clipboardOwner=this;
        Reposition(this,EventArgs.Empty);
    }
    private IntPtr ClipboardMessage(IntPtr h,int message,IntPtr wp,IntPtr lp,
        ref bool handled)
    {
        if(message==WM_CLIPBOARDUPDATE&&!disposed&&!ownClipboardWrite&&
           (clipboardOwner==null||ReferenceEquals(clipboardOwner,this)))
            host.Dispatcher.BeginInvoke(new Action(()=>CaptureSelection(true)));
        return IntPtr.Zero;
    }
    private async void CaptureSelection(bool clipboardEvent)
    {
        if(disposed || captureBusy)return;
        captureBusy=true;
        try
        {
            // Read native Excel data on a separate STA thread. Clipboard
            // notifications never block scrolling or WPF repainting.
            var entry=clipboardEvent
                ? await DeskSpaceExcelWorkerV41.CopyEventAsync()
                : await DeskSpaceExcelWorkerV41.CaptureAsync(
                    "Cells · "+DateTime.Now.ToString("HH:mm:ss"),"",true);
            if(clipboardEvent && !disposed && (entry==null || entry.Cells.Count==0))
            {
                await System.Threading.Tasks.Task.Delay(180);
                entry=await DeskSpaceExcelWorkerV41.CopyEventAsync();
            }
            if(disposed || entry==null || entry.Cells.Count==0)return;
            entry.Cells.ForEach(c=>c.Role="Value");
            bool added=RecordSharedClip(entry);
            if(!clipboardEvent && added)
                SetStatus("Captured "+entry.Cells.Count+" cells from "+
                    entry.SourceSheet+" ("+entry.SourceAddress+")");
            else if(!clipboardEvent && !added)
                SetStatus("Selection unchanged ("+entry.SourceSheet+" · "+entry.SourceAddress+")");
            Render();
        }
        catch(Exception ex)
        {
            if(!clipboardEvent&&!disposed)
                ConfirmModal("DeskSpace Excel clipboard",ex.Message,false);
        }
        finally{captureBusy=false;}
    }
    public void Enable(){if(!disposed)Render();}
    private void Reposition(object? sender,EventArgs e)
    {
        if(disposed||customPosition)return;
        var working=SystemParameters.WorkArea;
        // Begin alongside the ordinary Files shelf. The user can move this
        // clipboard freely afterwards; window movement preserves offsets.
        popup.HorizontalOffset=host.Left+host.Width+315<working.Right ? 314 : -315;
    }
    private void Visible(object sender,DependencyPropertyChangedEventArgs e)
    {if(!disposed)popup.IsOpen=false;}
    private void HideShelf()
    {
        userHidden=true;
        manualOpen=false;
        dragging=false;
        dragHeader?.ReleaseMouseCapture();
        popup.IsOpen=false; // Hide only. Retain all copied cell snapshots.
    }
    private void DragStart(object sender,MouseButtonEventArgs e)
    {
        if(disposed||e.ChangedButton!=MouseButton.Left)return;
        if(sender is not FrameworkElement handle)return;
        dragHeader=handle;
        dragStart=e.GetPosition(host);
        dragOffsetX=popup.HorizontalOffset;
        dragOffsetY=popup.VerticalOffset;
        dragging=handle.CaptureMouse();
        if(dragging)e.Handled=true;
    }
    private void DragMove(object sender,MouseEventArgs e)
    {
        if(!dragging)return;
        var now=e.GetPosition(host);
        double nextX=dragOffsetX+now.X-dragStart.X;
        double nextY=dragOffsetY+now.Y-dragStart.Y;
        // Bound movement to the visible working area, including multi-monitor
        // DPI-aware WPF device-independent coordinates of this host.
        var work=SystemParameters.WorkArea;
        popup.HorizontalOffset=Math.Clamp(nextX,
            work.Left-host.Left-host.Width,work.Right-host.Left-20);
        popup.VerticalOffset=Math.Clamp(nextY,
            work.Top-host.Top-host.Height,work.Bottom-host.Top-20);
        customPosition=true;
        e.Handled=true;
    }
    private void DragEnd(object sender,MouseButtonEventArgs e)
    {
        if(!dragging)return;
        dragging=false;
        dragHeader?.ReleaseMouseCapture();
        e.Handled=true;
    }
    private void Closed(object? sender,EventArgs e)=>Dispose();
    private static TextBlock Label(string text,int size=12)=>new(){
        Text=text,Foreground=Brushes.White,FontSize=size,
        TextTrimming=TextTrimming.CharacterEllipsis,
        VerticalAlignment=VerticalAlignment.Center
    };
    private Button Button(string text,Action action)
    {
        var b=new Button{Content=text,FontSize=11,Padding=new Thickness(6,3,6,3),
            Margin=new Thickness(2),MinHeight=25};
        b.Click+=(_,_)=>action();return b;
    }
    private void Render()
    {
        if(disposed)return;
        list.Children.Clear();
        if(SharedClips.Count==0&&!manualOpen){popup.IsOpen=false;return;}
        var head=new DockPanel{Margin=new Thickness(2,2,2,6),
            Background=new SolidColorBrush(Color.FromArgb(180,35,62,99))};
        // Close and collapse are always visible, even if zero cells exist.
        // Drag only on the title, never on actionable buttons.
        var close=Button("×",HideShelf);
        close.ToolTip="Close Excel clipboard (copied cells remain available)";
        DockPanel.SetDock(close,Dock.Right);head.Children.Add(close);
        var collapse=Button(collapsed?"+":"−",()=>{collapsed=!collapsed;Render();});
        collapse.ToolTip=collapsed?"Expand Excel clipboard":"Minimize Excel clipboard";
        DockPanel.SetDock(collapse,Dock.Right);head.Children.Add(collapse);
        var clear=Button("Clear",()=>{SharedClips.Clear();NotifyChanged();manualOpen=true;Render();});
        clear.ToolTip="Delete Excel clipboard copies";
        DockPanel.SetDock(clear,Dock.Right);head.Children.Add(clear);
        var title=Label("⋮⋮ Excel clipboard · "+SharedClips.Count,13);
        title.Cursor=Cursors.SizeAll;
        title.ToolTip="Hold and drag to move the Excel clipboard";
        title.MouseLeftButtonDown+=DragStart;
        title.MouseMove+=DragMove;
        title.MouseLeftButtonUp+=DragEnd;
        head.Children.Add(title);
        list.Children.Add(head);
        if(!collapsed && SharedClips.Count==0)
        {
            list.Children.Add(Label("Copy a range in Microsoft Excel to collect cells here."));
            list.Children.Add(Button("Capture selected Excel cells",()=>CaptureSelection(false)));
        }
        foreach(var clip in (collapsed?Array.Empty<DeskSpaceExcelTemplateV16>():SharedClips.ToArray()))
        {
            var row=new StackPanel{Margin=new Thickness(2,2,2,6)};
            var header=new DockPanel();
            var drop=Button("×",()=>{SharedClips.Remove(clip);NotifyChanged();Render();});
            DockPanel.SetDock(drop,Dock.Right);header.Children.Add(drop);
            header.Children.Add(Label(clip.SourceSheet+" · "+clip.SourceAddress));
            row.Children.Add(header);
            var caption=Label(clip.RowCount+" rows × "+clip.ColumnCount+
                " cols · "+clip.Cells.Count+" copied cells",10);
            caption.Foreground=Brushes.LightSteelBlue;
            row.Children.Add(caption);
            var actions=new WrapPanel();
            actions.Children.Add(Button("Copy values",()=>CopyPlain(clip)));
            actions.Children.Add(Button("Paste to Excel",()=>PasteExcel(clip)));
            row.Children.Add(actions);
            list.Children.Add(row);
        }
        Reposition(this,EventArgs.Empty);
        popup.IsOpen=false;
    }
    internal static string Tsv(DeskSpaceExcelTemplateV16 entry)
    {
        int rows=Math.Min(entry.RowCount,250),cols=Math.Min(entry.ColumnCount,60);
        var matrix=new string[rows,cols];
        foreach(var cell in entry.Cells)
        {
            if(cell.RowOffset<0||cell.ColumnOffset<0||
               cell.RowOffset>=rows||cell.ColumnOffset>=cols)continue;
            matrix[cell.RowOffset,cell.ColumnOffset]=cell.RawValue;
        }
        var lines=new List<string>();
        for(int r=0;r<rows;r++)
        {
            var values=new string[cols];
            for(int c=0;c<cols;c++)
            {
                // TSV/Excel clipboard: quote multiline/tab/quoted text.
                var v=matrix[r,c]??"";
                values[c]=v.IndexOfAny(new[]{'\t','\n','\r','"'})>=0 ?
                    "\""+v.Replace("\"","\"\"")+"\"" : v;
            }
            lines.Add(string.Join("\t",values));
        }
        return string.Join("\r\n",lines);
    }
    internal static string ColumnLetter(int oneBasedCol)
    {
        if(oneBasedCol<1)return "?";
        int n=oneBasedCol;
        var sb=new StringBuilder();
        while(n>0)
        {
            n--;
            sb.Insert(0,(char)('A'+(n%26)));
            n/=26;
        }
        return sb.ToString();
    }
    internal static string CellDisplayText(DeskSpaceExcelCellV16 cell)=>
        !string.IsNullOrWhiteSpace(cell.Display)?cell.Display:(cell.RawValue??"");
    internal static DeskSpaceExcelCellV16?[,] BuildCellMatrix(
        DeskSpaceExcelTemplateV16 entry,int maxRows,int maxCols)
    {
        int rows=Math.Clamp(entry.RowCount,1,maxRows);
        int cols=Math.Clamp(entry.ColumnCount,1,maxCols);
        var matrix=new DeskSpaceExcelCellV16?[rows,cols];
        foreach(var cell in entry.Cells)
        {
            if(cell.RowOffset<0||cell.ColumnOffset<0||
               cell.RowOffset>=rows||cell.ColumnOffset>=cols)continue;
            matrix[cell.RowOffset,cell.ColumnOffset]=cell;
        }
        return matrix;
    }
    internal static string[,] BuildDisplayMatrix(
        DeskSpaceExcelTemplateV16 entry,int maxRows,int maxCols)
    {
        var cells=BuildCellMatrix(entry,maxRows,maxCols);
        int rows=cells.GetLength(0),cols=cells.GetLength(1);
        var matrix=new string[rows,cols];
        for(int r=0;r<rows;r++)
            for(int c=0;c<cols;c++)
                matrix[r,c]=cells[r,c]!=null?CellDisplayText(cells[r,c]!):"";
        return matrix;
    }
    internal static string ClipSummarySnippet(DeskSpaceExcelTemplateV16 entry)
    {
        if(entry.Cells.Count==0)return "";
        int rows=Math.Clamp(entry.RowCount,1,24),cols=Math.Clamp(entry.ColumnCount,1,8);
        var matrix=BuildDisplayMatrix(entry,rows,cols);
        for(int r=0;r<rows;r++)
        {
            var items=new List<string>();
            for(int c=0;c<cols;c++)
            {
                var v=(matrix[r,c]??"").Replace("\r"," ").Replace("\n"," ").Trim();
                if(v.Length>0)items.Add(v.Length>18?v.Substring(0,17)+"…":v);
                if(items.Count>=4)break;
            }
            if(items.Count>0)
            {
                string line=string.Join(" | ",items);
                if(entry.ColumnCount>cols || items.Count<entry.ColumnCount)
                    line+=" …";
                return line.Length>66?line.Substring(0,65)+"…":line;
            }
        }
        return "(blank cells)";
    }
    internal static DeskSpaceExcelTemplateV16? BuildClipFromClipboardText(string? text)
    {
        if(string.IsNullOrWhiteSpace(text))return null;
        var parsedRows=new List<List<string>>();
        var row=new List<string>();
        var cell=new StringBuilder();
        bool inQuotes=false;
        for(int i=0;i<text.Length;i++)
        {
            char ch=text[i];
            if(inQuotes)
            {
                if(ch=='"' && i+1<text.Length && text[i+1]=='"')
                {
                    cell.Append('"');
                    i++;
                }
                else if(ch=='"')inQuotes=false;
                else cell.Append(ch);
                continue;
            }
            if(ch=='"' && cell.Length==0){inQuotes=true;continue;}
            if(ch=='\t'){row.Add(cell.ToString());cell.Clear();continue;}
            if(ch=='\r' || ch=='\n')
            {
                if(ch=='\r' && i+1<text.Length && text[i+1]=='\n')i++;
                row.Add(cell.ToString());cell.Clear();
                parsedRows.Add(row);
                row=new List<string>();
                if(parsedRows.Count>=250)break;
                continue;
            }
            cell.Append(ch);
        }
        if(cell.Length>0 || row.Count>0)
        {
            row.Add(cell.ToString());
            parsedRows.Add(row);
        }
        while(parsedRows.Count>0 && parsedRows[parsedRows.Count-1].All(string.IsNullOrEmpty))
            parsedRows.RemoveAt(parsedRows.Count-1);
        if(parsedRows.Count==0)return null;
        int colCount=Math.Clamp(parsedRows.Max(r=>r.Count),1,60);
        var entry=new DeskSpaceExcelTemplateV16 {
            Name="Clipboard TSV · "+DateTime.Now.ToString("HH:mm:ss"),
            SourceWorkbook="Clipboard",
            SourceSheet="Clipboard TSV",
            SourceAddress="$A$1",
            SourceRow=1,SourceColumn=1,
            SourceKind="Clipboard TSV",
            CoordinatesVerified=true,
            RowCount=parsedRows.Count,
            ColumnCount=colCount
        };
        for(int r=0;r<parsedRows.Count;r++)
        {
            var rCells=parsedRows[r];
            for(int c=0;c<colCount;c++)
            {
                string raw=c<rCells.Count?rCells[c]:"";
                string trimmed=raw.Trim();
                string kind="text";
                if(string.IsNullOrEmpty(raw))kind="blank";
                else if(bool.TryParse(trimmed,out _))kind="boolean";
                else if(double.TryParse(trimmed,System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture,out _))kind="number";
                entry.Cells.Add(new DeskSpaceExcelCellV16 {
                    RowOffset=r,ColumnOffset=c,
                    RawValue=raw,Display=raw,
                    NumberFormat="General",
                    CellAddress="$"+ColumnLetter(c+1)+"$"+(r+1),
                    AddressVerified=true,
                    ValueKind=kind,
                    Role="Value",
                    FixedOrVariable="Variable input (clipboard)"
                });
            }
        }
        return entry;
    }

    internal static bool ConfirmModal(string title,string body,bool yesNo,
        string confirmLabel="Yes, Paste",string cancelLabel="Cancel")
    {
        BeforeModalDialog?.Invoke();
        bool result=false;
        var win=new Window {
            Title=title,
            Width=440,
            SizeToContent=SizeToContent.Height,
            MinHeight=160,
            MaxWidth=520,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,
            ResizeMode=ResizeMode.NoResize,
            Topmost=true,
            ShowInTaskbar=false,
            Background=new SolidColorBrush(Color.FromRgb(23,38,66)),
            Foreground=Brushes.White
        };
        var root=new StackPanel{Margin=new Thickness(18,16,18,16)};
        root.Children.Add(new TextBlock {
            Text=title,FontSize=14,FontWeight=FontWeights.SemiBold,
            Foreground=new SolidColorBrush(Color.FromRgb(186,220,255)),
            Margin=new Thickness(0,0,0,8),TextWrapping=TextWrapping.Wrap
        });
        root.Children.Add(new TextBlock {
            Text=body,FontSize=12.5,
            Foreground=new SolidColorBrush(Color.FromRgb(232,240,252)),
            TextWrapping=TextWrapping.Wrap,
            Margin=new Thickness(0,0,0,16)
        });
        var buttons=new StackPanel {
            Orientation=Orientation.Horizontal,
            HorizontalAlignment=HorizontalAlignment.Right
        };
        if(yesNo)
        {
            var cancelBtn=new Button {
                Content=cancelLabel,MinWidth=88,MinHeight=32,
                Padding=new Thickness(14,6,14,6),
                Margin=new Thickness(0,0,8,0),IsCancel=true,
                Background=new SolidColorBrush(Color.FromRgb(38,56,92)),
                Foreground=Brushes.White,
                BorderBrush=new SolidColorBrush(Color.FromRgb(94,132,184))
            };
            cancelBtn.Click+=(_,_)=>{result=false;win.Close();};
            buttons.Children.Add(cancelBtn);
        }
        var okBtn=new Button {
            Content=yesNo?confirmLabel:"OK",MinWidth=96,MinHeight=32,
            Padding=new Thickness(14,6,14,6),IsDefault=true,
            Background=new SolidColorBrush(Color.FromRgb(54,124,214)),
            Foreground=Brushes.White,
            BorderBrush=new SolidColorBrush(Color.FromRgb(118,178,248)),
            FontWeight=FontWeights.SemiBold
        };
        okBtn.Click+=(_,_)=>{result=true;win.Close();};
        buttons.Children.Add(okBtn);
        root.Children.Add(buttons);
        win.Content=root;
        win.ShowDialog();
        return result;
    }

    internal static void CopyPlain(DeskSpaceExcelTemplateV16 clip)
    {
        try {
            ownClipboardWrite=true;
            Clipboard.SetText(Tsv(clip),TextDataFormat.UnicodeText);
            SetStatus("Copied "+clip.Cells.Count+" cells to Windows clipboard");
        }
        catch(Exception ex){
            ConfirmModal("DeskSpace Excel","Cannot copy Excel cells: "+ex.Message,false);
        }
        finally{ownClipboardWrite=false;}
    }
    internal static async void PasteExcel(DeskSpaceExcelTemplateV16 clip)
    {
        if(pasteBusy)return;
        pasteBusy=true;
        try
        {
            // Preview safely off UI dispatcher using active Excel selection.
            var preview=await DeskSpaceExcelWorkerV41.PreviewClipboardAsync(clip,true);
            if(!preview.Verified||preview.Writable==0)
                throw new InvalidOperationException("No writable target cells at the active Excel selection. Select a non-formula cell in Excel and try again.");
            bool approved=ConfirmModal(
                "DeskSpace · Paste to Excel",
                "Paste "+preview.Writable+" values into "+
                preview.SheetName+" starting at the active cell?\n"+
                "Existing formulas will be preserved and a workbook backup will be saved first.",
                true);
            if(!approved)return;
            await DeskSpaceExcelWorkerV41.ApplyClipboardAsync(preview,clip,true);
            SetStatus("Pasted "+preview.Writable+" cells to "+preview.SheetName+" · backup saved");
        }
        catch(Exception ex){ConfirmModal("DeskSpace Excel",ex.Message,false);}
        finally{pasteBusy=false;}
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        Instances.Remove(this);
        if(ReferenceEquals(active,this))active=Instances.Count>0?Instances[Instances.Count-1]:null;
        if(ReferenceEquals(clipboardOwner,this))
            clipboardOwner=Instances.FirstOrDefault(x=>!x.disposed && x.hwnd!=IntPtr.Zero);
        popup.IsOpen=false;
        host.SourceInitialized-=SourceReady;
        host.LocationChanged-=Reposition;
        host.SizeChanged-=Reposition;
        host.IsVisibleChanged-=Visible;
        host.Closed-=Closed;
        if(source!=null){source.RemoveHook(ClipboardMessage);source=null;}
        if(hwnd!=IntPtr.Zero){RemoveClipboardFormatListener(hwnd);hwnd=IntPtr.Zero;}
    }
}
