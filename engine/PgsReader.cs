using System.Buffers.Binary;
using System.IO.Compression;
namespace AETHER.Engine;

// A display set of PGS packets. Reassemble the first presentation object;
// unsupported objects, invalid runs and incomplete palettes produce no overlay.
internal sealed class PgsReader
{
    readonly uint[] palette=new uint[256];
    readonly MemoryStream encoded=new();
    int width,height,id=-1,selected=-1,remaining=6<<20;
    bool complete;
    static int U(ReadOnlySpan<byte> p)=>BinaryPrimitives.ReadUInt16BigEndian(p);
    public void ReadFile(Stream input, CaptionStream target)
    {
        byte[] head=new byte[13];
        while(input.Position<input.Length)
        {
            input.ReadExactly(head);
            if(head[0]!='P'||head[1]!='G')throw new InvalidDataException();
            byte[] data=new byte[U(head.AsSpan(11))];input.ReadExactly(data);
            Accept(head[10],data,BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(2))/90000d,0,target);
        }
    }
    public void ReadPacket(ReadOnlySpan<byte> input,double time,double length,CaptionStream target)
    {
        while(input.Length>=3)
        {
            int n=U(input[1..]);if(n>input.Length-3)return;
            Accept(input[0],input.Slice(3,n),time,length,target);input=input[(n+3)..];
        }
    }
    void Accept(int kind,ReadOnlySpan<byte> data,double time,double length,CaptionStream target)
    {
        static uint Clamp(double x)=>(uint)Math.Clamp((int)Math.Round(x),0,255);
        switch(kind)
        {
            case 0x14:
                for(int i=2;i+5<=data.Length;i+=5)
                {
                    int y=data[i+1]-16,r=data[i+2]-128,b=data[i+3]-128;
                    uint a=data[i+4];
                    palette[data[i]]=(a<<24)|(Clamp(1.164*y+1.793*r)*a/255<<16)|
                        (Clamp(1.164*y-.213*b-.533*r)*a/255<<8)|Clamp(1.164*y+2.112*b)*a/255;
                }
                break;
            case 0x16 when data.Length>=11:
                selected=data[10]>0&&data.Length>=13?U(data[11..]):-1;
                if(selected==-1)target.Add(new(time,time+12,""));
                break;
            case 0x15 when data.Length>=4:
                if(U(data)!=selected)return;
                if((data[3]&128)!=0)
                {
                    if(data.Length<11)return;
                    width=U(data[7..]);height=U(data[9..]);id=selected;
                    encoded.SetLength(0);complete=false;data=data[3..];
                    if(width is >0 and <=4096&&height is >0 and <=1080&&width*height<=1500000)
                        encoded.Write(data[8..]);
                    else id=-1;
                    complete=(data[0]&64)!=0;
                }
                else if(id==selected&&encoded.Length<1048576){encoded.Write(data[4..]);complete=(data[3]&64)!=0;}
                break;
            case 0x80 when complete&&selected>=0&&id==selected&&remaining>0:
                if(Render() is {} picture&&picture.Length<=120000)
                {
                    remaining-=picture.Length;
                    target.Add(new(time,time+(length>0?length:12),"",picture));
                }
                complete=false;
                break;
        }
    }
    string? Render()
    {
        var pixels=new uint[width*height];var d=encoded.GetBuffer();
        int at=0,x=0,y=0;
        while(at<encoded.Length&&y<height)
        {
            int color=d[at++],len=1;
            if(color==0)
            {
                if(at>=encoded.Length)return null;
                int flags=d[at++];
                if(flags==0){x=0;y++;continue;}
                len=flags&63;
                if((flags&64)!=0){if(at>=encoded.Length)return null;len=(len<<8)|d[at++];}
                if((flags&128)!=0){if(at>=encoded.Length)return null;color=d[at++];}
            }
            if(len<1||x+len>width)return null;
            Array.Fill(pixels,palette[color],y*width+x,len);x+=len;
        }
        if(y!=height)return null;
        using var buffer=new MemoryStream();
        using(var z=new ZLibStream(buffer,CompressionLevel.Fastest,true))z.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pixels.AsSpan()));
        return width+"x"+height+":"+Convert.ToBase64String(buffer.ToArray());
    }
}
