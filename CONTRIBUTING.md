# Contributing to AETHER

Start with [the build guide](docs/development/NATIVE_BUILD.md). Keep
test media, profiles and generated binaries outside version control.
Use synthetic local fixtures for playback and network regression tests.

Check both interface languages, keyboard access and diagnostic redaction.
Review every source change, including the allowlist in build/source-inputs.txt.
Run build/Preflight.ps1 with -Full from a clean Git checkout before packaging.
Keep security findings private and use [the security policy](SECURITY.md).

Discuss substantial changes in [Discussions](https://github.com/vmry/AETHER/discussions) first. Use one branch per change, describe how to reproduce the original behaviour and include a regression test. Explain which Windows versions and devices you checked. Pull requests run with read-only permissions. By submitting original code you agree to distribute it under GPL-3.0-or-later. See the [code of conduct](CODE_OF_CONDUCT.md).
