using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace AETHER;

public sealed partial class MainWindow
{
    // Only the category identifier belongs to the profile. Never serialize
    // search terms, inputs, source identifiers, or a tree of live controls.
    readonly Dictionary<string,(double Scroll,string Focus)> settingsPlaces=new();
    string settingsFilter="";
    Button settingsBackButton=null!;
    Button settingsIndexButton=null!;
    bool SettingsActive=>railOpen&&SettingsParent(panelId)!=null;

    static string? SettingsParent(string id)=>id switch
    {
        "settings"=>"",
        "general" or "sound" or "video" or "recordings" or "sources" or "profile" or "help"=>"settings",
        "format"=>"video",
        "jobs"=>"recordings",
        "listings"=>"sources",
        "updates" or "diagnosis"=>"help",
        _=>null
    };

    void WireSettingsTrail()
    {
        Button ActionButton(string id,string label,string glyph,HorizontalAlignment alignment)
        {
            var line=new StackPanel{Spacing=8,Orientation=Orientation.Horizontal};
            line.Children.Add(new FontIcon{Glyph=glyph,FontSize=14});
            line.Children.Add(new TextBlock{Text=label});
            var button=Id17(new Button{Content=line,HorizontalAlignment=alignment,
                Padding=new(10,6,10,7),CornerRadius=new(6),BorderThickness=new(0),
                Foreground=Paint17("Gold"),Background=new SolidColorBrush(Microsoft.UI.Colors.Transparent)},id,label);
            SettingsTrail.Children.Add(button);
            return button;
        }
        settingsBackButton=ActionButton("settings.back",L("Zurück","Back"),"\uE72B",HorizontalAlignment.Left);
        settingsBackButton.Click+=(_,_)=>SettingsBack();
        AutomationProperties.SetAcceleratorKey(settingsBackButton,"Alt+Left");
        ToolTipService.SetToolTip(settingsBackButton,L("Zurück   Alt+Links oder Esc","Back   Alt+Left or Esc"));
        settingsIndexButton=ActionButton("settings.overview",L("Übersicht","Overview"),"\uE713",HorizontalAlignment.Right);
        ToolTipService.SetToolTip(settingsIndexButton,L("Alle Einstellungen","All settings"));
        settingsIndexButton.Click+=(_,_)=>{
            settingsFilter="";
            settingsPlaces["settings"]=(0,"settings.find");
            SettingsOverview();
        };
        WireAltBack(Root,()=>!dialogActive&&!inMenu&&SettingsBack());
    }

    static void WireAltBack(UIElement host,Func<bool> goBack)
    {
        var accelerator=new KeyboardAccelerator{Key=VirtualKey.Left,Modifiers=VirtualKeyModifiers.Menu};
        accelerator.Invoked+=(_,args)=>args.Handled=goBack();
        host.KeyboardAccelerators.Add(accelerator);
    }

    bool SettingsBackKey(VirtualKey key)=>
        (key is VirtualKey.Escape or VirtualKey.GoBack || key==VirtualKey.Left&&Down(VirtualKey.Menu))&&SettingsBack();

    bool SettingsBack()
    {
        if(closing||dialogActive||applyingUpdate)return false;
        if(!railOpen)return BackFromSourceManager();
        if(!SettingsActive)return false;
        if(Choosing){DismissOptions();return true;}
        if(panelId=="settings")
        {
            if(RailScroll.Content is StackPanel list&&list.Children.FirstOrDefault() is TextBox search&&search.Text.Length!=0)
            {
                search.Text="";
                search.Focus(FocusState.Programmatic);
            }
            else CloseRail();
        }
        else if(area=="setup"&&panelId=="listings")CloseRail();
        else OpenSettingsCategory(SettingsParent(panelId)!);
        return true;
    }

    void PreferencesMenu()
    {
        if(!SettingsActive)OpenSettingsCategory(state.SettingsCategory);
    }
    void OpenSettingsCategory(string id)
    {
        switch(id)
        {
            case "general":General19();break;
            case "video":VideoSettings19();break;
            case "sound":SoundSettings();break;
            case "recordings":RecordingSettings();break;
            case "sources":Sources19();break;
            case "profile" when !studio:ProfileFiles();break;
            case "help":HelpSettings();break;
            default:SettingsOverview();break;
        }
    }

    void RememberSettingsPage()
    {
        if(!SettingsActive)return;
        string focus="";
        if(FocusManager.GetFocusedElement(Root.XamlRoot) is FrameworkElement control)
        {
            string id=AutomationProperties.GetAutomationId(control);
            if(id?.StartsWith("settings.",StringComparison.Ordinal)==true&&id is not ("settings.back" or "settings.overview"))
                focus=id;
        }
        if(focus==""&&settingsPlaces.TryGetValue(panelId,out var previous))focus=previous.Focus;
        settingsPlaces[panelId]=(RailScroll.VerticalOffset,focus);
    }

    void PrepareSettingsPage(FrameworkElement body,string id)
    {
        string? parent=SettingsParent(id);
        SettingsTrail.Visibility=Visible(parent is {Length:>0});
        if(parent==null)return;
        bool inSourceEditor=area=="setup"&&id=="listings";
        settingsIndexButton.Visibility=Visible(!inSourceEditor);
        string category=parent=="settings"?id:parent;
        if(!inSourceEditor&&state.SettingsCategory!=category)
        {
            if(id=="settings"&&SettingsParent(state.SettingsCategory)=="settings"&&!settingsPlaces.ContainsKey(id))
                settingsPlaces[id]=(0,"settings."+state.SettingsCategory);
            state.SettingsCategory=category;
            SaveState();
        }
        settingsPlaces.TryGetValue(id,out var place);
        // The reused ScrollViewer still measures its previous child during
        // navigation. Restore only after the new page has a real viewport.
        void Ready(object sender,RoutedEventArgs args)
        {
            body.Loaded-=Ready;
            DispatcherQueue.TryEnqueue(()=>{
                if(closing||!railOpen||dialogActive||Choosing||!ReferenceEquals(RailScroll.Content,body)||!body.IsLoaded)return;
                if(body is StackPanel list)
                {
                    var target=list.Children.OfType<Control>().FirstOrDefault(c=>c.Visibility==Visibility.Visible&&
                        c.IsEnabled&&AutomationProperties.GetAutomationId(c)==place.Focus);
                    target??=id=="settings"?list.Children.FirstOrDefault() as TextBox:settingsBackButton;
                    target?.Focus(FocusState.Programmatic);
                }
                if(place.Scroll>0)RailScroll.ChangeView(null,Math.Min(place.Scroll,RailScroll.ScrollableHeight),null,true);
            });
        }
        body.Loaded+=Ready;
    }
}
