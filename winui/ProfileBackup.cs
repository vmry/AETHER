using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace AETHER;

public sealed partial class MainWindow
{
    bool profileBusy;
    Action? profileRestore;

    void ProfileFiles()
    {
        if(studio)return;
        var page=Page19();
        page.Children.Add(Hint17(L("Nur unter demselben Windows-Benutzerkonto auf diesem PC wiederherstellbar. Bewahre die Dateien privat auf. Sendernamen, Titel und Verlauf können im Profil lesbar sein.",
            "Restore with the same Windows account on this PC. Keep these files private. Channel names, titles and viewing history can be readable in profile backups.")));
        void Add(string id,string label,string description,bool restore,bool config)=>
            page.Children.Add(Entry19(id,restore?"\uE8B5":"\uE74E",label,description,()=>ProfileAction(restore,config)));
        Add("backup",L("Profil sichern","Back up profile"),L("Quellen, Bibliothek, Planung und Einstellungen","Sources, library, timers and settings"),false,false);
        Add("restore",L("Profil wiederherstellen","Restore profile"),".trbackup",true,false);
        Add("settingsExport",L("Einstellungen exportieren","Export settings"),L("Ohne Quellen und Verlauf","Excludes sources and history"),false,true);
        Add("settingsImport",L("Einstellungen importieren","Import settings"),".trconfig",true,true);
        page.Children.Add(Hint17(L("Aufnahmevideos bleiben in ihrem Ordner. Sicherungen enthalten die Aufnahmeliste, keine Videos.",
            "Videos stay in their recording folder. Profile backups contain the list of recordings only.")));
        OpenRail(L("Sicherung und Wiederherstellung","Backup and restore"),page,"profile");
    }

    static void CheckProfileLocation(string path,bool source)
    {
        if(!Network.Local(path))throw new InvalidDataException();
        for(DirectoryInfo? dir=new(source?Path.GetDirectoryName(path)!:path);dir!=null;dir=dir.Parent)
            if(!dir.Exists||dir.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        if(source&&(!File.Exists(path)||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))
            throw new InvalidDataException();
    }

    bool ProfileIdle=>CanUpdate&&transfer==null&&!applyingUpdate&&!installAtExit&&
        !db.Jobs().Any(j=>j.State=="queued"&&j.Start<=Clock.Now+240&&j.End>Clock.Now);
    async void ProfileAction(bool restore,bool config)
    {
        if(studio||closing||dialogActive||profileBusy)return;
        string title=restore?L("Wiederherstellen","Restore"):L("Sichern","Back up");
        string wait=L("Beende zuerst die Wiedergabe. Warte, bis Aufnahmen, Importe und Updates abgeschlossen sind. In den nächsten vier Minuten darf keine Aufnahme oder Erinnerung anstehen.",
            "Stop playback and wait for recordings, imports and updates to finish. No recording or reminder may be due in the next four minutes.");
        string suffix=config?".trconfig":".trbackup";
        profileBusy=true;
        try
        {
            if(!ProfileIdle){await Sheet17(title,new StackPanel{Children={Hint17(wait)}});return;}
            if(restore)
            {
                var picker=new FileOpenPicker();
                InitializeWithWindow.Initialize(picker,hwnd);
                picker.FileTypeFilter.Add(suffix);
                if(await picker.PickSingleFileAsync() is not {} file||closing)return;
                string path=file.Path;
                CheckProfileLocation(path,true);
                if(!string.Equals(Path.GetExtension(path),suffix,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
                var body=DialogBody();
                body.Children.Add(Hint17(file.Name,true));
                body.Children.Add(Hint17(config
                    ?L("Die aktuellen Einstellungen werden ersetzt. Quellen, Verlauf und Sendungsplanung bleiben erhalten.",
                        "This replaces your settings and keeps your sources, history and scheduled programmes.")
                    :L("Das Profil wird ersetzt. Eine Sicherung des alten Profils wird im Profilordner angelegt. Wiederhergestellte Quellen und geplante Aufnahmen können beim nächsten Start aktiv werden.",
                        "This replaces your profile. A backup of the current profile will be saved in its folder. Restored sources and scheduled recordings may become active at next start.")));
                body.Children.Add(Hint17(L("Verwende nur deine eigene Sicherung. AETHER schließt sich nach der Prüfung. Öffne es anschließend erneut.",
                    "Use only your own backup. AETHER will close after verification. Open it again afterwards.")));
                if(!await Sheet17(title,body,L("Übernehmen und schließen","Apply and close"))||closing)return;
                if(!ProfileIdle){await Sheet17(title,new StackPanel{Children={Hint17(wait)}});return;}
                var window=JsonSerializer.SerializeToUtf8Bytes(state);
                profileRestore=()=>{
                    CheckProfileLocation(path,true);
                    if(config)db.Save(Library.ImportProfileSettings(path,cfg));
                    else db.RestoreOffline(path,cfg,window,data=>{
                        if(JsonSerializer.Deserialize<LocalState>(data)?.Tracks==null)throw new InvalidDataException();
                    });
                };
                await Shutdown();
            }
            else
            {
                var picker=new FolderPicker();
                InitializeWithWindow.Initialize(picker,hwnd);picker.FileTypeFilter.Add("*");
                if(await picker.PickSingleFolderAsync() is not {} folder||closing)return;
                CheckProfileLocation(folder.Path,false);
                if(!ProfileIdle){await Sheet17(title,new StackPanel{Children={Hint17(wait)}});return;}
                string name=$"AETHER-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..30]+suffix;
                string target=Path.Combine(folder.Path,name);
                state.Mute=muted;
                var window=JsonSerializer.SerializeToUtf8Bytes(state);
                var prefs=cfg with{};
                await Task.Run(()=>{
                    if(config)Library.ExportProfileSettings(prefs,target);
                    else {db.Save(prefs);db.Backup(target,window);}
                });
                if(!closing)await Sheet17(L("Gespeichert","Saved"),new StackPanel{Children={Hint17(name)}});
            }
        }
        catch(Exception ex) when(Fault.Recoverable(ex)||ex is System.Runtime.InteropServices.COMException)
        {
            if(closing)return;
            await Sheet17(title,new StackPanel{Children={Hint17(L("Datei nicht verfügbar. Verwende einen lokalen Ordner ohne Verknüpfungen und prüfe freien Speicher und Zugriffsrechte.",
                "File unavailable. Choose a local folder without links and check disk space and permissions."))}});
        }
        finally{profileBusy=false;}
    }

    async Task ApplyProfileOnExit()
    {
        if(profileRestore is not {} restore)return;
        try { await Task.Run(restore); }
        catch(Exception)
        {
            // Profile names, credentials and paths must never enter diagnostics.
            var error=new ContentDialog{XamlRoot=Root.XamlRoot,Title=L("Import fehlgeschlagen","Import failed"),
                Content=L("Das bisherige Profil bleibt erhalten. Prüfe Windows-Konto, Sicherungsdatei und freien Speicher.",
                          "Your current profile is unchanged. Check the Windows account, backup file and free space."),
                CloseButtonText=L("Schließen","Close")};
            await error.ShowAsync();
        }
    }
}
