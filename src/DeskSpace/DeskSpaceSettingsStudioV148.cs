using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace DeskSpace;

// Independent visual preferences: never alter passwords, workspace data,
// captured Excel mappings, app launch paths, or existing widget-v3.json.
// All WidgetShellWindow brushes reference Current to support live refresh.
internal sealed class DeskSpaceAppearanceV148
{
    public string Style {get;set;}="Modern";
    public string Mode {get;set;}="Dark";
    public string Accent {get;set;}="#8291FF";
    public double Scale {get;set;}=1;
    public double Opacity {get;set;}=.96;
    public int Softness {get;set;}=16;
    public string DonutStyle {get;set;}="LiquidGlass";
    public string OpenTransition {get;set;}="SpringBloom";
    public bool MixGlassFrost {get;set;}=true;
    public bool MixNeonEdge {get;set;}
    public bool MixFloatingGaps {get;set;}
    public bool MixAuroraGradient {get;set;}
    public bool MixWireframe {get;set;}
    public bool MotionHoverLift {get;set;}=true;
    public bool MotionHoverGlow {get;set;}=true;
    public bool MotionStaggerRipple {get;set;}
    public bool MotionScrollGlide {get;set;}=true;

    private static DeskSpaceAppearanceV148? cached;
    private static DateTime cachedStampUtc=DateTime.MinValue;
    private static DateTime lastReloadProbeUtc=DateTime.MinValue;

    internal static readonly string[] ValidDonutStyles={
        "LiquidGlass","FloatingPetals","NeonCyber","AuroraGradient","MinimalWireframe","ClassicSynced"
    };
    internal static readonly string[] ValidTransitions={
        "SpringBloom","IrisUnfold","SmoothGlide","RadialPop","SpiralSpin","FadeSlide","Instant"
    };

    internal static string PathName=>System.IO.Path.Combine(WorkspaceStore.Root,"appearance-v148.json");
    internal static DeskSpaceAppearanceV148 Current
    {
        get
        {
            ReloadIfChanged();
            return cached??=Load();
        }
    }
    internal static void ReloadIfChanged(bool force=false)
    {
        var now=DateTime.UtcNow;
        if(!force && cached!=null && (now-lastReloadProbeUtc).TotalMilliseconds<300)
            return;
        lastReloadProbeUtc=now;
        try
        {
            DateTime stamp=File.Exists(PathName)?File.GetLastWriteTimeUtc(PathName):DateTime.MinValue;
            if(force || cached==null || stamp!=cachedStampUtc)
            {
                cached=Load();
                cachedStampUtc=stamp;
            }
        }
        catch(IOException){}
        catch(UnauthorizedAccessException){}
    }
    internal static DeskSpaceAppearanceV148 Load()
    {
        try{
            if(!File.Exists(PathName))return new();
            var loaded=JsonSerializer.Deserialize<DeskSpaceAppearanceV148>(
                File.ReadAllText(PathName))??new();
            cachedStampUtc=File.GetLastWriteTimeUtc(PathName);
            return Sanitize(loaded);
        }catch(Exception ex) when(ex is IOException or JsonException or
            UnauthorizedAccessException){System.Diagnostics.Debug.WriteLine(ex);return new();}
    }
    internal static DeskSpaceAppearanceV148 Sanitize(DeskSpaceAppearanceV148 item)
    {
        item.Style=item.Style is "Modern" or "Material" or "Soft"?item.Style:"Modern";
        item.Mode=new[]{"Light","Dark","System"}.Contains(item.Mode)?item.Mode:"System";
        item.Accent=TryColor(item.Accent,out _)?item.Accent.ToUpperInvariant():"#7364D3";
        item.Scale=double.IsFinite(item.Scale)?Math.Clamp(item.Scale,.75,1.25):1;
        item.Opacity=double.IsFinite(item.Opacity)?Math.Clamp(item.Opacity,.65,1):.96;
        item.Softness=Math.Clamp(item.Softness,0,32);
        item.DonutStyle=Array.IndexOf(ValidDonutStyles,item.DonutStyle)>=0?item.DonutStyle:"LiquidGlass";
        item.OpenTransition=Array.IndexOf(ValidTransitions,item.OpenTransition)>=0?item.OpenTransition:"SpringBloom";
        return item;
    }
    internal static void ApplyDonutPresetDefaults(DeskSpaceAppearanceV148 item,string preset)
    {
        item.DonutStyle=Array.IndexOf(ValidDonutStyles,preset)>=0?preset:"LiquidGlass";
        item.MixGlassFrost=false;
        item.MixNeonEdge=false;
        item.MixFloatingGaps=false;
        item.MixAuroraGradient=false;
        item.MixWireframe=false;
        switch(item.DonutStyle)
        {
            case "LiquidGlass":
                item.MixGlassFrost=true;
                break;
            case "FloatingPetals":
                item.MixFloatingGaps=true;
                break;
            case "NeonCyber":
                item.MixNeonEdge=true;
                break;
            case "AuroraGradient":
                item.MixAuroraGradient=true;
                break;
            case "MinimalWireframe":
                item.MixWireframe=true;
                break;
            case "ClassicSynced":
                break;
        }
    }
    internal static DeskSpaceAppearanceV148 Clone(DeskSpaceAppearanceV148 s)=>new()
    {
        Style=s.Style,Mode=s.Mode,Accent=s.Accent,
        Scale=s.Scale,Opacity=s.Opacity,Softness=s.Softness,
        DonutStyle=s.DonutStyle,OpenTransition=s.OpenTransition,
        MixGlassFrost=s.MixGlassFrost,MixNeonEdge=s.MixNeonEdge,
        MixFloatingGaps=s.MixFloatingGaps,MixAuroraGradient=s.MixAuroraGradient,
        MixWireframe=s.MixWireframe,MotionHoverLift=s.MotionHoverLift,
        MotionHoverGlow=s.MotionHoverGlow,MotionStaggerRipple=s.MotionStaggerRipple,
        MotionScrollGlide=s.MotionScrollGlide
    };
    internal static bool TryColor(string? value,out Color color)
    {
        color=Colors.MediumPurple;
        if(value==null||value.Length!=7||value[0]!='#')return false;
        if(!int.TryParse(value.Substring(1),System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture,out int x))return false;
        color=Color.FromRgb((byte)((x>>16)&255),(byte)((x>>8)&255),(byte)(x&255));
        return true;
    }
    internal static void Save(DeskSpaceAppearanceV148 data)
    {
        // Never advertise uncommitted preferences as active if the disk write fails.
        var next=Sanitize(Clone(data));
        Directory.CreateDirectory(WorkspaceStore.Root);
        var tmp=PathName+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(tmp,JsonSerializer.Serialize(next));
            File.Move(tmp,PathName,true);
            cached=next;
            try{cachedStampUtc=File.GetLastWriteTimeUtc(PathName);}catch{}
            lastReloadProbeUtc=DateTime.UtcNow;
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static Color AccentColor
    {
        get{TryColor(Current.Accent,out var c);return c;}
    }
    // Use the draft mode in the settings preview rather than the last saved mode.
    internal static bool IsDarkFor(DeskSpaceAppearanceV148 appearance)
    {
        if(appearance.Mode=="Dark")return true;
        if(appearance.Mode=="Light")return false;
        try
        {
            var value=Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",1);
            return Convert.ToInt32(value)==0;
        }
        catch{return false;}
    }
    private static bool Dark=>IsDarkFor(Current);
    internal static Brush AccentBrush=>new SolidColorBrush(AccentColor);
    internal static Brush LightBrush
    {
        get
        {
            if(Current.Style=="Modern")
                return DeskSpaceDesignV283.Solid(
                    DeskSpaceDesignV283.Current.Raised);
            var accent=AccentColor;
            double blend=Current.Style=="Material"?.78:.88;
            // Softness is a tonal, not transparency, adjustment.
            blend=Math.Clamp(blend+(Current.Softness-16)*.003,.67,.94);
            Color baseColor=Dark?Color.FromRgb(32,34,49):Colors.White;
            return new SolidColorBrush(Mix(accent,baseColor,blend));
        }
    }
    internal static Brush SecondaryBrush=>
        Current.Style=="Modern"?
            DeskSpaceDesignV283.Solid(DeskSpaceDesignV283.Current.Surface):
            new SolidColorBrush(Mix(AccentColor,Dark?Color.FromRgb(41,43,56):
                Colors.White,Current.Style=="Material"?.68:.80));
    internal static Brush InkBrush=>new SolidColorBrush(
        Dark?Color.FromRgb(244,242,255):Color.FromRgb(48,43,73));
    internal static Color Mix(Color a,Color b,double frac)=>
        Color.FromRgb((byte)Math.Clamp((int)(a.R*(1-frac)+b.R*frac),0,255),
                      (byte)Math.Clamp((int)(a.G*(1-frac)+b.G*frac),0,255),
                      (byte)Math.Clamp((int)(a.B*(1-frac)+b.B*frac),0,255));
    internal static void Apply(Window widget)
    {
        widget.Opacity=Current.Opacity;
    }
}

internal sealed class DeskSpaceVisualPresetV148
{
    public string Name {get;set;}="";
    public string Style {get;set;}="Modern";
    public string Mode {get;set;}="Dark";
    public string Accent {get;set;}="#8291FF";
    public double Scale {get;set;}=1;
    public double Opacity {get;set;}=.96;
    public int Softness {get;set;}=16;
    public string DonutStyle {get;set;}="LiquidGlass";
    public string OpenTransition {get;set;}="SpringBloom";
    public bool MixGlassFrost {get;set;}=true;
    public bool MixNeonEdge {get;set;}
    public bool MixFloatingGaps {get;set;}
    public bool MixAuroraGradient {get;set;}
    public bool MixWireframe {get;set;}
    public bool MotionHoverLift {get;set;}=true;
    public bool MotionHoverGlow {get;set;}=true;
    public bool MotionStaggerRipple {get;set;}
    public bool MotionScrollGlide {get;set;}=true;
}
internal static class DeskSpaceAppearancePresetsV148
{
    internal static string Filename=>System.IO.Path.Combine(WorkspaceStore.Root,
        "appearance-presets-v148.json");
    internal static List<DeskSpaceVisualPresetV148> Load()
    {
        try{return File.Exists(Filename)?
            (JsonSerializer.Deserialize<List<DeskSpaceVisualPresetV148>>(
                File.ReadAllText(Filename))??new())
                .Where(x=>x!=null && !string.IsNullOrWhiteSpace(x.Name) &&
                    x.Name.Length<=48)
                .Take(20).ToList():new();}
        catch(Exception e) when(e is JsonException or IOException or UnauthorizedAccessException)
        {System.Diagnostics.Debug.WriteLine(e);return new();}
    }
    internal static void Save(DeskSpaceVisualPresetV148 preset)
    {
        if(string.IsNullOrWhiteSpace(preset.Name)||preset.Name.Length>48)
            throw new ArgumentException("Preset name must be 1–48 characters.");
        var entries=Load();
        entries.RemoveAll(x=>x.Name.Equals(preset.Name,StringComparison.OrdinalIgnoreCase));
        entries.Insert(0,preset);
        if(entries.Count>20)entries.RemoveRange(20,entries.Count-20);
        Directory.CreateDirectory(WorkspaceStore.Root);
        var tmp=Filename+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(tmp,JsonSerializer.Serialize(entries));File.Move(tmp,Filename,true);}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
}

// Settings is a STUDIO for the existing 12-sector DeskSpace widget, not a
// second donut widget or a Filee conversion engine. The 6+6 module topology
// remains fixed so module hit targets, sub-donuts, and preferences do not regress.
internal sealed class DeskSpaceSettingsStudioV148:Window
{
    private readonly WidgetSettingsV3 settings;
    private readonly Action refresh;
    private readonly Action general;
    private readonly DeskSpaceAppearanceV148 draft;
    private readonly StackPanel body=new(){Margin=new Thickness(26,25,26,28)};
    private readonly TextBlock subtitle=new(){FontSize=13,Margin=new Thickness(0,4,0,8)};
    private readonly TextBlock status=new(){FontSize=12,TextWrapping=TextWrapping.Wrap};
    private readonly List<FrameworkElement> previewWedges=new();
    // Edits stay local to this settings window until Apply is clicked.
    private readonly List<string> pinnedDraft=new();
    private readonly ListBox pinned=new(){Height=230,MinWidth=270};
    private readonly Canvas donut=new(){Width=290,Height=290};
    private string current="Donut toolbar";
    private readonly Dictionary<string,Button> navigationV283=new();
    private StackPanel? navigationPanelV283;
    private Grid? chromeV283;
    private TextBlock? brandV283;
    private TextBlock? helpV283;
    private DockPanel? pageHostV283;
    private bool showEveryMonitorDraft;
    private static DeskSpaceSettingsStudioV148? open;
    private static readonly string[] Modules={
        "Search","Calendar","Calculator","Clock","Weather","Settings",
        "Information","Notes","Reminders","Clipboard","Applications","Excel Functions"
    };
    private static readonly string[] Swatches={
        "#7364D3","#199978","#DA633E","#3589DE","#D64D80",
        "#B77615","#629924","#5F5F63"
    };
    private DeskSpaceSettingsStudioV148(Window owner,WidgetSettingsV3 prefs,
        Action redraw,Action showGeneral)
    {
        settings=prefs;refresh=redraw;general=showGeneral;
        pinnedDraft.AddRange(settings.PinnedApps??new List<string>());
        showEveryMonitorDraft=DeskSpaceMultiMonitorV151.Enabled;
        var source=DeskSpaceAppearanceV148.Current;
        draft=DeskSpaceAppearanceV148.Clone(source);
        DeskSpaceFluentBackdropV380.ApplyToWindow(this);
        Title="DeskSpace · Donut & Appearance";Width=1040;Height=760;
        MinWidth=800;MinHeight=580;ShowInTaskbar=true;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        var root=new Grid();
        chromeV283=root;
        root.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(226)});
        root.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        var nav=new StackPanel{Margin=new Thickness(0)};
        navigationPanelV283=nav;
        nav.Children.Add(new TextBlock{Text="  YOUR WORKSPACE",FontSize=10,
            FontWeight=FontWeights.SemiBold,Margin=new Thickness(18,23,8,2)});
        brandV283=new TextBlock{Text="DeskSpace",FontSize=28,
            FontWeight=FontWeights.Bold,Margin=new Thickness(18,5,8,4)};
        nav.Children.Add(brandV283);
        nav.Children.Add(new TextBlock{Text="CONTROL CENTER  ·  V2",
            FontSize=10,Margin=new Thickness(18,0,8,23)});
        foreach(var name in new[]{"Donut toolbar","Theme","Displays","Presets","General"})
        {
            var selection=name;
            var b=Button(selection,()=>Navigate(selection));
            b.Margin=new Thickness(12,4,12,4);
            b.MinHeight=44;
            navigationV283[selection]=b;
            nav.Children.Add(b);
        }
        helpV283=new TextBlock{
            Text="LOCAL FIRST  ·  PRIVATE BY DESIGN\nYour files and Excel mappings stay on your PC.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(18,30,12,0),
            FontSize=11};
        nav.Children.Add(helpV283);
        Grid.SetColumn(nav,0);root.Children.Add(nav);
        var host=new DockPanel{LastChildFill=true};
        pageHostV283=host;
        var footer=new DockPanel{Margin=new Thickness(25,10,25,21)};
        var footerBtns=new WrapPanel{Orientation=Orientation.Horizontal};
        var applyBtn=Button("Apply changes",Apply);
        applyBtn.Margin=new Thickness(0,0,8,4);
        var resetBtn=Button("Reset appearance",()=>{
            var d=new DeskSpaceAppearanceV148();
            var reset=DeskSpaceAppearanceV148.Clone(d);
            draft.Style=reset.Style;draft.Mode=reset.Mode;draft.Accent=reset.Accent;
            draft.Scale=reset.Scale;draft.Opacity=reset.Opacity;draft.Softness=reset.Softness;
            draft.DonutStyle=reset.DonutStyle;draft.OpenTransition=reset.OpenTransition;
            draft.MixGlassFrost=reset.MixGlassFrost;draft.MixNeonEdge=reset.MixNeonEdge;
            draft.MixFloatingGaps=reset.MixFloatingGaps;draft.MixAuroraGradient=reset.MixAuroraGradient;
            draft.MixWireframe=reset.MixWireframe;
            draft.MotionHoverLift=reset.MotionHoverLift;draft.MotionHoverGlow=reset.MotionHoverGlow;
            draft.MotionStaggerRipple=reset.MotionStaggerRipple;draft.MotionScrollGlide=reset.MotionScrollGlide;
            Navigate(current);
        });
        resetBtn.Margin=new Thickness(0,0,10,4);
        footerBtns.Children.Add(applyBtn);
        footerBtns.Children.Add(resetBtn);
        DockPanel.SetDock(footerBtns,Dock.Left);
        footer.Children.Add(footerBtns);
        status.VerticalAlignment=VerticalAlignment.Center;
        footer.Children.Add(status);
        DockPanel.SetDock(footer,Dock.Bottom);host.Children.Add(footer);
        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=body};
        host.Children.Add(scroll);Grid.SetColumn(host,1);root.Children.Add(host);
        Content=root;Navigate(current);
        Closed+=(_,_)=>{if(ReferenceEquals(open,this))open=null;};
    }
    internal static void Show(Window owner,WidgetSettingsV3 prefs,
        Action refresh,Action general)
    {
        if(open!=null)
        {
            try{open.Activate();return;}
            catch(InvalidOperationException){open=null;}
        }
        try
        {
            open=new DeskSpaceSettingsStudioV148(owner,prefs,refresh,general);
            open.Show();
            open.Activate();
        }
        catch(Exception ex)
        {
            open=null;
            DeskSpaceSettingsDiagnosticsV151.Report("Open settings",ex);
        }
    }
    private DeskSpaceDesignV283.Palette DraftPalette()=>DeskSpaceDesignV283.Resolve(
        DeskSpaceAppearanceV148.IsDarkFor(draft),
        SystemParameters.HighContrast,
        DeskSpaceAppearanceV148.TryColor(draft.Accent,out var accentV283)?
            accentV283:Colors.MediumPurple);

    private static Button Button(string name,Action click,DeskSpaceDesignV283.Palette? palette=null)
    {
        var b=new Button{Content=name,
            Margin=new Thickness(0,0,9,6),
            HorizontalContentAlignment=HorizontalAlignment.Left};
        DeskSpaceDesignV283.Button(b,name=="Apply changes",palette);
        // WPF treats uncaught Click handlers as fatal dispatcher exceptions.
        // An invalid/stale preset or a failing page must never exit DeskSpace.
        b.Click+=(_,_)=>{
            try{click();}
            catch(Exception ex){DeskSpaceSettingsDiagnosticsV151.Report(
                "Settings action: "+name,ex);}
        };
        return b;
    }
    private static TextBlock Caption(string title,DeskSpaceDesignV283.Palette? palette=null)=>new(){
        Text=title,Foreground=DeskSpaceDesignV283.Solid(
            (palette??DeskSpaceDesignV283.Current).Muted),
        FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,16,0,7)};
    private void UpdateChromeV283()
    {
        if(chromeV283==null)return;
        var palette=DraftPalette();
        DeskSpaceDesignV283.ApplyWindow(this,palette);
        chromeV283.Background=DeskSpaceDesignV283.Solid(palette.Canvas);
        if(navigationPanelV283!=null)
            navigationPanelV283.Background=DeskSpaceDesignV283.Solid(
                palette.Navigation);
        if(pageHostV283!=null)
            pageHostV283.Background=DeskSpaceDesignV283.Solid(palette.Surface);
        if(brandV283!=null)brandV283.Foreground=
            DeskSpaceDesignV283.Solid(palette.Text);
        if(helpV283!=null)helpV283.Foreground=
            DeskSpaceDesignV283.Solid(palette.Muted);
        foreach(var pair in navigationV283)
        {
            bool selected=pair.Key==current;
            DeskSpaceDesignV283.Button(pair.Value,false,palette);
            pair.Value.Background=DeskSpaceDesignV283.Solid(
                selected?palette.AccentSoft:palette.Navigation);
            pair.Value.Foreground=DeskSpaceDesignV283.Solid(
                selected?palette.Text:palette.Muted);
            pair.Value.BorderThickness=new Thickness(selected?1:0);
            pair.Value.BorderBrush=DeskSpaceDesignV283.Solid(
                selected?palette.Accent:palette.Navigation);
            pair.Value.FontWeight=selected?FontWeights.SemiBold:
                FontWeights.Normal;
        }
        subtitle.Foreground=DeskSpaceDesignV283.Solid(palette.Muted);
        status.Foreground=DeskSpaceDesignV283.Solid(palette.Muted);
    }

    private void Navigate(string page)
    {
        current=page;
        try
        {
            UpdateChromeV283();
            var palette=DraftPalette();
            body.Children.Clear();
            body.Children.Add(DeskSpaceDesignV283.Eyebrow("DESKSPACE  /  SETTINGS",palette));
            body.Children.Add(new TextBlock{
                Text=page,FontSize=29,
                FontWeight=FontWeights.Bold,
                Foreground=DeskSpaceDesignV283.Solid(palette.Text),
                Margin=new Thickness(0,0,0,13)
            });
            if(page=="Donut toolbar")DonutPage();
            else if(page=="Theme")ThemePage();
            else if(page=="Displays")DisplaysPage();
            else if(page=="Presets")PresetsPage();
            else GeneralPage();
        }
        catch(Exception ex)
        {
            body.Children.Clear();
            body.Children.Add(new TextBlock{
                Text="This settings page could not be opened. Other modules remain available.",
                TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,12)});
            body.Children.Add(Button("Try again",()=>Navigate(page)));
            DeskSpaceSettingsDiagnosticsV151.Report("Settings page: "+page,ex);
        }
    }
    private void DonutPage()
    {
        var palette=DraftPalette();
        body.Children.Add(new TextBlock{Text=
            "DeskSpace has six inner tools and six outer modules. Their positions "+
            "are linked to hover gestures and sub-donuts, so moving those fixed "+
            "sectors is intentionally disabled. Pinned shortcuts can be reordered.",
            TextWrapping=TextWrapping.Wrap,Foreground=DeskSpaceDesignV283.Solid(palette.Muted)});
        var layout=new Grid{Margin=new Thickness(0,10,0,0)};
        layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(310)});
        layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(16)});
        layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});

        var left=new StackPanel();
        left.Children.Add(Caption("Live two-ring widget preview",palette));
        if(donut.Parent is Panel previous)previous.Children.Remove(donut);
        left.Children.Add(DeskSpaceDesignV283.Card(donut,palette));
        Grid.SetColumn(left,0);
        layout.Children.Add(left);

        var right=new StackPanel();
        right.Children.Add(Caption("Pinned applications",palette));
        right.Children.Add(new TextBlock{Text="Order changes apply to the existing Applications module.",
            TextWrapping=TextWrapping.Wrap,Foreground=DeskSpaceDesignV283.Solid(palette.Muted),
            Margin=new Thickness(0,0,0,8)});
        DeskSpaceDesignV283.Selection(pinned,palette);
        ScrollViewer.SetHorizontalScrollBarVisibility(pinned,ScrollBarVisibility.Disabled);
        pinned.ItemsSource=pinnedDraft;
        pinned.DisplayMemberPath="";
        // This ListBox is reused when revisiting the Donut page. WPF will
        // throw if it is still parented to the old (detached) page container.
        if(pinned.Parent is Panel oldPinnedHost)oldPinnedHost.Children.Remove(pinned);
        right.Children.Add(pinned);
        var buttons=new WrapPanel{Margin=new Thickness(0,10,0,0)};
        buttons.Children.Add(Button("Move up",()=>MovePin(-1),palette));
        buttons.Children.Add(Button("Move down",()=>MovePin(1),palette));
        buttons.Children.Add(Button("Pin application",AddPin,palette));
        buttons.Children.Add(Button("Unpin",RemovePin,palette));
        right.Children.Add(buttons);
        var rightCard=DeskSpaceDesignV283.Card(right,palette);
        Grid.SetColumn(rightCard,2);
        layout.Children.Add(rightCard);

        body.Children.Add(layout);
        body.Children.Add(Caption("Donut appearance",palette));
        body.Children.Add(Slider("Widget size",.75,1.25,draft.Scale,
            v=>{draft.Scale=v;Draw();},v=>$"{v:P0}",palette));
        body.Children.Add(new TextBlock{
            Text="Scaling the existing whole widget preserves the original "+
            "hit areas and nesting geometry. The centre hole stays aligned "+
            "with the current interaction layout.",
            Foreground=DeskSpaceDesignV283.Solid(palette.Muted),TextWrapping=TextWrapping.Wrap});
        Draw();
    }
    private void ThemePage()
    {
        var palette=DraftPalette();
        body.Children.Add(new TextBlock{Text=
            "Customize the live donut, Applications, Information & Excel sub-donuts together. "+
            "Pick any preset, or combine 2–3+ mix layers and transitions at once.",
            Foreground=DeskSpaceDesignV283.Solid(palette.Muted),TextWrapping=TextWrapping.Wrap});

        var split=new Grid{Margin=new Thickness(0,10,0,0)};
        split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(16)});
        split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(320)});

        var leftControls=new StackPanel();

        leftControls.Children.Add(Caption("Donut visual style (6 presets)",palette));
        var donutStyles=new WrapPanel();
        foreach(string id in DeskSpaceAppearanceV148.ValidDonutStyles)
        {
            string cap=id;
            var b=Button(DeskSpaceDonutThemeV380.FriendlyStyleName(cap),()=>{
                DeskSpaceAppearanceV148.ApplyDonutPresetDefaults(draft,cap);
                ThemePageRefresh();
            },palette);
            DeskSpaceDesignV283.Button(b,string.Equals(draft.DonutStyle,cap,StringComparison.OrdinalIgnoreCase),palette);
            donutStyles.Children.Add(b);
        }
        leftControls.Children.Add(donutStyles);

        leftControls.Children.Add(Caption("Mix style layers (combine any 2–3+ at once)",palette));
        var mixPanel=new WrapPanel{Margin=new Thickness(0,0,0,4)};
        void AddMixCheck(string label,bool isOn,Action<bool> onSet)
        {
            var cb=new CheckBox{
                Content=label,IsChecked=isOn,FontSize=12,Margin=new Thickness(0,2,14,6),
                Cursor=System.Windows.Input.Cursors.Hand,
                Foreground=DeskSpaceDesignV283.Solid(palette.Text)};
            cb.Checked+=(_,_)=>{onSet(true);Draw();};
            cb.Unchecked+=(_,_)=>{onSet(false);Draw();};
            mixPanel.Children.Add(cb);
        }
        AddMixCheck("Glass Frost",draft.MixGlassFrost,v=>draft.MixGlassFrost=v);
        AddMixCheck("Neon Edge Glow",draft.MixNeonEdge,v=>draft.MixNeonEdge=v);
        AddMixCheck("Floating Petals Gaps",draft.MixFloatingGaps,v=>draft.MixFloatingGaps=v);
        AddMixCheck("Aurora Depth Gradient",draft.MixAuroraGradient,v=>draft.MixAuroraGradient=v);
        AddMixCheck("Minimal Wireframe",draft.MixWireframe,v=>draft.MixWireframe=v);
        leftControls.Children.Add(mixPanel);

        leftControls.Children.Add(Caption("Open transition & motion effects",palette));
        var transWrap=new WrapPanel();
        foreach(string tr in DeskSpaceAppearanceV148.ValidTransitions)
        {
            string capTr=tr;
            var b=Button(DeskSpaceDonutThemeV380.FriendlyTransitionName(capTr),()=>{
                draft.OpenTransition=capTr;
                ThemePageRefresh();
                PlayPreviewTransition();
            },palette);
            DeskSpaceDesignV283.Button(b,string.Equals(draft.OpenTransition,capTr,StringComparison.OrdinalIgnoreCase),palette);
            transWrap.Children.Add(b);
        }
        var replay=Button("↻ Replay transition",PlayPreviewTransition,palette);
        transWrap.Children.Add(replay);
        leftControls.Children.Add(transWrap);

        var motionPanel=new WrapPanel{Margin=new Thickness(0,4,0,4)};
        AddMotionCheck(motionPanel,"Radial Hover Lift",draft.MotionHoverLift,v=>draft.MotionHoverLift=v,palette);
        AddMotionCheck(motionPanel,"Hover Accent Glow",draft.MotionHoverGlow,v=>draft.MotionHoverGlow=v,palette);
        AddMotionCheck(motionPanel,"Staggered Sector Ripple",draft.MotionStaggerRipple,v=>{draft.MotionStaggerRipple=v;PlayPreviewTransition();},palette);
        AddMotionCheck(motionPanel,"Fluid Scroll Glide",draft.MotionScrollGlide,v=>draft.MotionScrollGlide=v,palette);
        leftControls.Children.Add(motionPanel);

        leftControls.Children.Add(Caption("Base surface tone & appearance",palette));
        var types=new WrapPanel();
        foreach(var (label,val) in new[]{("Modern · immersive","Modern"),("Soft pastel","Soft"),("Material tonal","Material")})
        {
            string cap=val;
            var b=Button(label,()=>{draft.Style=cap;ThemePageRefresh();},palette);
            DeskSpaceDesignV283.Button(b,string.Equals(draft.Style,cap,StringComparison.OrdinalIgnoreCase),palette);
            types.Children.Add(b);
        }
        leftControls.Children.Add(types);
        var modes=new WrapPanel{Margin=new Thickness(0,2,0,0)};
        foreach(var type in new[]{"System","Light","Dark"}){
            var local=type;
            var b=Button(type,()=>{draft.Mode=local;ThemePageRefresh();},palette);
            DeskSpaceDesignV283.Button(b,string.Equals(draft.Mode,local,StringComparison.OrdinalIgnoreCase),palette);
            modes.Children.Add(b);
        }
        leftControls.Children.Add(modes);

        leftControls.Children.Add(Caption("Accent colour",palette));
        var swatches=new WrapPanel{Margin=new Thickness(0,0,0,4)};
        foreach(var hex in Swatches){
            var colour=hex;
            var swatchColor=(Color)ColorConverter.ConvertFromString(hex);
            bool selected=string.Equals(hex,draft.Accent,StringComparison.OrdinalIgnoreCase);
            swatches.Children.Add(DeskSpaceFluentBackdropV380.CreateSwatchButton(
                swatchColor,selected,()=>{draft.Accent=colour;ThemePageRefresh();},hex));
        }
        leftControls.Children.Add(swatches);
        var custom=new TextBox{Text=draft.Accent,Width=155,
            HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,5,0,7)};
        DeskSpaceDesignV283.Input(custom,palette);
        custom.LostFocus+=(_,_)=>{
            try{
                if(DeskSpaceAppearanceV148.TryColor(custom.Text,out _)){
                    draft.Accent=custom.Text;Draw();
                }else{custom.Text=draft.Accent;status.Text="Use a colour like #7364D3.";}
            }catch(Exception ex){DeskSpaceSettingsDiagnosticsV151.Report("Accent colour",ex);}
        };
        leftControls.Children.Add(custom);
        leftControls.Children.Add(Slider("Widget opacity",.65,1,draft.Opacity,
            v=>draft.Opacity=v,v=>$"{v:P0}",palette));
        leftControls.Children.Add(Slider("Colour softness",0,32,draft.Softness,
            v=>{draft.Softness=(int)v;Draw();},v=>$"{v:0}",palette));

        Grid.SetColumn(leftControls,0);
        split.Children.Add(leftControls);

        var rightPreview=new StackPanel{VerticalAlignment=VerticalAlignment.Top};
        rightPreview.Children.Add(Caption("Live main + sub-donut preview",palette));
        if(donut.Parent is Panel previous)previous.Children.Remove(donut);
        rightPreview.Children.Add(DeskSpaceDesignV283.Card(donut,palette));
        Grid.SetColumn(rightPreview,2);
        split.Children.Add(rightPreview);

        body.Children.Add(split);
        Draw();
    }
    private void AddMotionCheck(WrapPanel host,string label,bool isOn,Action<bool> onSet,DeskSpaceDesignV283.Palette? palette=null)
    {
        var p=palette??DraftPalette();
        var cb=new CheckBox{
            Content=label,IsChecked=isOn,FontSize=12,Margin=new Thickness(0,2,14,6),
            Cursor=System.Windows.Input.Cursors.Hand,
            Foreground=DeskSpaceDesignV283.Solid(p.Text)};
        cb.Checked+=(_,_)=>onSet(true);
        cb.Unchecked+=(_,_)=>onSet(false);
        host.Children.Add(cb);
    }
    private void PlayPreviewTransition()
    {
        Draw();
        DeskSpaceDonutThemeV380.AnimateOpen(donut,previewWedges,145,145,-90,isSubArc:false,overrideApp:draft);
    }
    private void ThemePageRefresh(){Navigate("Theme");}
    private static FrameworkElement Slider(string label,double min,double max,
        double value,Action<double> changed,Func<double,string> display,DeskSpaceDesignV283.Palette? palette=null)
    {
        var p=palette??DeskSpaceDesignV283.Current;
        var stack=new StackPanel{Margin=new Thickness(0,7,16,14)};
        var text=new TextBlock{Text=label+" · "+display(value),Foreground=DeskSpaceDesignV283.Solid(p.Text),Margin=new Thickness(0,0,0,4)};
        var slider=new System.Windows.Controls.Slider{Minimum=min,Maximum=max,Value=value,Width=370,
            HorizontalAlignment=HorizontalAlignment.Left};
        slider.ValueChanged+=(_,_)=>{
            try{
                text.Text=label+" · "+display(slider.Value);
                changed(slider.Value);
            }catch(Exception ex){DeskSpaceSettingsDiagnosticsV151.Report(label,ex);}
        };
        stack.Children.Add(text);stack.Children.Add(slider);return stack;
    }
    private void DisplaysPage()
    {
        var palette=DraftPalette();
        var modeInner=new StackPanel();
        modeInner.Children.Add(new TextBlock{
            Text="Show the DeskSpace donut on one monitor or on every connected "+
                "monitor of this Windows computer. All widgets use the same "+
                "saved information and Excel mappings.",
            TextWrapping=TextWrapping.Wrap,Foreground=DeskSpaceDesignV283.Solid(palette.Muted)});
        modeInner.Children.Add(Caption("Widget display mode",palette));
        var modeBtns=new WrapPanel();
        modeBtns.Children.Add(Button(
            (showEveryMonitorDraft?"○ ":"● ")+"Only my current monitor",
            ()=>{showEveryMonitorDraft=false;Navigate("Displays");},palette));
        modeBtns.Children.Add(Button(
            (showEveryMonitorDraft?"● ":"○ ")+"Every connected monitor",
            ()=>{showEveryMonitorDraft=true;Navigate("Displays");},palette));
        modeInner.Children.Add(modeBtns);
        var modeCard=DeskSpaceDesignV283.Card(modeInner,palette);
        modeCard.Margin=new Thickness(0,0,0,12);
        body.Children.Add(modeCard);

        var monitors=System.Windows.Forms.Screen.AllScreens;
        body.Children.Add(Caption("Connected displays ("+monitors.Length+")",palette));
        body.Children.Add(Button(
            "Save actual monitor / DPI diagnostic to Downloads",()=>{
                var output=DeskSpaceDpiAuditV285.SaveToDownloads();
                status.Text="Monitor and DPI report saved: "+output;
            }));
        var monList=new StackPanel();
        foreach(var screen in monitors)
        {
            monList.Children.Add(new TextBlock{
                Text=(screen.Primary?"Primary · ":"Display · ")+
                    screen.DeviceName+" — "+screen.Bounds.Width+" × "+
                    screen.Bounds.Height+" (Work: "+screen.WorkingArea.Width+" × "+screen.WorkingArea.Height+")",
                Foreground=DeskSpaceDesignV283.Solid(palette.Text),
                Margin=new Thickness(0,3,0,5),
                TextWrapping=TextWrapping.Wrap});
        }
        var monCard=DeskSpaceDesignV283.Card(monList,palette);
        body.Children.Add(monCard);
        body.Children.Add(new TextBlock{
            Text="Click Apply changes to save. DeskSpace automatically reconciles "+
                "monitors when screens connect or disconnect. The main donut and "+
                "the Windows auto-updater stay under a single host.",
            Margin=new Thickness(0,12,0,8),Foreground=DeskSpaceDesignV283.Solid(palette.Muted),
            TextWrapping=TextWrapping.Wrap});
    }
    private void PresetsPage()
    {
        var palette=DraftPalette();
        body.Children.Add(new TextBlock{Text=
            "Save and recall themes and widget size. Existing workspace profiles "+
            "continue to store centre mode, weather choice and pinned applications "+
            "without storing notes, Excel data or passwords.",
            TextWrapping=TextWrapping.Wrap,Foreground=DeskSpaceDesignV283.Solid(palette.Muted)});

        var visualInner=new StackPanel();
        visualInner.Children.Add(Caption("Visual presets",palette));
        var name=new TextBox{Text="My DeskSpace",Width=280,
            HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,6,0,8)};
        DeskSpaceDesignV283.Input(name,palette);
        visualInner.Children.Add(name);
        visualInner.Children.Add(Button("Save current appearance",()=>{
            try{
                DeskSpaceAppearancePresetsV148.Save(new DeskSpaceVisualPresetV148{
                    Name=name.Text.Trim(),Style=draft.Style,Mode=draft.Mode,
                    Accent=draft.Accent,Scale=draft.Scale,
                    Opacity=draft.Opacity,Softness=draft.Softness,
                    DonutStyle=draft.DonutStyle,OpenTransition=draft.OpenTransition,
                    MixGlassFrost=draft.MixGlassFrost,MixNeonEdge=draft.MixNeonEdge,
                    MixFloatingGaps=draft.MixFloatingGaps,MixAuroraGradient=draft.MixAuroraGradient,
                    MixWireframe=draft.MixWireframe,MotionHoverLift=draft.MotionHoverLift,
                    MotionHoverGlow=draft.MotionHoverGlow,MotionStaggerRipple=draft.MotionStaggerRipple,
                    MotionScrollGlide=draft.MotionScrollGlide});
                Navigate("Presets");status.Text="Appearance preset saved.";
            }catch(Exception ex){status.Text=ex.Message;}
        },palette));
        var presetsWrap=new WrapPanel{Margin=new Thickness(0,6,0,0)};
        foreach(var preset in DeskSpaceAppearancePresetsV148.Load()){
            var item=preset;
            presetsWrap.Children.Add(Button(item.Name+" · "+DeskSpaceDonutThemeV380.FriendlyStyleName(item.DonutStyle)+" · "+item.Accent,()=>{
                draft.Style=item.Style;draft.Mode=item.Mode;draft.Accent=item.Accent;
                draft.Scale=item.Scale;draft.Opacity=item.Opacity;draft.Softness=item.Softness;
                draft.DonutStyle=item.DonutStyle;draft.OpenTransition=item.OpenTransition;
                draft.MixGlassFrost=item.MixGlassFrost;draft.MixNeonEdge=item.MixNeonEdge;
                draft.MixFloatingGaps=item.MixFloatingGaps;draft.MixAuroraGradient=item.MixAuroraGradient;
                draft.MixWireframe=item.MixWireframe;draft.MotionHoverLift=item.MotionHoverLift;
                draft.MotionHoverGlow=item.MotionHoverGlow;draft.MotionStaggerRipple=item.MotionStaggerRipple;
                draft.MotionScrollGlide=item.MotionScrollGlide;
                Apply();
                status.Text="Applied preset "+item.Name+".";
            },palette));
        }
        visualInner.Children.Add(presetsWrap);
        var visualCard=DeskSpaceDesignV283.Card(visualInner,palette);
        visualCard.Margin=new Thickness(0,10,0,12);
        body.Children.Add(visualCard);

        var profInner=new StackPanel();
        profInner.Children.Add(Caption("Existing workspace layouts",palette));
        profInner.Children.Add(Button("Save current workspace profile",()=>{
            try{
                var profile=DeskSpaceWorkspaceProfilesV85.Capture(name.Text,settings);
                DeskSpaceWorkspaceProfilesV85.Save(profile);
                Navigate("Presets");status.Text="Workspace profile saved.";
            }catch(Exception ex){status.Text=ex.Message;}
        },palette));
        var profWrap=new WrapPanel{Margin=new Thickness(0,6,0,0)};
        foreach(var profile in DeskSpaceWorkspaceProfilesV85.Load().Where(p=>p!=null &&
            !string.IsNullOrWhiteSpace(p.Name))){
            var selected=profile;
            profWrap.Children.Add(Button("Apply layout · "+selected.Name,()=>{
                try{DeskSpaceWorkspaceProfilesV85.Apply(selected,settings);
                    refresh();Navigate("Presets");status.Text="Layout profile applied.";}
                catch(Exception ex){status.Text=ex.Message;}
            },palette));
        }
        profInner.Children.Add(profWrap);
        body.Children.Add(DeskSpaceDesignV283.Card(profInner,palette));
    }
    private void GeneralPage()
    {
        var palette=DraftPalette();
        var inner=new StackPanel();
        inner.Children.Add(new TextBlock{Text=
            "The existing DeskSpace general settings remain intact: "+
            "Windows startup, weather, visibility, and centre mode.",
            Foreground=DeskSpaceDesignV283.Solid(palette.Muted),
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
        inner.Children.Add(Button("Open existing general settings",general,palette));
        body.Children.Add(DeskSpaceDesignV283.Card(inner,palette));
    }
    private void MovePin(int direction)
    {
        int index=pinned.SelectedIndex;
        int destination=index+direction;
        if(index<0||destination<0||destination>=pinnedDraft.Count)return;
        (pinnedDraft[index],pinnedDraft[destination])=
            (pinnedDraft[destination],pinnedDraft[index]);
        pinned.Items.Refresh();pinned.SelectedIndex=destination;
    }
    private void AddPin()
    {
        var chooser=new OpenFileDialog{Filter="Applications|*.exe;*.lnk|All files|*.*",
            Title="Pin a Windows application to DeskSpace"};
        if(chooser.ShowDialog()!=true)return;
        if(pinnedDraft.Contains(chooser.FileName,StringComparer.OrdinalIgnoreCase))return;
        pinnedDraft.Add(chooser.FileName);pinned.Items.Refresh();
    }
    private void RemovePin()
    {
        int i=pinned.SelectedIndex;
        if(i<0||i>=pinnedDraft.Count)return;
        pinnedDraft.RemoveAt(i);pinned.Items.Refresh();
    }
    private static Point Polar(double cx,double cy,double r,double degrees)
    {
        var a=degrees*Math.PI/180;return new Point(cx+r*Math.Cos(a),cy+r*Math.Sin(a));
    }
    private static Geometry Wedge(double centre,double inner,double outer,
        double start,double end)
    {
        var p=new PathFigure{StartPoint=Polar(centre,centre,outer,start),IsClosed=true};
        p.Segments.Add(new ArcSegment(Polar(centre,centre,outer,end),
            new Size(outer,outer),0,false,SweepDirection.Clockwise,true));
        p.Segments.Add(new LineSegment(Polar(centre,centre,inner,end),true));
        p.Segments.Add(new ArcSegment(Polar(centre,centre,inner,start),
            new Size(inner,inner),0,false,SweepDirection.Counterclockwise,true));
        var geometry=new PathGeometry();geometry.Figures.Add(p);return geometry;
    }
    private void Draw()
    {
        donut.Children.Clear();
        previewWedges.Clear();
        var dark=DeskSpaceAppearanceV148.IsDarkFor(draft);
        bool hc=SystemParameters.HighContrast;
        donut.Background=DeskSpaceDesignV283.Solid(
            dark || draft.DonutStyle=="NeonCyber"
                ?Color.FromRgb(13,20,35)
                :Color.FromRgb(236,241,250));
        double radius=Math.Clamp(98*Math.Clamp(draft.Scale,.75,1.25),76,104);
        double gap=DeskSpaceDonutThemeV380.GetMainGapDegrees(draft);
        double halfAdjust=(gap-1.5)*0.5;
        for(int i=0;i<12;i++)
        {
            bool outer=i>=6;int slot=i%6;
            double inner=outer?radius*.67:radius*.36;
            double outerRadius=outer?radius:radius*.63;
            double a0=-120+slot*60+halfAdjust;
            double a1=a0+60-gap-0.5;
            bool isHov=i==6;
            var vis=DeskSpaceDonutThemeV380.ResolveWedge(draft,hc,outer?1:0,i,false,false,isHov);
            var path=new System.Windows.Shapes.Path{
                Data=Wedge(145,inner,outerRadius,a0,a1),
                Fill=vis.Fill,Stroke=vis.Stroke,StrokeThickness=vis.StrokeThickness,Effect=vis.Effect};
            donut.Children.Add(path);
            previewWedges.Add(path);
            var pos=Polar(145,145,(inner+outerRadius)/2,(a0+a1)/2);
            var label=new TextBlock{Text=Modules[i],FontSize=outer?8.5:7.8,
                TextAlignment=TextAlignment.Center,Width=62,TextWrapping=TextWrapping.Wrap,
                Foreground=hc?SystemColors.WindowTextBrush:vis.TextBrush,IsHitTestVisible=false};
            Canvas.SetLeft(label,pos.X-31);Canvas.SetTop(label,pos.Y-9);
            donut.Children.Add(label);
        }
        // Sample sub-donut arc showing live theme + mix layering on sub-donuts
        var subItems=new[]{("Alpha Co…",false),("Beta LLP…",false),("⚙ Fields",true)};
        double subInset=DeskSpaceDonutThemeV380.GetSubArcGapInset(draft);
        double subStart=-138,subStep=32;
        for(int s=0;s<subItems.Length;s++)
        {
            double sa0=subStart+s*subStep+subInset;
            double sa1=subStart+(s+1)*subStep-subInset;
            var sVis=DeskSpaceDonutThemeV380.ResolveWedge(draft,hc,2,s,subItems[s].Item2,false,s==0);
            var sPath=new System.Windows.Shapes.Path{
                Data=Wedge(145,radius*1.04,radius*1.32,sa0,sa1),
                Fill=sVis.Fill,Stroke=sVis.Stroke,StrokeThickness=sVis.StrokeThickness,Effect=sVis.Effect};
            donut.Children.Add(sPath);
            previewWedges.Add(sPath);
            var sp=Polar(145,145,radius*1.18,(sa0+sa1)/2);
            var sLbl=new TextBlock{Text=subItems[s].Item1,FontSize=8.2,Width=52,
                FontWeight=subItems[s].Item2?FontWeights.SemiBold:FontWeights.Normal,
                TextAlignment=TextAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,
                Foreground=hc?SystemColors.WindowTextBrush:sVis.TextBrush,IsHitTestVisible=false};
            Canvas.SetLeft(sLbl,sp.X-26);Canvas.SetTop(sLbl,sp.Y-7);
            donut.Children.Add(sLbl);
        }
        var hubVis=DeskSpaceDonutThemeV380.ResolveHub(draft,hc);
        var centre=new Ellipse{Width=radius*.66,Height=radius*.66,
            Fill=hubVis.Fill,Stroke=hubVis.Stroke,StrokeThickness=hubVis.StrokeThickness,Effect=hubVis.Effect};
        Canvas.SetLeft(centre,145-radius*.33);Canvas.SetTop(centre,145-radius*.33);
        donut.Children.Add(centre);
        var centerText=new TextBlock{Text="DeskSpace",Width=radius*.66,
            FontSize=11,Foreground=hc?SystemColors.WindowTextBrush:hubVis.TextBrush,
            FontWeight=FontWeights.Bold,TextAlignment=TextAlignment.Center,IsHitTestVisible=false};
        Canvas.SetLeft(centerText,145-radius*.33);
        Canvas.SetTop(centerText,138);donut.Children.Add(centerText);
    }
    private void Apply()
    {
        try
        {
            // Cancel/closing the studio has no effect on the shared pin list.
            // Apply is the single commit point for staged application changes.
            settings.PinnedApps ??= new List<string>();
            settings.PinnedApps.Clear();
            foreach(var app in pinnedDraft)settings.PinnedApps.Add(app);
            settings.Save();
            DeskSpaceAppearanceV148.Save(draft);
            DeskSpaceMultiMonitorV151.Configure(showEveryMonitorDraft);
            refresh();
            status.Text="Saved. Appearance, pinned applications and monitor preferences updated.";
        }
        catch(Exception ex){status.Text="Could not save settings: "+ex.Message;}
    }
}


// Only Settings errors are intercepted. Keep an inspectable report in Downloads
// while avoiding process-wide handlers that might swallow unrelated defects.
internal static class DeskSpaceSettingsDiagnosticsV151
{
    internal static void Report(string action,Exception error)
    {
        var message=action+": "+error.Message;
        try
        {
            var dir=System.IO.Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.UserProfile),"Downloads");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir,
                "DeskSpace_Settings_Errors.log"),
                "["+DateTime.Now.ToString("O")+"] "+action+Environment.NewLine+
                error+Environment.NewLine+Environment.NewLine);
        }
        catch(Exception failure){System.Diagnostics.Debug.WriteLine(failure);}
        try{System.Windows.MessageBox.Show(
            "DeskSpace is still running. "+message+
            "\n\nDetails were recorded in Downloads > DeskSpace_Settings_Errors.log.",
            "DeskSpace settings",MessageBoxButton.OK,MessageBoxImage.Warning);}
        catch(Exception failure){System.Diagnostics.Debug.WriteLine(failure);}
    }
}
