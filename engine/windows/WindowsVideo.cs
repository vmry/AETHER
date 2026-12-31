using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Playback;

namespace AETHER;

// This window belongs to the isolated worker. The UI owns its clipping parent.
// Only the render thread touches DXGI and the immediate context. The frame
// callback never waits on dispatch, resize, a GPU fence, or a full queue.
internal sealed unsafe partial class WindowsVideo(nint parent,MediaPlayer player,Action<int> failure) : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct SwapDescription
    {
        public int Width,Height,Hz,Denominator,Format,Scan,Scaling,Samples,Quality,Usage,Buffers;
        public nint Window;
        public int Windowed,Effect,Flags;
    }
    [StructLayout(LayoutKind.Sequential)] struct Box { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Message { public nint Window;public uint Id;public nuint W;public nint L;public uint Time;public int X,Y,Private; }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern nint CreateWindowExW(uint ex,string cls,string title,uint flags,int x,int y,int w,int h,nint owner,nint menu,nint instance,nint arg);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint window,nint z,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint window,out Box box);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out Message msg,nint h,uint lo,uint hi,uint remove);
    [DllImport("user32.dll")] static extern nint DispatchMessageW(ref Message msg);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("d3d11.dll",ExactSpelling=true)]
    static extern int D3D11CreateDeviceAndSwapChain(nint adapter,int type,nint software,int flags,nint levels,int count,int sdk,
        ref SwapDescription desc,out nint swap,out nint device,out int level,out nint context);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("d3d11.dll",ExactSpelling=true)]
    static extern int CreateDirect3D11SurfaceFromDXGISurface(nint dxgi,out nint surface);

    [DllImport("user32.dll")] static extern nint GetAncestor(nint window,uint flags);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);

    readonly AutoResetEvent changed=new(false);
    volatile bool stopped, minimized;
    Thread? thread;
    nint window,swap,device,context,buffer;
    IDirect3DSurface? surface;
    int pending,resets,frames,coalesced;
    public int Frames=>Volatile.Read(ref frames);
    public int Coalesced=>Volatile.Read(ref coalesced);
    public int Resets=>Volatile.Read(ref resets);
    public volatile string Mode="auto",Screen="";
    public double Aspect,Zoom=1;
    public int Top,Probes,SourceHeight;
    public double ExpectedFps,Rate;
    int late,skipped,hidden;
    long begin,last;
    int submitted;
    public int Late=>Volatile.Read(ref late);
    public int Skipped=>Volatile.Read(ref skipped);
    public int Hidden=>Volatile.Read(ref hidden);
    public void Skip()=>Interlocked.Increment(ref skipped);
    void Presented()
    {
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        double period=(now-last)/(double)System.Diagnostics.Stopwatch.Frequency;
        if(period>.35||last==0){begin=now;submitted=0;Rate=0;}
        else
        {
            if(ExpectedFps>0&&period*ExpectedFps>1.75)late++;
            double span=(now-begin)/(double)System.Diagnostics.Stopwatch.Frequency;
            submitted++;
            if(span>=1){Volatile.Write(ref Rate,submitted/span);submitted=0;begin=now;}
        }
        last=now;
    }
    public void Start()
    {
        thread=new Thread(Render){Name="AETHER DXGI",IsBackground=true};
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }
    public void Frame()
    {
        if(stopped)return;
        trace?.Callback();
        if(minimized){Interlocked.Increment(ref hidden);return;}
        if(Interlocked.Exchange(ref pending,1)!=0){Interlocked.Increment(ref coalesced);return;}
        changed.Set();
    }
    static nint Method(nint com,int index)=>(*(nint**)com)[index];
    static void Check(int hr)=>Marshal.ThrowExceptionForHR(hr);
    void Create(int width,int height)
    {
        textureWidth=width;textureHeight=height;
        SwapDescription desc=new(){Width=width,Height=height,Denominator=1,Format=useFloat?10:87,Samples=1,
            Usage=0x20|0x10,Buffers=2,Window=window,Windowed=1,Effect=4};
        Check(D3D11CreateDeviceAndSwapChain(0,1,0,0x20,0,0,7,ref desc,out swap,out device,out _,out context));
        ConfigureOutput();
        Guid iid=new("cafcb56c-6ac3-4889-bf47-9e23bbd260ec"); // IDXGISurface
        nint ptr=0;
        var get=(delegate* unmanaged[Stdcall]<nint,uint,Guid*,nint*,int>)Method(swap,9);
        Check(get(swap,0,&iid,&ptr));buffer=ptr;
        Check(CreateDirect3D11SurfaceFromDXGISurface(buffer,out var s));
        try{surface=WinRT.MarshalInterface<IDirect3DSurface>.FromAbi(s);}
        finally{Marshal.Release(s);}
    }
    static void Release(ref nint p){if(p!=0){Marshal.Release(p);p=0;}}
    void Clear()
    {
        Release(ref staging);Release(ref probeSource);pendingMap=false;Levels="";
        trace?.Detach(this);
        surface?.Dispose();surface=null;
        Release(ref buffer);Release(ref swap);Release(ref context);Release(ref device);
    }
    void Render()
    {
        try
        {
            window=CreateWindowExW(0x24,"static","",0x5C000004,0,0,1,1,parent,0,0,0);
            if(window==0)throw new InvalidOperationException();
            int x=-1,y=-1,w=0,h=0,errors=0;
            var root=GetAncestor(parent,2);
            while(!stopped)
            {
                while(PeekMessageW(out var msg,0,0,0,1))DispatchMessageW(ref msg);
                bool next=Interlocked.Exchange(ref pending,0)!=0;
                // Do not copy, probe or flip a hidden surface. Audio and input
                // remain active. Count callbacks separately for the stall monitor.
                if(root!=0&&frames>0&&IsIconic(root))
                {
                    minimized=true;
                    if(next)Interlocked.Increment(ref hidden);
                    last=0;Rate=0;changed.WaitOne(60);continue;
                }
                if(minimized){minimized=false;next=true;}
                if(!GetClientRect(parent,out Box bounds))return;
                double aspect=Volatile.Read(ref Aspect);
                // The WinUI surface stays hidden until the first submitted frame.
                // Bootstrap at display aspect even while the parent is still 1 px.
                if(aspect>0&&(bounds.Right<=1||bounds.Bottom<=1))
                {bounds.Bottom=SourceHeight;bounds.Right=(int)Math.Round(aspect*SourceHeight);}
                if(bounds.Right>1&&bounds.Bottom>1&&aspect>0)
                {
                    int ph=SourceHeight;
                    string mode=Mode;
                    int manual=mode.StartsWith("zoom-")&&int.TryParse(mode.AsSpan(5),out var n)?n:100;
                    double zoom=Engine.Picture.Zoom(aspect,(double)bounds.Right/bounds.Bottom,
                        ph>0?(double)ph/Math.Max(1,ph-2*Top):1,mode,manual);
                    Volatile.Write(ref Zoom,zoom);
                    double height=Math.Min(bounds.Bottom,bounds.Right/aspect)*zoom;
                    int nw=(int)Math.Round(height*aspect),nh=(int)Math.Round(height);
                    int nx=(bounds.Right-nw)/2,ny=(bounds.Bottom-nh)/2;
                    if((nx,ny,nw,nh)!=(x,y,w,h))
                    {
                        SetWindowPos(window,0,nx,ny,nw,nh,0x54);
                        (x,y,w,h)=(nx,ny,nw,nh);Screen=bounds.Right+"x"+bounds.Bottom;
                    }
                    bool linear=(next||swap!=0)&&SelectOutput();
                    if(swap!=0&&linear!=useFloat)next=true;
                    if(next)
                    {
                        try
                        {
                            int tw=(int)Math.Clamp(Math.Round(aspect*ph),2,8192),th=Math.Clamp(ph,2,4320);
                            if(swap!=0&&(tw!=textureWidth||th!=textureHeight||linear!=useFloat))
                            {
                                Clear();lastMode="";
                                DestroyWindow(window);
                                window=CreateWindowExW(0x24,"static","",0x5C000004,x,y,w,h,parent,0,0,0);
                                if(window==0)throw new InvalidOperationException();
                            }
                            if(swap==0){useFloat=linear;Create(tw,th);}
                            trace?.BeginCopy();
                            long start=measure?Stopwatch.GetTimestamp():0;
                            player.CopyFrameToVideoSurface(surface);
                            long copied=measure?Stopwatch.GetTimestamp():0;
                            Probe();
                            long probed=measure?Stopwatch.GetTimestamp():0;
                            var present=(delegate* unmanaged[Stdcall]<nint,uint,uint,int>)Method(swap,8);
                            if(!useFloat)trace?.Stage(this);
                            int result=present(swap,0,0);
                            if(measure)
                            {
                                copyTicks+=copied-start;
                                probeTicks+=probed-copied;
                                presentTicks+=Stopwatch.GetTimestamp()-probed;
                            }
                            if(!useFloat)trace?.Submitted(this,result);
                            Check(result);
                            Interlocked.Increment(ref frames);Presented();errors=0;
                        }
                        catch(Exception ex)
                        {
                            if(useFloat){failedFloat=true;nextOutput=0;useFloat=false;}
                            Clear();Interlocked.Increment(ref resets);
                            if(++errors>2){failure(ex.HResult);return;}
                        }
                    }
                }
                else if(next)Interlocked.Exchange(ref pending,1);
                if(trace?.Poll(this)==true)trace.AwaitSignal(changed);
                else changed.WaitOne(24);
            }
        }
        catch(Exception ex){if(!stopped)failure(ex.HResult);}
        finally{Clear();trace?.Dispose();if(window!=0)DestroyWindow(window);}
    }
    // Copy only the 64 columns actually consumed by Picture.Border. Poll on
    // a later decoded frame instead of synchronizing the renderer with a GPU
    // readback. The resource lifetime is bound to the swap chain.
    [StructLayout(LayoutKind.Sequential)] struct Region{public int X,Y,Z,Right,Bottom,Back;}
    nint probeSource,staging;
    bool pendingMap;
    byte[]? toneGrid;
    int MeasureBorder(Mapping data,int height)
    {
        ReadLevels(data);
        if(!useFloat)return Engine.Picture.BorderColumns(
            new ReadOnlySpan<byte>((void*)data.Pointer,checked(data.Pitch*height)),height,data.Pitch);
        // Express scRGB in sRGB code values for the same near-black tests.
        // This small readback never participates in actual presentation.
        int length=height*256;
        if(toneGrid==null||toneGrid.Length<length)toneGrid=new byte[length];
        for(int y=0;y<height;y++)
        {
            Half* row=(Half*)((byte*)data.Pointer+y*data.Pitch);
            for(int x=0;x<256;x+=4)
            {
                float v=Math.Max((float)row[x],Math.Max((float)row[x+1],(float)row[x+2]));
                toneGrid[y*256+x]=(byte)(v>=.081f?81:v>=.0097f?25:v>=.0086f?23:v>=.0056f?17:v>=.0044f?14:0);
            }
        }
        return Engine.Picture.BorderColumns(toneGrid,height,256);
    }
    [StructLayout(LayoutKind.Sequential)] struct Texture
    {
        public int Width,Height,Mips,Count,Format,Samples,Quality,Usage,Bind,Access,Misc;
    }
    [StructLayout(LayoutKind.Sequential)] struct Mapping { public nint Pointer;public int Pitch,Depth; }
    long nextProbe;
    int candidate=-1,repeat,textureWidth,textureHeight;
    string lastMode="";
    void Probe()
    {
        long now=Environment.TickCount64;
        if(lastMode!=Mode)
        {
            pendingMap=false;Top=Probes=repeat=0;candidate=-1;nextProbe=0;lastMode=Mode;
        }
        if((!pendingMap&&now<nextProbe)||Mode is not ("auto" or "fill")||Aspect>=2.34||textureWidth<256||textureHeight<160)return;
        int height=textureHeight;
        if(!pendingMap)
        {
            nextProbe=now+(Probes<6?(height>1440?650:400):Top>0?1700:7500);
            if(probeSource==0&&Marshal.QueryInterface(buffer,new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"),out probeSource)<0)return;
            if(staging==0)
            {
                Texture desc=new(){Width=64,Height=height,Mips=1,Count=1,Format=useFloat?10:87,Samples=1,Usage=3,Access=0x20000};
                var create=(delegate* unmanaged[Stdcall]<nint,Texture*,nint,nint*,int>)Method(device,5);
                nint resource=0;
                if(create(device,&desc,0,&resource)<0)return;
                staging=resource;
            }
            var copy=(delegate* unmanaged[Stdcall]<nint,nint,uint,uint,uint,uint,nint,uint,Region*,void>)Method(context,46);
            for(int x=0;x<64;x++)
            {
                int col=(2*x+1)*textureWidth/128;
                Region box=new(){X=col,Right=col+1,Bottom=height,Back=1};
                copy(context,staging,0,(uint)x,0,0,probeSource,0,&box);
            }
            probeBytes+=64L*height*(useFloat?8:4);
            pendingMap=true;
            return;
        }
        Mapping data=default;
        var map=(delegate* unmanaged[Stdcall]<nint,nint,int,int,int,Mapping*,int>)Method(context,14);
        int status=map(context,staging,0,1,0x100000,&data);
        if(status==unchecked((int)0x887A000A)){busyMaps++;return;}
        pendingMap=false;
        if(status<0)return;
        int edge;
        try{edge=MeasureBorder(data,height);}
        finally
        {
            var unmap=(delegate* unmanaged[Stdcall]<nint,nint,int,void>)Method(context,15);
            unmap(context,staging,0);
        }
        {
            Probes++;
            if(edge<0){candidate=-1;repeat=0;return;}
            if(candidate>=0&&Math.Abs(candidate-edge)<=2){candidate=Math.Min(candidate,edge);repeat++;}
            else{candidate=edge;repeat=1;}
            if(repeat>=(edge==0?2:3))Top=candidate;
            // Stabilise a likely positive crop before an early pause. Require three
            // distinct frame probes and retain the slower cadence for 4K readback.
            if(candidate!=Top)nextProbe=now+(height<=1080&&Probes<4?110:380);
        }

    }
    public void Dispose()
    {
        stopped=true;changed.Set();
        thread?.Join(600);
    }
}
