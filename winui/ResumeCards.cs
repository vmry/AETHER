using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace AETHER;

public sealed partial class MainWindow
{
    sealed partial class ShelfPage
    {
        string resumeTarget="";
        int resumeIndex=-1;
        readonly StackPanel emptyResume=new(){Spacing=15,Margin=new Thickness(10,25,10,0),
            HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Visibility=Visibility.Collapsed};

        void AddResumeEmpty()
        {
            emptyResume.Children.Add(Label(L("Noch nichts angefangen","Nothing in progress"),25,true));
            var hint=Label(L("Angefangene Filme und Folgen findest du hier wieder.",
                "Films and episodes you start will appear here."),16);
            hint.Foreground=Ink("Quiet");
            emptyResume.Children.Add(hint);
            Grid.SetRow(emptyResume,1);
            overview.Children.Add(emptyResume);
        }
        void ShowResumeEmpty()
        {
            ((TextBlock)emptyResume.Children[0]).Text=host.cfg.History?L("Noch nichts angefangen","Nothing in progress"):
                L("Verlauf ausgeschaltet","Watch history is off");
            ((TextBlock)emptyResume.Children[1]).Text=host.cfg.History?
                L("Angefangene Filme und Folgen findest du hier wieder.","Films and episodes you start will appear here."):
                L("Aktiviere den Verlauf in den Einstellungen, um hier weiterzuschauen.","Enable watch history in Settings to continue watching here.");
            tiles.Height=scroll.ActualHeight;
            if(emptyResume.Children.Count>2)emptyResume.Children.RemoveAt(2);
            int next=groups["films"].Count!=0?0:groups["series"].Count!=0?1:-1;
            var back=Command(next==0?L("Filme entdecken","Browse films"):next==1?L("Serien entdecken","Browse series"):
                L("Zum Live-TV","Go to live TV"),"discover",()=>
            {
                if(next<0){host.GoLive();return;}
                host.NavigateShelf(next==0?"films":"series");
                categories.Focus(FocusState.Programmatic);
            },"\uE72A",true);
            emptyResume.Children.Add(back);
            emptyResume.Visibility=Visibility.Visible;
        }

        void ContinueItem(Item item,int index,bool restart)
        {
            if(!Active||host.area!="shelf"||Section!="resume"||detail!=null)return;
            Remember();
            resumeTarget=item.Id;
            resumeIndex=index;
            if(!restart)host.PlayItem(item);
            else{host.CloseMosaic();host.Start(item,false,true);}
        }

        async Task RemoveItem(Item item,int index)
        {
            if(!Active||Section!="resume"||detail!=null)return;
            var previous=host.removedResumeItem;
            if(host.current?.Id==item.Id)host.removedResumeItem=host.current;
            try
            {
                await Task.Run(()=>host.db.RemoveBookmark(item.Id),lifetime.Token);
                if(!Active||Section!="resume"||detail!=null)return;
                Remember();
                Reset(item.Id,index);
            }
            catch(Exception e)when(Fault.Recoverable(e))
            {
                if(host.removedResumeItem?.Id==item.Id)host.removedResumeItem=previous;
                Error(e);
            }
        }

        static double ResumeHeight(double width,int total)
        {
            if(total==1)return Math.Max(430,Math.Min(646,Math.Round(width*.36)));
            if(width<460)return 358;
            return width>=960?418:width>=770?336:286;
        }

        sealed class ResumeCard
        {
            readonly ShelfPage owner;
            readonly TileView tile;
            readonly int index;
            readonly bool single;
            readonly Grid layout=new(){VerticalAlignment=VerticalAlignment.Top};
            readonly StackPanel identity=new(){Spacing=8,HorizontalAlignment=HorizontalAlignment.Left};
            readonly StackPanel controls=new(){Spacing=15,HorizontalAlignment=HorizontalAlignment.Stretch};
            readonly StackPanel actions=new(){Spacing=10,Orientation=Orientation.Horizontal};
            readonly Button open,restart,remove,more;
            readonly MenuFlyoutItem rewind;
            readonly TextBlock context=Label("",14,true,2);
            readonly TextBlock title=Label("",20,true,3);
            readonly TextBlock description=Label("",16,false,3);
            readonly TextBlock elapsed=Label("",14,true);
            readonly TextBlock left=Label("",14);
            readonly ProgressBar bar=new(){Height=5,Maximum=1,Foreground=Ink("Gold")};
            readonly Grid times=new(){ColumnSpacing=12,RowSpacing=4};
            internal readonly Grid Surface=new(){CornerRadius=new CornerRadius(12)};
            internal readonly Button Continue;
            string parent="";
            double lastWidth=-1,lastHeight=-1;
            Border? scene;
            double previousRoom;
            string L(string de,string en)=>owner.L(de,en);
            public ResumeCard(ShelfPage owner,TileView tile,Item item,int index,CancellationToken token)
            {
                this.owner=owner;this.tile=tile;this.index=index;single=owner.count==1;
                Surface.Background=Ink("Surface");
                if(single&&!owner.host.accessibility.HighContrast)Atmosphere();
                Surface.Children.Add(layout);
                layout.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
                layout.ColumnDefinitions.Add(new ColumnDefinition());
                layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                open=Identify(new Button{Content=tile.Cover,Padding=new Thickness(0),
                    HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,
                    Background=new SolidColorBrush(Colors.Transparent),BorderThickness=new Thickness(0),
                    CornerRadius=new CornerRadius(8)},"open."+index,item.Title);
                owner.host.Hover19(open);
                open.Click+=(_,_)=>owner.Open(tile.Data,tile,index);
                ToolTipService.SetToolTip(open,L("Details anzeigen","Show details"));
                open.PreviewKeyDown+=(_,e)=>owner.Arrow(index,e);
                layout.Children.Add(open);
                context.Foreground=Ink("Gold");
                identity.Children.Add(context);
                title.TextTrimming=single?TextTrimming.None:TextTrimming.CharacterEllipsis;
                title.MaxLines=single?0:3;
                ToolTipService.SetToolTip(title,item.Title);
                if(single)AutomationProperties.SetHeadingLevel(title,AutomationHeadingLevel.Level1);
                identity.Children.Add(title);
                description.Foreground=Ink("Quiet");
                identity.Children.Add(description);
                Grid.SetColumn(identity,1);
                layout.Children.Add(identity);

                times.ColumnDefinitions.Add(new ColumnDefinition());
                times.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
                times.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                times.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                times.Children.Add(elapsed);
                left.Foreground=Ink("Quiet");
                times.Children.Add(left);
                var timeline=new StackPanel{Spacing=7};
                timeline.Children.Add(bar);
                timeline.Children.Add(times);
                controls.Children.Add(timeline);

                string start=L("Fortsetzen","Resume");
                string again=L("Von vorne","Start over");
                string forget=L("Aus Weiterschauen entfernen","Remove from Continue watching");
                Continue=Command(start,"continue."+index,()=>owner.ContinueItem(tile.Data,index,false),"\uE768",single);
                owner.host.Hover19(Continue);
                Continue.PreviewKeyDown+=(_,e)=>owner.Arrow(index,e);
                Continue.MinHeight=single?46:37;
                AutomationProperties.SetName(Continue,start+" · "+item.Title);
                restart=Command(again,"restart."+index,()=>owner.ContinueItem(tile.Data,index,true),"\uE72C");
                remove=Command(forget,"remove."+index,()=>_=owner.RemoveItem(tile.Data,index),"\uE711");
                remove.Style=(Style)Application.Current.Resources["SubtleButtonStyle"];
                restart.MinHeight=remove.MinHeight=Continue.MinHeight;
                more=Identify(new Button{Content=new FontIcon{Glyph="\uE712",FontSize=17},
                    MinHeight=Continue.MinHeight,MinWidth=42},"more."+index,L("Weitere Aktionen","More actions"));
                var menu=new MenuFlyout();
                rewind=Identify(new MenuFlyoutItem{Text=again},"moreRestart."+index,again);
                rewind.Click+=(_,_)=>owner.ContinueItem(tile.Data,index,true);
                var forgetItem=Identify(new MenuFlyoutItem{Text=forget},"moreRemove."+index,forget);
                forgetItem.Click+=(_,_)=>_=owner.RemoveItem(tile.Data,index);
                menu.Items.Add(rewind);menu.Items.Add(forgetItem);more.Flyout=menu;
                ToolTipService.SetToolTip(more,L("Weitere Aktionen","More actions"));
                foreach(var button in new[]{Continue,restart,remove,more})actions.Children.Add(button);
                controls.Children.Add(actions);
                Grid.SetRow(controls,1);Grid.SetColumn(controls,1);
                layout.Children.Add(controls);
                if(single)Surface.SizeChanged+=(_,_)=>{if(!token.IsCancellationRequested)owner.SetExtent();};
                Update(item);
                if(item.Kind==Kind.Episode&&item.Parent.Length>0)_=ShowParent(item.Parent,token);
            }

            void Atmosphere()
            {
                // A single shared decoded poster supplies the background, without a
                // second download. Paint the brush separately from layout so its
                // intrinsic pixel size can never move the controls out of view.
                var wash=new ImageBrush{Stretch=Stretch.UniformToFill,AlignmentY=AlignmentY.Center};
                var scenery=scene=new Border{Background=wash,Opacity=.62,IsHitTestVisible=false};
                Surface.Children.Add(scenery);
                tile.Art.Tag=wash;
                var shade=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,0)};
                foreach(var (position,alpha) in new (double,byte)[]{(0,236),(.40,231),(.67,186),(.94,60),(1,78)})
                    shade.GradientStops.Add(new GradientStop{Offset=position,Color=ColorHelper.FromArgb(alpha,15,17,23)});
                var fade=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(0,1)};
                foreach(var (position,alpha) in new (double,byte)[]{(0,20),(.56,0),(.82,122),(1,255)})
                    fade.GradientStops.Add(new GradientStop{Offset=position,Color=ColorHelper.FromArgb(alpha,12,13,16)});
                Surface.Children.Add(new Border{Background=shade,IsHitTestVisible=false});
                Surface.Children.Add(new Border{Background=fade,IsHitTestVisible=false});
            }

            async Task ShowParent(string id,CancellationToken token)
            {
                try
                {
                    var series=await Task.Run(()=>owner.host.db.Find(id),token);
                    if(token.IsCancellationRequested||series==null)return;
                    parent=series.Title;
                    Update(tile.Data);
                }
                catch(Exception e)when(Fault.Recoverable(e)){/* The episode's original title remains accessible. */}
            }

            internal void Update(Item item)
            {
                var info=item.Details;
                bool episode=item.Kind==Kind.Episode;
                string season=info?.Season>0?L($"Staffel {info.Season}",$"Season {info.Season}"):"";
                string number=info?.Episode>0?L($"Folge {info.Episode}",$"Episode {info.Episode}"):"";
                string[] tags=episode?[parent.Length>0?parent:L("Serie","Series"),season,number]:
                    [L("Film","Film"),info?.Year??"",info?.Genre??""];
                context.Text=string.Join("   ·   ",tags.Where(v=>!string.IsNullOrWhiteSpace(v)));
                title.Text=episode&&parent.Length>0?NameForEpisode(parent,item):item.Title;
                description.Text=info?.Description?.Trim()??"";
                bool duration=double.IsFinite(item.Length)&&item.Length>0;
                elapsed.Text=Stamp(item.Position)+(duration?"   /   "+Stamp(item.Length):"");
                double seconds=Math.Max(0,item.Length-item.Position);
                string remaining=seconds>0?Stamp(seconds):"0:00";
                left.Text=duration?L("Noch "+remaining,remaining+" left"):"";
                left.Visibility=Visible(duration);
                bar.Visibility=Visible(duration);
                bar.Value=duration?Math.Clamp(item.Position/item.Length,0,1):0;
                AutomationProperties.SetName(bar,L("Wiedergabefortschritt","Playback progress"));
                AutomationProperties.SetHelpText(Continue,context.Text+" · "+elapsed.Text+" · "+left.Text);
            }

            internal void Place(double width,double height)
            {
                if(lastWidth==width&&lastHeight==height&&previousRoom==owner.scroll.ActualHeight)return;
                previousRoom=owner.scroll.ActualHeight;
                lastWidth=width;lastHeight=height;
                double available=Math.Max(100,width-14);
                bool tight=single&&previousRoom<388;
                bool small=available<560;
                if(scene!=null)scene.Opacity=available>=1900?.64:.20;
                bool large=available>=940;
                double mask=single?Math.Clamp(Math.Round(available*.035),15,68):large?28:17;
                double poster=single?Math.Clamp(Math.Floor(available*.24),74,Math.Clamp((previousRoom-100)*.53,180,460)):
                    large?224:available>=756?174:Math.Clamp(Math.Floor(available*.248),72,148);
                if(tight){mask=14;poster=Math.Min(110,poster);}
                double gap=single?Math.Clamp(Math.Round(available*.032),14,64):large?30:16;
                double text=Math.Max(110,available-poster-gap-2*mask);
                double room=small?available-2*mask:text;
                bool stackButtons=room<228;

                Surface.Width=available;
                if(single)
                {
                    Surface.MinHeight=Math.Max(0,previousRoom-8);
                    layout.VerticalAlignment=VerticalAlignment.Center;
                }
                Surface.Height=single?double.NaN:height-16;
                layout.Margin=new Thickness(mask,single?Math.Min(mask,46):mask,mask,mask);
                layout.ColumnSpacing=gap;
                layout.RowSpacing=tight?10:single?26:14;
                tile.Cover.Width=poster;tile.Cover.Height=Math.Round(poster*1.50);
                Grid.SetRowSpan(open,small?1:2);
                Grid.SetColumn(controls,small?0:1);
                Grid.SetColumnSpan(controls,small?2:1);
                identity.MaxWidth=single?1120:700;
                controls.MaxWidth=single?1000:680;
                controls.HorizontalAlignment=HorizontalAlignment.Left;
                controls.Width=Math.Max(100,Math.Min(room,controls.MaxWidth));
                identity.Margin=new Thickness(0,single&&large?14:0,0,0);
                identity.Spacing=single&&large?15:7;
                context.FontSize=single&&large?17:14;
                title.FontSize=tight?19:single?Math.Clamp(Math.Round(text*.049),22,available>2380?60:49):large?29:available>=756?23:20;
                title.LineHeight=Math.Ceiling(title.FontSize*1.22);
                title.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
                description.Visibility=Visible(single&&!tight&&text>=540&&description.Text.Length>0);
                description.HorizontalAlignment=HorizontalAlignment.Left;
                description.MaxWidth=790;
                description.FontSize=text>=760?18:16;
                description.LineHeight=Math.Ceiling(description.FontSize*1.45);
                elapsed.FontSize=left.FontSize=single&&large?16:14;
                Grid.SetColumn(left,room<288?0:1);
                Grid.SetRow(left,room<288?1:0);
                controls.Spacing=tight?7:single?20:13;
                bool inline=room>=650;
                actions.Orientation=stackButtons?Orientation.Vertical:Orientation.Horizontal;
                actions.Spacing=single?11:8;
                restart.Visibility=Visible(room>=370);
                rewind.Visibility=Visible(room<370);
                remove.Visibility=Visible(inline);
                more.Visibility=Visible(!inline);
                Continue.Padding=single&&!stackButtons?new Thickness(22,9,22,9):new Thickness(12,6,12,6);
                if(!single&&owner.count<4)Continue.Style=(Style)Application.Current.Resources["AccentButtonStyle"];
            }
        }
    }
}
