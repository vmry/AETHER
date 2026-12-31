using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Collections.ObjectModel;
using Windows.System;

namespace AETHER;

// Keep only data in the result list. WinUI creates visual rows for the viewport.
[Microsoft.UI.Xaml.Data.Bindable]
public sealed class SearchHit
{
    internal string Key { get; }
    public string Title { get; }
    public string Metadata { get; }
    public string Glyph { get; }
    public string Description => Title + "  " + Metadata;
    internal Action Select { get; }
    internal SearchHit(string key, string title, string metadata, string glyph, Action select)
    {
        Key = key; Title = title; Metadata = metadata; Glyph = glyph; Select = select;
    }
    public override string ToString() => Description;
}

public sealed partial class MainWindow
{
    const int FindPageSize = 60;
    sealed record SearchPlan(int Scope, string Term, long Anchor, Query Items, bool Stars, Item[] Stations);
    sealed record FinderVisit(string Destination, int Index, double Offset);
    readonly ObservableCollection<SearchHit> results = [];
    bool finding, hasMore, restoringFind, dismissingFind;
    int findVersion;
    string appliedSearch = "";
    CancellationTokenSource? findWork;
    UIElement? searchOrigin;
    SearchPlan? plan;
    FinderVisit? visit;
    ScrollViewer? resultScroll;
    TextBox FindInput => OverlaySearch.Visibility == Visibility.Visible ? OverlaySearch : Search;
    bool InPlayerWindow => AppWindow.Presenter.Kind is AppWindowPresenterKind.CompactOverlay or AppWindowPresenterKind.FullScreen;

    void RememberFocus()
    {
        if (FocusManager.GetFocusedElement(Root.XamlRoot) is UIElement target && target != FindInput)
            searchOrigin = target;
    }
    void WireFinder()
    {
        Label(HideFind, L("Suche schließen · Esc", "Close search · Esc"));
        MoreMatches.Content = L("Weitere Treffer laden", "Load more results");
        MoreMatches.Click += async (_, _) => await LoadMoreMatches(true);
        Matches.ItemsSource = results;
        AutomationProperties.SetName(Matches, L("Suchergebnisse", "Search results"));
        AutomationProperties.SetName(CompactScope, L("Suchbereich", "Search in"));
        AutomationProperties.SetName(OverlaySearch, L("Suchen", "Search"));
        OverlaySearch.PlaceholderText = L("Suchen", "Search");
        string[] names = [L("Sender", "Channels"), L("Sendungen", "Programmes"), L("Filme", "Films"), L("Serien", "Series")];
        for (int i = 0; i < names.Length; i++)
        {
            var scope = new SelectorBarItem { Text = names[i], Tag = i };
            AutomationProperties.SetAutomationId(scope, "scope." + i);
            AutomationProperties.SetName(scope, names[i]);
            Scopes.Items.Add(scope);
            CompactScope.Items.Add(names[i]);
        }
        Scopes.SelectionChanged += (_, _) =>
        {
            if (Scopes.SelectedItem?.Tag is not int scope) return;
            CompactScope.SelectedIndex = scope;
            if (finding && !restoringFind) ScheduleSearch();
        };
        CompactScope.SelectionChanged += (_, _) =>
        {
            if (CompactScope.SelectedIndex >= 0)
                Scopes.SelectedItem = Scopes.Items[CompactScope.SelectedIndex];
        };
        Search.GettingFocus += (_, e) =>
        {
            if (!finding && e.OldFocusedElement is UIElement old) searchOrigin = old;
        };
        Search.GotFocus += (_, _) => OpenFinder();
        foreach (var box in new[] { Search, OverlaySearch })
        {
            box.TextChanged += (_, _) =>
            {
                if (finding && box == FindInput && !restoringFind && box.Text.Trim() != plan?.Term)
                    ScheduleSearch();
            };
            box.KeyDown += (_, e) =>
            {
                if (e.Key == VirtualKey.Down && results.Count > 0) { FocusHit(0); e.Handled = true; }
                if (e.Key == VirtualKey.Enter) { Confirm(Math.Max(0, Matches.SelectedIndex)); e.Handled = true; }
            };
        }
        Finder.SizeChanged += (_, _) =>
        {
            bool narrow = Finder.ActualWidth < 464;
            Scopes.Visibility = Visible(!narrow);
            CompactScope.Visibility = Visible(narrow);
        };
        searching.Tick += async (_, _) => { searching.Stop(); await QueryFinder(); };
        Matches.ItemClick += (_, e) => { if (e.ClickedItem is SearchHit hit) Confirm(results.IndexOf(hit)); };
        Matches.PreviewKeyDown += async (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, MoreMatches) || ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot), MoreMatches)) return;
            int at = FocusManager.GetFocusedElement(Root.XamlRoot) is ListViewItem row ?
                Matches.IndexFromContainer(row) : Matches.SelectedIndex;
            if (at < 0) return;
            if (e.Key == VirtualKey.Enter) { e.Handled = true; Confirm(at); }
            else if (e.Key == VirtualKey.Down && at + 1 == results.Count && hasMore)
            { e.Handled = true; await LoadMoreMatches(true); }
            else if (e.Key == VirtualKey.Up && at == 0)
            { e.Handled = true; FindInput.Focus(FocusState.Keyboard); }
        };
        // The list starts collapsed and its template is not yet realized
        // during Loaded. Attach to the viewport when it receives layout.
        Matches.SizeChanged += (_, _) =>
        {
            if (resultScroll != null) return;
            resultScroll = ResultsViewport(Matches);
            if (resultScroll != null) resultScroll.ViewChanged += async (_, _) =>
            {
                if (finding && !restoringFind && hasMore && resultScroll.ScrollableHeight > 0 &&
                    resultScroll.VerticalOffset > resultScroll.ScrollableHeight - 32)
                    await LoadMoreMatches(false);
            };
        };
        StationSetChanged += _ =>
        {
            ClearFinderReturn();
            if (finding) ScheduleSearch();
            else { results.Clear(); plan = null; }
        };
        HideFind.Click += (_, _) => DismissSearch(true);
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!finding) return;
            for (var p = e.OriginalSource as DependencyObject; p != null; p = VisualTreeHelper.GetParent(p))
                if (ReferenceEquals(p, Finder) || ReferenceEquals(p, Search)) return;
            DismissSearch(false);
        }), true);
    }

    static ScrollViewer? ResultsViewport(DependencyObject parent)
    {
        if (parent is ScrollViewer scroll) return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
            if (ResultsViewport(VisualTreeHelper.GetChild(parent, i)) is { } viewer) return viewer;
        return null;
    }
    void FocusFinderInput()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!finding || closing) return;
            FindInput.Focus(FocusState.Keyboard);
            FindInput.SelectAll();
        });
    }
    void ShowFinderFrame()
    {
        // Search over the video, including compact overlay. No presenter change
        // means Escape cannot move a window to another display or alter its bounds.
        OverlaySearch.Visibility = Visible(InPlayerWindow||Search.Visibility!=Visibility.Visible);
        FindCaption.Visibility = Visible(OverlaySearch.Visibility!=Visibility.Visible);
        Finder.Visibility = Visibility.Visible;
        finding = true;
        Clip();
    }
    void OpenFinder()
    {
        if (finding || dismissingFind || closing || area == "setup") return;
        if (ReturnToFinder()) return;
        int index = area switch
        {
            "watch" => current?.Kind == Kind.Episode ? 3 : 2,
            "shelf" => shelfSection == "series" ? 3 : 2,
            "guide" => 1,
            _ => 0
        };
        Scopes.SelectedItem = Scopes.Items[index];
        CompactScope.SelectedIndex = index;
        ShowFinderFrame();
        ScheduleSearch();
    }
    void StopQuery()
    {
        ++findVersion;
        searching.Stop();
        findWork?.Cancel();
        findWork = null;
    }
    void ScheduleSearch()
    {
        if (!finding) return;
        restoringFind = false;
        StopQuery();
        plan = null;
        hasMore = false;
        appliedSearch = "";
        results.Clear();
        MoreMatches.Visibility = Visibility.Collapsed;
        Matches.SelectedIndex = -1;
        FindCaption.Text = Scopes.SelectedItem?.Text ?? L("Suche", "Search");
        OverlayCount.Text = "";
        bool empty = string.IsNullOrWhiteSpace(FindInput.Text);
        FindStatus.Text = empty ? L("Suchbegriff eingeben", "Enter a search term") : L("Suche …", "Searching…");
        FindStatus.Visibility = Visibility.Visible;
        Matches.Visibility = Visibility.Collapsed;
        if (!empty) searching.Start();
    }
    void ClearFinderReturn()
    {
        if (visit == null) return;
        visit = null;
        if (area == "live") Back.Visibility = Visibility.Collapsed;
    }
    void DismissSearch(bool restore, bool keepResults = false)
    {
        if (!finding)
        {
            if (!restore && visit != null) { ClearFinderReturn(); results.Clear(); plan = null; }
            return;
        }
        dismissingFind = true;
        finding = restoringFind = false;
        StopQuery();
        Finder.Visibility = Visibility.Collapsed;
        Search.Text = OverlaySearch.Text = "";
        if (!keepResults) { results.Clear(); plan = null; hasMore = false; }
        Clip();
        if (restore)
        {
            keyboard = true;
            ShowControls();
            if (searchOrigin is not { XamlRoot: not null } target || !target.Focus(FocusState.Keyboard))
                (Viewing ? VideoSlot as UIElement : SwitchArea).Focus(FocusState.Programmatic);
        }
        else if (ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot), FindInput))
            (InPlayerWindow ? VideoSlot as UIElement : SwitchArea).Focus(FocusState.Programmatic);
        searchOrigin = null;
        dismissingFind = false;
    }
    void Confirm(int at)
    {
        if (!finding || at < 0 || at >= results.Count || plan == null) return;
        var hit = results[at];
        double offset = resultScroll?.VerticalOffset ?? 0;
        DismissSearch(false, true);
        if (InPlayerWindow) WindowMode(AppWindowPresenterKind.Overlapped);
        hit.Select();
        visit = new(area, at, offset);
        if (area == "live") Back.Visibility = Visibility.Visible;
    }
    internal bool ReturnToFinder()
    {
        if (closing || finding || visit is not { } last || area != last.Destination ||
            plan == null || last.Index >= results.Count) return false;
        ClearFinderReturn();
        RememberFocus();
        restoringFind = true;
        ShowFinderFrame();
        Scopes.SelectedItem = Scopes.Items[plan.Scope];
        FindInput.Text = plan.Term;
        UpdateResultCaption();
        FocusHit(last.Index, last.Offset);
        return true;
    }
    void FocusHit(int index, double? offset = null)
    {
        if (index < 0 || index >= results.Count) return;
        int generation = findVersion;
        Matches.SelectedIndex = index;
        Matches.UpdateLayout();
        Matches.ScrollIntoView(results[index]);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (closing || !finding || generation != findVersion || index >= results.Count) return;
            if (offset.HasValue) resultScroll?.ChangeView(null, offset.Value, null, true);
            Matches.UpdateLayout();
            if (Matches.ContainerFromIndex(index) is ListViewItem target) target.Focus(FocusState.Keyboard);
            else { Matches.ScrollIntoView(results[index]); Matches.Focus(FocusState.Keyboard); }
            restoringFind = false;
        });
    }
    void UpdateResultCaption()
    {
        string count = results.Count + (hasMore ? "+" : "");
        FindCaption.Text = Scopes.SelectedItem.Text + "   ·   " + count;
        AutomationProperties.SetName(Matches, FindCaption.Text);
        MoreMatches.Visibility = Visible(hasMore);
        MoreMatches.IsEnabled = true;
        if (InPlayerWindow||OverlaySearch.Visibility==Visibility.Visible)
        {
            OverlayCount.Text = count;
            OverlaySearch.PlaceholderText = L("Suchen", "Search");
            AutomationProperties.SetHelpText(OverlaySearch, FindCaption.Text);
        }
        else OverlayCount.Text = "";
        FindStatus.Text = L("Keine Treffer", "No matches");
        FindStatus.Visibility = Visible(results.Count == 0);
        Matches.Visibility = Visible(results.Count > 0);
    }
    async Task LoadMoreMatches(bool focus)
    {
        if (!finding || !hasMore || findWork != null || plan == null) return;
        int old = results.Count, version = findVersion;
        await QueryFinder();
        if (focus && finding && version == findVersion && results.Count > old) FocusHit(old);
    }
    async Task QueryFinder()
    {
        if (!finding || findWork != null || Scopes.SelectedItem?.Tag is not int scope) return;
        string term = FindInput.Text.Trim();
        if (term.Length == 0) return;
        int version = findVersion;
        using var cancel = findWork = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        var token = cancel.Token;
        MoreMatches.IsEnabled = false;
        try
        {
            var request = plan ??= new(scope, term, Clock.Now,
                scope == 0 ? StationQuery(term, FindPageSize) :
                new Query(scope == 2 ? "films" : "series", Text: term, Limit: FindPageSize, Sort: 1),
                scope == 0 && stationStarsOnly, scope == 1 ? ProgrammeStations() : []);
            int offset = results.Count;
            List<SearchHit> page = [];
            if (scope == 1)
            {
                var entries = await Task.Run(() => db.SearchProgrammes(request.Term, request.Stations,
                    request.Anchor, token, offset, FindPageSize + 1), token);
                token.ThrowIfCancellationRequested();
                long now = Clock.Now;
                foreach (var (station, show) in entries)
                {
                    bool running = show.Start <= now && now < show.End;
                    string status = running ? L("Jetzt ansehen", "Watch now") :
                        (show.End <= now ? L("Vergangen", "Past") : L("Demnächst", "Upcoming")) +
                        "  ·  " + L("Im Zeitraster", "View in guide");
                    string when = Clock.Local(show.Start).ToString("ddd, d MMM");
                    page.Add(new(station.Id + "/" + show.Start, show.Name,
                        $"{station.Title}   ·   {when}   {show.Times}   ·   {status}", running ? "\uE768" : "\uE787",
                        () => { if (show.Start <= Clock.Now && Clock.Now < show.End) PlayItem(station);
                                else LocateProgramme(station, show); }));
                }
            }
            else
            {
                var query = request.Items with { Page = offset / FindPageSize };
                var items = await Task.Run(() => db.FinderPage(query, request.Stars, token), token);
                token.ThrowIfCancellationRequested();
                foreach (var item in items)
                {
                    string extra = string.Join("    ·    ", new[] { item.Category, item.Details?.Year, item.Details?.Genre }
                        .Where(v => !string.IsNullOrWhiteSpace(v)).Distinct());
                    page.Add(new(item.Id, item.Title, extra, scope == 0 ? "\uE7F4" : "\uE8B2",
                        () => { if (scope == 0) PlayItem(item); else OpenShelfItem(item); }));
                }
            }
            if (version != findVersion || closing || !finding) return;
            hasMore = page.Count > FindPageSize;
            foreach (var hit in page.Take(FindPageSize)) results.Add(hit);
            appliedSearch = request.Term;
            UpdateResultCaption();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (Fault.Recoverable(ex))
        {
            if (!finding || findVersion != version || token.IsCancellationRequested) return;
            MoreMatches.IsEnabled = true;
            if (results.Count == 0) FindStatus.Text = Ui.Error(ex);
            else Notice(L("Suche", "Search"), Ui.Error(ex));
        }
        finally { if (findWork == cancel) findWork = null; }
    }
}
