using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace AETHER;

public sealed partial class MainWindow
{
    // One small decoded image per recently realized channel. The row owns its
    // request, so scrolling never assigns a late image to a recycled container.
    readonly SemaphoreSlim logoSlots = new(3);
    readonly Dictionary<string, BitmapImage?> logos = [];
    readonly Queue<string> logoOrder = [];
    readonly Dictionary<FrameworkElement, CancellationTokenSource> loadingLogo = [];
    readonly HashSet<FrameworkElement> hoverStations = [];
    HashSet<string> stationLan = [];

    void UnbindStation(FrameworkElement row)
    {
        if (row.Tag is StationLine old) old.PropertyChanged -= StationDescriptionChanged;
        row.Tag = null;
        if (loadingLogo.Remove(row, out var request)) request.Cancel();
    }

    void StationDescriptionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not (nameof(StationLine.OnAir) or nameof(StationLine.Programme) or nameof(StationLine.Favorite))) return;
        foreach (var row in stationElements)
            if (ReferenceEquals(row.Tag, sender)) DescribeStation(row);
    }

    void DescribeStation(FrameworkElement row)
    {
        if (row.Tag is not StationLine line) return;
        bool playing = line.OnAir == Visibility.Visible, starred = line.Station.Star;
        var spoken = new List<string> { line.Number, line.Title };
        if (line.Programme != line.Title) spoken.Add(line.Programme);
        if (playing) spoken.Add(L("Läuft gerade", "Now playing"));
        if (starred) spoken.Add(L("Favorit", "Favourite"));
        string label = string.Join(", ", spoken);
        if (Channels.ContainerFromItem(line) is ListViewItem container)
        {
            AutomationProperties.SetName(container, label);
            AutomationProperties.SetHelpText(container, L("Eingabe zum Einschalten, Strg+D für Favoriten", "Enter to watch, Ctrl+D to change favourite"));
        }
        ToolTipService.SetToolTip(row, label);
        if (row.FindName("RowFavorite") is not Button button) return;
        button.Visibility = Visible(starred || hoverStations.Contains(row));
        if (button.Content is FontIcon icon)
        {
            icon.Glyph = starred ? "\uE735" : "\uE734";
            icon.Foreground = Application.Current.Resources[starred ? "Gold" : "Quiet"] as Brush;
        }
        Label(button, (starred ? L("Aus Favoriten entfernen", "Remove from favourites") :
            L("Zu Favoriten hinzufügen", "Add to favourites")) + " · " + line.Title);
    }

    void RowEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement row && hoverStations.Add(row)) DescribeStation(row);
    }
    void RowExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement row && hoverStations.Remove(row)) DescribeStation(row);
    }
    void RowFavoriteClicked(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: StationLine row }) ChangeStationStar(row);
    }

    void BindStation(FrameworkElement row)
    {
        UnbindStation(row);
        if (closing || row.FindName("StationLogo") is not Image logo ||
            row.FindName("StationNumber") is not TextBlock number ||
            row.FindName("StudioMark") is not Grid mark) return;
        logo.Source = null;
        number.Visibility = Visibility.Visible;
        mark.Children.Clear();
        if (row.DataContext is not StationLine line) return;
        row.Tag = line;
        line.PropertyChanged += StationDescriptionChanged;
        DescribeStation(row);
        PaintStationBadge(row, line.Station, logo, number, mark);
    }

    Viewbox GuideStationBadge(Item station, Brush quiet)
    {
        var root = new Grid { Width = 38, Height = 38 };
        var number = new TextBlock { Text = station.Number > 0 ? station.Number.ToString("00") : "–",
            Foreground = quiet, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var mark = new Grid();
        var logo = new Image { Stretch = Stretch.Uniform, Margin = new(3) };
        root.Children.Add(new Viewbox { Width = 34, Height = 24, StretchDirection = StretchDirection.DownOnly, Child = number });
        root.Children.Add(logo);
        root.Children.Add(mark);
        root.Loaded += (_, _) =>
        {
            UnbindStation(root);
            mark.Children.Clear();
            number.Visibility = Visibility.Visible;
            logo.Source = null;
            PaintStationBadge(root, station, logo, number, mark);
        };
        root.Unloaded += (_, _) => UnbindStation(root);
        return new Viewbox { Width = 33, Height = 33, Child = root, IsHitTestVisible = false };
    }

    async void PaintStationBadge(FrameworkElement row, Item station, Image logo, TextBlock number, Grid mark)
    {
        if (studio)
        {
            if (DrawStudioMark(mark, station.Number)) number.Visibility = Visibility.Collapsed;
            return;
        }
        if (!cfg.Artwork) return;
        bool allowLan = stationLan.Contains(station.Source);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        var token = request.Token;
        loadingLogo[row] = request;
        try
        {
            if (!logos.TryGetValue(station.Id, out var image))
            {
                await logoSlots.WaitAsync(token);
                try
                {
                    if (!logos.TryGetValue(station.Id, out image))
                    {
                        image = await LoadStationLogo(station, allowLan, token);
                        if (token.IsCancellationRequested) return;
                        if (logos.TryAdd(station.Id, image))
                        {
                            logoOrder.Enqueue(station.Id);
                            if (logoOrder.Count > 96) logos.Remove(logoOrder.Dequeue());
                        }
                    }
                }
                finally { logoSlots.Release(); }
            }
            if (image == null || token.IsCancellationRequested || closing || loadingLogo.GetValueOrDefault(row) != request) return;
            logo.Source = image;
            number.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (Fault.Recoverable(ex) || ex is System.Runtime.InteropServices.COMException)
        {
            // A missing, unsupported or unreachable logo always leaves the channel number.
        }
        finally
        {
            if (loadingLogo.GetValueOrDefault(row) == request) loadingLogo.Remove(row);
        }
    }

    async Task<BitmapImage?> LoadStationLogo(Item station, bool allowLan, CancellationToken token)
    {
        var bytes = await Task.Run(async () =>
        {
            string url = db.Resolve(station.Id).Art;
            if (string.IsNullOrWhiteSpace(url)) return null;
            Network.Url(url, allowLan);
            var policy = allowLan ? new Source { Id = station.Source, AllowLan = true } : null;
            return await network.Fetch(url, policy, token, 2048 * 1024, artwork: true).ConfigureAwait(false);
        }, token);
        if (bytes == null || token.IsCancellationRequested) return null;
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if (decoder.PixelWidth is 0 or > 4096 || decoder.PixelHeight is 0 or > 4096 ||
            (ulong)decoder.PixelWidth * decoder.PixelHeight > 8000000 || decoder.FrameCount > 1 || token.IsCancellationRequested) return null;
        stream.Seek(0);
        var result = new BitmapImage();
        if (decoder.PixelWidth >= decoder.PixelHeight) result.DecodePixelWidth = Math.Min(96, (int)decoder.PixelWidth);
        else result.DecodePixelHeight = Math.Min(96, (int)decoder.PixelHeight);
        await result.SetSourceAsync(stream);
        return result;
    }

    // Original, resolution-independent marks for the fictional sample stations.
    // No remote artwork is requested in offline mode.
    bool DrawStudioMark(Grid parent, int channel)
    {
        if (channel is < 1 or > 18) return false;
        Brush tint(uint rgb) => accessibility.HighContrast ? (Brush)Application.Current.Resources["Quiet"] :
            new SolidColorBrush(Windows.UI.Color.FromArgb(255,(byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));
        var ice=tint(0xE2F2FF);
        var sky=tint(0x82BCFA);
        var coral=tint(0xFF9479);
        var mint=tint(0x72D7BE);
        Canvas art = new() { Width=38, Height=38 };
        parent.Children.Add(art);
        void Disc(double x, double y, double radius, Brush color, bool ring=false)
        {
            var ellipse = new Ellipse { Width=2*radius, Height=2*radius };
            if (ring) { ellipse.Stroke=color; ellipse.StrokeThickness=2.3; }
            else ellipse.Fill=color;
            Canvas.SetLeft(ellipse, x-radius); Canvas.SetTop(ellipse, y-radius);
            art.Children.Add(ellipse);
        }
        void Shape(Brush color, params double[] points)
        {
            var p = new Polygon { Fill=color, Points = new Microsoft.UI.Xaml.Media.PointCollection() };
            for(int i=0;i<points.Length;i+=2)p.Points.Add(new(points[i],points[i+1]));
            art.Children.Add(p);
        }
        switch(channel)
        {
            case 1:
                Disc(19,19,10.5,ice,true); Disc(19,19,4.2,sky); Disc(27,12,3.8,mint); break;
            case 2:
                Shape(sky,5,28,17,8,29,28);
                Shape(ice,12,16,17,8,22,16,17,14);
                Shape(ice,18,28,26,15,34,28); break;
            case 3:
                Disc(24,13,5,coral); Shape(ice,7,23,17,8,17,23);
                Shape(mint,5,25,33,25,26,30,11,30); break;
            case 4:
                Shape(coral,5,29,17,9,24,9,12,29);
                Shape(ice,16,29,28,9,34,9,22,29); break;
            case 5:
                Shape(ice,10,8,28,8,28,13,15,13,15,16,27,16,27,30,10,30,10,25,22,25,22,21,10,21); break;
            case 6:
                Disc(19,19,11,sky,true); Shape(ice,4,18,34,18,34,20,4,20);
                Shape(ice,18,5,20,5,20,33,18,33); break;
            case 7:
                Disc(23,15,7,coral); Shape(ice,5,33,14,17,20,23); break;
            case 8:
                Disc(18,19,11,ice); Disc(23,15,10,tint(0x191B20)); Disc(26,12,2,sky); break;
            case 9:
                Shape(mint,7,14,12,8,12,23,7,29);
                Shape(ice,16,13,21,7,21,25,16,31);
                Shape(sky,25,17,30,11,30,24,25,30); break;
            case 10:
                Shape(coral,7,16,31,16,31,22,7,22); Shape(ice,16,7,22,7,22,31,16,31); break;
            case 11:
                Shape(ice,5,15,19,7,33,15); Shape(ice,7,27,31,27,31,30,7,30);
                for (int x=10;x<=26;x+=8) Shape(sky,x-2,17,x+2,17,x+2,25,x-2,25); break;
            case 12:
                Disc(15,19,9,sky,true); Disc(23,19,9,ice,true); break;
            case 13:
                Shape(ice,5,29,19,7,33,29); Shape(sky,13,25,19,15,25,25); break;
            case 14:
                Shape(ice,5,19,12,19,15,9,22,25,24,17,33,17,33,20,26,20,23,31,16,17,14,22,5,22); break;
            case 15:
                Shape(mint,7,21,30,8,22,28,12,30); Shape(ice,9,29,24,16,14,29); break;
            case 16:
                Shape(coral,7,7,23,19,7,31); Shape(ice,18,7,34,19,18,31); break;
            case 17:
                Shape(sky,6,9,32,9,32,15,6,15); Shape(ice,16,15,22,15,22,30,16,30); break;
            case 18:
                Shape(mint,5,10,12,10,19,23,26,10,33,10,19,32); break;
        }
        return true;
    }
}
