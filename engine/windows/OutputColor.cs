using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Globalization;
namespace AETHER;

internal sealed unsafe partial class WindowsVideo
{
    // DXGI_OUTPUT_DESC1 (x64). Do not use the primary display's capabilities
    // for a video on another monitor, or infer HDR from the link bit depth.
    [StructLayout(LayoutKind.Sequential)] struct OutputDesc
    {
        public fixed char Name[32];
        public Box Desktop;
        public int Attached,Rotation;
        public nint Monitor;
        public uint Bits,Space;
        public fixed float Chromaticity[8];
        public float Min,Peak,Full;
    }
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("dxgi.dll",ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int CreateDXGIFactory1(in Guid iid,out nint factory);
    public volatile bool HdrSource;
    public volatile string Signal="",ColorTarget="",Levels="";
    long nextOutput;
    nint monitor;
    bool useFloat,failedFloat,haveOutput,lastSource;
    public string Profile=>measure?FormattableString.Invariant(
        $"{frames},{copyTicks},{probeTicks},{presentTicks},{probeBytes},{busyMaps},{Stopwatch.Frequency}"):"";
    readonly bool measure=Environment.GetEnvironmentVariable("AETHER_QA_QUIET")=="1"&&
        Environment.GetEnvironmentVariable("AETHER_QA_PROFILE")=="1";
    long copyTicks,probeTicks,presentTicks,probeBytes,busyMaps;
    static bool Describe(nint display,out OutputDesc desc)
    {
        desc=default;
        if(display==0||CreateDXGIFactory1(new Guid("770aae78-f26f-4dba-a829-253c83d1b387"),out nint factory)<0)return false;
        nint adapter=0,output=0,six=0;
        try
        {
            var enumerate=(delegate* unmanaged[Stdcall]<nint,uint,nint*,int>)Method(factory,12);
            for(uint i=0;i<32&&enumerate(factory,i,&adapter)>=0;i++)
            {
                var outputs=(delegate* unmanaged[Stdcall]<nint,uint,nint*,int>)Method(adapter,7);
                for(uint j=0;j<64&&outputs(adapter,j,&output)>=0;j++)
                {
                    if(Marshal.QueryInterface(output,new Guid("068346e8-aaec-4b84-add7-137f513f77a1"),out six)>=0)
                    {
                        OutputDesc d=default;
                        var read=(delegate* unmanaged[Stdcall]<nint,OutputDesc*,int>)Method(six,27);
                        if(read(six,&d)>=0&&d.Attached!=0&&d.Monitor==display){desc=d;return true;}
                        Release(ref six);
                    }
                    Release(ref output);
                }
                Release(ref adapter);
            }
            return false;
        }
        finally{Release(ref six);Release(ref output);Release(ref adapter);Release(ref factory);}
    }
    bool SelectOutput()
    {
        long now=Environment.TickCount64;
        bool hdr=HdrSource;
        if(now<nextOutput&&hdr==lastSource)return useFloat;
        var current=MonitorFromWindow(parent,2);
        nextOutput=now+600;
        if(haveOutput&&monitor==current&&!hdr&&!lastSource)return false;
        if(current!=monitor||hdr!=lastSource){failedFloat=false;monitor=current;lastSource=hdr;}
        haveOutput=Describe(current,out var desc);
        if(haveOutput&&desc.Space!=12)failedFloat=false;
        Signal=haveOutput?(desc.Space==12?"HDR PQ BT.2020":desc.Space==0?"SDR G22 BT.709":"DXGI "+desc.Space)+
            " · "+desc.Bits+" bpc":"";
        nextOutput=now+(hdr?1500:700);
        return hdr&&haveOutput&&desc.Space==12&&!failedFloat;
    }
    // A linear scRGB swap chain delegates conversion to the active Windows
    // display. Never tag a tone-mapped BGRA texture as HDR10.
    void ConfigureOutput()
    {
        if(!useFloat){ColorTarget=failedFloat?"SDR BGRA8 (fallback)":"SDR BGRA8";return;}
        Check(Marshal.QueryInterface(swap,new Guid("94d99bdb-f1f8-4ab0-b236-7da0170edab1"),out var chain));
        try
        {
            uint supported=0;
            var query=(delegate* unmanaged[Stdcall]<nint,int,uint*,int>)Method(chain,37);
            var set=(delegate* unmanaged[Stdcall]<nint,int,int>)Method(chain,38);
            Check(query(chain,1,&supported));
            if((supported&1)==0)throw new NotSupportedException();
            Check(set(chain,1));
            ColorTarget="scRGB FP16 · G10 P709";
        }
        finally{Release(ref chain);}
    }
    // Numeric readings for the synthetic eight-step chart in a QA session.
    // No recording of the desktop, display name or source location.
    void ReadLevels(Mapping data)
    {
        if(!measure||textureWidth!=960||textureHeight!=540||Levels.Length!=0)return;
        var values=new string[8];
        for(int i=0;i<8;i++)
        {
            int k=(i*8+4)*4;
            byte* row=(byte*)data.Pointer+250*data.Pitch;
            values[i]=(useFloat?(float)((Half*)row)[k+1]:row[k+1]/255f).ToString("F5",CultureInfo.InvariantCulture);
        }
        Levels=string.Join(",",values);
    }
}
