using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using System.ComponentModel;
using System.Windows.Input;
using Windows.System;

namespace AETHER;

// Only data rows are allocated for the full category list. ListView creates
// and recycles the native row controls for the current viewport.
[Microsoft.UI.Xaml.Data.Bindable]
public sealed class CategoryLine : INotifyPropertyChanged
{
    internal string Key="";
    internal bool Pinned;
    public string Name { get; internal init; }="";
    public string Source { get; internal init; }="";
    public string Amount { get; internal init; }="";
    public string Id { get; internal init; }="";
    public string Caption => (Source.Length>0?Name+" · "+Source:Name)+" · "+Amount;
    public double LineHeight=>Source.Length==0?44:56;
    public Visibility Detail => Source.Length>0?Visibility.Visible:Visibility.Collapsed;
    public Visibility CanPin => Pin==null?Visibility.Collapsed:Visibility.Visible;
    public ICommand? Pin {get;internal set;}
    public string PinLabel {get;internal set;}="";
    public string PinGlyph => Pinned?"\uE77A":"\uE718";
    public string Mark {get;internal set;}="";
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Update(bool active,bool multiple)
    {
        Mark=active?(multiple?"\uE73D":"\uE73E"):multiple?"\uE739":"";
        PropertyChanged?.Invoke(this,new(nameof(Mark)));
    }
    public override string ToString()=>Caption;
}

public sealed partial class MainWindow
{
    sealed class PinCommand(Action action) : ICommand
    {
        public event EventHandler? CanExecuteChanged {add{} remove{}}
        public bool CanExecute(object? parameter)=>true;
        public void Execute(object? parameter)=>action();
    }
    const string CategoryMarkup="""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <Grid ColumnSpacing="10" Height="{Binding LineHeight}" HorizontalAlignment="Stretch"
                  AutomationProperties.AutomationId="{Binding Id}" AutomationProperties.Name="{Binding Caption}"
                  ToolTipService.ToolTip="{Binding Caption}">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="22"/><ColumnDefinition Width="*"/>
                    <ColumnDefinition Width="Auto"/><ColumnDefinition Width="34"/>
                </Grid.ColumnDefinitions>
                <FontIcon FontSize="16" Glyph="{Binding Mark}" Foreground="#FFCF54"/>
                <StackPanel Grid.Column="1" VerticalAlignment="Center">
                    <TextBlock Text="{Binding Name}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/>
                    <TextBlock Text="{Binding Source}" FontSize="12" Opacity=".76" Visibility="{Binding Detail}" TextTrimming="CharacterEllipsis"/>
                </StackPanel>
                <TextBlock Grid.Column="2" Text="{Binding Amount}" Opacity=".8" VerticalAlignment="Center"/>
                <Button Grid.Column="3" Padding="6" Background="Transparent" BorderThickness="0" Command="{Binding Pin}"
                    AutomationProperties.Name="{Binding PinLabel}" ToolTipService.ToolTip="{Binding PinLabel}" Visibility="{Binding CanPin}">
                    <FontIcon FontSize="14" Glyph="{Binding PinGlyph}"/>
                </Button>
            </Grid>
        </DataTemplate>
        """;
    DataTemplate? categoryTemplate;
    string CategoryName(string scope,Section s)=>
        s.Name.Length==0&&groups.Style(scope,s.Id).Alias.Length==0?L("Ohne Kategorie","Uncategorised"):groups.Label(scope,s);
    string CategoryCaption(string scope,List<Section> sections)
    {
        var selected=groups.Current(scope);
        var names=new List<string>();
        if(groups.FavoritesOnly.Contains(scope))names.Add(L("Favoriten","Favourites"));
        foreach(var s in sections.Where(x=>selected.Contains(x.Id)))
        {
            string name=CategoryName(scope,s);
            if(sections.Any(x=>selected.Contains(x.Id)&&x.Provider!=s.Provider&&CategoryName(scope,x)==name))name+=" ("+s.Label+")";
            names.Add(name);
            if(names.Count==2)break;
        }
        int remaining=selected.Count+(groups.FavoritesOnly.Contains(scope)?1:0)-names.Count;
        return L("Kategorien","Categories")+" · "+(names.Count==0?L("Alle","All"):string.Join(" · ",names))+
            (remaining>0?" +"+remaining:"");
    }

    void ShowStationGroups(FrameworkElement anchor)=>ShowCategories(anchor,"live",stationSections,()=>_=SaveStationGroups());

    void ShowCategories(FrameworkElement anchor,string scope,List<Section> source,Action applyFilter)
    {
        if(closing||inMenu||!anchor.IsLoaded)return;
        var available=source.Where(x=>!groups.Style(scope,x.Id).Hidden).ToList();
        bool distinguish=available.Select(s=>s.Provider).Distinct().Take(2).Count()>1;
        HashSet<string> draft=new(groups.Current(scope));
        bool stars=groups.FavoritesOnly.Contains(scope);
        var flyout=new Flyout{AreOpenCloseAnimationsEnabled=MotionAllowed,Placement=anchor==Categories?FlyoutPlacementMode.RightEdgeAlignedTop:FlyoutPlacementMode.BottomEdgeAlignedLeft};
        var surface=new Grid{Width=Math.Clamp(Root.ActualWidth-94,260,404),RowSpacing=10};
        var list=new ListView{Height=Math.Clamp(Root.ActualHeight-245,110,412),SelectionMode=ListViewSelectionMode.None,
            IsItemClickEnabled=true,SingleSelectionFollowsFocus=false,ItemTemplate=categoryTemplate??=(DataTemplate)XamlReader.Load(CategoryMarkup)};
        var head=new Grid();
        var label=new TextBlock{Text=L("Kategorien","Categories"),FontSize=20,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
        var multi=new ToggleButton{Content=L("Mehrfachauswahl","Select multiple"),HorizontalAlignment=HorizontalAlignment.Right};
        head.Children.Add(label);head.Children.Add(multi);
        var search=new TextBox{PlaceholderText=L("Kategorie oder Quelle suchen","Find category or source"),IsSpellCheckEnabled=false,IsTextPredictionEnabled=false};
        var body=new Grid();
        var none=new TextBlock{Text=L("Keine passende Kategorie","No matching category"),HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed};
        body.Children.Add(list);body.Children.Add(none);
        var footer=new StackPanel{Spacing=8,Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Visibility=Visibility.Collapsed};
        var cancel=new Button{Content=L("Abbrechen","Cancel")};
        var apply=new Button{Content=L("Übernehmen","Apply"),Style=(Style)Application.Current.Resources["AccentButtonStyle"]};
        var reset=new Button{Content=L("Zurücksetzen","Reset")};
        footer.Children.Add(reset);footer.Children.Add(cancel);footer.Children.Add(apply);
        foreach(var c in new FrameworkElement[]{head,search,body,footer})
        {
            Grid.SetRow(c,surface.RowDefinitions.Count);
            surface.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            surface.Children.Add(c);
        }
        foreach(var (e,key) in new (FrameworkElement,string)[]{(search,"search"),(multi,"multiple"),(list,"list"),(apply,"apply"),(cancel,"cancel"),(reset,"reset")})
            AutomationProperties.SetAutomationId(e,"groups."+key);
        AutomationProperties.SetName(search,search.PlaceholderText);
        AutomationProperties.SetName(list,label.Text);
        flyout.Content=surface;
        const string All="",Stars="*";
        List<CategoryLine> choices=[];
        void Refresh()
        {
            foreach(var c in choices)c.Update(c.Key switch{All=>draft.Count==0&&!stars,Stars=>stars,_=>draft.Contains(c.Key)},multi.IsChecked==true);
        }
        void Find()
        {
            var term=search.Text.Trim();
            var matches=choices.Where(c=>term.Length==0||c.Name.Contains(term,StringComparison.CurrentCultureIgnoreCase)||
                c.Source.Contains(term,StringComparison.CurrentCultureIgnoreCase)).ToList();
            int height=distinguish?56:44;
            list.Height=height*Math.Clamp(matches.Count,2,Math.Max(2,Math.Min(8,(int)(Root.ActualHeight-232)/height)));
            list.ItemsSource=matches;
            none.Visibility=Visible(matches.Count==0);
            if(list.IsLoaded&&matches.Count!=0)list.ScrollIntoView(matches[0]);
        }
        void Build()
        {
            choices=[
                new(){Key=All,Name=L("Alle","All"),Id="groups.all",Amount=available.Sum(x=>x.Count).ToString("N0")},
                new(){Key=Stars,Name=L("Favoriten","Favourites"),Id="groups.favorites",Amount=available.Sum(x=>x.Starred).ToString("N0")}];
            foreach(var s in available.OrderByDescending(s=>groups.Style(scope,s.Id).Pin)
                .ThenBy(s=>groups.Style(scope,s.Id).Rank).ThenBy(s=>CategoryName(scope,s),StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(s=>s.Label,StringComparer.CurrentCultureIgnoreCase))
            {
                bool pinned=groups.Style(scope,s.Id).Pin;
                var row=new CategoryLine{Key=s.Id,Name=CategoryName(scope,s),Source=distinguish?s.Label:"",
                    Amount=s.Count.ToString("N0"),Id="groups.choice."+(choices.Count-2),Pinned=pinned,
                    PinLabel=(pinned?L("Lösen","Unpin"):L("Anheften","Pin"))+" · "+CategoryName(scope,s)};
                row.Pin=new PinCommand(()=>
                {
                    groups.Update(scope,s.Id,groups.Style(scope,s.Id) with{Pin=!pinned});
                    _=StoreCategories();
                    Build();
                    FadeIn19(list,115);
                });
                choices.Add(row);
            }
            Refresh();Find();
        }
        bool done=false;
        void Commit()
        {
            if(done)return;
            done=true;
            var target=groups.Current(scope);
            target.Clear();target.UnionWith(draft);
            if(stars)groups.FavoritesOnly.Add(scope);else groups.FavoritesOnly.Remove(scope);
            flyout.Hide();applyFilter();
            if(anchor.IsLoaded)FadeIn19(anchor,130);
        }
        void Pick(CategoryLine row)
        {
            bool multiple=multi.IsChecked==true;
            if(!multiple||row.Key==All){draft.Clear();stars=false;}
            if(row.Key==Stars)stars=!stars;
            else if(row.Key!=All&&!draft.Add(row.Key))draft.Remove(row.Key);
            if(!multiple){Commit();return;}
            Refresh();
            if(list.ContainerFromItem(row) is FrameworkElement container)FadeIn19(container,110);
        }
        list.ContainerContentChanging+=(_,args)=>{
            if(args.InRecycleQueue||args.Item is not CategoryLine line)return;
            AutomationProperties.SetAutomationId(args.ItemContainer,line.Id);
            AutomationProperties.SetName(args.ItemContainer,line.Caption);
        };
        list.ItemClick+=(_,args)=>{if(args.ClickedItem is CategoryLine line)Pick(line);};
        multi.Click+=(_,_)=>{footer.Visibility=Visible(multi.IsChecked==true);Refresh();if(footer.IsLoaded)FadeIn19(footer,120);};
        search.TextChanged+=(_,_)=>Find();
        search.KeyDown+=(_,e)=>{
            if(list.Items.Count==0)return;
            if(e.Key==VirtualKey.Enter&&list.Items[0] is CategoryLine row){e.Handled=true;Pick(row);}
            if(e.Key==VirtualKey.Down&&list.ContainerFromIndex(0) is ListViewItem first){e.Handled=true;first.Focus(FocusState.Keyboard);}
        };
        reset.Click+=(_,_)=>{stars=false;draft.Clear();search.Text="";Refresh();Find();};
        cancel.Click+=(_,_)=>flyout.Hide();
        apply.Click+=(_,_)=>Commit();
        Build();
        flyout.Opened+=(_,_)=>{inMenu=true;search.Focus(FocusState.Programmatic);FadeIn19(surface,155);};
        flyout.Closed+=(_,_)=>{
            inMenu=false;
            if(closing)return;
            if(anchor is Control {IsLoaded:true} button)button.Focus(FocusState.Programmatic);
            if(Viewing)ShowControls();
        };
        try {flyout.ShowAt(anchor);}
        catch(Exception ex)when(Fault.Recoverable(ex)){inMenu=false;if(!closing)Notice(label.Text,Ui.Error(ex));}
    }
}
