using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace AETHER;

public sealed partial class MainWindow
{
    // The planner owns its own leases. An instant recording initially shares
    // a viewer's lease and may still be waiting for planner initialization.
    Session? openingRecordingLease;

    void PreserveRecording()
    {
        if(writingPlayer is not {} writer || (capture==null && !startingCapture))return;
        var owner=slot.Current?.Player==writer ? slot : tiles.FirstOrDefault(tile=>tile.Engine==writer)?.Slot;
        if(owner?.TakeForRecording(writer) is not {} lease)return;
        writingPlayer=null;
        if(capture!=null)capture.Retain(lease);
        else openingRecordingLease=lease;
    }

    void EndPlayback26()
    {
        if(closing || (current==null && tiles.Count==0 && !slot.Opening))return;
        // Invalidate all posted operations before a presenter or focus change
        // can re-enter WinUI. A pending channel-list load must not retune.
        ++tune;
        ++seekVersion;
        ++stationFocusVersion;
        stationPendingStep=0;
        stationFocusAfterLoad=false;
        retryAt=0;
        pending?.Cancel();
        bool library=current is {Kind:not Kind.Live};
        if(FocusedTile is {Failed:false,Engine:{Started:true,End:null},Station:{} station})
        {
            // Return to the picture the viewer actually chose. Empty or
            // failed tiles must never replace a playable last station.
            state.Last=station.Id;
            resumeItem=station;
            if(cfg.History && !ReferenceEquals(station,removedResumeItem))
            {
                try { db.Progress(station,0,0,false); }
                catch(Exception ex) when(Fault.Recoverable(ex)){Caption.Text=Ui.Error(ex);}
            }
        }
        else SavePosition();
        PreserveRecording();
        active=null;
        _=slot.Stop();
        CloseMosaic();
        if(mini||full)WindowMode(AppWindowPresenterKind.Overlapped);
        MarkPlayingStation(null);
        current=nextEpisode=null;
        restoreAfterSwitch=null;
        temporaryFrame=null;
        edgeClock=listingDelay=0;
        behindLive=videoAspect=0;
        firstSample=ended=dragging=editedPosition=awaitingEdge=seekPending=hoverHud=false;
        StartingArt.Source=null;
        RefreshTextLayers();
        Area(library ? db.Sources().Count==0 ? "setup" : "shelf" : "live");
        if(area=="live")
        {
            if(resumeItem!=null)
                for(int i=0;i<stationRows.Count;i++)
                    if(stationRows[i].Station.Id==resumeItem.Id){SelectStation(i,false);break;}
            Resume.Focus(FocusState.Programmatic);
        }
        if(capture!=null)Notice(L("Aufnahme läuft weiter","Recording continues"),capture.Job.Title);
    }
}
