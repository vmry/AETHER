using Microsoft.Data.Sqlite;
using System.Collections.Concurrent;

namespace AETHER;

internal sealed record GuideLine(string Station,string Title,string Channel,bool Assigned,bool Covered);
internal sealed record GuideChoice(string Channel,string Label,string Programme);
internal sealed record GuideOverview(List<GuideLine> Lines,List<GuideChoice> Choices,long Updated)
{
    internal int Covered=>Lines.Count(x=>x.Covered);
}

// The raw provider ID, the computed match and the user override have
// different lifetimes. A guide refresh must not rewrite a user override.
internal sealed partial class Library
{
    internal GuideOverview Coverage(string source)
    {
        using var c=Open();
        using var view=c.BeginTransaction(deferred:true);
        var now=Clock.Now;
        var choices=c.Read("""
            SELECT g.channel,coalesce(l.name,''),g.title,min(g.start)
            FROM guide g LEFT JOIN guideLabels l ON l.src=g.src AND l.channel=g.channel
            WHERE g.src=@p0 AND g.end>@p1 GROUP BY g.channel ORDER BY 2 COLLATE NOCASE,1
            """,r=>new GuideChoice(r.GetString(0),r.GetString(1),r.GetString(2)),source,now);
        var active=choices.Select(t=>t.Channel).ToHashSet(StringComparer.Ordinal);
        var lines=c.Read("""
            SELECT id,coalesce(alias,title),coalesce(mapping,epg,''),mapping IS NOT NULL
            FROM items WHERE src=@p0 AND active=1 AND hidden=0 AND kind=0 ORDER BY coalesce(rank,num),rowid
            """,r=>new GuideLine(r.GetString(0),r.GetString(1),r.GetString(2),r.GetBoolean(3),active.Contains(r.GetString(2))),source);
        return new(lines,choices,GuideSource(c,source).GuideUpdated);
    }

    Source GuideSource(SqliteConnection c,string id)=>c.One("SELECT data FROM sources WHERE id=@p0",id) is byte[] data
        ? Reveal<Source>(data,"src"+id) : throw new Fault("sourceGone");

    internal void AssignGuide(string source,string station,string? channel)
    {
        using var c=Open();
        if(c.Run("""
            UPDATE items SET mapping=@p2 WHERE id=@p0 AND src=@p1 AND kind=0 AND active=1
            AND (@p2 IS NULL OR EXISTS (SELECT 1 FROM guide WHERE src=@p1 AND channel=@p2 AND end>@p3))
            """,station,source,channel,Clock.Now)!=1)throw new Fault("guideEmpty");
    }

    internal void GuideInterval(string id,int hours)
    {
        if(hours is not (0 or 1 or 3 or 6 or 12 or 24 or 48))throw new ArgumentOutOfRangeException(nameof(hours));
        using var c=Open();using var tx=c.BeginTransaction();
        var source=GuideSource(c,id);
        Save(source with{GuideHours=hours,ListingsEnabled=hours>0||source.ListingsEnabled},c);
        tx.Commit();
    }

    internal static void GuideKeys(SqliteConnection c,string id)
    {
        c.Run("""
            DELETE FROM guideIds WHERE src=@p0;
            INSERT INTO guideIds SELECT src,id,epg FROM items WHERE src=@p0 AND active=1 AND kind=0;
            """,id);
    }

    internal void ApplyGuide(Source expected,Source changed,Importer.GuideBatch batch,CancellationToken ct,
        SqliteConnection? importing=null)
    {
        using var own=importing==null?Open():null;
        var c=importing??own!;
        using var tx=own?.BeginTransaction();
        if(importing==null && GuideSource(c,expected.Id)!=expected)throw new Fault("guideChanged");
        string id=changed.Id;
        var now=Clock.Now;
        var active=batch.Shows.Where(x=>x.End>now).Select(x=>x.Channel).ToHashSet(StringComparer.Ordinal);
        if(active.Count==0)throw new Fault("guideEmpty");
        var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        c.Run("DELETE FROM guideLabels WHERE src=@p0",id);
        using var label=c.Cmd("INSERT INTO guideLabels VALUES(@p0,@p1,@p2)",id,"","");
        foreach(var (channel,title) in batch.Labels)
        {
            ct.ThrowIfCancellationRequested();
            label.Parameters[1].Value=channel;label.Parameters[2].Value=title;label.ExecuteNonQuery();
            if(title.Length!=0 && !names.TryAdd(title,channel))names[title]="";
        }
        // Older databases may have no guideIds row yet. Capture their last
        // known provider key before making the first automatic choice.
        c.Run("""
            INSERT OR IGNORE INTO guideIds SELECT src,id,epg FROM items WHERE src=@p0 AND active=1 AND kind=0
            """,id);
        var stations=c.Read("""
            SELECT i.id,i.title,g.supplied,i.mapping FROM items i JOIN guideIds g ON g.src=i.src AND g.item=i.id
            WHERE i.src=@p0 AND i.kind=0 AND i.active=1
            """,r=>(Item:r.GetString(0),Title:r.GetString(1),Key:r.GetString(2),Manual:r.IsDBNull(3)?null:r.GetString(3)),id);
        using var change=c.Cmd("UPDATE items SET epg=@p0 WHERE id=@p1","","");
        bool hadGuide=c.One("SELECT 1 FROM guide WHERE src=@p0 AND end>@p1 LIMIT 1",id,now)!=null;
        var ambiguous=stations.GroupBy(x=>x.Title,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1)
            .Select(g=>g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int covered=0;
        foreach(var station in stations)
        {
            ct.ThrowIfCancellationRequested();
            string selected=active.Contains(station.Key)?station.Key:ambiguous.Contains(station.Title)?"":names.GetValueOrDefault(station.Title,"");
            if(active.Contains(station.Manual??selected))covered++;
            change.Parameters[0].Value=selected;
            change.Parameters[1].Value=station.Item;
            change.ExecuteNonQuery();
        }
        // Never displace a useful guide with an unrelated provider feed.
        // On first import an unmatched feed remains available for manual mapping.
        if(covered==0 && (changed.SharedGuide.Length>0 || hadGuide))throw new Fault("guideMismatch");
        c.Run("DELETE FROM guide WHERE src=@p0",id);
        using var add=c.Cmd("INSERT OR IGNORE INTO guide VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6)",id,"",0L,0L,"","","");
        add.Prepare();
        foreach(var show in batch.Shows)
        {
            ct.ThrowIfCancellationRequested();
            add.Parameters[1].Value=show.Channel;add.Parameters[2].Value=show.Start;add.Parameters[3].Value=show.End;
            add.Parameters[4].Value=show.Name;add.Parameters[5].Value=show.Body;add.Parameters[6].Value=show.Genre;
            add.ExecuteNonQuery();
        }
        Save(changed with{GuideUpdated=Clock.Now},c);
        ct.ThrowIfCancellationRequested();
        tx?.Commit();
    }

    internal Importer.GuideBatch LocalGuide(string source,CancellationToken ct)
    {
        using var c=Open();using var read=c.BeginTransaction(deferred:true);
        var provider=GuideSource(c,source);
        if(!provider.Enabled||provider.SharedGuide.Length!=0)throw new Fault("guideMismatch");
        var copy=new Importer.GuideBatch();
        foreach(var (id,name) in c.Read("SELECT channel,name FROM guideLabels WHERE src=@p0",r=>(r.GetString(0),r.GetString(1)),source))
            copy.Labels[id]=name;
        using var rows=c.Cmd("SELECT * FROM guide WHERE src=@p0 LIMIT 750001",source);
        using var reader=rows.ExecuteReader();
        while(reader.Read()){ct.ThrowIfCancellationRequested();copy.Shows.Add(ReadShow(reader));}
        if(copy.Shows.Count>750000)throw new Fault("tooLarge");
        return copy;
    }
}

internal sealed partial class Importer
{
    internal sealed class GuideBatch
    {
        internal readonly Dictionary<string,string> Labels=new(StringComparer.Ordinal);
        internal readonly List<Show> Shows=[];
    }
    readonly ConcurrentDictionary<string,byte> refreshing=new();
    sealed class Reservation(ConcurrentDictionary<string,byte> active,string id):IDisposable
    {
        public void Dispose()=>active.TryRemove(id,out _);
    }
    IDisposable ReserveGuide(string id)=>refreshing.TryAdd(id,0)?new Reservation(refreshing,id):throw new Fault("guideBusy");
    internal bool LoadingGuide(string id)=>refreshing.ContainsKey(id);
    static readonly Regex TvLink=new(@"(?:^|\s)(?:x-tvg-url|url-tvg)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s]+))",
        RegexOptions.NonBacktracking|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    // A redirect and a playlist header are both untrusted. Foreign guides
    // receive no source credentials, including those embedded in a redirect.
    internal static Func<Uri,bool> GuidePolicy(Source source)
    {
        Uri? provider=Uri.TryCreate(source.Address,UriKind.Absolute,out var parsed)&&parsed.Scheme is "http" or "https"?parsed:null;
        List<string> secrets=[source.User,source.Password];
        foreach(var pair in (provider?.Query??"").TrimStart('?').Split('&'))
        {
            var a=pair.Split('=',2);
            if(a.Length==2&&Uri.UnescapeDataString(a[0]).ToLowerInvariant() is "user" or "username" or "password" or "pass" or "token" or "key" or "auth" or "access_token" or "api_key" or "apikey" or "signature")
                secrets.Add(Uri.UnescapeDataString(a[1]));
        }
        return target=>{
            if(provider!=null&&Network.Same(provider,target))return true;
            var text=Uri.UnescapeDataString(target.AbsoluteUri);
            if(Regex.IsMatch(text,@"[?&](?:username|password|user|pass|auth)=",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return false;
            return !secrets.Any(secret=>secret.Length>0&&text.Contains(secret,StringComparison.Ordinal));
        };
    }

    internal static string PlaylistGuide(Source s,byte[] buffer,Uri? final,CancellationToken cancel)
    {
        string header="";
        using var reader=new StreamReader(new MemoryStream(buffer),Encoding.UTF8,true);
        while(reader.ReadLine() is { } raw)
        {
            cancel.ThrowIfCancellationRequested();
            string line=raw.Trim();
            if(line.StartsWith("#EXT-X-",StringComparison.OrdinalIgnoreCase))return "";
            if(header.Length==0&&line.Length<=32768&&line.StartsWith("#EXTM3U",StringComparison.OrdinalIgnoreCase))header=line;
        }
        var allowed=GuidePolicy(s);
        Uri? root=final;
        if(root==null && Uri.TryCreate(s.Address,UriKind.Absolute,out var address)&&address.Scheme is "http" or "https")root=address;
        List<string> links=[];
        foreach(Match match in TvLink.Matches(header))
        {
            string value=match.Groups[1].Value+match.Groups[2].Value+match.Groups[3].Value;
            foreach(string path in value.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
            {
                if(links.Count>=16 || path.Length>8192||path.Any(char.IsControl)||path.Contains('\\'))continue;
                try
                {
                    if(root==null&&Network.Local(s.Address)&&Path.GetFileName(path)==path&&
                        Path.GetExtension(path).ToLowerInvariant() is ".xml" or ".xmltv" or ".zip" or ".gz" && !path.Contains(':'))
                    {
                        var local=Path.Combine(Path.GetDirectoryName(s.Address)!,path);
                        if(File.Exists(local)&&!File.GetAttributes(local).HasFlag(FileAttributes.ReparsePoint))links.Add(local);
                    }
                    else if(Uri.TryCreate(root,path,out var uri)&&allowed(Network.Url(uri.AbsoluteUri,s.AllowLan)))
                        links.Add(uri.AbsoluteUri);
                }
                catch(Exception e)when(Fault.Recoverable(e)){ }
            }
        }
        return string.Join('\n',links.Distinct(StringComparer.Ordinal));
    }

    async Task<GuideBatch> DownloadGuide(Source s,CancellationToken ct,IProgress<int>? progress)
    {
        if(s.SharedGuide.Length>0 && s.Guides.Length==0)
            return library.LocalGuide(s.SharedGuide,ct);
        string guides=s.Guides.Length>0?s.Guides:s.Type==SourceType.Xtream
            ? s.Address.TrimEnd('/')+"/xmltv.php?username="+Uri.EscapeDataString(s.User)+"&password="+Uri.EscapeDataString(s.Password)
            :s.GuideHints;
        var paths=guides.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToArray();
        if(paths.Length==0)throw new Fault("guideNone");
        if(paths.Length>16)throw new Fault("tooLarge");
        var batch=new GuideBatch();
        var permit=GuidePolicy(s);
        foreach(var path in paths)
        {
            bool local=s.Guides.Length>0||Network.Local(s.Address);
            if(s.Guides.Length==0&&local&&Network.Local(path)&&
                (Path.GetDirectoryName(path)!=Path.GetDirectoryName(s.Address)||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))
                throw new Fault("blocked");
            var (data,_)=await network.Document(path,s,ct,80*1024*1024,local,permit:permit).ConfigureAwait(false);
            var shows=Xml(s,data,settings.Retention,ct,progress:progress,channelName:(id,name)=>{
                if(batch.Labels.Count>=250000)throw new Fault("tooLarge");
                batch.Labels.TryAdd(id,name);
            });
            if(!shows.Any(x=>x.End>Clock.Now))throw new Fault("guideEmpty");
            if(batch.Shows.Count+shows.Count>750000)throw new Fault("tooLarge");
            batch.Shows.AddRange(shows);
        }
        return batch;
    }

    async Task<Stats> ImportWithGuide(Source s,List<Item> items,int invalid,int duplicates,CancellationToken ct,IProgress<int>? progress)
    {
        GuideBatch? batch=null;
        string warning="";
        if(s.ListingsEnabled&&items.Any(x=>x.Kind==Kind.Live))
        {
            try{batch=await DownloadGuide(s,ct,progress).ConfigureAwait(false);}
            catch(Exception e)when(Fault.Recoverable(e))
            {
                ct.ThrowIfCancellationRequested();
                warning=e is Fault{Message:"guideNone"}?"guideNone":"guideFailed";
                if(library.Count(s.Id)>0&&library.Coverage(s.Id).Choices.Count>0)throw new Fault(warning);
            }
        }
        progress?.Report(-1);
        var saved=s with{Updated=Clock.Now};
        library.Merge(saved,items,null,ct,beforeCommit:c=>{
            Library.GuideKeys(c,s.Id);
            if(batch!=null)library.ApplyGuide(saved,saved,batch,ct,c);
        });
        return new(items.Count,duplicates,invalid,batch?.Shows.Count??0,warning);
    }

    internal async Task<GuideOverview> RefreshListings(string id,CancellationToken ct,bool discover=false,
        string? manual=null,string? reuse=null)
    {
        using var reservation=ReserveGuide(id);
        var source=library.Sources().First(x=>x.Id==id);
        var next=source with{ListingsEnabled=true};
        if(manual!=null)next=next with{Guides=manual,SharedGuide=""};
        if(reuse!=null)next=next with{Guides="",SharedGuide=reuse};
        if(next.Type==SourceType.Playlist&&next.Guides.Length==0&&next.SharedGuide.Length==0&&(discover||next.GuideHints.Length==0))
        {
            var (data,location)=await network.Document(next.Address,next,ct,local:true,permit:GuidePolicy(next)).ConfigureAwait(false);
            next=next with{GuideHints=PlaylistGuide(next,data,location,ct)};
        }
        var batch=await DownloadGuide(next,ct,null).ConfigureAwait(false);
        library.ApplyGuide(source,next,batch,ct);
        return library.Coverage(id);
    }
}
