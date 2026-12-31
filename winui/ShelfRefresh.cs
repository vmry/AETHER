using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AETHER;

public sealed partial class MainWindow
{
    void RefreshHistory() => mediaPage?.HistoryChanged();

    sealed partial class ShelfPage
    {
        CancellationTokenSource? orderWork;
        void Fade(UIElement content, int duration = 150)
        {
            if (!host.MotionAllowed || !View.IsLoaded) return;
            var visual = ElementCompositionPreview.GetElementVisual(content);
            var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
            animation.InsertKeyFrame(0, .64f);
            animation.InsertKeyFrame(1, 1);
            animation.Duration = TimeSpan.FromMilliseconds(duration);
            visual.StartAnimation("Opacity", animation);
        }

        internal void HistoryChanged()
        {
            if(!Active||!initialized)return;
            if(!host.cfg.History)
            {
                orderWork?.Cancel();
                if(Section=="resume")
                {
                    if(detail!=null)Back(true);
                    resumeTarget="";resumeIndex=-1;
                    Reset();return;
                }
            }
            foreach(var tile in visible.Values)tile.Refresh(tile.Data);
            if(detail is {} d)Update(d,d.Item);
            RestoreSelection();
        }

        // Resolve the identity with exactly the same predicates and tie breakers as
        // Browse. The temporary ID list carries no metadata or bitmaps.
        async Task PrepareOrder(string id,int previous)
        {
            var token=Replace(ref orderWork,lifetime.Token);
            var activeQuery=query!;
            busy.IsActive=true;busy.Visibility=Visibility.Visible;
            count=0;
            try
            {
                var result=await Task.Run(()=>
                {
                    var order=host.db.StationOrder(activeQuery,token);
                    return (order.Count,Index:id.Length>0?order.IndexOf(id):-1);
                },token);
                if(!Active||token.IsCancellationRequested||!host.cfg.History||Section!="resume")return;
                count=result.Count;
                busy.IsActive=false;busy.Visibility=Visibility.Collapsed;
                if(count==0){Empty();return;}
                if(id.Length>0)
                {
                    pendingFocus=result.Index>=0?result.Index:Math.Clamp(previous,0,count-1);

                }
                Resize();
            }
            catch(Exception e)when(Fault.Recoverable(e)){if(!token.IsCancellationRequested)Error(e);}
        }

        void DetailMessage(OpenDetail d,string message)
        {
            d.Feedback.Text=message;
            d.Feedback.Visibility=Visible(message.Length>0);
        }

        // Use the same API and transactional catalog as the desktop player. Cached
        // seasons are available immediately, including when a refresh later fails.
        async Task FetchDetails(OpenDetail d,CancellationToken token,bool force)
        {
            if(d.Updating||d!=detail||!Active||token.IsCancellationRequested)return;
            d.Updating=true;
            var parent=d.Item;
            bool series=parent.Kind==Kind.Series;
            bool Fresh()=>!token.IsCancellationRequested&&Active&&d==detail;
            try
            {
                if(!series&&!force&&parent.Details is {Description.Length:>0,Runtime.Length:>0,Genre.Length:>0})return;
                var provider=await Task.Run(()=>host.db.Sources().FirstOrDefault(s=>s.Id==parent.Source&&s.Enabled),token);
                if(!Fresh())return;
                if(series&&!force)await Chapters(d,token);
                if(!Fresh()||provider?.Type!=SourceType.Xtream)return;
                d.Reload.Visibility=Visibility.Visible;
                d.Reload.IsEnabled=false;
                if(series&&d.Numbers.Count==0)
                {
                    d.Rows!.Children.Clear();
                    d.Rows.Children.Add(Label(L("Folgen laden …","Loading episodes…")));
                }
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(host.cfg.Timeout,3,45)));
                var ct=deadline.Token;
                if(series)
                {
                    await Task.Run(()=>host.import.Episodes(provider,parent,ct),ct);
                    if(!Fresh())return;
                    await Chapters(d,token);
                }
                else
                {
                    var extra=await Task.Run(()=>host.import.Film(provider,parent,ct),ct);
                    if(!Fresh()||ct.IsCancellationRequested)return;
                    string Prefer(string value,string original)=>string.IsNullOrWhiteSpace(value)?original:value;
                    var before=parent.Details??new();
                    var info=extra.Info;
                    d.Rich=before with
                    {
                        Description=Prefer(info.Description,before.Description),Genre=Prefer(info.Genre,before.Genre),
                        Runtime=Prefer(info.Runtime,before.Runtime),Year=Prefer(info.Year,before.Year),Rating=Prefer(info.Rating,before.Rating)
                    };
                    Update(d,d.Item);
                    Fade(d.Synopsis);
                }
                if(Fresh())DetailMessage(d,"");
            }
            catch(Exception e)when(Fault.Recoverable(e))
            {
                if(!Fresh())return;
                if(series&&d.Numbers.Count==0)d.Rows?.Children.Clear();
                d.Reload.Visibility=Visibility.Visible;
                bool timeout=e is OperationCanceledException or TimeoutException or Fault{Message:"timeout"};
                DetailMessage(d,timeout?L("Zeitüberschreitung. Erneut laden mit ↻.","Timed out. Use ↻ to retry."):
                    series?L("Folgen konnten nicht aktualisiert werden.","Could not refresh episodes."):
                    L("Keine neuen Filmdetails verfügbar.","No new movie details available."));
            }
            finally
            {
                d.Updating=false;
                if(Fresh())d.Reload.IsEnabled=true;
            }
        }

        async Task Chapters(OpenDetail d,CancellationToken token)
        {
            string id=d.Item.Id;
            var (numbers,recent)=await Task.Run(()=>
            {
                var existing=host.db.Seasons(id);
                var last=host.cfg.History?host.db.Browse(new Query("episodes",Parent:id,Sort:3,Limit:1),false,token).FirstOrDefault():null;
                if(last is { Watched:true })last=host.db.Following(last)??last;
                return (existing,last);
            },token);
            if(token.IsCancellationRequested||!Active||detail!=d)return;
            var selector=d.Seasons!;
            if(numbers.Count==0)
            {
                d.Rows!.Children.Clear();
                d.Rows.Children.Add(Label(L("Keine Folgen verfügbar.","No episodes available.")));
                selector.Visibility=Visibility.Collapsed;
                return;
            }
            bool preserve=d.Numbers.Count!=0&&numbers.Contains(d.Season);
            int chosen=preserve?d.Season:recent?.Details?.Season??numbers[0];
            selector.Visibility=Visible(numbers.Count>1);
            if(!d.Numbers.SequenceEqual(numbers))
            {
                d.Selecting=true;
                d.Numbers=numbers;
                selector.Items.Clear();
                foreach(int n in numbers)selector.Items.Add(n==0?L("Alle Folgen","All episodes"):L($"Staffel {n}",$"Season {n}"));
                selector.SelectedIndex=Math.Max(0,numbers.IndexOf(chosen));
                d.Season=numbers[selector.SelectedIndex];
                d.Selecting=false;
            }
            await ReadEpisodes(d,true,preserve);
        }
    }
}
