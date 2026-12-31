using System.Buffers.Binary;
using System.Text;

namespace AETHER.Engine;

internal static partial class VideoSamples
{
    static PacketTrack Aac(ReadOnlySpan<byte> config)
    {
        Require(config.Length is >= 2 and <= 65536);
        int asc = U16(config, 0), channels = asc >> 3 & 15, index = asc >> 7 & 15;
        ReadOnlySpan<int> rates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];
        Require(index < rates.Length && channels is >= 1 and <= 7 && (asc >> 11) is >= 1 and <= 5);
        return new PacketTrack { Codec = "A_AAC", Private = config.ToArray(), Rate = rates[index],
            Channels = channels == 7 ? 8 : channels, Frame = 1024d / rates[index] };
    }

    internal static void FlashSound(FileStream f, ref PacketTrack? track, double time, int flags, long pos, int size)
    {
        if (flags >> 4 == 10)
        {
            Require(size >= 2);
            int kind = Read(f, pos, 1)[0];
            if (kind == 0)
            {
                Require(size <= 65537);
                var aac = Aac(Read(f, pos + 1, size - 1));
                if (track != null) Require(track.Private.AsSpan().SequenceEqual(aac.Private));
                else track = aac;
                return;
            }
            Require(kind == 1 && track?.Codec == "A_AAC");
            pos++;
            size--;
        }
        else if (flags >> 4 is 2 or 14)
        {
            if (track == null)
            {
                Require(size >= 4);
                uint header = U32(Read(f, pos, 4), 0);
                int version = (int)(header >> 19) & 3, rateCode = (int)(header >> 10) & 3;
                Require((header >> 21) == 2047 && version != 1 && (header >> 17 & 3) == 1 && rateCode != 3);
                int rate = (rateCode switch { 0 => 44100, 1 => 48000, _ => 32000 }) >> (version == 3 ? 0 : version == 2 ? 1 : 2);
                track = new PacketTrack { Codec = "A_MPEG/L3", Rate = rate,
                    Channels = (header >> 6 & 3) == 3 ? 1 : 2, Frame = (version == 3 ? 1152d : 576d) / rate };
            }
            Require(track.Codec == "A_MPEG/L3");
        }
        else return;
        Require(track!.Packets.Count < MaxSamples);
        track.Packets.Add(new MediaPacket(pos, size, time));
    }

    static List<PacketTrack> SoundTracks(FileStream f, Box movie, Box[] media, bool includeFlac = false, CancellationToken cancel = default)
    {
        var tracks = new List<PacketTrack>();
        int budget = MaxSamples;
        foreach (var trak in movie.Children(f).Where(b => b.Type == "trak").Take(32))
        {
            var mdia = trak.Child(f, "mdia");
            var handler = mdia.Child(f, "hdlr");
            if (handler.End - handler.Body < 12 || FourCC(Read(f, handler.Body, 12), 8) != "soun") continue;
            var table = mdia.Child(f, "minf").Child(f, "stbl");
            var desc = table.Child(f, "stsd");
            if (desc.End - desc.Body < 44) continue;
            var data = desc.Bytes(f, 1 << 20);
            int length = (int)U32(data, 8);
            Require(length >= 36 && length <= data.Length - 8);
            if (U32(data, 4) != 1) continue;
            var entry = data.AsSpan(8, length);
            string tag = FourCC(entry, 4);
            PacketTrack t;
            if (includeFlac && tag == "fLaC") t = FlacTrack(entry);
            else if (includeFlac && tag == "alac") t = AlacTrack(entry);
            else if (tag == "mp4a")
            {
                int start = U16(entry, 16) switch { 1 => 52, 2 => 72, _ => 36 };
                if (start >= entry.Length) continue;
                var config = SoundConfig(entry[start..], false);
                if (config.IsEmpty) continue;
                t = Aac(config);
            }
            else if (tag is "sowt" or "twos" or "raw " or "in24" or "in32")
            {
                int bits = tag switch { "raw " => 8, "in24" => 24, "in32" => 32, _ => U16(entry, 26) };
                int rate = U16(entry, 32), channels = U16(entry, 24);
                if (bits is not (8 or 16 or 24 or 32) || rate == 0 || channels is < 1 or > 8) continue;
                t = new PacketTrack { Codec = "A_PCM/INT/LIT", Rate = rate, Channels = channels, Depth = bits };
            }
            else continue;
            var header = mdia.Child(f, "mdhd").Bytes(f, 256);
            Require(header.Length >= 24 && header[0] <= 1);
            double scale = U32(header, header[0] == 1 ? 20 : 12);
            Require(scale > 0);
            if (t.Codec == "A_PCM/INT/LIT" && scale is >= 8000 and <= 384000) t.Rate = (int)scale;
            int languageIndex = header[0] == 1 ? 32 : 20;
            if (languageIndex + 2 <= header.Length)
            {
                int code = U16(header, languageIndex);
                string lang = new([(char)(96 + (code >> 10 & 31)), (char)(96 + (code >> 5 & 31)), (char)(96 + (code & 31))]);
                if (lang.All(char.IsAsciiLetter)) t.Language = lang;
            }
            // A single positive media-time offset is typically AAC encoder priming.
            long trim = 0;
            var edit = trak.Child(f, "edts").Child(f, "elst");
            if (edit.End - edit.Body is >= 20 and <= 4096)
            {
                var list = edit.Bytes(f, 4096);
                if (U32(list, 4) == 1)
                    trim = list[0] == 0 ? Math.Max(0, (int)U32(list, 12))
                        : list.Length >= 28 ? Math.Max(0L, I64(list, 16)) : 0;
            }
            bool swap = tag is "twos" or "in24" or "in32";
            int version = U16(entry, 16);
            int extensions = version switch { 0 => 36, 1 => 52, _ => 72 };
            if (t.Codec == "A_PCM/INT/LIT" && t.Depth > 8 && extensions < entry.Length) swap = Endian(entry[extensions..], swap, false);
            SoundPackets(f, table, media, t, scale, trim, swap, ref budget, cancel);
            if (t.Packets.Count != 0) tracks.Add(t);
            if (tracks.Count == 16) break;
        }
        return tracks;
    }

    // QuickTime's in24/in32 tags do not establish endianness by themselves.
    static bool Endian(ReadOnlySpan<byte> boxes, bool defaultBig, bool nested)
    {
        for (int p = 0; p <= boxes.Length - 8;)
        {
            int length = (int)U32(boxes, p);
            if (length < 8 || length > boxes.Length - p) break;
            string type = FourCC(boxes, p + 4);
            if (type == "enda" && length >= 10) return U16(boxes, p + 8) == 0;
            if (type == "wave" && !nested) return Endian(boxes.Slice(p + 8, length - 8), defaultBig, true);
            p += length;
        }
        return defaultBig;
    }

    static ReadOnlySpan<byte> SoundConfig(ReadOnlySpan<byte> boxes, bool nested)
    {
        for (int p = 0; p <= boxes.Length - 8;)
        {
            int length = (int)U32(boxes, p);
            Require(length >= 8 && length <= boxes.Length - p);
            string tag = FourCC(boxes, p + 4);
            var contents = boxes.Slice(p + 8, length - 8);
            p += length;
            if (tag == "wave" && !nested) return SoundConfig(contents, true);
            if (tag != "esds" || contents.Length < 6) continue;
            var descriptor = contents[4..];
            for (int i = 0; i < 3 && descriptor.Length >= 2; i++)
            {
                int kind = descriptor[0], used = 1, size = 0;
                do
                {
                    Require(used < descriptor.Length && used <= 4);
                    size = size * 128 + (descriptor[used] & 127);
                } while ((descriptor[used++] & 128) != 0);
                Require(size <= descriptor.Length - used);
                descriptor = descriptor.Slice(used, size);
                if (kind == 5) return descriptor;
                if (kind == 4 && size >= 13 && descriptor[0] is 0x40 or 0x66 or 0x67 or 0x68)
                    descriptor = descriptor[13..];
                else if (kind == 3 && size >= 3)
                {
                    int flags = descriptor[2], n = 3 + ((flags & 128) != 0 ? 2 : 0);
                    if ((flags & 64) != 0) { Require(n < descriptor.Length); n += descriptor[n] + 1; }
                    if ((flags & 32) != 0) n += 2;
                    Require(n <= descriptor.Length);
                    descriptor = descriptor[n..];
                }
                else return [];
            }
        }
        return [];
    }

    static void SoundPackets(FileStream f, Box table, Box[] media, PacketTrack target, double scale,
        long trim, bool swap, ref int budget, CancellationToken cancel = default)
    {
        var stsz = table.Child(f, "stsz").Bytes(f, 12 + MaxSamples * 4);
        Require(stsz.Length >= 12);
        int fixedSize = (int)U32(stsz, 4);
        long total = U32(stsz, 8);
        bool pcm = target.Codec == "A_PCM/INT/LIT";
        int align = target.Depth / 8 * target.Channels;
        // A sample in a PCM track represents one channel frame, not one packet.
        // Index bounded pieces of each chunk instead of millions of samples.
        if (pcm) Require(fixedSize == align || fixedSize == 1);
        else Require(total <= budget && (fixedSize != 0 || stsz.Length == 12 + total * 4));
        var co64 = table.Child(f, "co64");
        int entry = co64.End == 0 ? 4 : 8;
        var offsets = (entry == 8 ? co64 : table.Child(f, "stco")).Bytes(f, 8 + MaxSamples * entry);
        var map = table.Child(f, "stsc").Bytes(f, 8 + MaxSamples * 12);
        var timing = table.Child(f, "stts").Bytes(f, 8 + MaxSamples * 8);
        Require(offsets.Length >= 8 && offsets.Length == 8 + entry * (long)U32(offsets, 4));
        Require(map.Length >= 20 && map.Length == 8 + 12L * U32(map, 4) && U32(map, 8) == 1);
        Require(timing.Length >= 16 && timing.Length == 8 + 8L * U32(timing, 4));
        long index = 0, clock = 0, left = 0;
        int section = 8, region = 0, timeIndex = 8;
        uint step = 0;
        for (int i = 8, chunk = 1; i < offsets.Length; i += entry, chunk++)
        {
            if (section + 12 < map.Length && U32(map, section + 12) == chunk) section += 12;
            long length = U32(map, section + 4);
            Require(length > 0 && length <= total - index && U32(map, section + 8) == 1);
            long pos = entry == 8 ? I64(offsets, i) : U32(offsets, i);
            while (region < media.Length && media[region].End <= pos) region++;
            Require(region < media.Length && pos >= media[region].Body);
            while (length > 0)
            {
                Require(--budget >= 0);
                if ((budget & 1023) == 0) cancel.ThrowIfCancellationRequested();
                if (left == 0)
                {
                    Require(timeIndex <= timing.Length - 8);
                    left = U32(timing, timeIndex);
                    step = U32(timing, timeIndex + 4);
                    Require(left > 0 && step is > 0 and <= 1048576);
                    timeIndex += 8;
                }
                int n = pcm ? (int)Math.Min(Math.Min(length, left), 2048) : 1;
                int bytes = pcm ? align * n : fixedSize != 0 ? fixedSize : (int)U32(stsz, 12 + (int)index * 4);
                Require(bytes is > 0 and <= 33554432 && pos <= media[region].End - bytes);
                long end = clock + (long)n * step;
                if (end > trim)
                {
                    int omit = pcm && trim > clock ? (int)((trim - clock) / step) * align : 0;
                    var packet = new MediaPacket(pos + omit, bytes - omit, Math.Max(0L, clock - trim) / scale);
                    if (swap && target.Depth > 8) packet = LittleEndian(packet, target.Depth / 8);
                    target.Packets.Add(packet);
                }
                pos += bytes;
                clock = end;
                length -= n;
                index += n;
                left -= n;
            }
        }
        Require(index == total && left == 0 && timeIndex == timing.Length);
        target.Duration = Math.Max(0L, clock - trim) / scale;
    }

    static MediaPacket LittleEndian(MediaPacket packet, int size) =>
        packet with { Gather = source =>
        {
            var bytes = packet.Read(source);
            for (int i = 0; i < bytes.Length; i += size) bytes.AsSpan(i, size).Reverse();
            return bytes;
        } };
}
