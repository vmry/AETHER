// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;

namespace AETHER;

// This probe only asks the Windows audio client about formats. It does not
// initialize, open or take exclusive control of a device. No names or device IDs
// are included in telemetry, and capability never changes the PCM media source.
internal static class AudioEndpoint
{
    static readonly Guid ClientId = new("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2");

    [DllImport("mmdevapi.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int ActivateAudioInterfaceAsync(string renderId, in Guid iid, nint parameters,
        [MarshalAs(UnmanagedType.Interface)] IEndpointCompletion callback, out nint request);

    [StructLayout(LayoutKind.Sequential, Pack=2)]
    struct Transport
    {
        public ushort Tag, Channels;
        public uint SampleRate, Bytes;
        public ushort Alignment, Bits, Extra, Valid;
        public uint Mask;
        public Guid Type;
        public uint EncodedRate, EncodedChannels, Average;
    }

    // IEC 61937 HBR in eight 16-bit slots at 192 kHz, not a PCM subtype.
    static unsafe int Check(nint client, Guid type, uint mask, uint rate, uint channels)
    {
        Transport format = new()
        {
            Tag = 0xfffe, Channels = 8, SampleRate = 192000, Bytes = 3072000,
            Alignment = 16, Bits = 16, Extra = 34, Valid = 16,
            Mask = mask, Type = type, EncodedRate = rate, EncodedChannels = channels
        };
        var query = (delegate* unmanaged[Stdcall]<nint,int,Transport*,nint,int>)(*(nint**)client)[7];
        return query(client,1,&format,0); // AUDCLNT_SHAREMODE_EXCLUSIVE, exact match required
    }

    internal readonly record struct Capabilities(int Channels, int Rate, int Dts, int Mlp)
    {
        public string Description
        {
            get
            {
                if (Channels == 0) return "Windows Audio";
                string hd = (Dts,Mlp) switch
                {
                    (1,1) => "DTS-HD + MLP",
                    (1,_) => "DTS-HD",
                    (_,1) => "MLP",
                    (-1,-1) => "−",
                    _ => "?"
                };
                return $"Windows Audio · Mix {Channels} ch / {Rate} Hz · IEC HD {hd}";
            }
        }
    }

    static unsafe Capabilities Read(nint client)
    {
        var mix = (delegate* unmanaged[Stdcall]<nint,nint*,int>)(*(nint**)client)[8];
        nint ptr = 0;
        try
        {
            if (mix(client,&ptr) < 0 || ptr == 0) return default;
            int channels = Marshal.ReadInt16(ptr,2), rate = Marshal.ReadInt32(ptr,4);
            if (channels is < 1 or > 64 || rate is < 8000 or > 768000) return default;
            // Each exact match is only a format declaration by the driver.
            // A real encoded stream would still require matching initialization.
            return new(channels,rate,Supports(new("0000000b-0cea-0010-8000-00aa00389b71")),
                                     Supports(new("0000000c-0cea-0010-8000-00aa00389b71")));
        }
        finally { Marshal.FreeCoTaskMem(ptr); }
        int Supports(Guid type)
        {
            bool unknown = false;
            foreach (uint mask in (ReadOnlySpan<uint>)[0x63f,0xff])
                foreach (uint content in (ReadOnlySpan<uint>)[48000,96000])
                {
                    int hr = Check(client,type,mask,content,content == 48000 ? 6u : 8u);
                    if (hr == 0) return 1;
                    if ((uint)hr != 0x88890008) unknown = true; // AUDCLNT_E_UNSUPPORTED_FORMAT
                }
            return unknown ? 0 : -1;
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    sealed class Completion : IEndpointCompletion
    {
        internal readonly TaskCompletionSource<Capabilities> Result =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public unsafe int ActivateCompleted(nint operation)
        {
            nint raw = 0, client = 0;
            Capabilities value = default;
            try
            {
                var get = (delegate* unmanaged[Stdcall]<nint,int*,nint*,int>)(*(nint**)operation)[3];
                int status = -1;
                if (get(operation,&status,&raw) >= 0 && status >= 0 && raw != 0 &&
                    Marshal.QueryInterface(raw,in ClientId,out client) >= 0 && client != 0)
                    value = Read(client);
            }
            catch (Exception) { }
            finally
            {
                if (client != 0) Marshal.Release(client);
                if (raw != 0) Marshal.Release(raw);
                Result.TrySetResult(value);
            }
            return 0;
        }
    }

    internal static async Task<Capabilities> Probe(string renderId, CancellationToken token)
    {
        if (string.IsNullOrEmpty(renderId) || token.IsCancellationRequested) return default;
        var callback = new Completion();
        nint request = 0;
        try
        {
            if (ActivateAudioInterfaceAsync(renderId,in ClientId,0,callback,out request) < 0)
                return default;
            return await callback.Result.Task.WaitAsync(TimeSpan.FromSeconds(2),token).ConfigureAwait(false);
        }
        catch (Exception) { return default; }
        finally
        {
            if (request != 0) Marshal.Release(request);
            GC.KeepAlive(callback);
        }
    }
}

[ComVisible(true), Guid("41d949ab-9862-444a-80f6-c261334da5eb"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IEndpointCompletion
{
    [PreserveSig] int ActivateCompleted(nint operation);
}
