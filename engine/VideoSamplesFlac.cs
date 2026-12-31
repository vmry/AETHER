namespace AETHER.Engine;

internal static partial class VideoSamples
{
    // Index local unfragmented movies only when an elementary stream needs
    // software decoding. Keep ordinary AVC/HEVC playback on the system path.
    internal static List<PacketTrack>? IndexedMovie(FileStream file, CancellationToken cancel, bool studio = false)
    {
        long initial = file.Position;
        try
        {
            cancel.ThrowIfCancellationRequested();
            if (file.Length < 16 || FourCC(Read(file, 0, 8), 4) != "ftyp") return null;
            var roots = new Box("", 0, file.Length).Children(file).ToArray();
            var movie = roots.FirstOrDefault(b => b.Type == "moov");
            if (movie.End == 0 || roots.Any(b => b.Type == "moof") || movie.Child(file, "mvex").End != 0) return null;
            var media = roots.Where(b => b.Type == "mdat").ToArray();
            if (media.Length == 0) return null;
            bool custom = false;
            Box picture = default;
            int sounds = 0, tracks = 0;
            foreach (var trak in movie.Children(file).Where(b => b.Type == "trak"))
            {
                cancel.ThrowIfCancellationRequested();
                if (++tracks > 32) return null;
                var mdia = trak.Child(file, "mdia");
                var handler = mdia.Child(file, "hdlr");
                if (handler.End - handler.Body < 12) continue;
                var type = FourCC(Read(file, handler.Body, 12), 8);
                if (type is not ("soun" or "vide")) continue;
                var desc = mdia.Child(file, "minf").Child(file, "stbl").Child(file, "stsd");
                if (desc.End - desc.Body < 16) return null;
                var head = Read(file, desc.Body, 16);
                if (U32(head, 4) != 1) return null;
                string tag = FourCC(head, 12);
                if (type == "vide")
                {
                    if (picture.End != 0 || tag is not ("avc1" or "avc3" or "hev1" or "hvc1")) return null;
                    picture = trak;
                    if (tag is "avc1" or "avc3")
                    {
                        var entry = desc.Bytes(file, 1 << 20);
                        Require(entry.Length >= 94 && U32(entry, 8) >= 86 && U32(entry, 8) <= entry.Length - 8);
                        var avcc = Extension(entry.AsSpan(94, (int)U32(entry, 8) - 86), "avcC");
                        custom |= avcc.Length >= 7 && avcc[1] == 244;
                    }
                }
                else
                {
                    if (++sounds > 16) return null;
                    custom |= tag is "fLaC" or "alac";
                }
            }
            if (!custom && !studio) return null;
            var result = SoundTracks(file, movie, media, true, cancel);
            if (result.Count != sounds) return null;
            if (picture.End != 0) result.Insert(0, FlacPicture(file, picture, media, cancel));
            return result;
        }
        catch (InvalidDataException) { return null; }
        catch (EndOfStreamException) { return null; }
        finally { file.Position = initial; }
    }

    static ReadOnlySpan<byte> Extension(ReadOnlySpan<byte> data, string name)
    {
        for (int p = 0; p <= data.Length - 8;)
        {
            int length = (int)U32(data, p);
            Require(length >= 8 && length <= data.Length - p);
            if (FourCC(data, p + 4) == name) return data.Slice(p + 8, length - 8);
            p += length;
        }
        throw new InvalidDataException("Missing MP4 decoder configuration");
    }

    static PacketTrack AlacTrack(ReadOnlySpan<byte> entry)
    {
        int start = U16(entry, 16) switch { 0 => 36, 1 => 52, _ => 72 };
        Require(entry.Length > start);
        var ext = entry[start..];
        if (ext.Length >= 8 && FourCC(ext, 4) == "wave") ext = Extension(ext, "wave");
        var box = Extension(ext, "alac");
        Require(box.Length == 28 && U32(box, 0) == 0);
        var config = new AlacDecoder(box[4..]);
        return new PacketTrack { Codec = "A_ALAC", Private = box[4..].ToArray(),
            Rate = config.Rate, Channels = config.Channels, Depth = config.Bits };
    }

    static PacketTrack FlacTrack(ReadOnlySpan<byte> entry)
    {
        Require(entry.Length >= 36 && U16(entry, 16) == 0);
        var config = Extension(entry[36..], "dfLa");
        Require(config.Length >= 42 && U32(config, 0) == 0);
        // dfLa is a FullBox followed by native metadata blocks, without
        // the stream marker required by the same decoder used for Matroska.
        byte[] metadata = [.. "fLaC"u8, .. config[4..]];
        using var buffer = new MemoryStream(metadata, false);
        var decoder = new FlacDecoder(buffer);
        Require(buffer.Position == buffer.Length && decoder.SampleRate is >= 8000 and <= 384000);
        return new PacketTrack { Codec = "A_FLAC", Private = metadata,
            Rate = decoder.SampleRate, Channels = decoder.Channels, Depth = decoder.Bits };
    }

    static void CheckParameterSets(ReadOnlySpan<byte> data, bool avc)
    {
        Require(data.Length >= (avc ? 7 : 23) && data[0] == 1);
        int pos = avc ? 6 : 23, groups = avc ? 2 : data[22];
        for (int group = 0; group < groups; group++)
        {
            int count;
            if (avc)
            {
                Require(pos < data.Length);
                count = group == 0 ? data[5] & 31 : data[pos++];
            }
            else
            {
                Require(pos <= data.Length - 3);
                count = U16(data, pos + 1);
                pos += 3;
            }
            while (count-- > 0)
            {
                Require(pos <= data.Length - 2);
                int size = U16(data, pos);
                Require(size > 0 && size <= data.Length - pos - 2);
                pos += size + 2;
            }
        }
    }

    static PacketTrack FlacPicture(FileStream file, Box picture, Box[] media, CancellationToken cancel)
    {
        var mdia = picture.Child(file, "mdia");
        var table = mdia.Child(file, "minf").Child(file, "stbl");
        var header = mdia.Child(file, "mdhd").Bytes(file, 256);
        Require(header.Length >= 24 && header[0] <= 1);
        double scale = U32(header, header[0] == 1 ? 20 : 12);
        Require(scale > 0);
        var entry = table.Child(file, "stsd").Bytes(file, 1 << 20);
        Require(entry.Length >= 94 && U32(entry, 8) >= 86 && U32(entry, 8) <= entry.Length - 8);
        bool avc = FourCC(entry, 12) is "avc1" or "avc3";
        var config = Extension(entry.AsSpan(94, (int)U32(entry, 8) - 86), avc ? "avcC" : "hvcC");
        CheckParameterSets(config, avc);
        var video = new PacketTrack
        {
            Codec = avc ? "V_MPEG4/ISO/AVC" : "V_MPEGH/ISO/HEVC",
            Private = config.ToArray(), Width = U16(entry, 40), Height = U16(entry, 42)
        };
        Require(video.Width is > 0 and <= 8192 && video.Height is > 0 and <= 8192);
        // The unfragmented sample tables describe packets in decoding order.
        // Never discard initial references merely because the edit starts later.
        int budget = MaxSamples;
        SoundPackets(file, table, media, video, scale, 0, false, ref budget, cancel);
        int count = video.Packets.Count;
        Require(count > 0 && video.Duration > 0);
        video.Frame = video.Duration / count;
        Require(video.Frame >= 1d / 240);
        long trim = 0;
        var edit = picture.Child(file, "edts").Child(file, "elst");
        if (edit.End != 0)
        {
            var list = edit.Bytes(file, 64);
            Require(list.Length >= 20 && U32(list, 4) == 1 && list[0] <= 1);
            int rate = list[0] == 0 ? 16 : 24;
            Require(list.Length >= rate + 4 && U32(list, rate) == 65536);
            trim = list[0] == 0 ? (int)U32(list, 12) : I64(list, 16);
            Require(trim >= 0 && trim <= scale * video.Duration);
        }
        var sync = table.Child(file, "stss");
        var key = new bool[count];
        if (sync.End == 0) Array.Fill(key, true);
        else
        {
            var list = sync.Bytes(file, 8 + count * 4);
            Require(list.Length >= 8 && list.Length == 8 + 4L * U32(list, 4));
            for (int p = 8; p < list.Length; p += 4)
            {
                uint index = U32(list, p);
                Require(index > 0 && index <= count);
                key[index - 1] = true;
            }
        }
        Require(key[0]);
        var composition = table.Child(file, "ctts");
        byte[] shifts = composition.End != 0 ? composition.Bytes(file, 8 + count * 8) : [];
        if (shifts.Length > 0)
            Require(shifts.Length >= 16 && shifts[0] <= 1 && shifts.Length == 8 + 8L * U32(shifts, 4));
        int pos = 8;
        long offset = 0, remaining = 0;
        for (int i = 0; i < count; i++)
        {
            if ((i & 1023) == 0) cancel.ThrowIfCancellationRequested();
            if (shifts.Length != 0)
            {
                if (remaining == 0)
                {
                    Require(pos <= shifts.Length - 8);
                    remaining = U32(shifts, pos);
                    Require(remaining > 0 && remaining <= count - i);
                    uint value = U32(shifts, pos + 4);
                    offset = shifts[0] == 0 ? (long)value : (int)value;
                    pos += 8;
                }
                remaining--;
            }
            var packet = video.Packets[i];
            double dts = packet.Time - trim / scale;
            double pts = packet.Time + (offset - trim) / scale;
            Require(pts >= -video.Duration && pts <= video.Duration + video.Frame);
            video.Packets[i] = packet with { Time = Math.Max(0, pts), Dts = dts, Key = key[i] };
        }
        Require(shifts.Length == 0 || (remaining == 0 && pos == shifts.Length));
        return video;
    }
}
