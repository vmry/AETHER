# Playback compatibility

AETHER BETA 1.0 · Windows x64 · [Engine internals](development/ENGINE.md)

“Tested” means that representative inputs worked. Individual provider formats and codec profiles can differ. The app uses one playback engine. It does not start an external player or install a codec pack.

| Area | Evidence and limits |
|---|---|
| **Tested** · IPTV | M3U / M3U8, Xtream Codes, XMLTV, selected MPEG-TS, HLS and MPEG-DASH inputs. Covered by local provider fixtures, including redirects, time shift, catch-up, recording and reconnects. Archive access and simultaneous streams depend on the subscription. |
| **Tested** · Files | Representative MP4, MOV, Matroska, MPEG-TS and FLV inputs. Container recognition alone cannot guarantee playback of every stream inside. |
| **Tested** · Sound | AAC and selected lossless and compressed files, including FLAC, ALAC, Vorbis, DTS Core. Stereo output and downmix markers have been checked. |
| **Tested** · Captions | Text and selected image subtitles, track switching and Off for both tracks. Burned-in captions cannot be removed. Complex ASS layouts and layered PGS can differ. |
| **Hardware dependent** · Video | H.264 and HEVC including selected Main 10 streams. Local 4K content at 50 and 60 fps has been exercised. Windows Media Foundation, D3D11 and the installed graphics driver determine the active path. Windows N installations need the media components. |
| **Hardware dependent** · HDR | PQ and HLG reached the FP16 presentation path with Windows HDR enabled on a compatible display. This is a pipeline check. Panel brightness and colour accuracy were not calibrated. |
| **Hardware dependent** · Sound | AC-3 and E-AC-3 availability varies by Windows edition and decoder. Multi-channel decoding can result in stereo output. |
| **Experimental** | Selected high-depth AVC, DTS-HD MA/XLL and TrueHD profiles. The tests cover specific channel layouts and sample rates. Unsupported layouts can fail or provide only a core track. |
| **Unverified** | Sustained 8K playback, physical discrete surround, all audio-device changes during playback, every GPU and provider. A source may be audible before its video track is detected. Some live sources may remain audio-only. |
| **Unsupported** | Dolby Vision dynamic metadata, HDR10+ dynamic rendering, Atmos or DTS:X object rendering, HD bitstream passthrough and protected subscription apps requiring their own DRM client. |

Press **I** for the selected streams and decoder. For a reproducible fault, record a short trace in **Settings → Help → Diagnostics**. Keep the report private. [Troubleshooting](user/FAQ.md)

## Files with offset track starts

With a deliberately delayed first video timestamp, a local MP4 can start its picture early and hold the final frame while sound continues. A local MPEG-TS file can report a shortened duration or jump back near the end. Both effects also occurred with the Windows media API alone. In a separate live test, delivering the first video data 2.4 seconds after audio still produced continuous pictures. That test cannot account for every provider.
