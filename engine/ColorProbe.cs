// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
namespace AETHER.Engine;

/// <summary>Source signalling only. Never infers HDR presentation from a file, decoder or display.</summary>
public static class ColorProbe
{
    /// <summary>Visible source pixels in the first MP4 video track, before pixel aspect or rotation.</summary>
    public static (int Width, int Height) Aperture(Stream file)
    {
        if (!file.CanSeek || !file.CanRead) return default;
        long saved = file.Position;
        try { return new Reader(file).VisibleSize(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OverflowException or ArgumentException)
        { return default; }
        finally { file.Position = saved; }
    }

    public static string Read(Stream file)
    {
        if (!file.CanSeek || !file.CanRead) return "";
        long saved = file.Position;
        try { return new Reader(file).Inspect(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OverflowException or ArgumentException)
        { return ""; }
        finally { file.Position = saved; }
    }

    static int U16(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt16BigEndian(b);
    static uint U32(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt32BigEndian(b);
    static long U64(ReadOnlySpan<byte> b) => checked((long)BinaryPrimitives.ReadUInt64BigEndian(b));
    static void Check(bool state) { if (!state) throw new InvalidDataException(); }
    static bool IsDv(uint box) => box is 0x64766343 or 0x64767643 or 0x64767743;

    readonly record struct Element(uint Id, long Start, long End)
    {
        public long Size => End - Start;
    }

    sealed class Reader(Stream input)
    {
        int remaining = 2 << 20;
        int elements = 4096;

        byte[] Bytes(long pos, int count)
        {
            Check(pos >= 0 && count >= 0 && count <= remaining && pos <= input.Length - count);
            remaining -= count;
            byte[] data = new byte[count];
            input.Position = pos;
            input.ReadExactly(data);
            return data;
        }

        byte[] Content(Element e, int maximum = 65536) => Bytes(e.Start, (int)Math.Min(maximum, e.Size));

        public (int Width, int Height) VisibleSize()
        {
            var all = new Element(0, 0, input.Length);
            foreach (var m in Boxes(all).Where(e => e.Id == 0x6d6f6f76)) // moov
            foreach (var t in Boxes(m).Where(e => e.Id == 0x7472616b)) // trak
            foreach (var d in Boxes(t).Where(e => e.Id == 0x6d646961)) // mdia
            {
                var media = Boxes(d).ToArray();
                if (!media.Any(e => e.Id == 0x68646c72 && e.Size >= 12 &&
                    U32(Bytes(e.Start + 8, 4)) == 0x76696465)) continue; // hdlr: vide
                foreach (var f in media.Where(e => e.Id == 0x6d696e66))
                foreach (var s in Boxes(f).Where(e => e.Id == 0x7374626c))
                foreach (var b in Boxes(s).Where(e => e.Id == 0x73747364 && e.Size >= 8))
                {
                    if (U32(Bytes(b.Start + 4, 4)) == 0) continue;
                    var entry = Boxes(b, 8).FirstOrDefault(); // VisualSampleEntry
                    if (entry.Size < 78) continue;
                    var size = Bytes(entry.Start + 24, 4);
                    int w = U16(size), h = U16(size.AsSpan(2));
                    if (w == 0 || h == 0) return default;
                    var clap = Boxes(entry, 78).FirstOrDefault(e => e.Id == 0x636c6170);
                    if (clap.Id == 0) return (w, h);
                    if (clap.Size != 32) return default;
                    var c = Content(clap, 32);
                    static int Extent(ReadOnlySpan<byte> v, int maximum)
                    {
                        uint denominator = U32(v[4..]);
                        Check(denominator != 0);
                        double n = (double)U32(v) / denominator;
                        Check(n >= 1 && n <= maximum);
                        return (int)Math.Round(n, MidpointRounding.AwayFromZero);
                    }
                    return (Extent(c, w), Extent(c.AsSpan(8), h));
                }
            }
            return default;
        }

        // Walk only recognized container levels. Neither the file size nor a box size
        // controls an allocation. Skip mdat and seek to an indexed first sample.
        public string Inspect()
        {
            if (input.Length < 16) return "";
            var all = new Element(0, 0, input.Length);
            if (U32(Bytes(0, 4)) == 0x1a45dfa3) return Matroska(all);
            foreach (var m in Boxes(all).Where(e => e.Id == 0x6d6f6f76))
            foreach (var t in Boxes(m).Where(e => e.Id == 0x7472616b))
            foreach (var d in Boxes(t).Where(e => e.Id == 0x6d646961))
            foreach (var f in Boxes(d).Where(e => e.Id == 0x6d696e66))
            foreach (var s in Boxes(f).Where(e => e.Id == 0x7374626c))
            {
                var info = new Info();
                long first = -1;
                uint size = 0;
                foreach (var b in Boxes(s))
                {
                    if (b.Id == 0x73747364 && b.Size >= 8) // stsd
                    {
                        foreach (var entry in Boxes(b, 8))
                        {
                            if (entry.Id is not (0x68657631 or 0x68766331 or 0x64766865 or 0x64766831
                                or 0x61763031 or 0x61766331 or 0x76703039 or 0x64766131 or 0x64766176)) continue;
                            foreach (var attr in Boxes(entry, 78))
                            {
                                if (attr.Id == 0x68766343) info.Hevc(Content(attr, 262144));
                                else if (IsDv(attr.Id)) info.Dolby(Content(attr, 24));
                                else if (attr.Id == 0x636f6c72) info.Colour(Content(attr, 12));
                                else if (attr.Id == 0x6d646376) info.Master(Content(attr, 24));
                                else if (attr.Id == 0x636c6c69) info.Light(Content(attr, 4));
                                else if (attr.Id == 0x61763143) info.Av1(Content(attr, 4));
                            }
                            break;
                        }
                    }
                    else if (b.Id == 0x7374636f && b.Size >= 12) first = U32(Bytes(b.Start + 8, 4));
                    else if (b.Id == 0x636f3634 && b.Size >= 16) first = U64(Bytes(b.Start + 8, 8));
                    else if (b.Id == 0x7374737a && b.Size >= 12)
                    {
                        size = U32(Bytes(b.Start + 4, 4));
                        if (size == 0 && b.Size >= 16) size = U32(Bytes(b.Start + 12, 4));
                    }
                }
                if (info.NalLength > 0 && first >= 0 && first <= input.Length - size)
                    info.Sample(Bytes(first, (int)Math.Min(131072, size)));
                if (info.Describe() is { Length: > 0 } text) return text;
            }
            return "";
        }

        IEnumerable<Element> Boxes(Element box, int skip = 0)
        {
            for (long pos = box.Start + skip; pos <= box.End - 8;)
            {
                Check(--elements >= 0);
                byte[] h = Bytes(pos, 8);
                long n = U32(h), prefix = 8;
                if (n == 1) { n = U64(Bytes(pos + 8, 8)); prefix = 16; }
                else if (n == 0) n = box.End - pos;
                Check(n >= prefix && n <= box.End - pos);
                yield return new Element(U32(h.AsSpan(4)), pos + prefix, pos + n);
                pos += n;
            }
        }

        static long Vint(ReadOnlySpan<byte> data, ref int pos, bool id = false)
        {
            Check(pos < data.Length && data[pos] != 0);
            int marker = 0x80, n = 1;
            while ((data[pos] & marker) == 0) { marker >>= 1; n++; }
            Check((!id || n <= 4) && pos + n <= data.Length);
            long v = data[pos++] & (id ? 255 : marker - 1);
            for (int i = 1; i < n; i++) v = (v << 8) | data[pos++];
            return !id && v == (1L << (7 * n)) - 1 ? -1 : v;
        }

        IEnumerable<Element> Children(Element parent)
        {
            for (long pos = parent.Start; pos < parent.End;)
            {
                Check(--elements >= 0);
                var header = Bytes(pos, (int)Math.Min(12, parent.End - pos));
                int p = 0;
                uint id = (uint)Vint(header, ref p, true);
                long size = Vint(header, ref p);
                pos += p;
                if (size == -1) size = parent.End - pos;
                Check(size <= parent.End - pos);
                yield return new Element(id, pos, pos + size);
                pos += size;
            }
        }

        uint Number(Element e)
        {
            Check(e.Size is >= 1 and <= 4);
            uint n = 0;
            foreach (byte value in Content(e)) n = (n << 8) | value;
            return n;
        }

        double Real(Element e)
        {
            Check(e.Size is 4 or 8);
            return e.Size == 4 ? BinaryPrimitives.ReadSingleBigEndian(Content(e))
                               : BinaryPrimitives.ReadDoubleBigEndian(Content(e));
        }

        string Matroska(Element all)
        {
            var segment = Children(all).FirstOrDefault(e => e.Id == 0x18538067);
            var tracks = Children(segment).FirstOrDefault(e => e.Id == 0x1654ae6b);
            foreach (var t in Children(tracks).Where(e => e.Id == 0xae))
            {
                var fields = Children(t).ToArray();
                var video = fields.FirstOrDefault(e => e.Id == 0xe0);
                if (video.Size == 0) continue;
                var info = new Info();
                uint number = 0;
                var codec = fields.FirstOrDefault(e => e.Id == 0x86);
                string name = Encoding.ASCII.GetString(Content(codec, 64));
                foreach (var item in fields)
                {
                    if (item.Id == 0xd7) number = Number(item);
                    if (item.Id == 0x63a2)
                    {
                        if (name == "V_MPEGH/ISO/HEVC") info.Hevc(Content(item, 262144));
                        if (name == "V_AV1") info.Av1(Content(item, 4));
                    }
                    if (item.Id == 0x41e4) // BlockAdditionMapping
                    {
                        var attrs = Children(item).ToArray();
                        if (attrs.Any(e => e.Id == 0x41e7 && IsDv(Number(e))))
                            info.Dolby(Content(attrs.FirstOrDefault(e => e.Id == 0x41ed), 24));
                    }
                }
                foreach (var colour in Children(video).Where(e => e.Id == 0x55b0))
                foreach (var field in Children(colour))
                {
                    switch (field.Id)
                    {
                        case 0x55b1: info.Matrix = checked((int)Number(field)); break;
                        case 0x55b2: info.Depth = checked((int)Number(field)); break;
                        case 0x55b9: info.Range = checked((int)Number(field)); break;
                        case 0x55ba: info.Transfer = checked((int)Number(field)); break;
                        case 0x55bb: info.Primaries = checked((int)Number(field)); break;
                        case 0x55bc: info.Cll = checked((int)Number(field)); break;
                        case 0x55bd: info.Fall = checked((int)Number(field)); break;
                        case 0x55d0:
                            foreach (var v in Children(field))
                                if (v.Id == 0x55d9) info.Peak = Real(v);
                                else if (v.Id == 0x55da) info.Black = Real(v);
                            break;
                    }
                }
                if (info.NalLength > 0 && number > 0)
                {
                    var cluster = Children(segment).FirstOrDefault(e => e.Id == 0x1f43b675);
                    foreach (var block in Children(cluster).Take(64))
                    {
                        var item = block.Id == 0xa0 ? Children(block).FirstOrDefault(e => e.Id == 0xa1) : block;
                        if (item.Id is not (0xa1 or 0xa3) || item.Size < 5) continue;
                        int pos = 0;
                        if (Vint(Content(item, 8), ref pos) != number || item.Size <= pos + 3) continue;
                        byte[] sample = Content(item, 131072);
                        if ((sample[pos + 2] & 6) == 0) info.Sample(sample.AsSpan(pos + 3));
                        break;
                    }
                }
                return info.Describe();
            }
            return "";
        }
    }

    sealed class Info
    {
        public int Matrix = -1, Transfer = -1, Primaries = -1, Depth, Range, Cll, Fall, NalLength;
        public double Black = -1, Peak;
        int dv, compat, hevc;
        bool dynamic, baseLayer, vui, conflict, preferredHlg;
        string codec = "";

        public string Describe()
        {
            if (dv == 0 && Transfer is not (16 or 18) && !preferredHlg && !dynamic) return "";
            List<string> parts = [];
            if (dv > 0)
            {
                string layer = !baseLayer ? "BL absent" : compat switch
                {
                    1 => "BL HDR10", 2 => "BL SDR", 4 => "BL HLG", 6 => "BL Blu-ray PQ",
                    0 => "BL Dolby Vision", _ => $"BL ID {compat}"
                };
                parts.Add($"Dolby Vision P{dv} · CCID {compat} · {layer}");
            }
            if (dynamic) parts.Add("HDR10+ SEI");
            if (preferredHlg && Transfer != 18) parts.Add("HLG SEI");
            else if (Transfer == 18) parts.Add("HLG");
            else if (Transfer == 16 && dv != 0 && compat == 0 && Matrix == 15) parts.Add("PQ reshaped");
            else if (Transfer == 16)
                parts.Add((dv == 0 && !dynamic && Primaries == 9 && Matrix == 9 && Depth == 10 && Peak > 0)
                    ? "HDR10 PQ" : "PQ");
            if (hevc != 0) codec = hevc switch { 2 => "HEVC Main 10", 1 => "HEVC Main", _ => $"HEVC P{hevc}" };
            if (codec.Length != 0) parts.Add(codec);
            if (Depth is >= 8 and <= 16) parts.Add($"{Depth}-bit");
            if (Primaries >= 0) parts.Add(Primaries switch { 9 => "BT.2020", 1 => "BT.709", 12 => "P3 D65", _ => $"CICP P{Primaries}" });
            if (Matrix >= 0) parts.Add(Matrix switch { 9 => "BT.2020 NCL", 10 => "BT.2020 CL", 15 => "IPT-PQ-C2", 1 => "BT.709 YUV", 0 => "RGB", _ => $"CICP M{Matrix}" });
            if (Range is 1 or 2) parts.Add(Range == 1 ? "limited" : "full");
            if (Peak is > 0 and <= 10000)
            {
                string low = Black >= 0 && Black <= Peak ? Black.ToString("0.####", CultureInfo.InvariantCulture) + "–" : "";
                parts.Add("Mastering " + low + Peak.ToString("0.##", CultureInfo.InvariantCulture) + " cd/m²");
            }
            if (Cll is > 0 and <= 65535) parts.Add("MaxCLL " + Cll);
            if (Fall is > 0 and <= 65535) parts.Add("MaxFALL " + Fall);
            if (conflict) parts.Add("VUI ≠ colr");
            return string.Join(" · ", parts);
        }

        public void Dolby(ReadOnlySpan<byte> b)
        {
            if (b.Length < 5 || b[0] != 1) return;
            dv = b[2] >> 1;
            baseLayer = (b[3] & 1) != 0;
            compat = b[4] >> 4;
        }

        public void Av1(ReadOnlySpan<byte> b)
        {
            if (b.Length < 4 || b[0] != 0x81) return;
            codec = "AV1";
            Depth = (b[2] & 64) == 0 ? 8 : (b[2] & 32) == 0 ? 10 : 12;
        }

        public void Colour(ReadOnlySpan<byte> b)
        {
            if (b.Length < 10 || !(b[..4].SequenceEqual("nclx"u8) || b[..4].SequenceEqual("nclc"u8))) return;
            int p = U16(b[4..]), t = U16(b[6..]), m = U16(b[8..]);
            int r = b[3] == 'x' && b.Length >= 11 ? 1 + (b[10] >> 7) : 0;
            if (vui)
            {
                conflict |= Different(Primaries, p) || Different(Transfer, t) || Different(Matrix, m) || r > 0 && r != Range;
                if (Primaries == 2) Primaries = p;
                if (Transfer == 2) Transfer = t;
                if (Matrix == 2) Matrix = m;
                return;
            }
            Primaries = p; Transfer = t; Matrix = m;
            if (r > 0) Range = r;
        }

        static bool Different(int a, int b) => a >= 0 && a != 2 && b != 2 && b != a;

        public void Master(ReadOnlySpan<byte> b)
        {
            if (b.Length != 24) return;
            Peak = U32(b[16..]) / 10000d;
            Black = U32(b[20..]) / 10000d;
        }

        public void Light(ReadOnlySpan<byte> b)
        {
            if (b.Length != 4) return;
            Cll = U16(b); Fall = U16(b[2..]);
        }

        public void Hevc(ReadOnlySpan<byte> b)
        {
            if (b.Length < 23 || b[0] != 1) return;
            hevc = b[1] & 31;
            Depth = 8 + (b[17] & 7);
            NalLength = (b[21] & 3) + 1;
            int pos = 23;
            for (int i = 0; i < b[22] && pos + 3 <= b.Length; i++)
            {
                int count = U16(b[(pos + 1)..]);
                pos += 3;
                if (count > 128) return;
                for (int j = 0; j < count && pos + 2 <= b.Length; j++)
                {
                    int n = U16(b[pos..]);
                    pos += 2;
                    if (n > b.Length - pos) return;
                    Unit(b.Slice(pos, n));
                    pos += n;
                }
            }
        }

        public void Sample(ReadOnlySpan<byte> data)
        {
            for (int j = 0; j < 64 && data.Length >= NalLength; j++)
            {
                uint n = 0;
                for (int k = 0; k < NalLength; k++) n = (n << 8) | data[k];
                data = data[NalLength..];
                if (n > data.Length) break;
                Unit(data[..(int)n]);
                data = data[(int)n..];
            }
        }

        static int SeiNumber(ReadOnlySpan<byte> data, ref int p)
        {
            int value = 0;
            while (p < data.Length)
            {
                int part = data[p++];
                value += part;
                if (part != 255) return value;
            }
            return -1;
        }

        void Unit(ReadOnlySpan<byte> b)
        {
            if (b.Length < 3 || (b[0] & 0x81) != 0 || (b[1] & 0xf8) != 0 || (b[1] & 7) == 0) return;
            int type = b[0] >> 1;
            if (type is not (33 or 39 or 40)) return;
            byte[] cleaned = new byte[b.Length - 2];
            int len = 0;
            for (int i = 2; i < b.Length; i++)
                if (b[i] != 3 || i < 4 || b[i - 1] != 0 || b[i - 2] != 0) cleaned[len++] = b[i];
            var rbsp = cleaned.AsSpan(0, len);
            if (type == 33)
            {
                try { Sps(rbsp); } catch (InvalidDataException) { }
                return;
            }
            for (int p = 0, i = 0; i < 128 && p + 2 <= len; i++)
            {
                int key = SeiNumber(rbsp, ref p);
                int n = SeiNumber(rbsp, ref p);
                if (key < 0 || n < 0 || n > len - p) break;
                var field = rbsp.Slice(p, n);
                if (key == 137) Master(field);
                if (key == 144) Light(field);
                if (key == 147 && n == 1 && field[0] == 18) preferredHlg = true;
                if (key == 4 && n >= 8 && field[..6].SequenceEqual(new byte[] { 0xb5, 0, 0x3c, 0, 1, 4 }) && field[6] <= 1)
                    dynamic = true;
                p += n;
            }
        }

        // ITU-T H.265 SPS through the VUI video signal. No byte-pattern searches.
        void Sps(ReadOnlySpan<byte> payload)
        {
            var b = new Bits(payload);
            b.Skip(4);
            int sub = b.Read(3);
            Check(sub <= 6);
            b.Skip(97);
            if (sub > 0)
            {
                int flags = b.Read(16);
                for (int i = 0; i < sub; i++, flags <<= 2)
                {
                    if ((flags & 32768) != 0) b.Skip(88);
                    if ((flags & 16384) != 0) b.Skip(8);
                }
            }
            b.Ue();
            int chroma = b.Ue();
            if (chroma == 3) b.Skip(1);
            b.Ue(); b.Ue();
            if (b.Bit()) for (int i = 0; i < 4; i++) b.Ue();
            int depth = b.Ue() + 8;
            b.Ue();
            int poc = b.Ue() + 4;
            for (int i = b.Bit() ? 0 : sub; i <= sub; i++) { b.Ue(); b.Ue(); b.Ue(); }
            for (int i = 0; i < 6; i++) b.Ue();
            if (b.Bit() && b.Bit())
            {
                for (int i = 0; i < 4; i++)
                for (int j = 0; j < 6; j += i == 3 ? 3 : 1)
                {
                    if (!b.Bit()) { b.Ue(); continue; }
                    if (i > 1) b.Ue();
                    for (int n = 0; n < (i == 0 ? 16 : 64); n++) b.Ue();
                }
            }
            b.Skip(2);
            if (b.Bit()) { b.Skip(8); b.Ue(); b.Ue(); b.Skip(1); }
            int sets = b.Ue(), prev = 0;
            Check(sets <= 64 && poc <= 16);
            for (int i = 0; i < sets; i++)
            {
                if (i != 0 && b.Bit())
                {
                    b.Skip(1); b.Ue();
                    int used = 0;
                    for (int k = 0; k <= prev; k++) if (b.Bit() || b.Bit()) used++;
                    prev = used;
                }
                else
                {
                    prev = b.Ue() + b.Ue();
                    Check(prev <= 32);
                    for (int k = 0; k < prev; k++) { b.Ue(); b.Skip(1); }
                }
            }
            if (b.Bit())
            {
                int longTerm = b.Ue();
                Check(longTerm <= 32);
                b.Skip(longTerm * (poc + 1));
            }
            b.Skip(2);
            if (!b.Bit()) return;
            if (b.Bit() && b.Read(8) == 255) b.Skip(32);
            if (b.Bit()) b.Skip(1);
            if (!b.Bit()) return;
            b.Skip(3);
            Range = b.Bit() ? 2 : 1;
            Depth = depth;
            if (!b.Bit()) return;
            int p = b.Read(8), t = b.Read(8), m = b.Read(8);
            conflict |= Different(Primaries, p) || Different(Transfer, t) || Different(Matrix, m);
            if (p != 2 || Primaries < 0) Primaries = p;
            if (t != 2 || Transfer < 0) Transfer = t;
            if (m != 2 || Matrix < 0) Matrix = m;
            vui = true;
        }
    }

    ref struct Bits(ReadOnlySpan<byte> input)
    {
        readonly ReadOnlySpan<byte> data = input;
        int pos;
        public void Skip(int n) { Check(n >= 0 && pos + n <= data.Length * 8); pos += n; }
        public bool Bit() => Read(1) != 0;
        public int Read(int n)
        {
            Check(n >= 0 && pos + n <= data.Length * 8);
            int value = 0;
            for (int i = 0; i < n; i++, pos++)
                value = (value << 1) | ((data[pos >> 3] >> (7 - (pos & 7))) & 1);
            return value;
        }
        public int Ue()
        {
            int zeros = 0;
            while (!Bit()) Check(++zeros <= 24);
            return (1 << zeros) - 1 + Read(zeros);
        }
    }
}
