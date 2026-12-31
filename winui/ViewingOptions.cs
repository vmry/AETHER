using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.Storage.Pickers;
using WinRT.Interop;
namespace AETHER;

public sealed partial class MainWindow
{
    // One profile preference, an explicit off switch for the primary player,
    // a per-title choice, and ephemeral independent overrides for other tiles.
    sealed record Captions(string Primary,string Secondary="no");
    Captions DefaultSubtitles=>new(state.Subtitles?"auto":"no");
    Captions Preference(Item item)=>state.ManualOff?new("no"):
        state.Tracks?.GetValueOrDefault(item.Id)??DefaultSubtitles;
    static void SetIntent(Settings settings,Captions pair)
    {
        settings.SubtitleId=pair.Primary;settings.SecondarySubtitleId=pair.Secondary;
    }
    void WireViewing()
    {
        Label(CaptionsButton,L("Ton und Untertitel","Audio and subtitles"));
        TracksTitle.Text=L("Ton & Untertitel","Audio & subtitles");
        CaptionsButton.Click+=(_,_)=>TracksMenu(CaptionsButton);
        if(!ValidMode(state.FrameMode)||state.FrameMode=="cinema"||state.FrameMode.StartsWith("zoom-"))state.FrameMode="auto";
        Label(CloseOptions,L("Schließen","Close"));
        CloseOptions.Click+=(_,_)=>DismissOptions();
        OptionsLayer.Tapped+=(_,e)=>{if(ReferenceEquals(e.OriginalSource,OptionsLayer)){DismissOptions();e.Handled=true;}};
        OptionsPane.SizeChanged+=(_,_)=>Clip();
    }
    static bool ValidMode(string? mode)=>mode is "auto" or "fit" or "fill" or "cinema"||
        mode?.StartsWith("zoom-",StringComparison.Ordinal)==true&&int.TryParse(mode.AsSpan(5),out var n)&&n is >=100 and <=225;
    string ModeLabel(string mode)=>mode switch{
        "auto"=>L("Automatisch","Automatic"),"fit"=>L("Einpassen","Fit"),"fill"=>L("Ausfüllen","Fill"),
        "cinema"=>L("Kino-Zoom","Cinema zoom"),
        _=>mode.StartsWith("zoom-")?L("Zoom ","Zoom ")+mode[5..]+" %":"…"};
    sealed record PlayerChoice(string Id,string Text,bool Selected,Action Invoke,bool Enabled=true,string Icon="");
    readonly List<Button> optionRows=[];
    FrameworkElement? returnAnchor;
    EngineSession? optionPlayer;
    bool Choosing=>OptionsPane.Visibility==Visibility.Visible;
    static void Action18(List<PlayerChoice> menu,string id,string text,bool selected,Action invoke,bool enabled=true)
        =>menu.Add(new(id,text,selected,invoke,enabled));
    static void Group18(List<PlayerChoice> menu,string name)=>menu.Add(new("",name,false,()=>{},false));
    void PlaceOptions()
    {
        if(!Choosing||Root.XamlRoot==null)return;
        double w=Arena.ActualWidth,h=Arena.ActualHeight;
        double bottom=Math.Clamp(ConsoleBar.ActualHeight+28,76,Math.Max(76,h*.42));
        double right=Side.Visibility==Visibility.Visible?Side.Width:0;
        double left=Docked?Drawer.Width+6:0;
        OptionsPane.Width=Math.Min(412,Math.Max(120,w-left-right-20));
        OptionScroll.MaxHeight=Math.Max(55,h-bottom-83);
        double x=returnAnchor?.TransformToVisual(Arena).TransformPoint(new()).X??w/2;
        if(w-left-right>=1740)x=ConsoleBar.Margin.Left+ConsoleBar.Width+12;
        else x-=OptionsPane.Width*.55;
        x=Math.Clamp(x,left+10,Math.Max(left+10,w-right-OptionsPane.Width-10));
        OptionsPane.Margin=new(x,0,0,bottom);
    }
    void DismissOptions(bool focus=true)
    {
        if(!Choosing)return;
        OptionsLayer.Visibility=OptionsPane.Visibility=Visibility.Collapsed;
        optionPlayer=null;
        if(focus&&returnAnchor is Control target&&target.IsLoaded)target.Focus(FocusState.Programmatic);
        returnAnchor=null;OptionsStack.Children.Clear();optionRows.Clear();Clip();
        if(focus)ShowControls();
    }
    bool OptionKey(VirtualKey key,bool shift)
    {
        if(key==VirtualKey.Escape){DismissOptions();return true;}
        if(key is not (VirtualKey.Down or VirtualKey.Up or VirtualKey.Tab or VirtualKey.Home or VirtualKey.End))return false;
        int n=optionRows.Count;if(n==0)return true;
        int currentIndex=optionRows.FindIndex(x=>x.FocusState!=FocusState.Unfocused);
        int next=key switch{
            VirtualKey.Home=>0,VirtualKey.End=>n-1,
            VirtualKey.Up=>currentIndex-1,VirtualKey.Tab when shift=>currentIndex-1,_=>currentIndex+1};
        var row=optionRows[(next+n)%n];
        row.Focus(FocusState.Keyboard);row.StartBringIntoView();
        return true;
    }
    void PresentOptions(List<PlayerChoice> choices,FrameworkElement anchor,string title,EngineSession player)
    {
        DismissOptions(false);
        if(!Viewing||player!=SelectedPlayer||closing)return;
        ShowControls();
        OptionHeading.Text=title;returnAnchor=anchor;optionPlayer=player;
        foreach(var choice in choices)
        {
            if(choice.Id=="")
            {
                OptionsStack.Children.Add(new TextBlock{Text=choice.Text,Foreground=Paint17("Quiet"),FontSize=12,
                    FontWeight=Microsoft.UI.Text.FontWeights.SemiBold,Margin=new(12,10,6,6)});
                continue;
            }
            var line=new Grid{ColumnSpacing=9};
            line.ColumnDefinitions.Add(new(){Width=new GridLength(20)});
            line.ColumnDefinitions.Add(new());
            if(choice.Selected)line.Children.Add(new FontIcon{Glyph="\uE73E",FontSize=15,Foreground=Paint17("Gold")});
            else if(choice.Icon.Length>0)line.Children.Add(new FontIcon{Glyph=choice.Icon,FontSize=16});
            var label=new TextBlock{Text=choice.Text,TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis,
                FontSize=14,MaxLines=4,VerticalAlignment=VerticalAlignment.Center};
            if(choice.Selected)label.Foreground=Paint17("Gold");
            Grid.SetColumn(label,1);line.Children.Add(label);
            var b=new Button{Content=line,IsEnabled=choice.Enabled,Padding=new(10,8,7,8),MinHeight=38,BorderThickness=new(0),
                CornerRadius=new(6),HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Background=choice.Selected?new SolidColorBrush(Windows.UI.Color.FromArgb(26,255,207,84)):
                    new SolidColorBrush(Microsoft.UI.Colors.Transparent)};
            AutomationProperties.SetAutomationId(b,choice.Id);
            AutomationProperties.SetName(b,choice.Text+(choice.Selected?L(", ausgewählt",", selected"):""));
            b.Click+=(_,_)=>{if(player!=SelectedPlayer){DismissOptions();return;}DismissOptions();choice.Invoke();};
            if(choice.Enabled)optionRows.Add(b);
            OptionsStack.Children.Add(b);
        }
        OptionsLayer.Visibility=OptionsPane.Visibility=Visibility.Visible;
        PlaceOptions();OptionsLayer.UpdateLayout();Clip();
        OptionScroll.ChangeView(null,0,null,true);
        optionRows.FirstOrDefault()?.Focus(FocusState.Programmatic);
        if(MotionAllowed)
        {
            var visual=Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(OptionsPane);
            var enter=visual.Compositor.CreateScalarKeyFrameAnimation();
            enter.InsertKeyFrame(0,.65f);enter.InsertKeyFrame(1,1);enter.Duration=TimeSpan.FromMilliseconds(110);
            visual.StartAnimation("Opacity",enter);
        }
        DispatcherQueue.TryEnqueue(Clip);
    }
    void PictureMenu(FrameworkElement anchor)
    {
        if(SelectedPlayer is not {} p)return;
        var menu=new List<PlayerChoice>();
        string mode=p.Get("aether-framing");
        foreach(var m in new[]{"auto","fit","fill","cinema"})
        {
            string hint=m switch{
                "auto"=>L("Erkennt Balken und erhält die Proportionen.","Detects bars and keeps proportions."),
                "fit"=>L("Ganzes Bild, eventuell mit freien Rändern.","Full picture, possibly with borders."),
                "fill"=>L("Nutzt die Fläche. Bildränder können fehlen.","Fills the view. Edges may be cropped."),
                _=>L("Vergrößert Filme mit schwarzen Rändern.","Enlarges movies with black borders.")};
            Action18(menu,"frame."+m,ModeLabel(m)+(m=="auto"?L(" · empfohlen"," · recommended"):"")+"\n"+hint,mode==m,()=>ChangeFrame(m));
        }
        Group18(menu,L("Vorschau · nur dieser Titel","Preview · this title only")+"     "+p.Number("aether-zoom",1).ToString("P0"));
        Action18(menu,"frame.more",L("Vergrößern","Zoom in")+"     + 5 %",false,()=>IncrementZoom(1));
        Action18(menu,"frame.less",L("Verkleinern","Zoom out")+"     − 5 %",false,()=>IncrementZoom(-1));
        Action18(menu,"frame.reset",L("Zurücksetzen","Reset"),false,()=>{p.Set("video-aspect-override","no");ChangeFrame("auto");});
        Action18(menu,"frame.advanced",L("Erweitert   ›   Seitenverhältnis","Advanced   ›   Aspect ratio"),false,()=>{
            var ratios=new List<PlayerChoice>();
            foreach(var ratio in new[]{"no","1.333333","1.777778","2.39"})
            {
                string name=ratio switch{"no"=>L("Original","Original"),"1.333333"=>"4:3","1.777778"=>"16:9",_=>"2.39:1"};
                Action18(ratios,"ratio."+ratio,name,p.Get("video-aspect-override")==ratio,()=>{if(!p.Set("video-aspect-override",ratio))Busy();});
            }
            PresentOptions(ratios,anchor,L("Erzwingen · kann verzerren","Force ratio · may distort"),p);
        });
        PresentOptions(menu,anchor,L("Bildformat","Picture size"),p);
    }
    void IncrementZoom(int direction)
    {
        double zoom=SelectedPlayer?.Number("aether-zoom",1)??1;
        ChangeFrame("zoom-"+Math.Clamp((int)Math.Round(zoom*100)+direction*5,100,225));
    }
    async void ChangeFrame(string mode)
    {
        if(!ValidMode(mode)||SelectedPlayer is not {} p)return;
        Tile? tile=FocusedTile;
        var changes=captionLines.GetOrCreateValue(p);
        int request=++changes.ModeRequest;
        try
        {
            if(!await p.SetAsync("aether-framing",mode,life.Token)){if(!closing&&SelectedPlayer==p)Busy();return;}
            if(closing||request!=changes.ModeRequest||p!=(tile==null?Player:tile.Engine))return;
            if(tile==null)
            {
                temporaryFrame=mode=="cinema"||mode.StartsWith("zoom-")?mode:null;
                if(temporaryFrame==null){state.FrameMode=mode;SaveState();}
            }
            else tile.FrameMode=mode;
            if(SelectedPlayer==p&&mode.StartsWith("zoom-")&&!Choosing&&!railOpen)
            {PictureMenu(PlayerMenu);optionRows.ElementAtOrDefault(4)?.StartBringIntoView();}
            if(SelectedPlayer==p)
            {
                Notice(L("Bildformat","Picture size"),ModeLabel(mode)+(mode=="fill"?L(" · Bildränder können fehlen"," · Edges may be cropped"):""));
                ShowControls();
            }
            Layout();
        }
        catch(Exception ex) when(Fault.Recoverable(ex)){if(!closing&&SelectedPlayer==p)Busy();}
    }
    // Reserve room in DIPs even before the controls animate into view. Do not
    // change the saved position or push captions around when the mouse moves.
    sealed class SafeLines { public int Primary=-1,Secondary=-1,ModeRequest; }
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<EngineSession,SafeLines> captionLines=new();
    void PositionTracks(EngineSession p,VideoPlane surface)
    {
        if(!surface.Shown||surface.Bounds.Height<1||Root.XamlRoot==null)return;
        double height=surface.Bounds.Height/Root.XamlRoot.RasterizationScale;
        int bottom=(int)Math.Clamp(Math.Ceiling(100*104/height)-4,4,26);
        int top=(int)Math.Clamp(Math.Ceiling(100*104/height),7,27);
        int desired=Math.Min(cfg.SubPos,100-bottom);
        var saved=captionLines.GetOrCreateValue(p);
        if(saved.Primary!=desired&&p.Set("sub-pos",desired))saved.Primary=desired;
        if(saved.Secondary!=top&&p.Set("secondary-sub-pos",top))saved.Secondary=top;
    }
    double videoAspect;
    void UpdateViewing()
    {
        if(SelectedPlayer is not {} p)return;
        if(Player is {} main)PositionTracks(main,plane);
        foreach(var tile in tiles)if(tile.Engine is {} child)PositionTracks(child,tile.Surface);
        if(FocusedTile==null)
        {
            var aspect=p.Number("aether-active-aspect");
            if(Math.Abs(aspect-videoAspect)>.001){videoAspect=aspect;Layout();}
        }
        bool active=!p.SubtitlePending&&((p.Number("sid")>0&&p.Get("sub-visibility")=="yes")||
            (p.Number("secondary-sid")>0&&p.Get("secondary-sub-visibility")=="yes"));
        if(active!=captionsLit)
        {
            captionsLit=active;
            if(active)CaptionLabel.Foreground=Paint17("Gold");
            else CaptionLabel.ClearValue(TextBlock.ForegroundProperty);
        }
    }
    bool captionsLit;
    bool ViewingShortcut(VirtualKey key)
    {
        switch(key)
        {
            case VirtualKey.Number0:ChangeFrame("auto");break;
            case VirtualKey.Number1:ChangeFrame("fit");break;
            case VirtualKey.Number2:ChangeFrame("fill");break;
            case VirtualKey.Number3:ChangeFrame("cinema");break;
            case (VirtualKey)187:case VirtualKey.Add:IncrementZoom(1);break;
            case (VirtualKey)189:case VirtualKey.Subtract:IncrementZoom(-1);break;
            case VirtualKey.U:OpenCaptionShortcut();break;
            case VirtualKey.I:PlaybackInfo();break;
            default:return false;
        }
        return true;
    }

    async void OpenCaptionShortcut()
    {
        ShowControls();
        await Task.Delay(MotionAllowed?170:16);
        if(closing||inMenu||!Viewing)return;
        CaptionMenu(CaptionsButton.Visibility==Visibility.Visible?CaptionsButton:
            PlayerMenu.Visibility==Visibility.Visible?PlayerMenu:Full);
    }
    IEnumerable<(string Id,string Text)> SubtitleList(EngineSession player)
    {
        for(int i=0;i<Math.Min(256,player.Number("track-list/count"));i++)
        {
            var field="track-list/"+i+"/";
            if(player.Get(field+"type")!="sub")continue;
            var id=player.Get(field+"id");if(!int.TryParse(id,out _))continue;
            string lang=player.Get(field+"lang");
            string language=lang.ToLowerInvariant() switch
            {
                "de" or "deu" or "ger"=>L("Deutsch","German"),
                "en" or "eng"=>L("Englisch","English"),
                "ko" or "kor"=>L("Koreanisch","Korean"),
                "fr" or "fra" or "fre"=>L("Französisch","French"),
                "es" or "spa"=>L("Spanisch","Spanish"),
                "und"=>"",_=>lang
            };
            var labels=new[]{player.Get(field+"title"),language,
                player.Get(field+"default")=="yes"?L("Standard","Default"):"",
                player.Get(field+"forced")=="yes"?L("Erzwungen","Forced"):"",
                player.Get(field+"external")=="yes"?L("Extern","External"):""};
            string detail=string.Join(" · ",labels.Where(t=>t.Length>0&&t.Length<=70&&!t.Contains('/')&&!t.Contains('\\')&&!t.Contains('@')).Distinct());
            if(detail.Length==0)detail=L("Untertitel","Subtitles");
            yield return(id,id+"    "+detail);
        }
    }
    void CaptionMenu(FrameworkElement anchor)
    {
        if(SelectedPlayer is not {} p)return;
        var menu=new List<PlayerChoice>();
        var primary=p.Get("sid");var second=p.Get("secondary-sid");
        bool busy=p.SubtitlePending;
        bool firstVisible=!busy&&p.Get("sub-visibility")=="yes"&&int.TryParse(primary,out _);
        bool secondVisible=!busy&&p.Get("secondary-sub-visibility")=="yes"&&int.TryParse(second,out _);
        Action18(menu,"cc.off",L("Aus","Off"),p.SubtitlesOff,()=>Choose(p,new("no")),!busy);
        Action18(menu,"cc.auto",L("Automatische Auswahl","Automatic selection"),false,()=>Choose(p,new("auto")),!busy);
        var tracks=SubtitleList(p).ToList();
        if(tracks.Count>0)Group18(menu,L("Hauptspur","Primary track"));
        foreach(var track in tracks)
            Action18(menu,"cc.primary."+track.Id,track.Text,firstVisible&&primary==track.Id,
                ()=>Choose(p,new(track.Id,secondVisible&&second!=track.Id?second:"no")),!busy);
        if(firstVisible&&tracks.Count>1)
        {
            Group18(menu,L("Zweite Spur","Secondary track"));
            Action18(menu,"cc.secondary.no",L("Zweitspur aus","Turn off secondary track"),!secondVisible,()=>Choose(p,new(primary)),!busy);
            foreach(var t in tracks.Where(t=>t.Id!=primary))
                Action18(menu,"cc.secondary."+t.Id,t.Text,secondVisible&&second==t.Id,()=>Choose(p,new(primary,t.Id)),!busy);
        }
        Group18(menu,L("Weitere Optionen","More options"));
        Action18(menu,"cc.file",L("Untertiteldatei öffnen …","Open subtitle file…"),false,()=>ImportCaptions(p),!busy);
        Action18(menu,"cc.restore",L("Voreinstellung übernehmen","Use default setting"),false,()=>Choose(p,DefaultSubtitles,true),!busy);
        Action18(menu,"cc.info",L("Wiedergabeinformationen","Playback information"),false,PlaybackInfo);
        PresentOptions(menu,anchor,L("Untertitel","Subtitles"),p);
    }
    async void ImportCaptions(EngineSession p)
    {
        int generation=tune;
        try
        {
            var picker=new FileOpenPicker();
            InitializeWithWindow.Initialize(picker,hwnd);
            foreach(string ext in new[]{".srt",".vtt",".ssa",".ass",".sup"})picker.FileTypeFilter.Add(ext);
            var file=await picker.PickSingleFileAsync();
            if(file!=null&&generation==tune&&SelectedPlayer==p&&!closing)await AttachSrt(p,file.Path);
        }
        catch(Exception e) when(Fault.Recoverable(e)){if(!closing)Busy();}
    }
    async Task AttachSrt(EngineSession p,string path)
    {
        int generation=tune,order=captionIntent;
        var before=SubtitleList(p).Select(t=>t.Id).ToHashSet();
        if(await p.AddSubtitleAsync(path,life.Token))
        {
            for(int i=0;i<20&&!closing&&generation==tune&&order==captionIntent&&SelectedPlayer==p;i++)
            {
                var track=SubtitleList(p).FirstOrDefault(t=>!before.Contains(t.Id));
                if(track.Id!=null){Choose(p,new(track.Id),external:true);return;}
                await Task.Delay(100,life.Token);
            }
        }
        if(!closing&&order==captionIntent&&generation==tune&&p==SelectedPlayer)Notice(L("Untertitel","Subtitles"),L("Datei nicht geladen","File could not be loaded"));
    }
    int captionIntent;
    async void Choose(EngineSession p,Captions selection,bool reset=false,bool external=false)
    {
        if(p!=SelectedPlayer||closing||SelectedChannel is not {} item)return;
        var tile=FocusedTile;
        var generation=tile?.Generation??tune;
        var id=++captionIntent;
        if(tile!=null)tile.CaptionRequest=id;else primaryCaptionRequest=id;
        bool Valid()=>!closing&&(tile==null?tune==generation&&p==Player&&primaryCaptionRequest==id:
            tiles.Contains(tile)&&tile.Generation==generation&&tile.Engine==p&&tile.CaptionRequest==id);
        try
        {
            bool accepted=await p.SetSubtitleAsync(selection.Primary,selection.Secondary,life.Token);
            if(!Valid())return;
            if(!accepted){if(SelectedPlayer==p)Notice(L("Untertitel","Subtitles"),L("Auswahl nicht übernommen","Selection not applied"));return;}
            if(tile==null)
            {
                state.ManualOff=!reset&&selection.Primary=="no";
                state.Tracks??=new();
                if(reset||selection.Primary is "auto" or "no"||external)state.Tracks.Remove(item.Id);
                else
                {
                    if(state.Tracks.Count>=256)state.Tracks.Remove(state.Tracks.Keys.First());
                    state.Tracks[item.Id]=selection;
                }
                SetIntent(transportOptions,external?DefaultSubtitles:selection);
                SaveState();
            }
            else
            {
                tile.CaptionsOverride=reset||external?null:selection;
                SetIntent(tile.Config,tile.CaptionsOverride??DefaultSubtitles);
            }
            if(SelectedPlayer!=p)return;
            UpdateViewing();
            var value=p.SubtitlesOff?L("Aus","Off"):SubtitleStatus(p);
            Notice(L("Untertitel","Subtitles"),value);
        }
        catch(Exception ex) when(Fault.Recoverable(ex)){if(Valid()&&SelectedPlayer==p)Busy();}
    }
    int primaryCaptionRequest;
    string SubtitleStatus(EngineSession p)
    {
        if(p.SubtitlePending)return L("Auswahl wird geprüft …","Checking selection…");
        if(p.SubtitlesOff)return L("Untertitel aus. Sichtbarer Text kann Teil des Videobilds sein.","Subtitles off. Visible text may be part of the picture.");
        string Line(string prop,string visibility)
        {
            var n=p.Get(prop);bool on=p.Get(visibility)=="yes"&&int.TryParse(n,out _);
            return on?L("Spur ","Track ")+n:L("Keine","None");
        }
        return L("Hauptspur  ","Primary  ")+Line("sid","sub-visibility")+"    ·    "+L("Zweitspur  ","Secondary  ")+Line("secondary-sid","secondary-sub-visibility");
    }
    string? temporaryFrame;
    string fallbackReason="";
}
