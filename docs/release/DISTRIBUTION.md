# Distribution contents

Both Windows x64 downloads use the same self-contained .NET and Windows App SDK application. Setup adds per-user installation and repair. The ZIP selects the portable profile using `portable.flag`. Windows supplies Media Foundation, SQLite and graphics and audio drivers. Optional Windows codec extensions are not installed by AETHER.

The application source is licensed under [GPL-3.0-or-later](../../LICENSE). Consult [Third-party notices](../../THIRD_PARTY_NOTICES.md) for the numerical tables, the SDK and the installer, [NuGet provenance](../../build/evidence/nuget.csv) for dependency identities and [Windows notices](../../build/WINDOWS-NOTICES.md) for the terms of redistributed components. The files retain their respective licences.

A release provides the complete corresponding source, SHA-256 checksums, packaged notices and a CycloneDX SBOM. The source archive includes the installation and recovery code and [build instructions](../development/NATIVE_BUILD.md). Test media, publishing keys and private data are excluded. The initial download has no Authenticode signature. The player independently verifies signed update metadata and package digests.
