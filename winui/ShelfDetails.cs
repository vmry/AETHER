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
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace AETHER;

public sealed partial class MainWindow
{
    sealed partial class ShelfPage
    {
        sealed class OpenDetail
        {
            internal required Item Item;
            internal required Grid Layer,Poster;
            internal required ProgressBar Progress;
            internal required ScrollViewer Scroller;
            internal required StackPanel Body;
            internal required TextBlock Summary;
            internal required Button Close;
            internal required int Origin;
            internal Button? Play;
            internal required Button Reload;
            internal required TextBlock Synopsis, Feedback;
            internal bool Updating,Selecting;
            internal Info? Rich;
            internal Action? Reflow;
            internal ComboBox? Seasons;
            internal StackPanel? Rows;
            internal List<int> Numbers=[];
            internal List<Item> Episodes=[];
            internal string ReturnId="";
            internal double Position;
            internal bool More,Reading,Keyboard;
            internal int Season;
        }
        OpenDetail? detail;
        CancellationTokenSource? details,episodes;
        ConnectedAnimation? moving;

        void Prepare(FrameworkElement? source)
        {
            moving?.Cancel();
            moving = null;
            if (!host.MotionAllowed || source?.IsLoaded != true || source.ActualWidth <= 0) return;
            try
            {
                var animations = ConnectedAnimationService.GetForCurrentView();
                var previous = animations.DefaultDuration;
                try
                {
                    animations.DefaultDuration = TimeSpan.FromMilliseconds(240);
                    moving = animations.PrepareToAnimate("AETHER.Shelf.Poster", source);
                    moving.Configuration = new DirectConnectedAnimationConfiguration();
                }
                finally { animations.DefaultDuration = previous; }
            }
            catch (Exception ex) when (Fault.Recoverable(ex)) { moving = null; }
        }

        void Start(FrameworkElement target)
        {
            if (moving == null) return;
            try
            {
                if (!host.MotionAllowed || !moving.TryStart(target)) moving.Cancel();
            }
            catch (Exception ex) when (Fault.Recoverable(ex)) { moving = null; }
        }

        static void SetName(Button target,string text)
        {
            if(target.Content is StackPanel panel && panel.Children[panel.Children.Count-1] is TextBlock title)title.Text=text;
            AutomationProperties.SetName(target,text);
        }
        internal void OpenFromSearch(Item item)
        {
            if(!Active)return;
            if(!initialized){requested=item;return;}
            if(detail!=null)Back(true);
            var hit=visible.FirstOrDefault(x=>x.Value.Data.Id==item.Id);
            Open(item,hit.Value,hit.Value==null?-1:hit.Key);
        }

        void Open(Item item,TileView? origin,int index)
        {
            if(!Active||detail!=null)return;
            var token=Replace(ref details,lifetime.Token);
            bool series=item.Kind==Kind.Series;
            bool sparse=!series && string.IsNullOrWhiteSpace(item.Details?.Description);
            Remember();
            Prepare(origin?.Cover);
            var layer=new Grid();
            var backdrop=new Border{Background=new SolidColorBrush(ColorHelper.FromArgb(179,5,6,9))};
            backdrop.Tapped+=(_,_)=>Back();
            layer.Children.Add(backdrop);
            var panel=new Grid{Margin=new Thickness(18),Padding=new Thickness(24),ColumnSpacing=28,RowSpacing=16,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
                Background=Ink("Surface"),CornerRadius=new CornerRadius(14),
                BorderBrush=host.accessibility.HighContrast?Ink("Quiet"):new SolidColorBrush(ColorHelper.FromArgb(255,57,59,65)),
                BorderThickness=new Thickness(1),TabFocusNavigation=Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle};
            panel.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            panel.ColumnDefinitions.Add(new ColumnDefinition());
            panel.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            panel.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var poster=Poster(item,out var image,out var progress);
            poster.VerticalAlignment=VerticalAlignment.Top;
            if(origin?.Art.Source is BitmapImage cover)SetArt(poster,image,cover);
            else _=Art(item,poster,image,token);
            panel.Children.Add(poster);
            var type=Label(series?L("Serie","Series"):item.Kind==Kind.Film?L("Film","Film"):L("Folge","Episode"),14,true);
            type.Foreground=Ink("Gold");
            var close=Identify(new Button{Content=new FontIcon{Glyph="\uE711",FontSize=14},
                Style=(Style)Application.Current.Resources["GlyphButton"],HorizontalAlignment=HorizontalAlignment.Right},
                "back",L("Zur Mediathek","Back to library"));
            close.Click+=(_,_)=>Back();
            ToolTipService.SetToolTip(close,L("Zurück   Esc","Back   Esc"));
            var top=new Grid();
            top.Children.Add(type);top.Children.Add(close);
            var heading=Label(item.Title,sparse?30:34,true,3);
            AutomationProperties.SetHeadingLevel(heading,AutomationHeadingLevel.Level1);
            ToolTipService.SetToolTip(heading,item.Title);
            var stack=new StackPanel{Spacing=10,Margin=new Thickness(0,0,14,0)};
            stack.Children.Add(heading);
            var summary=Label("",14,false,3);
            summary.Foreground=Ink("Quiet");
            stack.Children.Add(summary);
            var desc=Label("",15,false,series?3:6);
            desc.LineHeight=22;
            desc.Margin=new Thickness(0,2,0,4);
            stack.Children.Add(desc);
            var feedback=Label("",13,false,2);
            feedback.Visibility=Visibility.Collapsed;
            feedback.Foreground=Ink("Quiet");
            AutomationProperties.SetLiveSetting(feedback,AutomationLiveSetting.Polite);
            stack.Children.Add(feedback);
            var reload=Identify(new Button{Content=new FontIcon{Glyph="\uE72C",FontSize=15},
                Margin=new Thickness(0,0,44,0),Style=(Style)Application.Current.Resources["GlyphButton"],
                HorizontalAlignment=HorizontalAlignment.Right,Visibility=Visibility.Collapsed},"refresh",
                series?L("Folgen aktualisieren","Refresh episodes"):L("Filmdetails aktualisieren","Refresh movie details"));
            ToolTipService.SetToolTip(reload,AutomationProperties.GetName(reload));
            top.Children.Add(reload);
            var view=Scroll();
            view.Content=stack;
            var text=new StackPanel{Spacing=4};
            text.Children.Add(top);
            text.Children.Add(view);
            var d=new OpenDetail{Item=item,Layer=layer,Poster=poster,Progress=progress,Scroller=view,Body=stack,
                Summary=summary,Close=close,Origin=index,Synopsis=desc,Feedback=feedback,Reload=reload,Keyboard=origin?.Button.FocusState==FocusState.Keyboard};
            detail=d;
            reload.Click+=(_,_)=>_=FetchDetails(d,token,true);
            if(series)
            {
                var strip=new StackPanel{Orientation=Orientation.Horizontal,Spacing=10,Margin=new Thickness(0,5,0,5)};
                d.Seasons=Identify(new ComboBox{MinWidth=116,MaxWidth=176},"season",L("Staffel","Season"));
                d.Seasons.SelectionChanged+=(_,_)=>{
                    if(d!=detail||d.Selecting||d.Seasons.SelectedIndex<0||d.Seasons.SelectedIndex>=d.Numbers.Count)return;
                    d.Season=d.Numbers[d.Seasons.SelectedIndex];
                    d.ReturnId="";d.Position=0;
                    _=ReadEpisodes(d,true);
                };
                d.Play=Command(L("Abspielen","Play"),"next",()=>{
                    if(d.Play?.Tag is Item next)Play(d,next,"next");
                },"\uE768",true);
                d.Play.Visibility=Visibility.Collapsed;
                strip.Children.Add(d.Seasons);strip.Children.Add(d.Play);
                d.Rows=new StackPanel{Spacing=0};
                d.Rows.Children.Add(Label(L("Folgen laden …","Loading episodes…")));
                // Keep the season switch and primary action in view while the
                // episode list scrolls. The outer viewer remains available for
                // small windows and unusually long localized headings.
                d.Scroller=Scroll();
                d.Scroller.Content=d.Rows;
                d.Scroller.MaxHeight=330;
                stack.Children.Add(strip);stack.Children.Add(d.Scroller);
                void FitEpisodes()
                {
                    double headingHeight=Math.Max(158,stack.ActualHeight-d.Scroller.ActualHeight);
                    if(double.IsFinite(view.MaxHeight))
                        d.Scroller.MaxHeight=Math.Max(132,Math.Floor(view.MaxHeight-headingHeight)-2);
                }
                stack.SizeChanged+=(_,_)=>FitEpisodes();
                view.SizeChanged+=(_,_)=>FitEpisodes();
                view.SizeChanged+=(_,e)=>strip.Orientation=e.NewSize.Width<410?Orientation.Vertical:Orientation.Horizontal;
                d.Scroller.ViewChanged+=(_,_)=>{
                    if(d==detail&&d.More&&!d.Reading&&d.Scroller.VerticalOffset+d.Scroller.ViewportHeight>d.Scroller.ExtentHeight-150)
                        _=ReadEpisodes(d,false);
                };
            }
            else
            {
                d.Play=Command(L("Abspielen","Play"),"play",()=>Play(d,d.Item,"play"),"\uE768",true);
                d.Play.Margin=new Thickness(0,11,0,2);
                d.Play.Padding=new Thickness(20,9,20,9);
                stack.Children.Add(d.Play);
            }
            Update(d,item);
            Grid.SetColumn(text,1);
            panel.Children.Add(text);
            layer.Children.Add(panel);
            void Size()
            {
                if(d!=detail)return;
                double available=Math.Max(230,View.ActualWidth-48);
                bool small=available<570;
                bool wide=available>=2000&&View.ActualHeight>900;
                panel.Width=Math.Min(wide?(series?1190:sparse?840:1070):series?960:sparse?690:845,available);
                panel.Padding=small?new Thickness(17):new Thickness(24);
                panel.ColumnSpacing=small?12:28;
                heading.FontSize=small?24:wide?40:sparse?30:34;
                poster.Width=small?70:Math.Clamp(panel.Width*(sparse?.28:.30),145,wide?342:series?270:235);
                poster.Height=Math.Min(poster.Width*1.5,Math.Max(90,View.ActualHeight-108));
                if(small)
                {
                    if(panel.Children.IndexOf(top)<0)
                    {
                        text.Children.Remove(top);
                        Grid.SetColumn(top,1);Grid.SetRow(top,0);panel.Children.Add(top);
                    }
                }
                else if(panel.Children.Contains(top))
                {
                    panel.Children.Remove(top);text.Children.Insert(0,top);
                }
                Grid.SetColumn(text,small?0:1);
                Grid.SetColumnSpan(text,small?2:1);
                Grid.SetRow(text,small?1:0);
                view.MaxHeight=Math.Max(110,Math.Min(series?540:440,View.ActualHeight-(small?228:142)));
            }
            d.Reflow=()=>{sparse=!series&&string.IsNullOrWhiteSpace(d.Item.Details?.Description);Size();};
            Size();
            layer.SizeChanged+=(_,_)=>Size();
            overview.IsHitTestVisible=false;
            overview.TabFocusNavigation=Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Local;
            overview.Visibility=Visibility.Visible;
            layer.Loaded+=(_,_)=>{
                if(d!=detail)return;
                Start(poster);Fade(text,180);
                if(d.ReturnId=="")(series?close:d.Play).Focus(FocusState.Programmatic);
            };
            View.Children.Add(layer);
            if(!series)_=RefreshDetails(d);
            if(series||item.Kind==Kind.Film)_=FetchDetails(d,token,false);
        }
        internal bool Back(bool fromSearch=false)
        {
            if(detail is not {} d||!Active)return false;
            if(!fromSearch&&host.ReturnToFinder())return true;
            Prepare(d.Poster);
            detail=null;
            details?.Cancel();
            View.Children.Remove(d.Layer);
            overview.IsHitTestVisible=true;
            // The player can detach the workspace, invalidating the ScrollViewer's
            // viewport. Re-establish it before restoring the virtualized choice.
            Fade(overview,115);
            if(Section=="resume")
            {
                moving?.Cancel();
                Reset(d.Item.Id,d.Origin);
                return true;
            }
            scroll.UpdateLayout();
            scroll.ChangeView(null,offsets.GetValueOrDefault((Section,Group)),null,true);
            Realize();
            if(visible.TryGetValue(d.Origin,out var tile))
            {
                tile.Button.Focus(d.Keyboard?FocusState.Keyboard:FocusState.Programmatic);
                Start(tile.Cover);
            }
            else
            {
                moving?.Cancel();
                categories.Focus(FocusState.Programmatic);
                if(d.Origin>=first&&d.Origin<=last&&d.Origin<count)pendingFocus=d.Origin;
            }
            return true;
        }

        void Update(OpenDetail d,Item current)
        {
            if(d.Rich!=null)current=current with{Details=d.Rich};
            d.Item=current;
            d.Synopsis.Text=current.Details?.Description?.Trim()??"";
            d.Synopsis.Visibility=Visible(d.Synopsis.Text.Length>0);
            ToolTipService.SetToolTip(d.Synopsis,d.Synopsis.Text);
            d.Reflow?.Invoke();
            SetBar(d.Progress,current);
            string state=State(current);
            string info=Metadata(current);
            d.Summary.Text=string.Join("    ·    ",new[]{info,state}.Where(s=>s.Length>0));
            d.Summary.Visibility=Visible(d.Summary.Text.Length!=0);
            if(current.Kind!=Kind.Series&&d.Play!=null)
            {
                bool started=host.cfg.History&&current.Position>0&&!current.Watched;
                string action=host.cfg.History&&current.Watched?L("Erneut abspielen","Play again"):
                    started?L("Fortsetzen","Resume"):L("Abspielen","Play");
                SetName(d.Play,action);
            }
            foreach(var data in pages.Values)
            {
                int index=data.FindIndex(item=>item.Id==current.Id);
                if(index>=0)data[index]=current;
            }
            foreach(var tile in visible.Values.Where(t=>t.Data.Id==current.Id))tile.Refresh(current);
        }
        void Play(OpenDetail d,Item item,string focus)
        {
            if(!Active||d!=detail||host.area!="shelf")return;
            d.ReturnId=focus;
            d.Position=d.Scroller.VerticalOffset;
            // Start immediately. The transport owns cancellation and reacquires the
            // latest item before resolving its URL, including history preferences.
            host.PlayItem(item);
        }

        async Task RefreshDetails(OpenDetail d)
        {
            var token=details!.Token;
            try
            {
                var row=await Task.Run(()=>host.db.Find(d.Item.Id),token);
                if(!Active||d!=detail||token.IsCancellationRequested)return;
                if(row!=null)Update(d,row);
                if(d.Seasons!=null&&d.Numbers.Count!=0)await ReadEpisodes(d,true,true);
                else if(d.ReturnId!="")RestoreFocus(d,d.Play);
            }
            catch(Exception e)when(Fault.Recoverable(e)){if(Active&&d==detail)d.Summary.Text=Ui.Error(e);}
        }
        void RestoreFocus(OpenDetail d,Button? button)
        {
            // After reattaching the workspace, a refreshed episode row can still
            // be outside the visual tree. Wait for this specific row's Loaded event.
            var target=button??d.Play??d.Close;
            var expected=d.ReturnId;
            var top=d.Position;
            void Schedule()=>View.DispatcherQueue.TryEnqueue(()=>{
                if(!Active||d!=detail||!target.IsLoaded||host.area!="shelf"||host.finding||d.ReturnId!=expected)return;
                d.Scroller.UpdateLayout();
                target.Focus(d.Keyboard?FocusState.Keyboard:FocusState.Programmatic);
                d.ReturnId="";
                d.Scroller.ChangeView(null,top,null,true);
            });
            void Loaded(object sender,RoutedEventArgs args)
            {
                target.Loaded-=Loaded;
                Schedule();
            }
            if(target.IsLoaded)Schedule();else target.Loaded+=Loaded;
        }
        internal void RestoreSelection()
        {
            if(!initialized||!Active)return;
            if(detail is {} d)_=RefreshDetails(d);
            if(detail==null&&Section=="resume")
            {
                if(resumeTarget.Length==0)Remember();
                Reset(resumeTarget,resumeIndex);
                resumeTarget="";
                resumeIndex=-1;
            }
        }

        // Only strip a prefix if the title and the actual season/episode numbers agree.
        // Leave the stored provider title intact for search and accessibility.
        internal static string NameForEpisode(string parent,Item episode)
        {
            string original=episode.Title;
            if(episode.Details is not {Episode:>0} info)return original;
            string tail=original;
            if(parent.Length>0&&tail.StartsWith(parent,StringComparison.Ordinal))
            {
                string rest=tail[parent.Length..];
                if(rest.StartsWith(" · ",StringComparison.Ordinal)||rest.StartsWith(" - ",StringComparison.Ordinal)||
                   rest.StartsWith(" – ",StringComparison.Ordinal))tail=rest[3..];
                else if(rest.StartsWith(" S",StringComparison.OrdinalIgnoreCase))tail=rest[1..];
                else return original;
            }
            string code=FormattableString.Invariant($"S{info.Season:D2}E{info.Episode:D2}");
            if(!tail.StartsWith(code+" ",StringComparison.OrdinalIgnoreCase))return original;
            string body=tail[(code.Length+1)..].Trim();
            if(body.StartsWith("- ",StringComparison.Ordinal)||body.StartsWith("· ",StringComparison.Ordinal)||body.StartsWith("– ",StringComparison.Ordinal))body=body[2..];
            return string.IsNullOrWhiteSpace(body)?original:body;
        }
        Button Episode(OpenDetail d,Item item,int i,bool current)
        {
            var line=new Grid{ColumnSpacing=12};
            line.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            line.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            int number=item.Details?.Episode??0;
            var count=Label(number>0?number.ToString("D2",CultureInfo.InvariantCulture):"",14,true);
            bool seen=host.cfg.History&&item.Watched;
            bool underway=host.cfg.History&&!seen&&item.Position>0;
            count.Foreground=Ink(current?"Gold":"Quiet");count.MinWidth=21;
            line.Children.Add(count);
            var title=Label(NameForEpisode(d.Item.Title,item),15,true,2);
            if(seen)title.Foreground=Ink("Quiet");
            else if(current)title.Foreground=Ink("Gold");
            Grid.SetColumn(title,1);line.Children.Add(title);
            string state=State(item);
            var meta=Label(state==""?TimeLabel(item):state,13,false,1);
            meta.Foreground=Ink(underway?"Gold":"Quiet");
            Grid.SetColumn(meta,2);line.Children.Add(meta);
            var icon=new FontIcon{Glyph=seen?"\uE73E":"\uE768",FontSize=13,
                Opacity=current||seen?1:0,Foreground=Ink(current?"Gold":"Quiet")};
            Grid.SetColumn(icon,3);line.Children.Add(icon);
            if(underway&&item.Length>0)
            {
                var progress=new ProgressBar{Maximum=1,Height=3,VerticalAlignment=VerticalAlignment.Bottom,
                    Margin=new Thickness(0,0,0,-6),Foreground=Ink("Gold")};
                SetBar(progress,item);
                Grid.SetColumn(progress,1);
                line.Children.Add(progress);
            }
            var button=Identify(new Button{Content=line,MinHeight=44,Padding=new Thickness(11,10,11,10),
                Background=current&&!host.accessibility.HighContrast?
                    new SolidColorBrush(ColorHelper.FromArgb(25,255,207,80)):new SolidColorBrush(Colors.Transparent),
                BorderBrush=current&&host.accessibility.HighContrast?Ink("Gold"):new SolidColorBrush(Colors.Transparent),
                HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6)},"episode."+i,item.Title);
            AutomationProperties.SetHelpText(button,(current?L("Aktuelle Folge. ","Current episode. "):"")+meta.Text);
            ToolTipService.SetToolTip(button,item.Title);
            button.Click+=(_,_)=>Play(d,item,item.Id);
            return button;
        }
        async Task ReadEpisodes(OpenDetail d,bool reset,bool preserve=false)
        {
            if(d!=detail||!Active||d.Rows==null||d.Play==null)return;
            var token=Replace(ref episodes,details!.Token);
            d.Reading=true;
            if(reset&&!preserve)
            {
                d.Play.Tag=null;
                d.Play.IsEnabled=false;
                d.Rows.IsHitTestVisible=false;
                foreach(var old in d.Rows.Children.OfType<Button>())old.IsEnabled=false;
            }
            int start=reset?0:d.Episodes.Count;
            int size=preserve?Math.Max(Chunk,d.Episodes.Count):Chunk;
            var query=new Query("episodes",Parent:d.Item.Id,Season:d.Season,Limit:size,Page:start/size);
            bool history=host.cfg.History;
            try
            {
                // Pick the most recent unfinished episode or its direct successor,
                // even if it is beyond the first batch of rows loaded into the UI.
                var (notes,recent)=await Task.Run(()=>
                {
                    var items=host.db.Browse(query,true,token);
                    var last=history&&reset?host.db.Browse(query with{Sort=3,Limit=1},false,token).FirstOrDefault():null;
                    if(last is not {Last:>0})last=null;
                    if(last?.Watched==true)
                    {
                        last=host.db.Following(last);
                        if(query.Season!=0&&last?.Details?.Season!=query.Season)last=null;
                    }
                    return (items,last);
                },token);
                if(token.IsCancellationRequested||!Active||d!=detail)return;
                if(reset)
                {
                    if(preserve&&d.ReturnId.Length==0&&View.IsLoaded&&
                       FocusManager.GetFocusedElement(View.XamlRoot) is Button selected)
                    {
                        int index=d.Rows.Children.IndexOf(selected);
                        if(index>=0&&index<d.Episodes.Count)
                        {
                            d.ReturnId=d.Episodes[index].Id;
                            d.Position=d.Scroller.VerticalOffset;
                        }
                    }
                    if(!preserve)d.Scroller.ChangeView(null,0,null,true);
                    d.Episodes.Clear();d.Rows.Children.Clear();d.Rows.IsHitTestVisible=true;
                }
                var candidate=recent??(!reset?d.Play.Tag as Item:null)??notes.FirstOrDefault(e=>!history||!e.Watched)??notes.FirstOrDefault();
                d.More=notes.Count>size;
                Button? restore=d.ReturnId=="next"?d.Play:null;
                foreach(var item in notes.Take(size))
                {
                    var row=Episode(d,item,d.Episodes.Count,item.Id==candidate?.Id);
                    d.Rows.Children.Add(row);
                    if(d.ReturnId==item.Id)restore=row;
                    d.Episodes.Add(item);
                }
                if(d.Episodes.Count==0)
                {
                    d.Play.Visibility=Visibility.Collapsed;
                    d.Rows.Children.Add(Label(L("Keine Folgen verfügbar.","No episodes available.")));
                    return;
                }
                Item next=recent??(!reset?d.Play.Tag as Item:null)??d.Episodes.FirstOrDefault(i=>!history||!i.Watched)??d.Episodes[0];
                d.Play.Tag=next;
                if(reset&&!preserve)Fade(d.Rows);
                int n=next.Details?.Episode??0;
                string prefix=history&&next.Watched?L("Erneut abspielen","Play again"):
                    history&&next.Position>0?L("Fortsetzen","Resume"):L("Abspielen","Play");
                SetName(d.Play,n>0?prefix+L($"  ·  Folge {n}",$"  ·  Episode {n}"):prefix);
                d.Play.Visibility=Visibility.Visible;
                d.Play.IsEnabled=true;
                if(preserve&&d.ReturnId!="")RestoreFocus(d,restore);
                else if(reset&&host.area=="shelf"&&View.IsLoaded&&d.Close.FocusState!=FocusState.Unfocused)
                    d.Play.Focus(FocusState.Programmatic);
            }
            catch(Exception e)when(Fault.Recoverable(e))
            {
                if(token.IsCancellationRequested||!Active||d!=detail)return;
                d.Rows.Children.Clear();
                d.Rows.IsHitTestVisible=true;
                d.Rows.Children.Add(Command(L("Erneut versuchen","Try again"),"retry",()=>_=ReadEpisodes(d,true)));
            }
            finally{if(!token.IsCancellationRequested)d.Reading=false;}
        }
    }
}
