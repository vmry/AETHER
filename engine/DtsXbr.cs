// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers.Binary;

namespace AETHER.Engine;

public sealed partial class DtsDecoder
{
    // ETSI TS 102 114 V1.5.1, 6.2 + 7.4. One presentation, one asset with
    // core-compatible XBR. No X96/XXCH, object decoding or XLL implied.
    public bool XbrDecoded { get; private set; }

    private sealed class Residual
    {
        public readonly int[] Width = new int[5];
        public readonly Channel[] Data = new Channel[5];
        public int Count;
        public bool Transient;
        public Residual()
        {
            for (int i = 0; i < Data.Length; i++)
            {
                Data[i] = new Channel();
                // XBR has no sample prefix codes. Use block and linear quantizers.
                Array.Fill(Data[i].Book,int.MaxValue);
            }
        }
    }

    private Residual? _residual;

    static bool CrcValid(ReadOnlySpan<byte> body)
    {
        int state = 0xffff;
        foreach (byte value in body)
        {
            state ^= value << 8;
            for (int i = 0; i < 8; i++)
                state = ((state << 1) ^ ((state & 0x8000) == 0 ? 0 : 0x1021)) & 0xffff;
        }
        return state == 0;
    }

    static ReadOnlySpan<byte> FirstExtension(ReadOnlySpan<byte> tail, int align)
    {
        if (align > 0 && tail.Length >= align && !tail[..align].ContainsAnyExcept((byte)0))
            tail = tail[align..];
        if (tail.Length < 4 || BinaryPrimitives.ReadUInt32BigEndian(tail) != DtsStream.ExSS) return [];
        int index = -1;
        int length = DtsStream.ExtensionSize(tail,ref index);
        if (length > tail.Length) throw new InvalidDataException("DTS: truncated extension.");
        return index == 0 ? tail[..length] : [];
    }

    static ReadOnlySpan<byte> FirstXbr(ReadOnlySpan<byte> data, int primary)
    {
        if (data.IsEmpty) return [];
        Reader ext = new(data) { Position = 42 };
        bool large = ext.Take(1) != 0;
        int header = ext.Take(large ? 12 : 8) + 1;
        int width = large ? 20 : 16;
        ext.Take(width);
        // Only inspect headers whose first payload really starts with XBR.
        if (header + 12 > data.Length || BinaryPrimitives.ReadUInt32BigEndian(data[header..]) != 0x655e315e)
            return [];
        if (!CrcValid(data[5..header])) throw new InvalidDataException("DTS: ExSS checksum.");
        ext.Limit = (header - 2) * 8;
        bool metadata = ext.Take(1) != 0;
        if (metadata)
        {
            ext.Take(5);
            if (ext.Take(1) != 0) { ext.Take(18); ext.Take(18); }
            if (ext.Take(6) != 0 || ext.Take(1) != 1 || ext.Take(8) != 1 || ext.Take(1) != 0)
                return []; // Multiple assets, secondary presentation or custom mix.
        }
        int assetSize = ext.Take(width) + 1;
        int start = ext.Position;
        int bits = (ext.Take(9) + 1) * 8;
        if (start + bits > ext.Limit || assetSize > data.Length - header)
            throw new InvalidDataException("DTS: asset length.");
        ext.Limit = start + bits;
        if (ext.Take(3) != 0) return [];
        bool stereo = false;
        if (metadata)
        {
            if (ext.Take(1) != 0) ext.Take(4);
            if (ext.Take(1) != 0) ext.Take(24);
            if (ext.Take(1) != 0) { int text = ext.Take(10) + 1; ext.Position += text * 8; }
            ext.Take(9); // resolution and sample rate
            int channels = ext.Take(8) + 1;
            if (channels != primary || ext.Take(1) == 0) return [];
            if (channels > 2) stereo = ext.Take(1) != 0;
            if (ext.Take(1) != 0) ext.Take((ext.Take(2) + 1) * 4);
            if (ext.Take(3) != 0) return []; // Remapped channels.
        }
        bool dynamics = ext.Take(1) != 0;
        if (dynamics) ext.Take(8);
        if (ext.Take(1) != 0) ext.Take(5);
        if (dynamics && stereo) ext.Take(8);
        if (ext.Take(2) != 0 || ext.Take(12) != 0x21) return [];
        int bytes = ext.Take(14) + 1;
        if (bytes < 12 || bytes > assetSize) throw new InvalidDataException("DTS: XBR length.");
        return data.Slice(header,bytes);
    }

    ReadOnlySpan<byte> StartXbr(ReadOnlySpan<byte> ext, int primary)
    {
        XbrDecoded = false;
        var data = FirstXbr(ext, Channels);
        if (data.IsEmpty) return [];
        Reader header = new(data) { Position = 32 };
        int size = header.Take(6) + 1;
        if (size < 11 || size >= data.Length || !CrcValid(data[4..size]))
            throw new InvalidDataException("DTS: XBR checksum.");
        header.Limit = (size - 2) * 8;
        if (header.Take(2) != 0) return [];
        int length = header.Take(14) + 1;
        if (length > data.Length - size) throw new InvalidDataException("DTS: XBR channel set.");
        var state = _residual ??= new Residual();
        state.Transient = header.Take(1) != 0;
        state.Count = header.Take(3) + 1;
        if (state.Count != primary) return [];
        int width = header.Take(2) + 5;
        for (int i = 0; i < state.Count; i++)
        {
            int bands = header.Take(width) + 1;
            if (bands > BandCount) return [];
            state.Data[i].Direct = bands;
        }
        return data.Slice(size,length);
    }

    static int Level(ref Reader r, int width, int codec)
    {
        int index = r.Take(width) * (codec == 6 ? 1 : 2);
        if (index >= Levels.Length) throw new InvalidDataException("DTS: XBR scale.");
        return Levels[index];
    }

    void ResidualHeader(ref Reader r)
    {
        var state = _residual!;
        var data = state.Data.AsSpan(0,state.Count);
        for (int i = 0; i < data.Length; i++) state.Width[i] = r.Take(2) + 2;
        for (int i = 0; i < data.Length; i++)
            for (int b = 0; b < data[i].Direct; b++)
            {
                int q = r.Take(state.Width[i]);
                if (q > 26) throw new InvalidDataException("DTS: XBR quantizer.");
                data[i].Bits[b] = q;
            }
        for (int i = 0; i < data.Length; i++)
        {
            state.Width[i] = r.Take(3);
            if (state.Width[i] == 0) throw new InvalidDataException("DTS: XBR scale width.");
        }
        for (int i = 0; i < data.Length; i++)
        {
            var c = data[i];
            var source = _channels[i];
            for (int b = 0; b < c.Direct; b++)
            {
                int q = c.Bits[b];
                if (q == 0) continue;
                double step = StepLossless[q] * Q22;
                c.Split[b] = state.Transient && b < source.Direct ? source.Split[b] : 0;
                c.Gain1[b] = step * Level(ref r,state.Width[i],source.ScaleCodec);
                if (c.Split[b] != 0) c.Gain2[b] = step * Level(ref r,state.Width[i],source.ScaleCodec);
            }
        }
    }

    void ApplyResidual(ref Reader r, int group, bool checkSync)
    {
        var state = _residual!;
        for (int i = 0; i < state.Count; i++)
        {
            var c = state.Data[i];
            ReadSamples(ref r,c,group);
            var dest = _channels[i].Samples;
            for (int j = 0; j < dest.Length; j++) dest[j] += c.Samples[j];
        }
        if (checkSync && r.Take(16) != 0xffff) throw new InvalidDataException("DTS: XBR sync.");
    }
}
