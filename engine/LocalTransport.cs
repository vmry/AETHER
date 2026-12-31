// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers;
using System.Buffers.Binary;
namespace AETHER.Engine;

/// <summary>
/// Local single-program TS (188) / Blu-ray M2TS (192) with an AVC picture per PES
/// and DTS Core or TrueHD. No effect on HLS, relay timing or ordinary MF playback.
/// </summary>
public static class LocalTransport
{
    const int MaxPes = 16 << 20;
    static int Word(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt16BigEndian(b);
    static uint U32(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt32BigEndian(b);
    static int Pid(ReadOnlySpan<byte> b) => Word(b) & 8191;
    static void Check(bool state) { if (!state) throw new InvalidDataException("Transport stream"); }

    public static List<PacketTrack>? Read(Stream file, CancellationToken cancel)
    {
        if (!file.CanSeek || file.Length < 3 * 192) return null;
        long saved = file.Position;
        try
        {
            Span<byte> first = stackalloc byte[576];
            file.Position = 0;
            file.ReadExactly(first);
            int stride = first[4] == 71 && first[196] == 71 && first[388] == 71 ? 192 :
                first[0] == 71 && first[188] == 71 && first[376] == 71 ? 188 : 0;
            if (stride == 0) return null;
            return new Index(file, stride, cancel).Scan();
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or OverflowException)
        { return null; }
        finally { file.Position = saved; }
    }

    static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> ts)
    {
        Check(ts[0] == 71 && (ts[1] & 128) == 0 && (ts[3] & 192) == 0 && (ts[3] & 48) != 0);
        if ((ts[3] & 16) == 0) return [];
        int p = (ts[3] & 32) == 0 ? 4 : 5 + ts[4];
        Check(p <= ts.Length);
        return ts[p..];
    }

    // ISO/IEC 13818-1 PSI. Respect the pointer field and permit a table section
    // spanning several transport packets. Only current tables with a valid CRC.
    sealed class Section
    {
        readonly byte[] data = new byte[1024];
        int used;
        public ReadOnlySpan<byte> Accept(ReadOnlySpan<byte> incoming, bool start)
        {
            if (incoming.IsEmpty) return [];
            if (start)
            {
                int pointer = incoming[0] + 1;
                Check(pointer <= incoming.Length);
                incoming = incoming[pointer..];
                used = 0;
            }
            else if (used == 0) return [];
            var part = incoming[..Math.Min(incoming.Length, data.Length - used)];
            part.CopyTo(data.AsSpan(used));
            used += part.Length;
            if (used < 3) return [];
            int size = 3 + (Word(data.AsSpan(1)) & 4095);
            Check(size >= 12 && size <= data.Length);
            if (used < size) return [];
            used = 0;
            uint crc = uint.MaxValue;
            foreach (byte value in data.AsSpan(0, size))
            {
                crc ^= (uint)value << 24;
                for (int j = 0; j < 8; j++) crc = (crc << 1) ^ (0x04c11db7u * (crc >> 31));
            }
            if (crc != 0 || (data[5] & 1) == 0) return [];
            return data.AsSpan(0, size - 4);
        }
    }

    sealed class Index(Stream file, int stride, CancellationToken cancel)
    {
        readonly Dictionary<int, Elementary> tracks = [];
        readonly Section table = new();
        int programMap = -1;
        bool mapped;

        public List<PacketTrack>? Scan()
        {
            file.Position = 0;
            byte[] bulk = new byte[512 * stride];
            long limit = file.Length;
            for (long pos = 0; pos < limit;)
            {
                cancel.ThrowIfCancellationRequested();
                int n = (int)Math.Min(bulk.Length, limit - pos);
                Check(n % stride == 0);
                file.ReadExactly(bulk, 0, n);
                for (int i = 0; i < n; i += stride)
                {
                    var ts = bulk.AsSpan(i + stride - 188, 188);
                    Check(ts[0] == 71);
                    int pid = Pid(ts[1..]);
                    bool start = (ts[1] & 64) != 0;
                    if (!mapped)
                    {
                        if (pos + i > 2097152) return null;
                        if (pid != (programMap < 0 ? 0 : programMap)) continue;
                        var section = table.Accept(Payload(ts), start);
                        if (section.IsEmpty) continue;
                        if (programMap < 0)
                        {
                            Check(section[0] == 0);
                            for (int a = 8; a + 4 <= section.Length; a += 4)
                                if (Word(section[a..]) != 0) { programMap = Pid(section[(a + 2)..]); break; }
                        }
                        else
                        {
                            ParseMap(section);
                            if (!tracks.Values.Any(t => t.Track.Codec is "A_DTS" or "A_TRUEHD")) return null;
                            mapped = true;
                        }
                    }
                    else if (tracks.TryGetValue(pid, out var track))
                        track.Push(pos + i, ts, start);
                }
                pos += n;
            }
            foreach (var t in tracks.Values) t.Finish();
            var active = tracks.Values.Where(t => t.Track.Packets.Count > 0).ToArray();
            if (!active.Any(t => t.Track.Codec is "A_DTS" or "A_TRUEHD")) return null;
            double zero = active.Min(t => t.Track.Packets[0].Time);
            foreach (var t in active) t.Rebase(zero);
            return active.OrderByDescending(t => t.Video).Select(t => t.Track).ToList();
        }

        void ParseMap(ReadOnlySpan<byte> pmt)
        {
            Check(pmt.Length >= 12 && pmt[0] == 2);
            int pos = 12 + (Word(pmt[10..]) & 4095);
            for (; pos + 5 <= pmt.Length;)
            {
                int kind = pmt[pos], pid = Pid(pmt[(pos + 1)..]);
                int n = Word(pmt[(pos + 3)..]) & 4095;
                pos += 5;
                Check(n <= pmt.Length - pos);
                string language = "";
                for (int j = pos; j + 2 <= pos + n;)
                {
                    int tag = pmt[j], count = pmt[j + 1];
                    j += 2;
                    Check(count <= pos + n - j);
                    if (tag == 10 && count >= 3)
                        language = System.Text.Encoding.ASCII.GetString(pmt.Slice(j, 3));
                    if (kind == 6 && (tag == 0x7b || tag == 5 && count >= 4 &&
                        U32(pmt[j..]) is >= 0x44545331 and <= 0x44545333)) kind = 0x82;
                    j += count;
                }
                pos += n;
                string codec = kind switch
                {
                    0x1b => "V_MPEG4/ISO/AVC",
                    0x82 or 0x85 or 0x86 or 0x8a => "A_DTS",
                    0x83 => "A_TRUEHD",
                    _ => ""
                };
                if (codec.Length == 0) continue;
                Check(tracks.Count < 8);
                tracks[pid] = new Elementary(pid, stride, codec, language);
            }
        }
    }

    sealed class Elementary(int pid, int stride, string codec, string language)
    {
        public readonly PacketTrack Track = new() { Codec = codec, Language = language };
        public bool Video => Track.Codec[0] == 'V';
        readonly MemoryStream buffer = new();
        long origin = -1, lastStamp = -1, absolute;
        int continuity = -1;
        long cacheOrigin = -1;
        byte[] cache = [];

        public void Push(long offset, ReadOnlySpan<byte> ts, bool start)
        {
            var bytes = Payload(ts);
            if (bytes.IsEmpty) return;
            int cc = ts[3] & 15;
            if (cc == continuity) return;
            Check(continuity == -1 || cc == ((continuity + 1) & 15) ||
                ((ts[3] & 32) != 0 && ts[4] >= 1 && (ts[5] & 128) != 0));
            continuity = cc;
            if (start)
            {
                Finish();
                origin = offset;
                buffer.SetLength(0);
            }
            if (origin < 0) return;
            Check(buffer.Length + bytes.Length <= MaxPes);
            buffer.Write(bytes);
        }

        static long Ticks(ReadOnlySpan<byte> b)
        {
            Check((b[0] & b[2] & b[4] & 1) == 1);
            return ((long)(b[0] & 14) << 29) | ((long)(Word(b[1..]) >> 1) << 15) | (uint)(Word(b[3..]) >> 1);
        }

        public void Finish()
        {
            if (origin < 0) return;
            var raw = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
            Check(raw.Length >= 14 && U32(raw) >> 8 == 1 && (raw[6] & 192) == 128);
            int end = Word(raw[4..]);
            end = end > 0 ? end + 6 : raw.Length;
            int start = raw[8] + 9;
            Check(end <= raw.Length && start < end && (raw[7] & 128) != 0 && start >= 14);
            long tick = Ticks(raw[9..]);
            absolute = lastStamp < 0 ? tick : absolute + TsTimeline.Difference(tick, lastStamp);
            lastStamp = tick;
            double pts = absolute / 90000d;
            double? dts = null;
            if ((raw[7] & 64) != 0)
            {
                Check(start >= 19);
                dts = (absolute + TsTimeline.Difference(Ticks(raw[14..]), tick)) / 90000d;
            }
            var body = raw[start..end];
            if (Video)
            {
                bool key = InspectAvc(body);
                Add(start, body.Length, pts, key, dts);
            }
            else if (Track.Codec == "A_TRUEHD") IndexTrueHd(body, start, pts);
            else IndexDts(body, start, pts);
        }

        void IndexTrueHd(ReadOnlySpan<byte> body, int start, double pts)
        {
            if (body.Length >= 2 && Word(body) == 0x0b77) return; // independent AC-3 component
            int group = 0, units = 0;
            bool key = false;
            for (int p = 0; p < body.Length;)
            {
                Check(p + 8 <= body.Length);
                int n = (Word(body[p..]) & 4095) * 2;
                Check(n >= 8 && n <= body.Length - p);
                bool major = U32(body[(p + 4)..]) == 0xf8726fba;
                if (major && Track.Rate == 0)
                {
                    Check(n >= 32);
                    int rate = body[p + 8] >> 4;
                    Check((rate & 7) <= 2);
                    Track.Rate = ((rate & 8) == 0 ? 48000 : 44100) << (rate & 7);
                    Track.Frame = (double)(40 << (rate & 7)) / Track.Rate;
                }
                if (Track.Rate == 0) { p += n; group = p; continue; }
                if ((major || units == 16) && p > group)
                {
                    Add(start + group, p - group, pts, key);
                    group = p;
                    pts += units * Track.Frame;
                    units = 0;
                }
                if (units == 0) key = major;
                units++;
                p += n;
            }
            if (units != 0)
            {
                Add(start + group, body.Length - group, pts, key);
                Track.Duration = pts + units * Track.Frame;
            }
        }

        void IndexDts(ReadOnlySpan<byte> body, int start, double pts)
        {
            ReadOnlySpan<int> rates = [0,8000,16000,32000,0,0,11025,22050,44100,0,0,12000,24000,48000,0,0];
            for (int p = 0; p < body.Length;)
            {
                var h = body[p..];
                if (h.Length >= 4 && U32(h) == 0x64582025) break; // DTS-HD extension; output is Core
                Check(h.Length >= 12 && U32(h) == 0x7ffe8001);
                int n = 1 + ((h[5] & 3) << 12) + (h[6] << 4) + (h[7] >> 4);
                Check(n >= 12 && n <= h.Length);
                int blocks = 1 + ((h[4] & 1) << 6) + (h[5] >> 2);
                Track.Rate = rates[(h[8] >> 2) & 15];
                Check(Track.Rate > 0);
                Track.Frame = 32d * blocks / Track.Rate;
                Add(start + p, n, pts, true);
                pts += Track.Frame;
                Track.Duration = pts;
                p += n;
            }
        }

        bool InspectAvc(ReadOnlySpan<byte> b)
        {
            bool key = false;
            int pos = 0;
            while (pos + 4 <= b.Length)
            {
                int at = b[pos..].IndexOf("\0\0\x01"u8);
                if (at < 0 || (pos += at + 3) >= b.Length) break;
                int type = b[pos] & 31;
                if (type == 5) key = true;
                if (type is 1 or 5) break;
                if (type == 7 && Track.Width == 0)
                {
                    int n = b[pos..].IndexOf("\0\0\x01"u8);
                    Check(n is >= 5 and <= 65535);
                    var avcc = new byte[n + 8];
                    BinaryPrimitives.WriteUInt16BigEndian(avcc.AsSpan(6), (ushort)n);
                    b.Slice(pos, n).CopyTo(avcc.AsSpan(8));
                    (Track.Width, Track.Height) = FlashVideo.Dimensions(avcc);
                    Check(Track.Width is > 0 and <= 16384 && Track.Height is > 0 and <= 16384);
                }
            }
            return key;
        }

        public void Rebase(double zero)
        {
            var p = Track.Packets;
            if (Video)
            {
                Check(Track.Width > 0 && p.Count >= 2);
                double[] times = p.Take(120).Select(x => x.Time).Order().ToArray();
                var steps = times.Zip(times.Skip(1), (a, b) => b - a).Order().ToArray();
                Track.Frame = steps[steps.Length / 2];
                Check(Track.Frame > 0 && Track.Frame <= 1);
                Track.Duration = p.Max(x => x.Time) + Track.Frame;
            }
            Track.Duration -= zero;
            for (int i = 0; i < p.Count; i++)
                p[i] = p[i] with { Time = p[i].Time - zero, Dts = p[i].Dts - zero };
            buffer.SetLength(0);
            buffer.Capacity = 0;
        }

        // Retain offsets, not a copy of the movie. Only the current PES per track
        // is cached; its access units share the transport-packet reassembly.
        void Add(int from, int size, double pts, bool key, double? dts = null)
        {
            Check(Track.Packets.Count < 1500000);
            long offset = origin;
            int total = (int)buffer.Length;
            Track.Packets.Add(new MediaPacket(offset, size, pts, key, dts)
            {
                Gather = source => Slice(source, offset, total, from, size)
            });
        }

        byte[] Slice(Stream source, long offset, int total, int from, int size)
        {
            if (cacheOrigin != offset)
            {
                byte[] result = new byte[total];
                int p = 0;
                source.Position = offset;
                byte[] chunk = ArrayPool<byte>.Shared.Rent(128 * stride);
                try
                {
                    while (p < total)
                    {
                        int n = Math.Min(128, (total - p + 183) / 184) * stride;
                        Check(source.Position - offset < 64L << 20 && n <= source.Length - source.Position);
                        source.ReadExactly(chunk, 0, n);
                        for (int i = 0; i < n; i += stride)
                        {
                            var ts = chunk.AsSpan(i + stride - 188, 188);
                            if (Pid(ts[1..]) != pid) continue;
                            var bytes = Payload(ts);
                            Check(bytes.Length <= total - p);
                            bytes.CopyTo(result.AsSpan(p));
                            p += bytes.Length;
                        }
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(chunk); }
                cache = result;
                cacheOrigin = offset;
            }
            return cache.AsSpan(from, size).ToArray();
        }
    }
}
