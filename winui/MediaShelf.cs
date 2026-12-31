using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Globalization;
using Windows.System;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace AETHER;

public sealed partial class MainWindow
{
    ShelfPage? mediaPage;
    string shelfSection = "films";

    void NavigateShelf(string kind)
    {
        if(kind is not ("films" or "series" or "resume")||closing)return;
        if(mediaPage!=null&&shelf!=null)mediaPage.SelectSection(kind);
        else shelfSection=kind;
        if(area!="shelf"||shelf==null)Area("shelf");
        RefreshNavigation();
    }

    FrameworkElement CreateShelf(string search)
    {
        mediaPage?.Stop();
        mediaPage = new ShelfPage(this, search.Trim());
        return mediaPage.View;
    }

    partial void BackShelf(ref bool handled)
    {
        if (!handled && mediaPage is { } page && page.View.IsLoaded) handled = page.Back();
    }

    // Search results enter the same workspace. Opening details is never a tune.
    ImageSource? ShelfCover(Item item)=>mediaPage?.CoverFor(item);

    void OpenShelfItem(Item item)
    {
        if(item.Kind is not (Kind.Film or Kind.Episode or Kind.Series))return;
        NavigateShelf(item.Kind==Kind.Film?"films":"series");
        mediaPage?.OpenFromSearch(item);
    }

    sealed partial class ShelfPage
    {
        readonly MainWindow host;
        readonly string filter;
        readonly CancellationTokenSource lifetime = new();
        readonly CancellationTokenRegistration closing;
        readonly Grid overview = new() { Padding = new Thickness(22, 10, 22, 0), RowSpacing = 10 };
        readonly Button categories = new() { MinWidth=214,MaxWidth=390,HorizontalContentAlignment=HorizontalAlignment.Stretch,HorizontalAlignment=HorizontalAlignment.Left };
        readonly TextBlock categoryName=Label("",14,true,1);
        readonly TextBlock totals=Label("",14);
        readonly TextBlock notice = Label("", 16);
        readonly ProgressRing busy = new() { Width = 22, Height = 22, IsActive = false, Visibility = Visibility.Collapsed };
        readonly ScrollViewer scroll = Scroll();
        readonly Canvas tiles = new() { VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Left, XYFocusKeyboardNavigation=XYFocusKeyboardNavigationMode.Enabled };
        readonly Dictionary<(string,string),int> focusByFilter=[];
        readonly Dictionary<(string,string),double> offsets = [];
        readonly Dictionary<int,TileView> visible = [];
        readonly Dictionary<int,List<Item>> pages = [];
        readonly Dictionary<int,CancellationTokenSource> loading = [];
        Dictionary<string,List<Section>> groups = [];
        Query? query;
        const int Chunk=48;
        int count, columns=1, first, last, pendingFocus=-1;
        double cell=184, row=338, targetOffset;
        bool started, initialized, more;
        Item? requested;
        internal Grid View { get; } = new();
        string Section => host.shelfSection;
        string Group="";
        bool starred;
        internal ImageSource? CoverFor(Item item)
        {
            if(detail is {} d&&(d.Item.Id==item.Id||d.Item.Id==item.Parent)&&d.Poster.Children[2] is Image art)return art.Source;
            return visible.Values.FirstOrDefault(t=>t.Data.Id==item.Id||t.Data.Id==item.Parent)?.Art.Source;
        }
        bool Active => !lifetime.IsCancellationRequested && host.mediaPage==this;
        static Brush Ink(string name)=>(Brush)Application.Current.Resources[name];

        string L(string de, string en) => host.L(de, en);

        static ScrollViewer Scroll() => new()
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top
        };

        static TextBlock Label(string text, double size = 14, bool strong = false, int lines = 0) => new()
        {
            Text = text, FontSize = size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap, MaxLines = lines, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        static T Identify<T>(T element, string id, string name) where T : FrameworkElement
        {
            AutomationProperties.SetAutomationId(element, "shelf." + id);
            AutomationProperties.SetName(element, name);
            return element;
        }

        static Button Command(string text, string key, Action action, string glyph = "", bool primary = false)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (glyph != "") content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 15 });
            content.Children.Add(Label(text, primary ? 16 : 14, primary));
            var button = Identify(new Button { Content = content, MinHeight = primary ? 42 : 34 }, key, text);
            if (primary) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            button.Click += (_, _) => action();
            return button;
        }

        static CancellationToken Replace(ref CancellationTokenSource? slot, CancellationToken parent)
        {
            slot?.Cancel();
            slot?.Dispose();
            slot = CancellationTokenSource.CreateLinkedTokenSource(parent);
            return slot.Token;
        }

        internal ShelfPage(MainWindow host, string filter)
        {
            this.host = host;
            this.filter = filter;
            localSources = new(() => Task.Run(() => host.db.Sources()
                .Where(s => s.Enabled && s.AllowLan).Select(s => s.Id).ToHashSet(StringComparer.Ordinal), lifetime.Token));
            overview.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            overview.RowDefinitions.Add(new RowDefinition());
            var head = new Grid { ColumnSpacing=10, RowSpacing=6 };
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
            var chip=new Grid{ColumnSpacing=9};
            chip.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            chip.ColumnDefinitions.Add(new ColumnDefinition());
            chip.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            chip.Children.Add(new FontIcon{Glyph="\uE71C",FontSize=13});
            Grid.SetColumn(categoryName,1);chip.Children.Add(categoryName);
            var down=new FontIcon{Glyph="\uE70D",FontSize=10};
            Grid.SetColumn(down,2);chip.Children.Add(down);
            categories.Content=chip;
            Identify(categories,"categories",L("Kategorien","Categories"));
            head.Children.Add(categories);
            Grid.SetColumn(totals,1);
            totals.Foreground=Ink("Quiet");
            head.Children.Add(totals);
            overview.Children.Add(head);
            categories.Click+=(_,_)=>{
                var scope=Section;
                if(!initialized||scope=="resume")return;
                host.ShowCategories(categories,scope,groups[scope],()=>{
                    _=host.StoreCategories();
                    if(!Active||scope!=Section)return;
                    Remember();SetCategory();Reset();
                    Fade(scroll,130);
                });
            };
            Identify(scroll,"grid",L("Titelauswahl","Browse titles"));
            scroll.Content=tiles;
            scroll.ViewChanged+=(_,_)=>{ if(initialized&&View.IsLoaded)
            {
                if(scroll.ActualHeight>0&&detail==null&&targetOffset<0)offsets[(Section,Group)]=scroll.VerticalOffset;
                Realize();
            }};
            scroll.SizeChanged+=(_,_)=>Resize();
            Grid.SetRow(scroll,1);
            overview.Children.Add(scroll);
            notice.HorizontalAlignment=HorizontalAlignment.Center;
            notice.MaxWidth=410;
            AutomationProperties.SetAutomationId(notice,"shelf.status");
            AutomationProperties.SetLiveSetting(notice,AutomationLiveSetting.Polite);
            Grid.SetRow(notice,1); Grid.SetRow(busy,1);
            overview.Children.Add(notice);
            overview.Children.Add(busy);
            AddResumeEmpty();
            View.Children.Add(overview);
            View.Loaded+=async (_,_)=>{
                if(!started){ started=true; await Initialize(); }
                else if(initialized)
                {
                    if(detail==null&&Section!="resume")
                    {
                        targetOffset=offsets.GetValueOrDefault((Section,Group));
                        pendingFocus=focusByFilter.GetValueOrDefault((Section,Group),-1);
                    }
                    Resize();
                }
            };
            closing=host.life.Token.Register(Stop);
        }
        internal void Stop()
        {
            if(lifetime.IsCancellationRequested)return;
            closing.Unregister();
            lifetime.Cancel();
            moving?.Cancel();
            Clear();
            if(host.mediaPage==this)host.mediaPage=null;
        }
        void Clear()
        {
            foreach(var value in loading.Values)value.Cancel();
            loading.Clear();
            foreach(var tile in visible.Values)tile.Release();
            visible.Clear();pages.Clear();tiles.Children.Clear();
        }
        void Error(Exception ex)
        {
            if(!Active)return;
            busy.Visibility=Visibility.Collapsed;
            busy.IsActive=false;
            notice.Text=Ui.Error(ex);
        }
        internal void SelectSection(string kind)
        {
            if(!Active)return;
            if(detail!=null)Back(true);
            if(kind==Section)return;
            if(initialized)Remember();
            host.shelfSection=kind;
            requested=null;
            if(!initialized)return;
            SetCategory();Reset();
            Fade(overview,180);
        }
        async Task Initialize()
        {
            var token=lifetime.Token;
            try
            {
                busy.IsActive=true;busy.Visibility=Visibility.Visible;
                var snapshot=await Task.Run(()=>(Films:host.db.Sections("films"),Series:host.db.Sections("series")),token);
                if(!Active)return;
                groups["films"]=snapshot.Films;
                groups["series"]=snapshot.Series;
                groups["resume"]=[];
                if(host.groups.Reconcile("films",snapshot.Films)|host.groups.Reconcile("series",snapshot.Series))
                    _=host.StoreCategories();
                SetCategory();
                initialized=true;
                Reset();
                if(requested is {} hit){requested=null;OpenFromSearch(hit);}
            }
            catch(Exception e)when(Fault.Recoverable(e)){ Error(e); }
        }
        void SetCategory()
        {
            bool browse=Section!="resume";
            categories.Visibility=totals.Visibility=Visible(browse);
            starred=browse&&host.groups.FavoritesOnly.Contains(Section);
            Group=browse?(starred?"★":"")+string.Join("\u001e",host.groups.Current(Section).Order(StringComparer.Ordinal)):"";
            if(!browse)return;
            string text=host.CategoryCaption(Section,groups[Section]);
            categoryName.Text=text;
            AutomationProperties.SetName(categories,text);
            ToolTipService.SetToolTip(categories,text);
        }
        void Remember()
        {
            var key=(Section,Group);
            if(scroll.IsLoaded&&scroll.ActualHeight>0)offsets[key]=scroll.VerticalOffset;
            if(focusByFilter.TryGetValue(key,out var index)&&(!visible.ContainsKey(index)||index/columns*row+row<=scroll.VerticalOffset||
                index/columns*row>=scroll.VerticalOffset+scroll.ActualHeight))focusByFilter.Remove(key);
        }
        void Reset(string anchor="",int previous=-1)
        {
            if(!initialized||!Active)return;
            orderWork?.Cancel();
            Clear();
            pendingFocus=-1;
            emptyResume.Visibility=Visibility.Collapsed;
            busy.IsActive=false;busy.Visibility=Visibility.Collapsed;
            notice.Text="";
            query=host.groups.Filter(new Query(Section,Text:filter,Limit:Chunk));
            var selected=query.Include?.ToHashSet();
            var eligible=groups[Section].Where(s=>!host.groups.Style(Section,s.Id).Hidden&&
                (selected is not {Count:>0}||selected.Contains(s.Id)));
            more=Section!="resume"&&filter.Length>0;
            targetOffset=offsets.GetValueOrDefault((Section,Group));
            if(Section=="resume")
            {
                if(!host.cfg.History){count=0;Empty();return;}
                _=PrepareOrder(anchor,previous);return;
            }
            count=more?Chunk:eligible.Sum(x=>starred?x.Starred:x.Count);
            totals.Text=count.ToString("N0")+" "+(Section=="films"?
                count==1?L("Film","Movie"):L("Filme","Movies"):count==1?L("Serie","Series"):L("Serien","Series"));
            pendingFocus=focusByFilter.GetValueOrDefault((Section,Group),-1);
            if(pendingFocus>=count)pendingFocus=-1;
            Resize();
            if(count==0)Empty();
        }
        void Empty()
        {
            busy.Visibility=Visibility.Collapsed;busy.IsActive=false;
            if(Section=="resume"){ShowResumeEmpty();return;}
            notice.Text=filter.Length>0?L("Keine passenden Titel gefunden.","No matching titles."):
                Section=="films"?L("Keine Filme in dieser Auswahl.","No films in this selection."):
                Section=="series"?L("Keine Serien in dieser Auswahl.","No series in this selection."):L("Alles zu Ende gesehen.","Nothing left to finish.");
        }
        void Resize()
        {
            if(!initialized||!Active||scroll.ActualWidth<1||scroll.ActualHeight<1)return;
            double width=Math.Max(120,scroll.ActualWidth-14);
            bool resume=Section=="resume";
            int next=resume?Math.Clamp((int)(width/584),1,Math.Max(1,Math.Min(count,7))):Math.Clamp((int)(width/(width>=2500&&scroll.ActualHeight>=880?265:width>=1670?222:194)),1,24);
            double newCell=Math.Floor(width/next);
            double newRow=resume?ResumeHeight(newCell,count):Math.Floor((newCell-14)*1.5)+91;
            if(cell!=newCell||columns!=next||row!=newRow)
            {
                if(targetOffset<0)targetOffset=Math.Floor(Math.Floor(scroll.VerticalOffset/row)*columns/next)*newRow;
                cell=newCell;columns=next;row=newRow;
            }
            if(targetOffset>=0&&pendingFocus>=0)
            {
                double top=pendingFocus/columns*row;
                if(top<targetOffset||top+Math.Min(row,scroll.ActualHeight)>targetOffset+scroll.ActualHeight)
                    targetOffset=Math.Max(0,top-Math.Max(0,scroll.ActualHeight-row)/2);
            }
            tiles.Width=cell*columns;
            SetExtent();
            if(targetOffset>=0)
            {
                double offset=targetOffset;
                targetOffset=-1;
                scroll.UpdateLayout();
                scroll.ChangeView(null,Math.Min(offset,scroll.ScrollableHeight),null,true);
            }
            Realize();
        }

        // A ScrollContentPresenter can center a short canvas despite the viewer's
        // VerticalContentAlignment. Fill the viewport and anchor every row at y=0.
        void SetExtent()
        {
            double extent=Math.Ceiling(count/(double)columns)*row;
            if(Section=="resume"&&count==1&&visible.TryGetValue(0,out var card)&&card.Element.ActualHeight>0)
                extent=card.Element.ActualHeight;
            double needed=Math.Max(scroll.ActualHeight,extent);
            if(tiles.Height!=needed)tiles.Height=needed;
        }

        // Retain only the visible rows plus a one-row buffer on each side.
        // Query by the actual viewport, including after a jump with the scroll thumb.
        void Realize()
        {
            if(!Active||query==null||count==0||scroll.ActualHeight<1)return;
            double y=scroll.VerticalOffset;
            first=Math.Max(0,Math.Min(count-1,(int)Math.Floor(y/row)*columns-columns));
            last=Math.Min(count-1,((int)Math.Ceiling((y+scroll.ActualHeight)/row)+1)*columns-1);
            if(first>last)return;
            foreach(var key in visible.Keys.Where(i=>i<first||i>last).ToArray())
            {
                var gone=visible[key];visible.Remove(key);
                gone.Release();tiles.Children.Remove(gone.Element);
            }
            foreach(var key in loading.Keys.Where(p=>p<first/Chunk||p>last/Chunk).ToArray())
            {
                loading[key].Cancel();loading.Remove(key);
            }
            foreach(var key in pages.Keys.Where(p=>p<first/Chunk-1||p>last/Chunk+1).ToArray())pages.Remove(key);
            for(int i=first;i<=last;i++)
            {
                if(!pages.TryGetValue(i/Chunk,out var data))
                {
                    if(!loading.ContainsKey(i/Chunk))_=Fetch(i/Chunk);
                    continue;
                }
                if(i%Chunk>=data.Count)continue;
                if(!visible.TryGetValue(i,out var tile))
                {
                    int index=i;
                    tile=new TileView(this,data[i%Chunk],i);
                    tile.Button.GotFocus+=(_,_)=>{if(Active&&visible.GetValueOrDefault(index)==tile)focusByFilter[(Section,Group)]=index;};
                    tile.Button.Loaded+=(_,_)=>FocusPending(index,tile);
                    visible[i]=tile;tiles.Children.Add(tile.Element);
                }
                tile.Place(i,columns,cell,row);
                if(i==pendingFocus)FocusPending(i,tile);
            }
        }
        void FocusPending(int index,TileView tile)
        {
            if(index!=pendingFocus||!Active||detail!=null||!tile.Button.IsLoaded||
                visible.GetValueOrDefault(index)!=tile)return;
            pendingFocus=-1;
            if(host.area=="shelf"&&!host.finding)tile.Button.Focus(FocusState.Keyboard);
        }
        async Task Fetch(int page)
        {
            using var request=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var token=request.Token;
            loading.Add(page,request);
            var q=query! with{Page=page};
            try
            {
                bool favorites=starred;
                var data=await Task.Run(()=>favorites?host.db.FinderPage(q,true,token):host.db.Browse(q,true,token),token);
                if(token.IsCancellationRequested||!Active)return;
                loading.Remove(page);
                busy.IsActive=false;busy.Visibility=Visibility.Collapsed;
                var extra=data.Count>Chunk;
                if(extra)data.RemoveAt(Chunk);
                pages[page]=data;
                if(more&&count==(page+1)*Chunk)
                {
                    if(extra)count+=Chunk;
                    else{count=page*Chunk+data.Count;more=false;}
                    SetExtent();
                }
                if(count==0){Empty();return;}
                Realize();
            }
            catch(Exception ex)when(Fault.Recoverable(ex))
            {
                if(token.IsCancellationRequested||!Active)return;
                loading.Remove(page);
                pages[page]=[];
                Error(ex);
            }
        }
        void Arrow(int index,KeyRoutedEventArgs e)
        {
            int target=e.Key switch{
                VirtualKey.Up=>index-columns,VirtualKey.Down=>index+columns,
                VirtualKey.Left=>index-1,VirtualKey.Right=>index+1,
                VirtualKey.Home=>0,VirtualKey.End=>count-1,_=>-1};
            if(target<0||target>=count)return;
            e.Handled=true;
            pendingFocus=target;
            double top=target/columns*row;
            if(top<scroll.VerticalOffset||top+row>scroll.VerticalOffset+scroll.ActualHeight)
                scroll.ChangeView(null,Math.Max(0,top<scroll.VerticalOffset?top:top+row-scroll.ActualHeight),null,true);
            Realize();
        }
    }
}
