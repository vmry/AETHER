# Components in AETHER ENGINE

AETHER's original source is distributed under [GPL-3.0-or-later](LICENSE).
The [component list](build/WINDOWS-NOTICES.md) identifies third-party
software and links to the applicable terms. The installer uses
[Inno Setup](licenses/innosetup.txt). The Windows media framework and
device drivers are supplied by the operating system or hardware vendor.
Optional codecs depend on the target machine. This beta does
not install codec packages.

In the packaged app, see WinUILicenses for original notices and
SBOM.cdx.json for package versions, hashes and dependencies. For a
source build the corresponding records are in build/evidence.
No sample library or test fixtures are included in the distribution.

## Decoder specifications and numeric data

AETHER implements the bitstream processing and signal reconstruction.
The following numeric parameters come from published technical standards.
The copyright notices on those publications remain applicable to the
publications. The documents themselves are not redistributed.

- [ETSI TS 102 114 V1.5.1](https://www.etsi.org/deliver/etsi_ts/102100_102199/102114/01.05.01_60/ts_102114v010501p.pdf)
  © ETSI and European Broadcasting Union 2018. The DTS Core and XBR
  paths use levels, steps, channel scaling, prefix codes and synthesis
  filters from D.1–D.3, D.5 and D.8. The representation in
  `engine/DtsTables.cs` uses 62 decision trees derived from 2,705
  codewords and four folded filter kernels of 256 numbers each.
  `engine/DtsXll.cs` implements a limited independent XLL profile.
  It calculates the reflection coefficients from their indices at
  runtime. No XLL coefficient table was copied.
- [ITU-T H.264 (08/2021)](https://www.itu.int/rec/T-REC-H.264-202108-S/en)
  © ITU 2021. The limited AVC High 4:4:4 path accepts tagged GBR and
  selected YCbCr streams. `engine/AvcTables.cs` contains 363 variable-length
  codewords, 1,032 stored context initialization pairs, scan increments,
  probability ranges and transitions from clauses 9.2 and 9.3.
  `engine/AvcCabac.cs` and `engine/AvcRgbDecoder.cs` implement context
  mapping, prediction and reconstruction using clauses 8 and 9.
  `engine/AvcDepth.cs` includes the scaling factors in equation 8-318.
  `engine/AvcFilter.cs` uses the nontrivial index ranges of tables
  8-16 and 8-17 for in-loop filtering.

The SBOM records SHA-256 for these six parameter-bearing files
(UTF-8 without BOM, LF). No endorsement, conformance certification
or patent licence is claimed for any codec.

ALAC packet parsing, Rice coding and prediction
are implemented in engine/AlacDecoder.cs. The format description of Apple's
ALACSpecificConfig informs the parser. No Apple decoder code is included.
The app does not load the independent reference encoders or decoders used
in testing. Do not distribute any test fixtures with the application.
