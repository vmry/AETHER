using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Globalization;
using Windows.UI.ViewManagement;

namespace AETHER;

public sealed partial class MainWindow : Window
{
    // Do not retain elements from a detached workspace or a previous search.
    readonly GuidePosition guidePosition = new();
    sealed class GuidePosition
    {
        internal long Start;
        internal string Station = "", SourceChannel = "";
        internal long? EventStart;
        internal int Page;
        internal double Offset;
        internal bool LocateRequested;
    }

    void LocateProgramme(Item station, Show show)
    {
        if (closing || station.Source != show.Source || station.Epg != show.Channel) return;
        var local = Clock.Local(show.Start);
        guidePosition.Station = station.Id;
        guidePosition.EventStart = show.Start;
        guidePosition.Start = show.Start - (local.Minute % 30 * 60L + local.Second);
        guidePosition.LocateRequested = true;
        guidePosition.Offset = 0;
        guide = null;
        Area("guide");
    }

    FrameworkElement CreateGridGuide(string search, Item? currentChannel) =>
        new ProgrammeGrid(this, guidePosition, currentChannel).View;

    sealed class ProgrammeGrid
    {
        const int PageSize = 24;
        const long HalfHour = 1800, WindowSeconds = 4 * HalfHour;
        readonly MainWindow host;
        readonly GuidePosition saved;
        readonly Grid view = new() { RowSpacing = 10, Padding = new(12, 8, 12, 10) };
        readonly ScrollViewer scroll = new() { HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        readonly StackPanel rows = new() { Spacing = 3, VerticalAlignment = VerticalAlignment.Top };
        readonly Grid ruler = new();
        readonly Border needle = new() { Width = 2, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left, Opacity = .8 };
        readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(20) };
        readonly TextBlock date, range, status, filter;
        readonly Button category, sort;
        readonly Button previous, next;
        readonly Grid footer;
        readonly List<(Item Item, Show? Entry, Button Control)> cells = [];
        readonly Brush ink, quiet, surface, accent, backdrop, active;
        readonly CultureInfo culture;
        readonly int height;
        CancellationTokenSource? activeLoad;
        List<Item> stations = [];
        Dictionary<string, List<Show>> nowNext = [];
        HashSet<(string Station, long Start)> archive = [];
        Button? hovered;
        bool locate;
        long lastUpdate;
        double channelWidth = 210;
        bool restoring;
        internal FrameworkElement View => view;
        string T(string de, string en) => host.L(de, en);

        internal ProgrammeGrid(MainWindow owner, GuidePosition position, Item? channel)
        {
            host = owner;
            saved = position;
            height = Math.Clamp(host.cfg.RowHeight + 20, 66, 82);
            culture = CultureInfo.GetCultureInfo(host.German ? "de-DE" : "en-US");
            bool contrast = new AccessibilitySettings().HighContrast;
            var system = new UISettings();
            Brush Paint(uint rgb, UIElementType role) => new SolidColorBrush(contrast ? system.UIElementColor(role) :
                Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            backdrop = Paint(0x0C0D10, UIElementType.Window);
            surface = Paint(0x191B20, UIElementType.Window);
            active = Paint(0x242833, UIElementType.Window);
            ink = Paint(0xF4F4F6, UIElementType.WindowText);
            quiet = Paint(0xA9AFBC, UIElementType.WindowText);
            accent = Paint(0xFFCF54, UIElementType.Hotlight);
            view.Background = backdrop;

            string live = channel is { Kind: Kind.Live } ? channel.Id : "";
            if (saved.Start == 0) saved.Start = Anchor();
            locate = saved.LocateRequested || saved.SourceChannel != live || saved.Station.Length == 0;
            if (locate && !saved.LocateRequested)
            {
                saved.Station = live;
                saved.SourceChannel = live;
                saved.Page = 0;
                saved.EventStart = null;
                saved.Offset = 0;
            }
            saved.SourceChannel = live;
            saved.LocateRequested = false;

            date = Label("", ink, 17, true);
            range = Label("", quiet, 13);
            status = Label("", quiet, 15);
            status.HorizontalAlignment = HorizontalAlignment.Center;
            previous = Arrow("E70E", T("Vorherige Sender", "Previous channels"), "guide.pageUp", () => Page(-1));
            next = Arrow("E70D", T("Weitere Sender", "More channels"), "guide.pageDown", () => Page(1));
            var now = Action(Label(T("Jetzt", "Now"), accent, 14, true), T("Zur aktuellen Zeit", "Go to current time"), "guide.now",
                () => Move(Anchor()));
            now.Padding = new(13, 5, 13, 5);
            var toolbar = Columns(GridLength.Auto, Star(), GridLength.Auto);
            Put(toolbar, Stack(6, Arrow("E76B", T("Eine Stunde früher", "One hour earlier"), "guide.earlier", () => Move(saved.Start - 3600)),
                now, Arrow("E76C", T("Eine Stunde später", "One hour later"), "guide.later", () => Move(saved.Start + 3600))), 0);
            date.Margin = new(14, 0, 8, 0);
            Put(toolbar, date, 1);
            var listingsTitle=T("Programmdaten suchen","Find programme data");
            var listings=Action(Label(listingsTitle,ink,13,true),listingsTitle,"guide.listings",()=>host.OpenProgramData());
            Put(toolbar, Stack(8,listings,range,previous,next),2);

            var header = Split();
            header.Margin = new(0, 4, 0, 0);
            var controls = Columns(Star(), GridLength.Auto);
            controls.ColumnSpacing = 3;
            controls.Margin = new(0, 0, 5, 0);
            var contents = Columns(GridLength.Auto, Star());
            contents.ColumnSpacing = 8;
            filter = Label("", ink, 13, true);
            Put(contents, new FontIcon { Glyph = "\uE71C", FontSize = 12 }, 0);
            Put(contents, filter, 1);
            category = new Button { Content = contents, Padding = new(8, 4, 8, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetAutomationId(category, "guide.categories");
            category.Click += (_, _) => host.ShowStationGroups(category);
            sort = Arrow("E8CB", T("Sender sortieren", "Sort channels"), "guide.sort", () => _ = host.SortStations());
            Put(controls, category, 0);
            Put(controls, sort, 1);
            Put(header, controls, 0);
            Put(header, ruler, 1);
            var body = new Grid();
            scroll.Content = rows;
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.ViewChanged += (_, _) =>
            {
                if (!restoring && view.IsLoaded) saved.Offset = scroll.VerticalOffset;
                MarkNow();
            };
            rows.SizeChanged += (_, _) => MarkNow();
            scroll.SizeChanged += (_, _) => MarkNow();
            body.Children.Add(scroll);
            needle.Background = accent;
            body.Children.Add(needle);
            body.Children.Add(status);
            footer = Columns(Star(), Star());
            footer.Padding = new(12, 9, 12, 9);
            footer.ColumnSpacing = 20;
            footer.Background = surface;
            footer.CornerRadius = new(5);
            footer.Visibility = Visibility.Collapsed;

            foreach (var section in new FrameworkElement[] { toolbar, header, body, footer })
            {
                int row = view.RowDefinitions.Count;
                view.RowDefinitions.Add(new RowDefinition { Height = row == 2 ? Star() : GridLength.Auto });
                Grid.SetRow(section, row);
                view.Children.Add(section);
            }
            view.SizeChanged += (_, _) =>
            {
                channelWidth = Math.Clamp(view.ActualWidth * .19, 211, 320);
                range.Visibility = Visible(view.ActualWidth >= 760);
                header.ColumnDefinitions[0].Width = new(channelWidth);
                foreach (Grid row in rows.Children.OfType<Grid>()) row.ColumnDefinitions[0].Width = new(channelWidth);
                MarkNow();
            };
            ruler.SizeChanged += (_, _) => MarkNow();
            view.Loaded += (_, _) =>
            {
                host.StationSetChanged += FiltersChanged;
                timer.Start();
                locate = saved.Station.Length > 0;
                Reload(true);
            };
            view.Unloaded += (_, _) =>
            {
                host.StationSetChanged -= FiltersChanged;
                timer.Stop();
                activeLoad?.Cancel();
            };
            timer.Tick += (_, _) =>
            {
                MarkNow();
                if (activeLoad == null && Clock.Now / 60 != lastUpdate / 60) Reload(false);
            };
        }

        static long Anchor()
        {
            var now = DateTimeOffset.Now;
            return now.ToUnixTimeSeconds() - now.Minute % 30 * 60 - now.Second;
        }
        static GridLength Star(long weight = 1) => new(weight, GridUnitType.Star);
        static Grid Columns(params GridLength[] columns)
        {
            var grid = new Grid();
            foreach (var size in columns) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = size });
            return grid;
        }
        Grid Split() => Columns(new GridLength(channelWidth), Star());
        static void Put(Grid parent, FrameworkElement child, int column)
        {
            Grid.SetColumn(child, column);
            parent.Children.Add(child);
        }
        static StackPanel Stack(int spacing, params FrameworkElement[] children)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
            foreach (var child in children) panel.Children.Add(child);
            return panel;
        }
        static TextBlock Label(string text, Brush color, int size, bool bold = false) => new()
        {
            Text = text, Foreground = color, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };
        static Button Action(FrameworkElement content, string label, string id, Action click)
        {
            var button = new Button { Content = content, MinWidth = 0, CornerRadius = new(5), Padding = new(9, 5, 9, 5) };
            AutomationProperties.SetAutomationId(button, id);
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
            button.Click += (_, _) => click();
            return button;
        }
        Button Arrow(string glyph, string title, string id, Action click) =>
            Action(new FontIcon { Glyph = ((char)Convert.ToInt32(glyph, 16)).ToString(), FontSize = 13 }, title, id, click);

        void Page(int direction)
        {
            saved.Page = Math.Max(0, saved.Page + direction);
            saved.Offset = 0;
            saved.Station = "";
            saved.EventStart = null;
            Reload(true);
        }
        void Move(long start)
        {
            saved.Start = start;
            saved.EventStart = null;
            Reload(false);
        }
        void MarkNow()
        {
            double at = (Clock.Now - saved.Start) / (double)WindowSeconds;
            double content = rows.Children.Count * (height + rows.Spacing) - rows.Spacing;
            needle.Height = Math.Max(0, Math.Min(scroll.ViewportHeight, content - scroll.VerticalOffset));
            needle.Visibility = Visible(at is >= 0 and < 1 && needle.Height > 0);
            needle.Margin = new(Math.Max(0, channelWidth + Math.Clamp(at, 0, 1) * ruler.ActualWidth), 0, 0, 0);
        }

        sealed record Data(List<Item> Stations, int Total, int Page, Dictionary<string, List<Show>> Events,
            Dictionary<string, List<Show>> Current, HashSet<(string Station, long Start)> Archive);

        void FiltersChanged(bool orderChanged)
        {
            locate = true;
            if (orderChanged) saved.Offset = 0;
            Reload(false);
        }

        // Snapshot only the 24 channels in this page, directly from the UI's
        // ordered channel source. Favourites, filtering and tie breakers are
        // identical even while a category change is being saved.
        Data Read(long start, long now, int page, int total, List<Item> channels, CancellationToken token)
        {
            var db = host.db;
            token.ThrowIfCancellationRequested();
            var listings = db.SchedulePage(channels, start, start + WindowSeconds, -1, token);
            HashSet<(string, long)> replay = [];
            foreach (var station in channels)
            {
                token.ThrowIfCancellationRequested();
                if (host.studio || !listings[station.Id].Any(show => show.End <= now)) continue;
                try
                {
                    // Resolve once off the UI thread. Retain only availability,
                    // never attach playback URLs to controls or the page model.
                    var resolved = station with { Media = db.Resolve(station.Id) };
                    foreach (var show in listings[station.Id])
                        if (host.CanReplay(resolved, show)) replay.Add((station.Id, show.Start));
                }
                catch (Exception ex) when (Fault.Recoverable(ex)) { /* Listings still work without catch-up. */ }
            }
            return new(channels, total, page, listings, db.SchedulePage(channels, now, now + 86400, 2, token), replay);
        }

        async void Reload(bool focus)
        {
            activeLoad?.Cancel();
            using var request = new CancellationTokenSource();
            activeLoad = request;
            var token = request.Token;
            long start = saved.Start, now = Clock.Now;
            filter.Text = host.Constraint.Text;
            var caption = filter.Text;
            AutomationProperties.SetName(category, caption);
            ToolTipService.SetToolTip(category, caption);
            if (sort.Content is FontIcon order) order.Glyph = host.stationAlphabetical ? "\uE8D2" : "\uE8CB";
            var sortName = AutomationProperties.GetName(host.Sort);
            AutomationProperties.SetName(sort, sortName);
            ToolTipService.SetToolTip(sort, sortName);
            int total = host.stationRows.Count;
            int page = Math.Clamp(saved.Page, 0, Math.Max(0, (total - 1) / PageSize));
            if (locate && saved.Station.Length > 0)
            {
                var wanted = host.stationRows.FirstOrDefault(r => r.Station.Id == saved.Station);
                page = wanted == null ? 0 : host.stationRows.IndexOf(wanted) / PageSize;
            }
            List<Item> channels = [];
            for (int i = page * PageSize; i < Math.Min((page + 1) * PageSize, total); i++)
                channels.Add(host.stationRows[i].Station);
            previous.IsEnabled = next.IsEnabled = false;
            if (rows.Children.Count == 0) status.Text = T("Programm wird geladen …", "Loading guide…");
            try
            {
                var data = await Task.Run(() => Read(start, now, page, total, channels, token), token);
                if (token.IsCancellationRequested || !view.IsLoaded) return;
                var focused = FocusManager.GetFocusedElement(view.XamlRoot);
                bool wasCell = cells.Any(c => ReferenceEquals(c.Control, focused));
                locate = false;
                lastUpdate = now;
                saved.Page = data.Page;
                int first = saved.Page * PageSize;
                previous.IsEnabled = first > 0;
                next.IsEnabled = first + data.Stations.Count < data.Total;
                range.Text = data.Total == 0 ? "" : $"{first + 1}–{first + data.Stations.Count}  /  {data.Total}";
                stations = data.Stations;
                nowNext = data.Current;
                archive = data.Archive;
                restoring = true;
                BuildRows(start, now, data.Events);
                status.Text = stations.Count == 0 ? T("Keine passenden Sender", "No matching channels") : "";
                var chosen = cells.FirstOrDefault(c => c.Item.Id == saved.Station && c.Entry?.Start == saved.EventStart);
                chosen = chosen.Control != null ? chosen : cells.FirstOrDefault(c => c.Item.Id == saved.Station);
                if (chosen.Control == null) chosen = cells.FirstOrDefault();
                if (chosen.Control != null) Detail(chosen.Item, chosen.Entry);
                bool restoreFocus = !host.finding && (wasCell || focus && (saved.EventStart != null || focused is not (TextBox or AutoSuggestBox)));
                view.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (token.IsCancellationRequested || activeLoad != null || !view.IsLoaded) return;
                    scroll.ChangeView(null, saved.Offset, null, true);
                    restoring = false;
                    if (!host.finding && restoreFocus && chosen.Control != null && (saved.EventStart != null || FocusManager.GetFocusedElement(view.XamlRoot) is not TextBox))
                    {
                        chosen.Control.Focus(saved.EventStart != null ? FocusState.Keyboard : FocusState.Programmatic);
                        chosen.Control.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                    }
                });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception exception) when (Fault.Recoverable(exception))
            {
                if (!token.IsCancellationRequested) status.Text = Ui.Error(exception);
            }
            finally { if (activeLoad == request) activeLoad = null; }
        }

        void BuildRows(long start, long now, Dictionary<string, List<Show>> events)
        {
            var today = Clock.Local(start);
            date.Text = today.ToString(host.German ? "ddd, d. MMM" : "ddd, MMM d", culture);
            ruler.Children.Clear();
            ruler.ColumnDefinitions.Clear();
            for (int i = 0; i < 4; i++)
            {
                ruler.ColumnDefinitions.Add(new ColumnDefinition { Width = Star() });
                var tick = Label(Clock.Local(start + i * HalfHour).ToString("t", culture), quiet, 13, true);
                tick.Margin = new(8, 0, 0, 0);
                Put(ruler, tick, i);
            }
            cells.Clear();
            hovered = null;
            rows.Children.Clear();
            footer.Visibility = Visibility.Collapsed;
            foreach (var station in stations)
            {
                var row = Split();
                row.Height = height;
                rows.Children.Add(row);
                Put(row, Cell(station, null, now), 0);
                var strip = new Grid();
                Put(row, strip, 1);
                long cursor = start, end = start + WindowSeconds;
                foreach (var entry in events[station.Id])
                {
                    long left = Math.Max(cursor, entry.Start), right = Math.Min(end, entry.End);
                    if (right <= left) continue;
                    if (left > cursor) strip.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(left - cursor) });
                    int col = strip.ColumnDefinitions.Count;
                    strip.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(right - left) });
                    Put(strip, Cell(station, entry, now), col);
                    cursor = right;
                    if (cursor >= end) break;
                }
                if (cursor < end) strip.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(end - cursor) });
                if (strip.Children.Count == 0)
                {
                    string text=T("Programmdaten suchen","Find programme data");
                    var empty=Action(Label(text,quiet,14),text+" · "+station.Title,"guide.find."+rows.Children.Count,()=>host.OpenProgramData(station.Source,station.Id));
                    empty.HorizontalAlignment=HorizontalAlignment.Left;
                    empty.VerticalAlignment=VerticalAlignment.Center;
                    empty.Margin = new(12, 0, 0, 0);
                    Put(strip, empty, 0);
                }
            }
            MarkNow();
        }

        Button Cell(Item station, Show? show, long now)
        {
            bool current = show != null && show.Start <= now && now < show.End;
            bool playing = station.Id == host.playingStation;
            bool replay = show != null && archive.Contains((station.Id, show.Start));
            var text = new StackPanel { Spacing = 2 };
            var heading = Label(show == null ? station.Title : show.Name, ink, 15, true);
            var sub = Label(show == null ?
                (playing ? T("Wiedergabe", "Playing") : station.Category) :
                show.Times + (replay ? "  ·  Catch-up" : ""), current || show == null && playing ? accent : quiet, 12);
            text.Children.Add(heading);
            text.Children.Add(sub);
            string time = show == null ? "" : Clock.Local(show.Start).ToString(host.German ? "ddd, d. MMM" : "ddd, MMM d", culture) + "   " + show.Times;
            string phase = show == null ? "" : current ? T("Läuft gerade", "On now") :
                now < show.Start ? T("Später", "Upcoming") : T("Beendet", "Ended");
            string title = show == null ? T("Live ansehen", "Watch live") + " · " + station.Title + (station.Star ? T(" · Favorit", " · Favourite") : "") :
                $"{phase} · {time} · {station.Title} · {show.Name}";
            if (show == null && playing) title = T("Wiedergabe", "Playing") + " · " + title;
            if (replay) title += " · Catch-up";
            var button = Action(text, title, "guide." + (show == null ? "station." : "show.") + cells.Count, () =>
            {
                saved.Station = station.Id;
                saved.EventStart = show?.Start;
                if (show == null || current && show.Start <= Clock.Now && Clock.Now < show.End)
                    host.PlayItem(station);
                else if (current) Reload(false);
            });
            button.VerticalAlignment = VerticalAlignment.Stretch;
            button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new(10, 4, 8, 4);
            button.Margin = new(0, 0, 3, 0);
            button.BorderThickness = new(0);
            button.UseSystemFocusVisuals = true;
            button.FocusVisualPrimaryThickness = new(2);
            button.Background = current || show == null && playing ? active : surface;
            if (show == null)
            {
                var channel = Columns(GridLength.Auto, Star(), GridLength.Auto);
                channel.ColumnSpacing = 7;
                Put(channel, host.GuideStationBadge(station, quiet), 0);
                button.Content = channel;
                Put(channel, text, 1);
                if (playing || station.Star)
                {
                    var marks = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                    if (playing) marks.Children.Add(new FontIcon { Glyph = "\uE768", FontSize = 11, Foreground = accent });
                    if (station.Star) marks.Children.Add(new FontIcon { Glyph = "\uE735", FontSize = 12, Foreground = accent });
                    Put(channel, marks, 2);
                }
                button.RightTapped += (_, e) =>
                {
                    if (host.stationRows.FirstOrDefault(x => x.Station.Id == station.Id) is not { } target) return;
                    e.Handled = true;
                    host.StationMenu(button, target);
                };
                button.KeyDown += (_, e) =>
                {
                    if (e.Key != Windows.System.VirtualKey.D || !Down(Windows.System.VirtualKey.Control)) return;
                    if (host.stationRows.FirstOrDefault(x => x.Station.Id == station.Id) is not { } target) return;
                    e.Handled = true;
                    host.ChangeStationStar(target);
                };
            }
            if (show != null)
            {
                // Time columns stay proportional. The content adapts to the
                // true width, including partial events at either boundary.
                button.Padding = new(0);
                var summary = new Grid();
                button.Content = summary;
                sub.TextTrimming = TextTrimming.Clip;
                sub.IsTextTrimmedChanged += (_, _) => sub.Opacity = sub.IsTextTrimmed ? 0 : 1;
                text.Margin = new(10, 0, 7, 0);
                text.VerticalAlignment = VerticalAlignment.Center;
                summary.Children.Add(text);
                var hint = new Border { Background = current ? accent : quiet, CornerRadius = new(2),
                    Width = 4, Height = 14, Opacity = .8, HorizontalAlignment = HorizontalAlignment.Center };
                summary.Children.Add(hint);
                button.SizeChanged += (_, _) =>
                {
                    double width = button.ActualWidth;
                    text.Visibility = Visible(width >= 110);
                    sub.Visibility = Visible(width >= (replay ? 205 : host.German ? 123 : 176));
                    hint.Visibility = Visible(width is >= 6 and < 110);
                };
                button.PointerEntered += (_, _) =>
                {
                    hovered = button;
                    Detail(station, show);
                };
                button.PointerExited += (_, _) =>
                {
                    if (hovered != button || !view.IsLoaded) return;
                    hovered = null;
                    var prior = cells.FirstOrDefault(c => c.Item.Id == saved.Station && c.Entry?.Start == saved.EventStart);
                    if (prior.Control != null) Detail(prior.Item, prior.Entry);
                };
                var info = new StackPanel { MaxWidth = 390, Spacing = 8 };
                var titleText = Label(show.Name, ink, 19, true);
                titleText.TextWrapping = TextWrapping.Wrap;
                info.Children.Add(titleText);
                info.Children.Add(Label(phase + "   ·   " + time, current ? accent : quiet, 14));
                info.Children.Add(Label(station.Title, ink, 14, true));
                if (!string.IsNullOrWhiteSpace(show.Body))
                    info.Children.Add(new TextBlock { Text = show.Body, TextWrapping = TextWrapping.Wrap, MaxLines = 7, TextTrimming = TextTrimming.CharacterEllipsis });
                var details = new Flyout { Content = info };
                if (show.End > now)
                {
                    var plan = new Button { Content = T("Aufnahme planen", "Schedule recording") };
                    AutomationProperties.SetAutomationId(plan, "guide.plan");
                    plan.Click += (_, _) => { details.Hide(); host.PlanRecording(station, show); };
                    info.Children.Add(plan);
                    if (show.Start > now)
                    {
                        var remind = new Button { Content = T("An Sendung erinnern", "Remind me") };
                        AutomationProperties.SetAutomationId(remind, "guide.remind");
                        remind.Click += (_, _) => { details.Hide(); host.PlanRecording(station, show, true); };
                        info.Children.Add(remind);
                    }
                }
                if (replay)
                {
                    var watch = new Button { Content = T("Aus dem Archiv abspielen", "Watch catch-up"), Style = Application.Current.Resources["AccentButtonStyle"] as Style };
                    watch.Click += (_, _) => { details.Hide(); host.PlayArchive(station, show); };
                    info.Children.Add(watch);
                }
                if (current)
                {
                    // Enter/click tunes directly. The context menu retains
                    // access to programme information without interrupting TV.
                    button.ContextFlyout = details;
                    AutomationProperties.SetName(button, T("Jetzt ansehen", "Watch now") + " · " + title);
                    AutomationProperties.SetHelpText(button, T("Sendungsdetails per Kontextmenü", "Show details in the context menu"));
                }
                else button.Flyout = details;
            }
            button.GotFocus += (_, _) =>
            {
                // A filter refresh may restore focus to a just-detached cell.
                if(!button.IsLoaded||!view.IsLoaded||!cells.Any(c=>c.Control==button)||!nowNext.ContainsKey(station.Id))return;
                saved.Station = station.Id;
                saved.EventStart = show?.Start;
                Detail(station, show);
            };
            cells.Add((station, show, button));
            return button;
        }

        void Detail(Item station, Show? selected = null)
        {
            if(!nowNext.TryGetValue(station.Id,out var entries))return;
            footer.Children.Clear();
            if (selected != null)
            {
                var summary = new StackPanel { Spacing = 3 };
                var duration = Clock.Local(selected.Start).ToString("ddd, d MMM", culture) + "   " + selected.Times;
                var heading = Label(duration + "   /   " + station.Title, accent, 12, true);
                var body = Label(selected.Name, ink, 15, true);
                body.TextWrapping = TextWrapping.Wrap;
                body.MaxLines = 2;
                summary.Children.Add(heading);
                summary.Children.Add(body);
                if(selected.End>Clock.Now)
                {
                    var plan=Action(Label(T("Aufnahme planen","Schedule recording"),ink,13,true),
                        T("Aufnahme planen","Schedule recording"),"guide.plan.current",()=>{
                            foreach(var cell in cells.Where(c=>c.Item.Id==station.Id&&c.Entry?.Start==selected.Start))
                            {
                                cell.Control.Flyout?.Hide();
                                cell.Control.ContextFlyout?.Hide();
                            }
                            host.PlanRecording(station,selected);
                        });
                    plan.HorizontalAlignment=HorizontalAlignment.Right;
                    plan.VerticalAlignment=VerticalAlignment.Center;
                    Put(footer,plan,1);
                }
                else Grid.SetColumnSpan(summary, 2);
                Put(footer, summary, 0);
                footer.Visibility = Visibility.Visible;
                return;
            }
            long now = Clock.Now;

            void Add(int column, string title, Show? entry)
            {
                var details = new StackPanel { Spacing = 3 };
                details.Children.Add(Label(title + (entry == null ? "" : "   ·   " + entry.Times), column == 0 ? accent : quiet, 12, true));
                details.Children.Add(Label(entry?.Name ?? T("Keine Programmdaten", "No listings"), ink, 15, true));
                Put(footer, details, column);
            }
            Add(0, T("Jetzt", "Now") + "   /   " + station.Title, entries.FirstOrDefault(e => e.Start <= now && now < e.End));
            Add(1, T("Danach", "Next"), entries.FirstOrDefault(e => e.Start > now));
            footer.Visibility = Visibility.Visible;
        }
    }
}
