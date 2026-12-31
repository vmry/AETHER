using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using static AETHER.Engine.VideoSamples;

namespace AETHER.Engine;

/// <summary>One local, indexed video track. Time is relative to the first video packet.
/// One cursor per consumer. Decoded BGRA buffers are independent of future reads.</summary>
public sealed class StudioVideo : IDisposable
{
    readonly FileStream source;
    readonly Record[] samples;
    readonly int depth;
    readonly bool prefix;
    public IReadOnlyList<PacketTrack> Audio { get; }
    readonly ProRes? proRes;
    readonly FlvSpark? spark;
    int previous = -1;
    byte[]? animation;
    public string Codec { get; }
    public int Width { get; }
    public int Height { get; }
    public uint AspectNumerator { get; }
    public uint AspectDenominator { get; }
    public int Count => samples.Length;
    public double Fps => Count / (Duration - samples[0].Time);
    public double Duration { get; }
    public double Time(int frameIndex) => frameIndex == Count ? Duration : samples[frameIndex].Time;
    public bool IsKey(int frameIndex) => samples[frameIndex].Sync;

    public static List<PacketTrack>? TryFlacMovie(FileStream file, CancellationToken cancel) =>
        VideoSamples.IndexedMovie(file, cancel);

    StudioVideo(FileStream stream, Track t)
    {
        source = stream;
        samples = t.Samples;
        Width = t.Width;
        Height = t.Height;
        AspectNumerator = t.AspectNumerator;
        AspectDenominator = t.AspectDenominator;
        Codec = t.Name;
        Duration = t.Seconds;
        depth = t.Depth;
        prefix = t.Prefix;
        Audio = t.Audio ?? [];
        Require(Width is >= 1 and <= 8192 && Height is >= 1 and <= 8192 && Width * Height <= 4096 * 2304);
        Require(Count is > 0 and <= MaxSamples && samples[0].Sync && Duration > samples[^1].Time);
        if (Codec == "FLV1") spark = new FlvSpark(Width, Height);
        if (Codec.StartsWith("ProRes", StringComparison.Ordinal)) proRes = new ProRes(Width, Height);
    }

    /// <summary>Matroska V_PRORES carries the frame header without
    /// the QuickTime size/identifier prefix. Recreate it in the rented packet.</summary>
    public static StudioVideo? FromPackets(string path, PacketTrack track)
    {
        if (track.Codec != "V_PRORES") return null;
        Require(track.Packets.Count is > 0 and <= MaxSamples);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 32768, FileOptions.RandomAccess);
        try
        {
            string tag = track.Private.Length >= 4 ? FourCC(track.Private, 0) : "";
            string codec = ProResName(tag) ?? "ProRes";
            var records = new Record[track.Packets.Count];
            for (int i = 0; i < records.Length; i++)
            {
                var packet = track.Packets[i];
                Require(packet is { Split: null, Offset: >= 0, Size: >= 20 and <= 67108864 }
                    && packet.Offset <= stream.Length - packet.Size && packet.Time >= 0 && double.IsFinite(packet.Time)
                    && (i == 0 || packet.Time > records[i - 1].Time));
                records[i] = new Record(packet.Offset, packet.Size, packet.Time, true);
            }
            double tail = track.Frame > 0 ? track.Frame :
                records.Length > 1 ? records[^1].Time - records[^2].Time : .04;
            double end = records[^1].Time + tail;
            bool synthesize = FourCC(Read(stream, records[0].Offset, 8), 4) != "icpf";
            return new StudioVideo(stream, new Track(codec, track.Width, track.Height, 10, end, records, Prefix: synthesize));
        }
        catch { stream.Dispose(); throw; }
    }

    public static StudioVideo? Open(string path)
    {
        if (!File.Exists(path)) return null;
        FileStream? stream = null;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 32768, FileOptions.RandomAccess);
            if (stream.Length < 16) return null;
            var magic = Read(stream, 0, 8);
            var track = magic.AsSpan(0, 3).SequenceEqual("FLV"u8) ? Flv(stream)
                : FourCC(magic, 4) is "ftyp" or "wide" or "mdat" or "moov" or "free" ? Mov(stream) : null;
            if (track is null) return null;
            var video = new StudioVideo(stream, track);
            stream = null;
            return video;
        }
        finally { stream?.Dispose(); }
    }

    public byte[] Decode(int frameIndex) => Decode(frameIndex, CancellationToken.None);

    public byte[] Decode(int frameIndex, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(!source.CanRead, this);
        if ((uint)frameIndex >= Count) throw new ArgumentOutOfRangeException(nameof(frameIndex));
        if (frameIndex == previous && animation is not null) return (byte[])animation.Clone();
        if (frameIndex == previous && spark != null) return spark.Display();
        int start = frameIndex;
        while (!samples[start].Sync && start != previous + 1) start--;
        try
        {
            for (int n = start; n <= frameIndex; n++)
            {
                cancellation.ThrowIfCancellationRequested();
                var s = samples[n];
                int extra = prefix ? 8 : 0;
                byte[] packet = ArrayPool<byte>.Shared.Rent(s.Length + extra);
                try
                {
                    var data = packet.AsSpan(0, s.Length + extra);
                    if (prefix)
                    {
                        BinaryPrimitives.WriteInt32BigEndian(data, data.Length);
                        "icpf"u8.CopyTo(data[4..]);
                    }
                    source.Position = s.Offset;
                    source.ReadExactly(data[extra..]);
                    if (proRes is not null) return proRes.Decode(data);
                    if (spark is not null)
                    {
                        spark.Unpack(data, s.Sync);
                        previous = n;
                        if (n == frameIndex) return spark.Display();
                    }
                    else
                    {
                        if (s.Sync || animation is null) animation = new byte[Width * Height * 4];
                        Qtrle.Unpack(data, animation, Width, Height, depth);
                        previous = n;
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(packet); }
            }
            return (byte[])animation!.Clone();
        }
        catch
        {
            // A partial reference must never be used by a later delta.
            animation = null;
            previous = -1;
            throw;
        }
    }

    public void Dispose() => source.Dispose();
}

internal static partial class VideoSamples
{
    internal const int MaxSamples = 1_000_000;
    const int MaxSampleSize = 64 * 1024 * 1024;
    internal readonly record struct Record(long Offset, int Length, double Time, bool Sync);
    internal sealed record Track(string Name, int Width, int Height, int Depth, double Seconds, Record[] Samples,
        uint AspectNumerator = 1, uint AspectDenominator = 1, bool Prefix = false, IReadOnlyList<PacketTrack>? Audio = null);

    internal static string? ProResName(string tag) => tag switch
    {
        "apco" => "ProRes Proxy", "apcs" => "ProRes LT",
        "apcn" => "ProRes 422", "apch" => "ProRes HQ", "ap4h" => "ProRes 4444",
        "ap4x" => "ProRes 4444 XQ", _ => null
    };

    internal static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException("Invalid or unsupported video packet.");
    }
    internal static int U16(ReadOnlySpan<byte> data, int index) => BinaryPrimitives.ReadUInt16BigEndian(data[index..]);
    internal static uint U32(ReadOnlySpan<byte> data, int index) => BinaryPrimitives.ReadUInt32BigEndian(data[index..]);
    static long I64(ReadOnlySpan<byte> data, int index) => BinaryPrimitives.ReadInt64BigEndian(data[index..]);
    internal static string FourCC(ReadOnlySpan<byte> data, int index) => Encoding.ASCII.GetString(data.Slice(index, 4));
    internal static byte[] Read(FileStream f, long pos, int count)
    {
        Require(pos >= 0 && count >= 0 && pos <= f.Length - count);
        f.Position = pos;
        byte[] data = new byte[count];
        f.ReadExactly(data);
        return data;
    }

    // Only top-level and the explicitly requested container levels are walked.
    // Skip mdat in place, even for a 64-bit box before the movie header.
    readonly record struct Box(string Type, long Body, long End)
    {
        public Box Child(FileStream f, string type) => Children(f).FirstOrDefault(box => box.Type == type);
        public byte[] Bytes(FileStream f, int limit)
        {
            Require(End > Body && End - Body <= limit);
            return Read(f, Body, (int)(End - Body));
        }
        public IEnumerable<Box> Children(FileStream f)
        {
            int budget = 8192;
            for (long pos = Body; pos < End;)
            {
                Require(budget-- > 0 && End - pos >= 8);
                var b = Read(f, pos, 8);
                long size = U32(b, 0);
                int header = size == 1 ? 16 : 8;
                if (size == 1) size = I64(Read(f, pos + 8, 8), 0);
                else if (size == 0) size = End - pos;
                Require(size >= header && size <= End - pos);
                yield return new Box(FourCC(b, 4), pos + header, pos + size);
                pos += size;
            }
        }
    }

    internal static Track? Mov(FileStream f)
    {
        var roots = new Box("", 0, f.Length).Children(f).ToArray();
        var moov = roots.FirstOrDefault(b => b.Type == "moov");
        var mdats = roots.Where(b => b.Type == "mdat").ToArray();
        foreach (var trak in moov.Children(f).Where(b => b.Type == "trak"))
        {
            var mdia = trak.Child(f, "mdia");
            var handler = mdia.Child(f, "hdlr");
            if (handler.End - handler.Body < 12 || FourCC(Read(f, handler.Body, 12), 8) != "vide") continue;
            var table = mdia.Child(f, "minf").Child(f, "stbl");
            var desc = table.Child(f, "stsd");
            if (desc.End - desc.Body < 16) continue;
            var tag = FourCC(Read(f, desc.Body, 16), 12);
            var name = tag == "rle " ? "QTRLE" : ProResName(tag);
            if (name is null) continue;
            var entry = desc.Bytes(f, 1 << 20);
            Require(entry.Length >= 94 && U32(entry, 4) == 1 && U32(entry, 8) >= 86 && U32(entry, 8) <= entry.Length - 8);
            int width = U16(entry, 40), height = U16(entry, 42), depth = U16(entry, 90);
            if (tag == "rle " && depth is not (16 or 24 or 32)) return null;
            uint horizontal = 1, vertical = 1;
            // stsd has an 8-byte preamble and an 86-byte visual sample entry,
            // followed by optional extension boxes such as pixel aspect ratio.
            int entryEnd = 8 + (int)U32(entry, 8);
            for (int p = 94; p <= entryEnd - 8;)
            {
                int sizeOfAtom = (int)U32(entry, p);
                if (sizeOfAtom < 8 || sizeOfAtom > entryEnd - p) break;
                if (sizeOfAtom >= 16 && entry.AsSpan(p + 4, 4).SequenceEqual("pasp"u8))
                {
                    uint x = U32(entry, p + 8), y = U32(entry, p + 12);
                    if (y != 0 && x / (double)y is >= 0.125 and <= 8)
                    {
                        horizontal = x;
                        vertical = y;
                    }
                    break;
                }
                p += sizeOfAtom;
            }
            var header = mdia.Child(f, "mdhd").Bytes(f, 256);
            Require(header.Length >= 24 && header[0] <= 1);
            double scale = U32(header, header[0] == 1 ? 20 : 12);
            Require(scale > 0 && mdats.Length > 0);
            var sizes = table.Child(f, "stsz").Bytes(f, 12 + MaxSamples * 4);
            Require(sizes.Length >= 12);
            int fixedSize = (int)U32(sizes, 4), count = (int)U32(sizes, 8);
            Require(count is > 0 and <= MaxSamples && (fixedSize != 0 || sizes.Length == 12 + count * 4));
            var records = new Record[count];

            byte[] Table(string kind, int stride, bool optional = false)
            {
                var box = table.Child(f, kind);
                if (optional && box.End == 0) return [];
                var bytes = box.Bytes(f, 8 + count * stride);
                Require(bytes.Length >= 8 && (bytes.Length - 8) == (long)U32(bytes, 4) * stride);
                return bytes;
            }

            var offsets = Table("co64", 8, true);
            int size = 8;
            if (offsets.Length == 0) { offsets = Table("stco", 4); size = 4; }
            var map = Table("stsc", 12);
            var sync = Table("stss", 4, true);
            Require(map.Length >= 20 && U32(map, 8) == 1);
            int index = 0, section = 8, region = 0;
            for (int i = 8, chunk = 1; i < offsets.Length; i += size, chunk++)
            {
                if (section + 12 < map.Length && U32(map, section + 12) == chunk) section += 12;
                int length = (int)U32(map, section + 4);
                Require(length > 0 && length <= count - index && U32(map, section + 8) == 1);
                long pos = size == 8 ? I64(offsets, i) : U32(offsets, i);
                while (region < mdats.Length && mdats[region].End <= pos) region++;
                Require(region < mdats.Length && pos >= mdats[region].Body);
                for (int j = 0; j < length; j++, index++)
                {
                    int bytes = fixedSize != 0 ? fixedSize : (int)U32(sizes, 12 + index * 4);
                    Require(bytes is > 0 and <= MaxSampleSize && pos <= mdats[region].End - bytes);
                    records[index] = new Record(pos, bytes, 0, sync.Length == 0 || name != "QTRLE");
                    pos += bytes;
                }
            }
            Require(index == count);
            for (int i = 8; i < sync.Length; i += 4)
            {
                int n = (int)U32(sync, i) - 1;
                Require((uint)n < count);
                records[n] = records[n] with { Sync = true };
            }
            var times = Table("stts", 8);
            long ticks = 0;
            index = 0;
            for (int i = 8; i < times.Length; i += 8)
            {
                int run = (int)U32(times, i);
                uint delta = U32(times, i + 4);
                Require(run > 0 && run <= count - index && delta > 0);
                for (int j = 0; j < run; j++, index++)
                {
                    records[index] = records[index] with { Time = ticks / scale };
                    ticks += delta;
                }
            }
            Require(index == count);
            return new Track(name, width, height, depth, ticks / scale, records, horizontal, vertical, Audio: SoundTracks(f, moov, mdats));
        }
        return null;
    }

    internal static Track? Flv(FileStream f)
    {
        var file = Read(f, 0, 9);
        if (file[3] != 1 || (file[4] & 1) == 0) return null;
        long pos = U32(file, 5);
        Require(pos >= 9 && U32(Read(f, pos, 4), 0) == 0);
        pos += 4;
        List<Record> records = [];
        PacketTrack? audio = null;
        int width = 0, height = 0;
        long origin = 0;
        int budget = MaxSamples * 6;
        Span<byte> tag = stackalloc byte[12], size = stackalloc byte[4];
        while (pos < f.Length)
        {
            Require(budget-- > 0 && pos <= f.Length - 15);
            f.Position = pos;
            f.ReadExactly(tag);
            int bytes = (int)(U32(tag, 0) & 0xFFFFFF);
            long end = pos + 11 + bytes;
            Require(end <= f.Length - 4);
            if (tag[0] == 9 && bytes > 0 && tag[11] >> 4 != 5)
            {
                if ((tag[11] & 15) != 2) return null;
                long stamp = (U32(tag, 4) >> 8) | ((long)tag[7] << 24);
                if (records.Count == 0)
                {
                    origin = stamp;
                    (width, height) = FlvSpark.Dimensions(Read(f, pos + 12, Math.Min(bytes - 1, 16)));
                }
                double time = (stamp - origin) / 1000d;
                Require(bytes > 1 && records.Count < MaxSamples && (records.Count == 0 || time > records[^1].Time));
                records.Add(new Record(pos + 12, bytes - 1, time, tag[11] >> 4 == 1));
            }
            else if (tag[0] == 8 && bytes > 1)
            {
                double time = ((U32(tag, 4) >> 8) | ((long)tag[7] << 24)) / 1000d;
                FlashSound(f, ref audio, time, tag[11], pos + 12, bytes - 1);
            }
            f.Position = end;
            f.ReadExactly(size);
            Require(U32(size, 0) == bytes + 11);
            pos = end + 4;
        }
        if (records.Count == 0) return null;
        double tail = records.Count > 1 ? records[^1].Time - records[^2].Time : .04;
        double first = audio is { Packets.Count: > 0 } ? Math.Min(origin / 1000d, audio.Packets[0].Time) : origin / 1000d;
        if (first < origin / 1000d)
            for (int i = 0; i < records.Count; i++)
                records[i] = records[i] with { Time = records[i].Time + origin / 1000d - first };
        if (audio != null)
            for (int i = 0; i < audio.Packets.Count; i++)
                audio.Packets[i] = audio.Packets[i] with { Time = audio.Packets[i].Time - first };
        return new Track("FLV1", width, height, 8, records[^1].Time + tail, records.ToArray(),
            Audio: audio is { Packets.Count: > 0 } ? [audio] : []);
    }
}
