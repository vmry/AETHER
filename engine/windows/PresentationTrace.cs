using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AETHER;

internal sealed unsafe partial class WindowsVideo
{
    // Test charts only. No path, URL, image, arbitrary pixel data or audio is logged.
    readonly PresentationTrace? trace =
        Environment.GetEnvironmentVariable("AETHER_QA_QUIET") == "1" &&
        Environment.GetEnvironmentVariable("AETHER_QA_FRAMES") == "1" ? new() : null;

    sealed class PresentationTrace : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Rectangle3D { public uint Left, Top, Front, Right, Bottom, Back; }
        [StructLayout(LayoutKind.Sequential)]
        struct Statistics
        {
            public uint PresentCount, PresentRefreshCount, SyncRefreshCount;
            public long SyncQPCTime, SyncGPUTime;
        }

        // Local one-shot kernel timer for the diagnostic process only. Does
        // not alter the Windows timer period or pace non-test presentation.
        readonly PresentationTimer? timer =
            Environment.GetEnvironmentVariable("AETHER_QA_TIMER") == "1" ? PresentationTimer.Create() : null;
        public void AwaitSignal(AutoResetEvent changed)
        {
            if (timer?.Wait(changed) != true) changed.WaitOne(3);
        }

        StreamWriter? log;
        nint staging, source;
        bool active, disabled;
        int callbacks, sequence, rows, epoch, bits, step, readStatus;
        long callbackTime, copyTime, presentTime, pollUntil;
        uint previousPresented;
        int previousStatus = int.MinValue;
        readonly string? chart = Environment.GetEnvironmentVariable("AETHER_QA_CHART");

        static long Ticks() => Stopwatch.GetTimestamp();
        static long To100ns(long ticks) => (long)Math.Round(ticks * (10_000_000d / Stopwatch.Frequency));

        public void Callback()
        {
            Interlocked.Increment(ref callbacks);
            Volatile.Write(ref callbackTime, Ticks());
        }
        public void BeginCopy() => copyTime = Ticks();

        bool Attach(WindowsVideo video)
        {
            if (log == null)
            {
                string name = $"AETHER-Present-{Environment.ProcessId}-{Ticks()}.csv";
                log = new StreamWriter(new FileStream(name, FileMode.CreateNew, FileAccess.Write, FileShare.Read), Encoding.ASCII);
                log.WriteLine("Event,Epoch,Submit,Width,Height,Callback100ns,Copy100ns,Present100ns,Return100ns,Sample100ns,Number,UncertainBits,ReadHr,ReadUs,PresentHr,LastHr,LastPresent,StatsHr,PresentCount,PresentRefreshCount,SyncRefreshCount,Sync100ns,Callbacks,Coalesced,Skipped,Hidden,Resets");
                log.Flush();
            }
            epoch++;
            active = true;
            previousStatus = int.MinValue;
            previousPresented = 0;
            (bits, step) = (video.textureWidth,chart) switch
            {
                (640,"loop") => (8,28),
                (640,_) => (7,30),
                (1280,"sync") => (1,1),
                _ => (9,36)
            };
            Guid iid = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); // ID3D11Texture2D
            readStatus = Marshal.QueryInterface(video.buffer, in iid, out source);
            if (readStatus < 0) return false;
            var desc = new Texture
            {
                Width = step * (bits - 1) + 1, Height = 1, Mips = 1, Count = 1,
                Format = 87, Samples = 1, Usage = 3, Access = 0x20000
            };
            var create = (delegate* unmanaged[Stdcall]<nint,Texture*,nint,nint*,int>)Method(video.device,5);
            nint dst = 0;
            readStatus = create(video.device, &desc, 0, &dst);
            staging = dst;
            return readStatus >= 0;
        }

        public void Stage(WindowsVideo video)
        {
            if (disabled || (video.textureWidth, video.textureHeight) is not ((640,360) or (1280,720))) return;
            try
            {
                if (!active) Attach(video);
                if (staging != 0 && source != 0)
                {
                    (uint x,uint y) = bits switch
                    {
                        1 => (967u,340u), // sync chart above the text
                        7 => (55u,chart=="rgb"?301u:282u),
                        8 => (54u,278u),
                        _ => (916u,625u)
                    };
                    var box = new Rectangle3D { Left = x, Top = y, Right = x + (uint)((bits - 1) * step + 1), Bottom = y + 1, Back = 1 };
                    var copy = (delegate* unmanaged[Stdcall]<nint,nint,uint,uint,uint,uint,nint,uint,Rectangle3D*,void>)Method(video.context,46);
                    copy(video.context, staging, 0, 0, 0, 0, source, 0, &box);
                }
                presentTime = Ticks();
            }
            catch { disabled = true; }
        }

        int Number(WindowsVideo video, out int uncertain)
        {
            uncertain = 0;
            if (staging == 0) return -1;
            var map = (delegate* unmanaged[Stdcall]<nint,nint,int,int,int,Mapping*,int>)Method(video.context,14);
            Mapping data = default;
            readStatus = map(video.context, staging, 0, 1, 0, &data);
            if (readStatus < 0) return -1;
            try
            {
                int width = (bits - 1) * step + 1, id = 0;
                if (data.Pointer == 0 || data.Pitch < width * 4) return -1;
                ReadOnlySpan<byte> row = new((void*)data.Pointer, width * 4);
                for (int i = 0; i < bits; i++)
                {
                    int green = row[i * step * 4 + 1];
                    if(bits==1) return row[2]>190 && green is >60 and <185 && row[0]<155 ? 1:0;
                    if (green is > 105 and < 175) uncertain++;
                    id = (id << 1) | (green >= 145 ? 1 : 0);
                }
                return id;
            }
            finally
            {
                var unmap = (delegate* unmanaged[Stdcall]<nint,nint,int,void>)Method(video.context,15);
                unmap(video.context, staging, 0);
            }
        }

        public void Submitted(WindowsVideo video, int result)
        {
            if (!active || disabled) return;
            try
            {
                long returned = Ticks();
                var last = (delegate* unmanaged[Stdcall]<nint,uint*,int>)Method(video.swap,17);
                uint present = 0;
                int status = last(video.swap, &present);
                long beforeRead = Ticks();
                int id = Number(video, out int unclear);
                long micros = To100ns(Ticks() - beforeRead) / 10;
                sequence++;
                // The stats for a flip-model present typically arrive later. Keep
                // polling through the tail even if there is no more decoder callback.
                pollUntil = returned + Stopwatch.Frequency / 4;
                Snapshot(video, true, returned, id, unclear, micros, result, status, present);
            }
            catch { disabled = true; }
        }

        void Snapshot(WindowsVideo video, bool submit, long returned, int id, int unclear, long micros,
            int result, int status, uint present)
        {
            Statistics stats = default;
            var query = (delegate* unmanaged[Stdcall]<nint,Statistics*,int>)Method(video.swap,16);
            int hr = query(video.swap, &stats);
            long now = Ticks();
            if (!submit && previousStatus == hr && previousPresented == stats.PresentCount) return;
            previousStatus = hr;
            previousPresented = stats.PresentCount;
            // LastPresent identifies the submitted buffer. PresentCount may belong
            // to an earlier one. Join by epoch and count, never by row number.
            string head = submit ? FormattableString.Invariant(
                $"submit,{epoch},{sequence},{video.textureWidth},{video.textureHeight},{To100ns(Volatile.Read(ref callbackTime))},{To100ns(copyTime)},{To100ns(presentTime)},{To100ns(returned)},{To100ns(now)},{id},{unclear},{readStatus},{micros},{result},{status},{present}")
                : FormattableString.Invariant($"poll,{epoch},{sequence},{video.textureWidth},{video.textureHeight},,,,,{To100ns(now)},-1,0,,,,,");
            log!.WriteLine(head + FormattableString.Invariant(
                $",{hr},{stats.PresentCount},{stats.PresentRefreshCount},{stats.SyncRefreshCount},{To100ns(stats.SyncQPCTime)},{Volatile.Read(ref callbacks)},{video.Coalesced},{video.Skipped},{video.Hidden},{video.Resets}"));
            if (++rows >= 8192) disabled = true;
            if ((rows & 7) == 1 || !submit || disabled) log.Flush();
        }

        public bool Poll(WindowsVideo video)
        {
            if (!active || disabled || video.swap == 0 || Ticks() > pollUntil) return false;
            try { Snapshot(video, false, 0, -1, 0, 0, 0, 0, 0); }
            catch { disabled = true; }
            return !disabled;
        }
        public void Detach(WindowsVideo video)
        {
            Poll(video);
            active = false;
            Release(ref staging);
            Release(ref source);
            try { log?.Flush(); } catch { disabled = true; }
        }
        public void Dispose()
        {
            timer?.Dispose();
            try { log?.Dispose(); } catch (IOException) { }
        }
    }
}
