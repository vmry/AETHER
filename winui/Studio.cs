using System.Security.Cryptography;

namespace AETHER;

internal static class Studio
{
    internal const string SourceId = "aether-offline-studio";
    const string Digest = "97be8a94c455f977aa07f02cf4403821828eedd70740e6851bfe41f3a3121504";
    const string Placeholder = "https://studio.invalid/";
    internal static string Clip { get; } = Path.Combine(AppContext.BaseDirectory, "Studio", "earth.mp4");

    internal static string PathFor(Item item)
    {
        if(item.Kind!=Kind.Live)return Clip;
        if(item.Number==4)
        {
            var rim=Path.Combine(AppContext.BaseDirectory,"Studio","rim.mp4");
            if(!File.Exists(rim)||(File.GetAttributes(rim)&FileAttributes.ReparsePoint)!=0)return Clip;
            using var scene=File.OpenRead(rim);
            return Convert.ToHexStringLower(SHA256.HashData(scene))=="15ef33b766f75a6e1646f3500a130b0cd3daa4fc6d3e67954eefbfcdeb7b4f4b"?rim:Clip;
        }
        if(item.Number==3)
        {
            var shore=Path.Combine(AppContext.BaseDirectory,"Studio","shore.mp4");
            if(!File.Exists(shore)||(File.GetAttributes(shore)&FileAttributes.ReparsePoint)!=0)return Clip;
            using var scene=File.OpenRead(shore);
            return Convert.ToHexStringLower(SHA256.HashData(scene))=="70a8ebf4aeaf9c40a36285330784008b7d6f010e9fd690166062f0142e2cc45a"?shore:Clip;
        }
        if(item.Number%2!=0)return Clip;
        string second=Path.Combine(AppContext.BaseDirectory,"Studio","earth-later.mp4");
        if(!File.Exists(second)||(File.GetAttributes(second)&FileAttributes.ReparsePoint)!=0)return Clip;
        using var file=File.OpenRead(second);
        return Convert.ToHexStringLower(SHA256.HashData(file))=="00de187f6f2e5d41dd585f4e9572d2dac1cf05a07d033937f33abf073b04675d"?second:Clip;
    }
    internal static int ArtFor(Item item)
    {
        int[] posters=[1,2,9,7,8,4,5,6,11];
        if(item.Kind==Kind.Film)return item.Number>0&&item.Number<=posters.Length?posters[item.Number-1]:-1;
        if(item.Kind==Kind.Episode)return item.Parent==Item.Key(SourceId,"alps")?0:8;
        return item.Kind==Kind.Series?(item.Number==1?0:8):-1;
    }
    internal static bool Available
    {
        get
        {
            try
            {
                if (!File.Exists(Clip) || (File.GetAttributes(Path.GetDirectoryName(Clip)!) & FileAttributes.ReparsePoint) != 0 ||
                    (File.GetAttributes(Clip) & FileAttributes.ReparsePoint) != 0) return false;
                using var media = File.OpenRead(Clip);
                return Convert.ToHexStringLower(SHA256.HashData(media)) == Digest;
            }
            catch (Exception ex) when (Fault.Recoverable(ex)) { return false; }
        }
    }

    internal static async Task Prepare(Library db, bool german, CancellationToken ct)
    {
        await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!Available) throw new Fault("unavailable");
            if (db.Sources().Any(s => s.Id != SourceId)) throw new Fault("blocked");
            string L(string de, string en) => german ? de : en;
            string[] groups = german ? ["Doku", "Natur", "Reisen", "Sport", "Kultur"]
                                     : ["Documentary", "Nature", "Travel", "Sport", "Culture"];
            string[] names = ["Orbit", "Alpin", "Riviera", "Arena", "Studio 5",
                L("Internationales Panorama für Wissenschaft, Forschung und Gesellschaft", "International Panorama of Science, Research and Society"),
                "Komet", "Nachtzug", "Nordlicht", "Sport Plus", "Kulturzeit", "Runde", "Delta", "Impuls", "Feld", "Tempo", "Tribüne", "Vista"];
            int[] category = [0, 1, 2, 3, 4, 0, 0, 2, 1, 3, 4, 4, 1, 0, 1, 3, 3, 2];
            string[] titles = german
                ? ["Der Sternenhimmel", "Pässe der Alpen", "Auf dem Küstenweg", "Eishockey", "Konzert im Studio", "Licht und Form",
                   "Kleine Welten", "Der Nachtzug", "Über den Wolken", "Finale in Berlin", "Im Hafen", "Gärten der Stadt", "Eis und Stein"]
                : ["The night sky", "Alpine passes", "Along the coast", "Ice hockey", "A studio concert", "Light and form",
                   "Little worlds", "The night train", "Above the clouds", "Final in Berlin", "In the harbour", "Urban gardens", "Ice and stone"];
            long now = Clock.Now;
            long epoch = now - now % 60 - 18 * 60;
            var source = new Source
            {
                Id = SourceId, Name = L("Lokales Studio", "Local studio"), Type = SourceType.Playlist,
                Address = Placeholder + "studio.m3u", Interval = 0, Updated = now
            };
            var items = new List<Item>();
            var shows = new List<Show>();
            for (int i = 0; i < names.Length; i++)
            {
                string key = FormattableString.Invariant($"ch{i + 1:D4}");
                string group = groups[category[i]];
                items.Add(new(Item.Key(SourceId, key), SourceId, Kind.Live, names[i], group, key, i + 1,
                    Media: new(Placeholder + "watch/" + key)));
                for (int slot = -8; slot < 40; slot++)
                {
                    long start = epoch + slot * 2700;
                    var title = titles[((i + slot * 5) % titles.Length + titles.Length) % titles.Length];
                    shows.Add(new(SourceId, key, start, start + 2700, title,
                        L($"Fiktive Sendung auf {names[i]} im lokalen Studio.", $"Fictional programme on {names[i]} in the local studio."), group));
                }
            }

            int rank=0;
            int[] genre=[2,4,0,2,1,2,1,1,0];
            foreach(int i in new[]{2,5,6,7,8,10,11,12,0})
            {
                string key=FormattableString.Invariant($"film-{i}");
                string group=groups[genre[rank]];
                string description=i switch
                {
                    2=>L("Ein schmaler Pfad zwischen Himmel und Meer. Von der Küste aus wechselt der Blick in die Erdumlaufbahn und folgt den Wolken über dem Wasser.",
                         "A narrow path between sea and sky. From the coast, the view moves into orbit to follow the clouds over the ocean."),
                    0=>L("Das Licht der Dämmerung auf den Bergen. Eine animierte Reise an einen stillen See.",
                         "Twilight settles on the mountains. An animated journey to a quiet lake."),
                    _=>""
                };
                items.Add(new(Item.Key(SourceId,key),SourceId,Kind.Film,titles[i],group,Number:++rank,
                    Details:new(description,(2025-rank).ToString(),group,Runtime:"1:40"),
                    Media:new(Placeholder+"film/"+key+".mp4")));
            }
            items.Add(new(Item.Key(SourceId,"missing-art"),SourceId,Kind.Film,
                L("Als der Winter über das letzte Tal zog und die Nacht noch einmal den Horizont berührte",
                "When winter settled over the last valley and the night touched the horizon one more time"),
                groups[1],Number:++rank,Media:new(Placeholder+"film/winter.mp4")));

            string[] chapters=german?["Aufbruch","Der lange Weg","Jenseits des Passes","Wendepunkt","Neue Perspektiven","Ankunft",
                "Am Grat","Das Hochtal","Über die Grenze","Der letzte Schnee","Ein neuer Pfad","Ins Tal"]
                :["A first step","Crossing the pass","The other side","Turning point","A different view","Arrival",
                "On the ridge","The high valley","Across the border","Last snow","A new trail","Into the valley"];
            string[] flight=german?["Start","Der Aufstieg","Über den Wolken","Landung"]:["Takeoff","The ascent","Above the clouds","Landing"];
            void Series(string slug,int order,int title,int group,string description,string[] names)
            {
                string parent=Item.Key(SourceId,slug);
                items.Add(new(parent,SourceId,Kind.Series,titles[title],groups[group],Number:order,
                    Details:new(description,"2025",groups[group])));
                for(int i=0;i<names.Length;i++)
                {
                    int season=i/6+1, episode=i%6+1;
                    string key=FormattableString.Invariant($"S{season:D2}E{episode:D2}");
                    items.Add(new(Item.Key(SourceId,slug+"-"+key),SourceId,Kind.Episode,$"{titles[title]} · {key} {names[i]}",
                        groups[group],Number:episode,Parent:parent,Details:new(Season:season,Episode:episode,Genre:groups[group],Runtime:"1:40"),
                        Media:new(Placeholder+slug+"/"+key+".mp4")));
                }
            }
            Series("alps",1,1,2,L("Auf alten Wegen durch die Alpen, vom ersten Aufstieg bis ins Tal hinter dem Pass.",
                "Along old trails through the Alps, from the first ascent to the valley beyond the pass."),chapters);
            Series("air",2,8,1,"",flight);

            // Stable IDs preserve favourites and play positions. Merge refreshes the schedule atomically.
            db.Merge(source, items, shows, ct);
        }, ct).ConfigureAwait(false);
    }
}
