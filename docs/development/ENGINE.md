# AETHER ENGINE 1.0.0-beta.1

The library has three cooperating layers. None starts an external media tool. A working console consumer is in [validation/Harness](../../validation/Harness/README.md).

* AETHER.Engine holds the transport and data types. TsTimeline consumes consecutive MPEG-TS segments, unwraps the 33-bit clock and returns a TsSegment with section, common shift, presentation and decoding clocks and keyframes. Do not mix transports in one instance. DashManifestReader produces local requests for the guarded relay. MatroskaIndex.Read accepts a seekable stream. Timing.Samples indicates whether measured cadence is available. The analysis is bounded. An absent value is not zero frames per second.
* PlaybackTimeline.Insert returns a one-based ID. Select takes a SubtitleSelection, including (0,0) for Off. Resolve takes media time and text delay in seconds and returns a CaptionPair. Text and PGS objects share this time base. Complex ASS layout and multi-object PGS are not guaranteed. Avoid sharing mutable timelines across sessions.
* AETHER.Core owns Network, Sessions, Relay, the recording service and the cancellable worker transport. Sessions.StartAsync accepts a provider or a local file, Media, an HWND, settings and a cancellation token. Dispose the returned session asynchronously before releasing its HWND. PlaybackSlot filters results by generation. Live changes can reuse the process, never the active MediaPlayer or a previous provider grant. A live seek uses a finite window, then a fresh live window on return. Connection slots are shared with timer recordings.
* The isolated desktop and console workers compile the same engine/windows adapter. Windows Media Foundation supplies the presentation clock, device negotiation and the Windows codecs in frame-server mode. WindowsVideo submits to DXGI through Direct3D 11. The UI reads cached snapshots, displays surfaces and composes captions. A successful Present call does not confirm physical scanout or HDMI output.

## Packet and sample contracts

PacketTrack describes packet locations, dimensions, channel count, decoder configuration, and times in seconds. MediaIndex parses Matroska lacing, captions, timestamps and codec-private data. FlashVideo normalizes AVC parameter sets, presentation and decoding timestamps. LocalTransport handles selected single-program AVC plus DTS or TrueHD files. StudioVideo indexes MOV samples and reconstructs QuickTime Animation, ProRes and FLV1 before the bounded BGRA conversion. The Windows path handles other supported profiles. A direct decoder error terminates the affected worker session. Do not retry untrusted Ogg or Vorbis input through an installed Web Media Extensions handler.

EngineAudio owns native interleaved integer samples, seeking and channel mapping. FlacDecoder uses integer prediction and 33-bit stereo side samples. VorbisDecoder uses floor 1, residue 0/1/2, coupling and a windowed inverse transform. TrueHdDecoder and DtsDecoder reconstruct supported substreams before channel reduction. The output of these decoders is a stereo float feed. Discrete multichannel playback, object rendering and passthrough are outside this feed. Extend PacketTrack and StreamAdapter together for a new codec. Keep decoder state per stream and network policy in the relay. StreamAdapter uses MediaStreamSource to submit raw frames, compressed access units and PCM to one media clock. A seek may require packets preceding the requested timestamp.

ColorProbe reports source signalling. The standard surface is SDR BGRA8. Local BT.2020 PQ and HLG may use a linear FP16 scRGB swap chain on an active HDR monitor. Windows manages the display transform. No dynamic Dolby Vision or explicit HDR10 metadata pass-through. Do not use the reported transfer function as evidence for HDR scanout. For local chart verification only, the combination of AETHER_QA_QUIET=1 and AETHER_QA_FRAMES=1 activates numeric chart telemetry in the worker directory. Both flags must be absent in normal operation.

The ISO reader also indexes ALAC sample descriptions (including
QuickTime wave atoms) and selected progressive AVC High 4:4:4 I/P tracks.
The tagged 8/10-bit path handles full-range GBR and BT.601/709 YCbCr at either
range. It supports up to four short-term references, CABAC and CAVLC, 4×4 and
8×8 reconstruction, and in-loop filtering. The 12-bit checks cover I_PCM and
P skip only. Output is rounded to BGRA8. A fresh decoder starts on the preceding
sync sample after a seek. It feeds BGRA into the same clock as ALAC or AAC.
DtsXll handles a primary single-band channel set with independent residuals. Multi-band, object audio and broad DTS-HD MA coverage remain unverified. TrueHD support is limited to tested channel assignments and rates. AudioEndpoint probes the selected device without starting an encoded stream. The tested XBR syntax adds residuals to DTS Core. Unknown extensions may
leave only core audio. Elementary DTS indexing is bounded. An audio format
change that would invalidate the opened channel mask stops this stream.

The live recorder accounts for complete AAC access units when joining
discontinuities. Studio timer recordings packetize already compressed
Studio AVC and AAC samples into TS. No provider sessions are opened for
that offline source. Minimized windows stop copying and analysing pictures.
The watchdog counts skipped notifications independently of submitted frames.

For local chart measurements only, AETHER_QA_CHART selects rgb, loop or sync
with the two diagnostic flags above. Logs contain numeric probe results.
Do not enable test flags for personal playback.

## References

* [RFC 9639](https://www.rfc-editor.org/rfc/rfc9639.html) and the [Vorbis I specification](https://xiph.org/vorbis/doc/Vorbis_I_spec.html) describe lossless prediction and Vorbis bitpacking.
* [Matroska codec mappings](https://www.matroska.org/technical/codec_specs.html) describe CodecPrivate and packet mappings.
* [MediaStreamSource](https://learn.microsoft.com/en-us/uwp/api/windows.media.core.mediastreamsource) describes the Windows sample boundary. [DXGI frame statistics](https://learn.microsoft.com/en-us/windows/win32/api/dxgi/nf-dxgi-idxgiswapchain-getframestatistics) describe the separate presentation observations.
* See the decoder headers for format-specific standards and limits.

The test host only accepts the authorised test directory. Use a local loopback fixture for integration tests. Only request multiple simultaneous streams if the source permits it. The default limit is one connection.
