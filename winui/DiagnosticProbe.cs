// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.Win32;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Windows.Media.Devices;

namespace AETHER;

internal static class DiagnosticProbe
{
    internal sealed record WindowsFault(DateTimeOffset Utc,int EventId,int? Code);
    internal sealed record SystemInfo(Dictionary<string,string> Values,List<WindowsFault>? ApplicationEvents);
    static string VersionOf(Assembly assembly)=>assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion??"";
    internal static Dictionary<string,string> Build()
    {
        var app=typeof(MainWindow).Assembly;
        string commit=VersionOf(app).Split('+').Last();
        return new(){
            ["AETHER"]=BuildNumber.Current.Label,["Build"]=app.ManifestModule.ModuleVersionId.ToString(),
            ["Commit"]=Regex.IsMatch(commit,@"\A[0-9a-f]{40}\z")?commit:"—",
            ["AETHER ENGINE"]=VersionOf(typeof(Engine.ProgressWatch).Assembly).Split('+')[0],
            ["Engine build"]=typeof(Engine.ProgressWatch).Assembly.ManifestModule.ModuleVersionId.ToString(),
            ["Core build"]=typeof(Diagnosis).Assembly.ManifestModule.ModuleVersionId.ToString(),
            ["Edition"]=Preview.Portable?"Portable":"Installed",
            ["Windows"]=Environment.OSVersion.Version+" · "+RuntimeInformation.OSArchitecture,
            [".NET"]=RuntimeInformation.FrameworkDescription,["WinUI"]=typeof(Microsoft.UI.Xaml.Window).Assembly.GetName().Version?.ToString()??"—"
        };
    }

    [StructLayout(LayoutKind.Sequential)] struct Memory
    {
        internal uint Size,Load;
        internal ulong Total,Available,TotalPage,FreePage,TotalVirtual,FreeVirtual,Extended;
    }
    [DllImport("kernel32.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool GlobalMemoryStatusEx(ref Memory data);

    internal static async Task<SystemInfo> Read(int days,bool includeEvents,CancellationToken cancel,bool hardware=true)
    {
        if(!hardware)return new([],includeEvents?ReadEvents(days):null);
        var values=Build();
        Memory memory=new(){Size=(uint)Marshal.SizeOf<Memory>()};
        if(GlobalMemoryStatusEx(ref memory))values["RAM"]=$"{memory.Available>>20} / {memory.Total>>20} MiB";
        try
        {
            using var cpu=Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if(cpu?.GetValue("ProcessorNameString") is string name&&
                Regex.IsMatch(name.Trim(),@"\A(?:AMD|Intel|Qualcomm|Snapdragon|Microsoft)[A-Za-z0-9()@+ .®™-]{1,112}\z"))
                values["CPU"]=name.Trim();
            // Displays.Inspect includes installed graphics drivers and active
            // signal paths, without monitor serial numbers or device identifiers.
            int g=0,m=0;
            foreach(string item in Displays.Inspect().Split('\n'))
            {
                if(Regex.IsMatch(item,@"\A(?:AMD|ATI|NVIDIA|Intel|Qualcomm|Microsoft)[A-Za-z0-9()@+ .®™-]{1,112}  ·  [0-9.]{3,30}\z"))
                    values[$"GPU {++g}"]=item;
                else if(Regex.IsMatch(item,@"\ADisplay [0-9]{1,3}  ·  [0-9.,—]{1,10} Hz  ·  [0-9]{1,3} bit  ·  (SDR|WCG|HDR|Advanced Color|—)( \(HDR [a-zA-Z]{2,5}\))?\z"))
                    values[$"Display {++m}"]=item;
            }
        }
        catch(Exception){}
        try
        {
            string render=MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default);
            var formats=await AudioEndpoint.Probe(render,cancel).ConfigureAwait(false);
            values["Default audio"]=formats.Description;
        }
        catch(Exception){}
        return new(values,includeEvents?ReadEvents(days):null);
    }

    // Read a bounded set of recent Application events on local Windows only.
    // No raw XML or event message leaves this method. Do not query Security.
    [DllImport("wevtapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern nint EvtQuery(nint session,string path,string query,int flags);
    [DllImport("wevtapi.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool EvtNext(nint query,int size,out nint entry,int timeout,int flags,out int found);
    [DllImport("wevtapi.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool EvtRender(nint context,nint entry,int flags,int size,[Out] byte[]? xml,out int bytes,out int count);
    [DllImport("wevtapi.dll"),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool EvtClose(nint handle);

    static List<WindowsFault>? ReadEvents(int days)
    {
        nint query=0;
        List<WindowsFault> found=[];
        try
        {
            string xpath=$"*[System[(EventID=1000 or EventID=1002 or EventID=1026) and TimeCreated[timediff(@SystemTime)<={days*86400000}]]]";
            query=EvtQuery(0,"Application",xpath,0x201);
            if(query==0)return null;
            XNamespace ns="http://schemas.microsoft.com/win/2004/08/events/event";
            for(int i=0;i<80&&found.Count<8&&EvtNext(query,1,out var entry,80,0,out int n)&&n==1;i++)
            {
                try
                {
                    EvtRender(0,entry,1,0,null,out int size,out _);
                    if(size<2||size>65536)continue;
                    byte[] data=new byte[size];
                    if(!EvtRender(0,entry,1,size,data,out int bytes,out _))continue;
                    var root=XElement.Parse(System.Text.Encoding.Unicode.GetString(data,0,bytes).TrimEnd('\0'));
                    var sys=root.Element(ns+"System");
                    if(!int.TryParse(sys?.Element(ns+"EventID")?.Value,out int id)||
                        !DateTimeOffset.TryParse((string?)sys?.Element(ns+"TimeCreated")?.Attribute("SystemTime"),CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal,out var stamp))continue;
                    var fields=root.Element(ns+"EventData")?.Elements(ns+"Data").ToArray();
                    if(fields==null||fields.Length==0)continue;
                    string? Field(string key)=>fields.FirstOrDefault(e=>(string?)e.Attribute("Name")==key)?.Value;
                    if(id==1026)
                    {
                        if(!Regex.IsMatch(fields[0].Value,@"\A(?:Application|Anwendung): AETHER\.exe(?:\r?\n|\z)",RegexOptions.IgnoreCase))continue;
                    }
                    else if(!"AETHER.exe".Equals(Field("AppName")??fields[0].Value,StringComparison.OrdinalIgnoreCase))continue;
                    if((Field("AppPath")??Field("ExeFileName")) is string path&&
                       !path.Equals(Environment.ProcessPath,StringComparison.OrdinalIgnoreCase))continue;
                    found.Add(new(stamp,id,int.TryParse(Field("ExceptionCode"),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out int code)?code:null));
                }
                finally{EvtClose(entry);}
            }
            return found;
        }
        catch(Exception){return null;}
        finally{if(query!=0)EvtClose(query);}
    }
}
