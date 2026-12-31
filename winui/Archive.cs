namespace AETHER;
public sealed partial class MainWindow
{
    bool CanReplay(Item station,Show show) =>
        station.Media is { Replay.Length:>0 } && show.End<=Clock.Now &&
        (station.Details is not { Days:>0 } d||Clock.Now-show.Start<=d.Days*86400L);

    async void PlayArchive(Item station,Show show)
    {
        int prior=tune;
        try
        {
            var replay=await Task.Run(()=>
            {
                var source=db.Sources().First(x=>x.Id==station.Source&&x.Enabled);
                var media=db.Resolve(station.Id);
                var link=Importer.Replay(source,media,show,station.Details?.Days??0);
                if(link==null)throw new Fault("unavailable");
                return new Item(Item.Key(station.Id,show.Start.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    station.Source,Kind.Film,show.Name,station.Title,Media:media with{Url=link},
                    Details:new Info(Genre:station.Title,Runtime:show.Times));
            },life.Token);
            if(!closing&&prior==tune&&area=="guide")PlayItem(replay);
        }
        catch(Exception ex) when(Fault.Recoverable(ex)){if(!closing)Notice("Catch-up",Ui.Error(ex));}
    }
}
