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
        readonly SemaphoreSlim thumbnails = new(4);
        readonly Lazy<Task<HashSet<string>>> localSources;
        readonly Dictionary<string,(BitmapImage Image, long Tick)> cache = [];
        long usage;

        static string Stamp(double seconds)
        {
            if(!double.IsFinite(seconds)||seconds<=0)return "";
            long t=(long)Math.Clamp(seconds,0,31536000);
            return t>=3600?$"{t/3600}:{t/60%60:D2}:{t%60:D2}":$"{t/60}:{t%60:D2}";
        }
        string TimeLabel(Item item)
        {
            if(item.Length>0)return Stamp(item.Length);
            return item.Details?.Runtime?.Trim()??"";
        }
        string State(Item item)
        {
            if(!host.cfg.History)return "";
            if(item.Watched)return L("Gesehen","Watched");
            if(item.Position<=0)return "";
            if(item.Length<=0)return L("Ab ","At ")+Stamp(item.Position);
            return Stamp(item.Position)+" / "+Stamp(item.Length);
        }
        string Metadata(Item item)
        {
            var info=item.Details;
            bool includesDuration=host.cfg.History&&!item.Watched&&item.Position>0&&item.Length>0;
            string[] parts=[info?.Year??"",info?.Genre??"",item.Kind==Kind.Series||includesDuration?"":TimeLabel(item)];
            return string.Join("   ·   ",parts.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase));
        }
        static void SetArt(Grid poster,Image cover,BitmapImage image)
        {
            double ratio=image.PixelWidth/(double)Math.Max(1,image.PixelHeight);
            cover.Stretch=ratio is >.56 and <.82?Stretch.UniformToFill:Stretch.Uniform;
            cover.Source=image;
            if(cover.Tag is ImageBrush wash)wash.ImageSource=image;
            poster.Children[0].Visibility=Visibility.Collapsed;
            poster.Children[1].Visibility=Visibility.Collapsed;
        }
        Grid Poster(Item item,out Image image,out ProgressBar bar)
        {
            var poster=new Grid{CornerRadius=new CornerRadius(7)};
            var background=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,1)};
            var tone=(item.Id.FirstOrDefault()%4) switch
            {
                0=>ColorHelper.FromArgb(255,66,74,97),1=>ColorHelper.FromArgb(255,91,61,72),
                2=>ColorHelper.FromArgb(255,51,74,73),_=>ColorHelper.FromArgb(255,77,67,55)
            };
            background.GradientStops.Add(new GradientStop{Color=tone});
            background.GradientStops.Add(new GradientStop{Color=ColorHelper.FromArgb(255,21,24,30),Offset=1});
            poster.Background=host.accessibility.HighContrast?Ink("Surface"):background;
            string initial=item.Title.Length==0?"":StringInfo.GetNextTextElement(item.Title).ToUpperInvariant();
            var letter=Label(initial,72);
            letter.FontFamily=new FontFamily("Georgia");letter.Opacity=.70;
            poster.Children.Add(new Viewbox{Margin=new Thickness(27),MaxWidth=135,Stretch=Stretch.Uniform,Child=letter});
            poster.Children.Add(new FontIcon{Glyph=item.Kind==Kind.Film?"\uE8B2":"\uE7F4",FontSize=16,Margin=new Thickness(14),
                HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Opacity=.8});
            image=new Image{Stretch=Stretch.UniformToFill};
            poster.Children.Add(image);
            bar=new ProgressBar{Maximum=1,Height=4,VerticalAlignment=VerticalAlignment.Bottom,Foreground=Ink("Gold")};
            SetBar(bar,item);
            poster.Children.Add(bar);
            return poster;
        }
        void SetBar(ProgressBar bar,Item item)
        {
            bool show=host.cfg.History&&item.Position>0&&item.Length>0&&!item.Watched;
            bar.Visibility=Visible(show);
            bar.Value=show?Math.Clamp(item.Position/item.Length,0,1):0;
            AutomationProperties.SetName(bar,L("Wiedergabefortschritt","Playback progress"));
        }
        sealed class TileView
        {
            readonly ShelfPage owner;
            internal readonly Button Button;
            internal readonly Grid Cover;
            internal readonly Image Art;
            readonly TextBlock? metadata;
            readonly ResumeCard? resume;
            internal FrameworkElement Element=>resume?.Surface??(FrameworkElement)Button;
            readonly ProgressBar progress;
            readonly CancellationTokenSource recycled;
            internal Item Data { get; private set; }
            internal TileView(ShelfPage owner,Item item,int index)
            {
                this.owner=owner;Data=item;
                recycled=CancellationTokenSource.CreateLinkedTokenSource(owner.lifetime.Token);
                Cover=owner.Poster(item,out Art,out progress);
                if(owner.Section=="resume")
                {
                    progress.Visibility=Visibility.Collapsed;
                    resume=new ResumeCard(owner,this,item,index,recycled.Token);
                    Button=resume.Continue;
                    if(owner.host.cfg.Artwork)_=owner.Art(item,Cover,Art,recycled.Token);
                    return;
                }
                var panel=new StackPanel{Spacing=5};
                panel.Children.Add(Cover);
                var title=Label(item.Title,16,true,2);title.Margin=new Thickness(0,3,0,0);
                panel.Children.Add(title);
                metadata=Label("",13,false,1);metadata.Foreground=Ink("Quiet");
                panel.Children.Add(metadata);
                Button=Identify(new Button{Content=panel,Padding=new Thickness(6),BorderThickness=new Thickness(1),
                    CornerRadius=new CornerRadius(10),HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    VerticalContentAlignment=VerticalAlignment.Top,Background=new SolidColorBrush(Colors.Transparent),
                    BorderBrush=new SolidColorBrush(Colors.Transparent)},"open."+index,item.Title);
                owner.host.Hover19(Button);
                Button.Click+=(_,_)=>owner.Open(Data,this,index);
                Button.PreviewKeyDown+=(_,e)=>owner.Arrow(index,e);
                ToolTipService.SetToolTip(Button,item.Title);
                Refresh(item);
                if(owner.host.cfg.Artwork)_=owner.Art(item,Cover,Art,recycled.Token);
            }
            internal void Refresh(Item item)
            {
                Data=item;
                if(resume!=null){resume.Update(item);return;}
                owner.SetBar(progress,item);
                string text=owner.State(item);
                metadata!.Text=text!=""?text:owner.Metadata(item);
                metadata.Visibility=Visible(metadata.Text.Length>0);
                AutomationProperties.SetHelpText(Button,metadata.Text);
            }
            internal void Place(int index,int columns,double width,double height)
            {
                if(resume!=null)resume.Place(width,height);
                else{Button.Width=width;Button.Height=height-6;Cover.Height=height-91;}
                Canvas.SetLeft(Element,(index%columns)*width);
                Canvas.SetTop(Element,(index/columns)*height);
            }
            internal void Release(){recycled.Cancel();recycled.Dispose();}
        }

        // Decode at display scale. Neither the provider nor a cancelled tile can grow
        // this cache without bound. BitmapImage instances remain on the UI thread.
        async Task Art(Item item,Grid poster,Image target,CancellationToken token)
        {
            if(!host.cfg.Artwork||token.IsCancellationRequested)return;
            if(cache.TryGetValue(item.Id,out var hit))
            {
                cache[item.Id]=(hit.Image,++usage);
                SetArt(poster,target,hit.Image);
                return;
            }
            try
            {
                await thumbnails.WaitAsync(token);
                try
                {
                    var bytes=await Task.Run(async ()=>
                    {
                        if(host.studio)
                        {
                            int index=Studio.ArtFor(item);
                            if(index<0)return null;
                            string file=Path.Combine(AppContext.BaseDirectory,"Studio",$"poster-{index}.png");
                            if(!File.Exists(file)||new FileInfo(file).Length>4*1024*1024)return null;
                            return await File.ReadAllBytesAsync(file,token).ConfigureAwait(false);
                        }
                        string url=host.db.Resolve(item.Id).Art;
                        if(url==""&&item.Kind==Kind.Episode&&item.Parent!="")url=host.db.Resolve(item.Parent).Art;
                        if(url=="")return null;
                        var trusted=await localSources.Value.ConfigureAwait(false);
                        var provider=trusted.Contains(item.Source)?new Source{Id=item.Source,AllowLan=true}:null;
                        Network.Url(url,provider!=null);
                        return await host.network.Fetch(url,provider,token,4*1024*1024,artwork:true).ConfigureAwait(false);
                    },token);
                    if(bytes==null||token.IsCancellationRequested)return;
                    using var stream=new InMemoryRandomAccessStream();
                    using(var writer=new DataWriter(stream))
                    {
                        writer.WriteBytes(bytes);
                        await writer.StoreAsync();
                        writer.DetachStream();
                    }
                    stream.Seek(0);
                    var decoder=await BitmapDecoder.CreateAsync(stream);
                    if(decoder.PixelWidth is 0 or >8192||decoder.PixelHeight is 0 or >8192||
                        (ulong)decoder.PixelWidth*decoder.PixelHeight>24000000||token.IsCancellationRequested)return;
                    stream.Seek(0);
                    var image=new BitmapImage();
                    if(decoder.PixelHeight>decoder.PixelWidth)image.DecodePixelHeight=Math.Min(620,(int)decoder.PixelHeight);
                    else image.DecodePixelWidth=Math.Min(480,(int)decoder.PixelWidth);
                    await image.SetSourceAsync(stream);
                    if(token.IsCancellationRequested)return;
                    cache[item.Id]=(image,++usage);
                    if(cache.Count>40)cache.Remove(cache.MinBy(pair=>pair.Value.Tick).Key);
                    SetArt(poster,target,image);
                }
                finally{thumbnails.Release();}
            }
            catch(Exception e)when(Fault.Recoverable(e)){ /* Keep the native fallback. */ }
        }
    }
}
