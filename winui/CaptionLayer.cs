using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.IO.Compression;
using System.Runtime.InteropServices.WindowsRuntime;
namespace AETHER;

public sealed partial class MainWindow
{
    // One caption pair per surface. An opaque, clipped rectangle is necessary
    // where the video HWND would otherwise occlude the WinUI text layer.
    sealed class OverlayCue
    {
        public readonly Border Box=new(){IsHitTestVisible=false,Visibility=Visibility.Collapsed,
            HorizontalAlignment=HorizontalAlignment.Center,CornerRadius=new CornerRadius(5),
            Background=new SolidColorBrush(Windows.UI.Color.FromArgb(255,10,12,16))};
        readonly TextBlock text=new(){TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,
            MaxLines=5,FontWeight=Microsoft.UI.Text.FontWeights.SemiBold};
        string last="";
        (double Width,double Height,double Position,double Size,string Color) style;
        public void Update(string message,double width,double height,bool top,Settings cfg)
        {
            if(message.Length==0||height<32||width<80)
            {
                if(last.Length!=0){Box.Visibility=Visibility.Collapsed;last="";}
                return;
            }
            var next=(width,height,(double)cfg.SubPos,(double)cfg.SubSize,cfg.SubColor);
            if(last==message&&next==style&&Box.Visibility==Visibility.Visible)return;
            style=next;
            Box.VerticalAlignment=top?VerticalAlignment.Top:VerticalAlignment.Bottom;
            var gap=Math.Min(height*.25,Math.Max(Math.Min(96,height*.14),top?24:(100-cfg.SubPos)*height/100));
            Box.Margin=top?new(0,gap,0,0):new(0,0,0,gap);
            Box.MaxWidth=Math.Max(64,width*.9);
            Box.MaxHeight=Math.Max(24,height*.35);
            if(message[0]=='\u0001')
            {
                if(last!=message)
                {
                    Box.Visibility=Visibility.Collapsed;
                    try
                    {
                        var field=message[1..].Split(':',2);
                        var size=field[0].Split('x');int w=int.Parse(size[0]),h=int.Parse(size[1]);
                        if(w<1||h<1||w>4096||h>1080||w*h>1500000)return;
                        var image=new WriteableBitmap(w,h);
                        using(var compressed=new MemoryStream(Convert.FromBase64String(field[1])))
                        using(var raw=new ZLibStream(compressed,CompressionMode.Decompress))
                        {
                            var bytes=new byte[w*h*4];raw.ReadExactly(bytes);
                            using var output=image.PixelBuffer.AsStream();output.Write(bytes);
                        }
                        image.Invalidate();
                        Box.Child=new Image{Source=image,Stretch=Stretch.Uniform,MaxWidth=w,MaxHeight=h};
                        Box.Padding=new Thickness(0);
                    }
                    catch(Exception){return;}
                }
            }
            else
            {
                if(text.Text!=message)text.Text=message;
                if(Box.Child!=text){Box.Child=text;Box.Padding=new Thickness(10,3,10,4);}
                text.FontSize=Math.Clamp(cfg.SubSize*Math.Min(1,height/900),12,Math.Min(106,Math.Max(12,height*.11)));
                var color=cfg.SubColor switch
                {
                    "#FFDC64"=>Windows.UI.Color.FromArgb(255,255,220,100),
                    "#BCEAFF"=>Windows.UI.Color.FromArgb(255,188,234,255),
                    "#B2FFBB"=>Windows.UI.Color.FromArgb(255,178,255,187),
                    _=>Microsoft.UI.Colors.White
                };
                if(text.Foreground is not SolidColorBrush b||b.Color!=color)text.Foreground=new SolidColorBrush(color);
            }
            last=message;Box.Visibility=Visibility.Visible;
        }
    }
    readonly Dictionary<Grid,(OverlayCue A,OverlayCue B)> captionsByHost=[];
    void UpdateTextLayer(Grid grid,EngineSession? player)
    {
        string Line(string key)=>player is {SubtitlePending:false,End:null} p&&p.Get("sub-visibility")=="yes"?p.Get(key):"";
        var first=Line("aether-caption");var second=Line("aether-caption2");
        if(!captionsByHost.TryGetValue(grid,out var pair))
        {
            if(first.Length==0&&second.Length==0)return;
            pair=(new(),new());captionsByHost.Add(grid,pair);
            foreach(var box in new[]{pair.A.Box,pair.B.Box})
            {
                grid.Children.Add(box);
                box.SizeChanged+=(_,_)=>Clip();
                box.RegisterPropertyChangedCallback(UIElement.VisibilityProperty,(_,_)=>Clip());
            }
        }
        pair.A.Update(first,grid.ActualWidth,grid.ActualHeight,false,cfg);
        pair.B.Update(second,grid.ActualWidth,grid.ActualHeight,true,cfg);
    }
    bool textVisible;
    void RefreshTextLayers()
    {
        UpdateTextLayer(VideoSlot,Player);
        foreach(var tile in tiles)UpdateTextLayer(tile.Host,tile.Engine);
        if(captionsByHost.Count>0)
        {
            bool visible=false;
            foreach(var pair in captionsByHost.Values)
                if(pair.A.Box.Visibility==Visibility.Visible||pair.B.Box.Visibility==Visibility.Visible){visible=true;break;}
            if(visible!=textVisible){textVisible=visible;Clip();}
        }
    }
}
