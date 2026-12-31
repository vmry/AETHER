using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Windows.System;
using Windows.UI.Core;

namespace AETHER;

// Keep the native ListView virtualizing. Only realized rows request programme data.
// Favourite changes update one binding without replacing the list, moving focus or reordering.
[Microsoft.UI.Xaml.Data.Bindable]
public sealed class StationLine : INotifyPropertyChanged
{
    internal Item Station { get; private set; }
    public string Number { get; }
    public string Title => Station.Title;
    public string Programme { get; private set; }
    public Visibility OnAir { get; private set; } = Visibility.Collapsed;
    public Visibility Favorite => Station.Star ? Visibility.Visible : Visibility.Collapsed;
    public event PropertyChangedEventHandler? PropertyChanged;
    internal StationLine(Item item, int index, string fallback)
    {
        Station = item;
        Number = (item.Number > 0 ? item.Number : index + 1).ToString("00");
        Programme = item.Category.Length == 0 ? fallback : item.Category;
    }
    void Notify(string name) => PropertyChanged?.Invoke(this, new(name));
    internal void Update(Show? show, string empty)
    {
        string name = show?.Name ?? (Station.Category.Length == 0 ? empty : Station.Category);
        if (Programme == name) return;
        Programme = name;
        Notify(nameof(Programme));
    }
    internal void Playing(bool value)
    {
        var next = value ? Visibility.Visible : Visibility.Collapsed;
        if (next == OnAir) return;
        OnAir = next;
        Notify(nameof(OnAir));
    }
    internal void SetStar(string favorite)
    {
        Station = Station with { Favorites = favorite };
        Notify(nameof(Favorite));
    }
    public override string ToString() => Title;
}

public sealed partial class MainWindow : Window
{
    ObservableCollection<StationLine> stationRows = [];
    readonly HashSet<FrameworkElement> stationElements = [];
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement,object> stationMotion = new();
    readonly HashSet<string> stationEdits = [];
    readonly DispatcherTimer stationClock = new() { Interval = TimeSpan.FromSeconds(20) };
    List<Section> stationSections = [];
    CancellationTokenSource? stationLoad;
    bool stationStarsOnly { get=>groups.FavoritesOnly.Contains("live"); set{if(value)groups.FavoritesOnly.Add("live");else groups.FavoritesOnly.Remove("live");} }
    bool stationAlphabetical, stationEpgBusy, stationEpgPending;
    bool stationFocusAfterLoad;
    int stationPendingStep, stationFocusVersion;

    event Action<bool>? StationSetChanged;
    string? playingStation;
    StationLine? markedStation;
    void MarkPlayingStation() => MarkPlayingStation(SelectedChannel is { Kind: Kind.Live } channel ? channel.Id : null);
    void MarkPlayingStation(string? id)
    {
        if (playingStation == id && markedStation != null) return;
        markedStation?.Playing(false);
        playingStation = id;
        markedStation = id == null ? null : stationRows.FirstOrDefault(row => row.Station.Id == id);
        markedStation?.Playing(true);
    }

    Query StationQuery(string text, int limit) => groups.Filter(new Query("live",
        text.Trim(), Sort: stationAlphabetical ? 1 : 0, Limit: limit));

    // Global search owns only its results. It must not replace the list, move
    // the selected item, or send a command to the active media session.
    // The Guide search takes a snapshot once per term so sorting and the
    // relative 'now' boundary remain stable while loading more rows.
    Item[] ProgrammeStations() => stationRows.Select(row => row.Station).ToArray();

    async Task SortStations()
    {
        stationAlphabetical = !stationAlphabetical;
        await RefreshStations("");
    }

    void WireStations()
    {
        ClearStationFilter.Content = L("Filter zurücksetzen", "Reset filters");
        ClearStationFilter.Click += async (_, _) =>
        {
            groups.Current("live").Clear();
            stationStarsOnly = false;
            await SaveStationGroups();
            if (!closing) RevealStation(true);
        };
        ChannelsLabel.Text = L("Sender", "Channels");
        AutomationProperties.SetName(Channels, ChannelsLabel.Text);
        AutomationProperties.SetAutomationId(Sort, "stations.sort");
        Channels.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is StationLine row) PlayItem(row.Station);
        };
        Channels.PreviewKeyDown += (_, e) =>
        {
            if (stationRows.Count == 0) return;
            int at = Channels.SelectedIndex;
            switch (e.Key)
            {
                case VirtualKey.Down: SelectStation(Math.Min(at + 1, stationRows.Count - 1), true); break;
                case VirtualKey.Up: SelectStation(Math.Max(at - 1, 0), true); break;
                case VirtualKey.Home: SelectStation(0, true); break;
                case VirtualKey.End: SelectStation(stationRows.Count - 1, true); break;
                case VirtualKey.Enter when at >= 0:
                    if (!e.KeyStatus.WasKeyDown) PlayItem(stationRows[at].Station);
                    break;
                case VirtualKey.Application:
                case VirtualKey.F10 when InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down):
                    if (at >= 0 && Channels.ContainerFromIndex(at) is FrameworkElement anchor)
                        StationMenu(anchor, stationRows[at]);
                    break;
                default: return;
            }
            e.Handled = true;
        };
        Sort.Click += async (_, _) => await SortStations();
        Categories.Click += (_, _) => ShowStationGroups(Categories);
        stationClock.Tick += (_, _) => UpdateStationShows();
        Closed += (_, _) => { stationClock.Stop(); stationLoad?.Cancel(); };
        StationLabels();
    }

    void StationLabels()
    {
        Count.Text = stationRows.Count == 0 ? L("Keine Treffer", "No matches") : stationRows.Count.ToString("N0");
        StationEmptyState();
        Constraint.Text = CategoryCaption("live",stationSections);
        AutomationProperties.SetName(Categories, Constraint.Text);
        ToolTipService.SetToolTip(Categories, Constraint.Text);
        var sortLabel = stationAlphabetical ? L("Nach Sendernummer", "Sort by channel number") : L("Alphabetisch sortieren", "Sort alphabetically");
        ToolTipService.SetToolTip(Sort, sortLabel);
        AutomationProperties.SetName(Sort, sortLabel);
        if (Sort.Content is FontIcon icon) icon.Glyph = stationAlphabetical ? "\uE8D2" : "\uE8CB";
    }

    void StationEmptyState()
    {
        bool none = stationRows.Count == 0 && (stationStarsOnly || groups.Current("live").Count != 0);
        EmptyStations.Visibility = Visible(none);
        StationMessage.Text = L("Kein Sender passt zur Auswahl.", "No channels match your filters.");
    }

    readonly SemaphoreSlim filterWrites = new(1,1);
    async Task StoreCategories()
    {
        var snapshot = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(groups);
        await filterWrites.WaitAsync();
        try { await Task.Run(() => db.Save(System.Text.Json.JsonSerializer.Deserialize<GroupBook>(snapshot)!)); }
        catch (Exception ex) when (Fault.Recoverable(ex)) { if (!closing) Notice(L("Kategorien","Categories"), Ui.Error(ex)); }
        finally { filterWrites.Release(); }
    }

    async Task SaveStationGroups()
    {
        StationLabels();
        await Task.WhenAll(StoreCategories(),RefreshStations(""));
        if(!closing&&Drawer.IsLoaded)FadeIn19(Channels,125);
    }

    async Task RefreshStations(string text)
    {
        if (closing) return;
        stationLoad?.Cancel();
        using var request = new CancellationTokenSource();
        var token = request.Token;
        stationLoad = request;
        var query = StationQuery(text, int.MaxValue);
        bool stars = stationStarsOnly;
        string none = L("Ohne Programmdaten", "No listings");
        try
        {
            var result = await Task.Run(() =>
            {
                var items = db.Browse(query, false, token);
                List<StationLine> data = new(items.Count);
                foreach (var item in items)
                {
                    token.ThrowIfCancellationRequested();
                    if (!stars || item.Star) data.Add(new(item, data.Count, none));
                }
                token.ThrowIfCancellationRequested();
                var lan = db.Sources().Where(s => s.Enabled && s.AllowLan).Select(s => s.Id).ToHashSet();
                return (Rows: new ObservableCollection<StationLine>(data), Sections: db.Sections("live"), Lan: lan);
            }, token);
            if (closing || token.IsCancellationRequested || stationLoad != request) return;
            stationLoad = null;
            if(groups.Reconcile("live",result.Sections))
            {
                await Task.WhenAll(StoreCategories(),RefreshStations(text));return;
            }
            stationRows = result.Rows;
            stationSections = result.Sections;
            stationLan = result.Lan;
            markedStation = null;
            MarkPlayingStation(playingStation);
            Channels.ItemsSource = stationRows;
            StationLabels();
            StationSetChanged?.Invoke(true);
            int delta = stationPendingStep;
            stationPendingStep = 0;
            if (delta != 0) StepStation(delta);
            bool focus = stationFocusAfterLoad;
            stationFocusAfterLoad = false;
            RevealStation(focus);
            UpdateStationShows();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (Fault.Recoverable(ex))
        {
            if (!token.IsCancellationRequested && !closing) Notice(L("Sender", "Channels"), Ui.Error(ex));
        }
        finally
        {
            if (stationLoad == request) { stationLoad = null; stationPendingStep = 0; stationFocusAfterLoad = false; }
        }
    }

    void RowLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement row || !stationElements.Add(row)) return;
        row.DataContextChanged += StationRecycled;
        if(stationMotion.TryAdd(row,new object()))Hover19(row);
        BindStation(row);
        if (!stationClock.IsEnabled) stationClock.Start();
        UpdateStationShows();
    }
    void RowUnloaded(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement row || !stationElements.Remove(row)) return;
        row.DataContextChanged -= StationRecycled;
        hoverStations.Remove(row);
        UnbindStation(row);
        if (stationElements.Count == 0) stationClock.Stop();
    }
    void StationRecycled(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        BindStation(sender);
        UpdateStationShows();
    }
    async void UpdateStationShows()
    {
        if (closing || stationElements.Count == 0 || Drawer.Visibility != Visibility.Visible) return;
        stationEpgPending = true;
        if (stationEpgBusy) return;
        stationEpgBusy = true;
        try
        {
            while (stationEpgPending && !closing)
            {
                await Task.Delay(45);
                if (closing || Drawer.Visibility != Visibility.Visible) return;
                stationEpgPending = false;
                var visible = stationElements.Select(el => el.DataContext).OfType<StationLine>()
                    .DistinctBy(r => r.Station.Id).ToArray();
                var targets = visible.Select(r => r.Station).ToList();
                long now = Clock.Now;
                var shows = await Task.Run(() => db.SchedulePage(targets, now, now + 1, 1, life.Token));
                if (closing) return;
                foreach (var row in visible)
                    row.Update(shows[row.Station.Id].FirstOrDefault(), L("Ohne Programmdaten", "No listings"));
            }
        }
        catch (Exception ex) when (Fault.Recoverable(ex)) { /* Keep titles and categories available without EPG. */ }
        finally { stationEpgBusy = false; }
    }

    int CurrentStationIndex()
    {
        if (SelectedChannel is not { } selected) return -1;
        for (int i = 0; i < stationRows.Count; i++)
            if (stationRows[i].Station.Id == selected.Id) return i;
        return -1;
    }
    string? lastRevealed;
    ObservableCollection<StationLine>? lastStationRows;
    void RevealStation(bool focus)
    {
        if (stationLoad != null) { stationFocusAfterLoad |= focus; return; }
        if (stationRows.Count == 0) return;
        var active=SelectedChannel?.Id;
        if(lastStationRows==stationRows&&lastRevealed==active&&Channels.SelectedIndex>=0)
        {
            // Merely returning from another area must not force-scroll to the playing channel.
            if(focus&&Drawer.Visibility==Visibility.Visible)
            {
                if(Channels.ContainerFromIndex(Channels.SelectedIndex) is ListViewItem row)row.Focus(FocusState.Keyboard);
                else Channels.Focus(FocusState.Programmatic);
            }
            UpdateStationShows();
            return;
        }
        lastStationRows=stationRows;
        lastRevealed=active;
        int at = CurrentStationIndex();
        SelectStation(at < 0 ? 0 : at, focus);
        UpdateStationShows();
    }
    void SelectStation(int at, bool focus)
    {
        if (at < 0 || at >= stationRows.Count) return;
        int version = ++stationFocusVersion;
        Channels.SelectedIndex = at;
        if (Drawer.Visibility != Visibility.Visible) return;
        Channels.ScrollIntoView(stationRows[at]);
        if (!focus) return;
        if (Channels.ContainerFromIndex(at) is ListViewItem item) { item.Focus(FocusState.Keyboard); return; }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (closing || version != stationFocusVersion || Drawer.Visibility != Visibility.Visible) return;
            if (Channels.ContainerFromIndex(at) is ListViewItem target) target.Focus(FocusState.Keyboard);
            else Channels.Focus(FocusState.Keyboard);
        });
    }
    void StepStation(int delta)
    {
        if (delta == 0 || closing) return;
        if (stationLoad != null) { stationPendingStep += delta; return; }
        int count = stationRows.Count;
        if (count == 0) { Notice(L("Sender", "Channels"), L("Keine passenden Sender", "No matching channels")); return; }
        int at = CurrentStationIndex();
        if (at < 0) at = delta > 0 ? -1 : 0;
        int next = ((at + delta) % count + count) % count;
        PlayItem(stationRows[next].Station);
        SelectStation(next, false);
    }
    void RowMenu(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StationLine row } element)
        {
            e.Handled = true;
            Channels.SelectedItem = row;
            StationMenu(element, row);
        }
    }
    void StationMenu(FrameworkElement element, StationLine row)
    {
        var menu = new MenuFlyout();
        var play = new MenuFlyoutItem { Text = L("Sender ansehen", "Watch channel"), Icon = new FontIcon { Glyph = "\uE768" } };
        play.Click += (_, _) => PlayItem(row.Station);
        var star = new MenuFlyoutItem
        {
            Text = row.Station.Star ? L("Aus Favoriten entfernen", "Remove from favourites") : L("Zu Favoriten hinzufügen", "Add to favourites"),
            Icon = new FontIcon { Glyph = row.Station.Star ? "\uE735" : "\uE734" },
            KeyboardAcceleratorTextOverride = L("Strg+D", "Ctrl+D")
        };
        star.Click += (_, _) => ChangeStationStar(row);
        menu.Items.Add(play);
        menu.Items.Add(star);
        MenuAction(menu,L("Aufnahme planen","Schedule recording"),"\uE823",()=>PlanRecording(row.Station));
        var listings=new MenuFlyoutItem{Text=L("Programmdaten suchen","Find programme data"),Icon=new FontIcon{Glyph="\uE787"}};
        listings.Click+=(_,_)=>OpenProgramData(row.Station.Source,row.Station.Id);
        menu.Items.Add(listings);
        OpenMenu(menu, element);
    }
    void StarStation()
    {
        int at = Drawer.Visibility == Visibility.Visible ? Channels.SelectedIndex : CurrentStationIndex();
        if (at >= 0 && at < stationRows.Count) ChangeStationStar(stationRows[at]);
    }
    async void ChangeStationStar(StationLine row)
    {
        var item = row.Station;
        if (!stationEdits.Add(item.Id)) return;
        string next = item.Star ? "" : "★";
        row.SetStar(next);
        if (MotionAllowed && Channels.ContainerFromItem(row) is ListViewItem container)
        {
            var visual = ElementCompositionPreview.GetElementVisual(container);
            var pulse = visual.Compositor.CreateScalarKeyFrameAnimation();
            pulse.InsertKeyFrame(0, .66f);
            pulse.InsertKeyFrame(1, 1);
            pulse.Duration = TimeSpan.FromMilliseconds(95);
            visual.StartAnimation("Opacity", pulse);
        }
        try
        {
            await Task.Run(() => db.Star(item, next));
            if (closing) return;
            if (current?.Id == item.Id) current = current with { Favorites = next };
            var n=stationSections.FindIndex(s=>s.Provider==item.Source&&s.Name==item.Category);
            if(n>=0)stationSections[n]=stationSections[n] with{Starred=Math.Clamp(stationSections[n].Starred+(next==""?-1:1),0,stationSections[n].Count)};
            if (stationLoad != null) { await RefreshStations(""); return; }
            var shown = stationRows.FirstOrDefault(x => x.Station.Id == item.Id);
            if (shown != null)
            {
                if (shown != row) shown.SetStar(next);
                if (stationStarsOnly && next.Length == 0)
                {
                    int at = stationRows.IndexOf(shown);
                    stationRows.RemoveAt(at);
                    SelectStation(Math.Min(at, stationRows.Count - 1), true);
                    StationLabels();
                }
                StationSetChanged?.Invoke(false);
            }
        }
        catch (Exception ex) when (Fault.Recoverable(ex))
        {
            row.SetStar(item.Favorites);
            if (!closing) Notice(item.Title, Ui.Error(ex));
        }
        finally { stationEdits.Remove(item.Id); }
    }
}
