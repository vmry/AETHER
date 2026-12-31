// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers.Binary;

namespace AETHER.Engine;

/// <summary>Seek index for elementary Coherent Acoustics streams. The codec
/// accepts a compatible core or independent XLL. No sync scanning inside compressed data.</summary>
public static class DtsStream
{
    internal const uint ExSS = 0x64582025;
    private const int MaxPackets = 2_000_000;
    private static ReadOnlySpan<int> Rates => [0,8000,16000,32000,0,0,11025,22050,44100,0,0,12000,24000,48000,0,0];
    private static ReadOnlySpan<int> Speakers => [1,2,2,2,2,3,3,4,4,5];

    internal readonly record struct Frame(int Bytes, int Samples, int Rate, int Mode, int Bass)
    {
        public int Channels => Speakers[Mode] + (Bass > 0 ? 1 : 0);
    }

    internal static Frame Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 14) throw new InvalidDataException("DTS: short header.");
        uint sync = BinaryPrimitives.ReadUInt32BigEndian(data);
        bool packed = sync is 0x1fffe800 or 0xff1f00e8;
        bool swapped = sync is 0xfe7f0180 or 0xff1f00e8;
        if (!packed && !swapped && sync != 0x7ffe8001)
            throw new InvalidDataException("DTS: frame boundary.");
        Span<byte> header = stackalloc byte[12];
        if (sync == 0x7ffe8001) data[..12].CopyTo(header);
        else Unpack(data[..14],header,packed,swapped);
        int blocks = (((header[4] & 1) << 6) | (header[5] >> 2)) + 1;
        int valid = ((header[4] >> 2) & 31) + 1;
        int size = (((header[5] & 3) << 12) | (header[6] << 4) | (header[7] >> 4)) + 1;
        int mode = ((header[7] & 15) << 2) | (header[8] >> 6);
        int rate = Rates[(header[8] >> 2) & 15];
        int bass = (header[10] >> 1) & 3;
        if ((header[4] >= 128 && (valid != 32 || blocks % 8 != 0)) ||
            size < 96 || rate == 0 || bass == 3 || (header[9] & 16) != 0)
            throw new InvalidDataException("DTS: invalid header.");
        if (mode >= Speakers.Length) throw new NotSupportedException("DTS: speaker layout.");
        int bytes = packed ? ((size * 8 + 13) / 14) * 2 : swapped ? (size + 1) & ~1 : size;
        return new(bytes,(blocks - 1) * 32 + valid,rate,mode,bass);
    }

    internal static void Unpack(ReadOnlySpan<byte> source, Span<byte> target, bool packed, bool swapped)
    {
        int bits = packed ? 14 : 16;
        int pending = 0, pos = 0, accumulator = 0;
        for (int i = 0; i + 1 < source.Length && pos < target.Length; i += 2)
        {
            ushort pair = swapped ? BinaryPrimitives.ReadUInt16LittleEndian(source[i..])
                                  : BinaryPrimitives.ReadUInt16BigEndian(source[i..]);
            accumulator = (accumulator << bits) | (pair & ((1 << bits) - 1));
            pending += bits;
            while (pending >= 8 && pos < target.Length)
                target[pos++] = (byte)(accumulator >> (pending -= 8));
        }
    }

    // ETSI TS 102 114 section 7.4.1. Skip exactly the announced extension
    // substream, including payloads that happen to contain a core sync word.
    internal static int ExtensionSize(ReadOnlySpan<byte> bytes, ref int previous) => ExtensionSize(bytes,ref previous,out _);
    static int ExtensionSize(ReadOnlySpan<byte> bytes, ref int previous, out int header)
    {
        if (bytes.Length < 10) throw new InvalidDataException("DTS: short extension.");
        int index = bytes[5] >> 6;
        bool large = (bytes[5] & 32) != 0;
        ulong fields = BinaryPrimitives.ReadUInt64BigEndian(bytes[2..]);
        int size = (int)(large ? (fields >> 5) & 0xfffff : (fields >> 13) & 0xffff) + 1;
        header = (int)(large ? (fields >> 25) & 0xfff : (fields >> 29) & 0xff) + 1;
        if (index <= previous || header < (large ? 12 : 11) || size <= header)
            throw new InvalidDataException("DTS: extension boundary.");
        previous = index;
        return size;
    }

    public static PacketTrack Read(Stream input, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead || !input.CanSeek) throw new NotSupportedException("DTS: seekable input required.");
        var track = new PacketTrack { Codec = "A_DTS" };
        long position = 0, clock = 0, length = input.Length;
        int layout = -1, extension = -1;
        Span<byte> header = stackalloc byte[16];
        byte[]? prefix = null;
        while (position < length)
        {
            cancel.ThrowIfCancellationRequested();
            input.Position = position;
            var bytes = header[..(int)Math.Min(length - position, header.Length)];
            input.ReadExactly(bytes);
            if (bytes.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(bytes) == ExSS)
            {
                if (layout < 0) extension = -1;
                int size = ExtensionSize(bytes,ref extension,out int boundary);
                if (size > length - position) throw new InvalidDataException("DTS: truncated extension.");
                if (layout < 0)
                {
                    if (track.Packets.Count == MaxPackets) throw new InvalidDataException("DTS: index budget.");
                    prefix ??= new byte[4100]; // ExSS header at most 4096 + XLL sync
                    var sample = prefix.AsSpan(0, Math.Min(size,boundary+4));
                    input.Position = position;
                    input.ReadExactly(sample);
                    var info = DtsDecoder.XllFormat(sample,size);
                    if (layout == -1)
                    {
                        layout = -2;
                        track.Rate = info.Rate;
                        track.Depth = info.Depth;
                        track.Channels = info.Channels;
                        track.Frame = info.Samples / (double)info.Rate;
                    }
                    if (track.Rate != info.Rate || track.Channels != info.Channels || track.Depth != info.Depth)
                        throw new NotSupportedException("DTS-HD XLL: format change.");
                    track.Packets.Add(new(position,size,clock/(double)info.Rate));
                    clock += info.Samples;
                }
                else
                {
                    var core = track.Packets[^1];
                    int span = checked((int)(position + size - core.Offset));
                    track.Packets[^1] = core with { Size = span };
                }
                position += size;
            }
            else
            {
                var info = Parse(bytes);
                if (info.Bytes > length - position) throw new InvalidDataException("DTS: truncated core.");
                if (track.Packets.Count == MaxPackets) throw new InvalidDataException("DTS: index budget.");
                if (layout == -1)
                {
                    track.Rate = info.Rate;
                    track.Channels = info.Channels;
                    track.Frame = info.Samples / (double)info.Rate;
                    layout = info.Mode;
                }
                if (layout != info.Mode || track.Rate != info.Rate || track.Channels != info.Channels)
                    throw new NotSupportedException("DTS: format change.");
                track.Packets.Add(new(position, info.Bytes, clock / (double)info.Rate));
                position += info.Bytes;
                clock += info.Samples;
                extension = -1;
            }
            // Optional DWORD padding between substreams, never scan ahead to
            // guess the start of the next frame after a corrupt length.
            int pad = (int)((-position) & 3);
            if (pad != 0 && pad <= length - position)
            {
                input.Position = position;
                input.ReadExactly(header[..pad]);
                if (!header[..pad].ContainsAnyExcept((byte)0)) position += pad;
            }
        }
        if (layout == -1) throw new InvalidDataException("DTS: no audio frames.");
        track.Duration = clock / (double)track.Rate;
        return track;
    }
}
