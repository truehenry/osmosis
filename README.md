# OsmosisView

Source build migration is in progress. Do not use the legacy prebuilt packaging workflow for releases: it fetches the older APPX. The source build scripts are untested and do not yet produce signed packages or a complete source and licence bundle.

`scripts/build-webkit-source.sh` follows upstream's pinned WebKit sources and patches using Release without PGO; it requires a separately provisioned upstream-compatible ARM MSVC/Windows SDK sysroot. `scripts/build-angle-source.ps1` builds upstream's pinned ANGLE revision with a Windows Phone 8.1 toolchain. The hosted Windows 2022 runner lacks that toolchain, as shown by the source-build preflight workflow. A Windows runner with Visual Studio 2013 and Windows Phone 8.1 SDK, or a verified way to install the equivalent toolset, is required.

Milestone 3 is **in progress and unverified**. This checkout contains a proposed Windows 10 Mobile ARM framework manifest, minimal UWP test host, packaging script and manually dispatched Windows workflow. It does not contain a working build, verified signatures, downloadable packages or device results.

The framework is designed to hold the five unmodified runtime files, downloaded from the pinned upstream APPX and hash checked. The test declares a package dependency, obtains the framework resource directory from the package graph, uses the C ABI represented by `third_party/upstream/lumiaweb.h`, and keeps application data in its own storage. No engine files are copied into the test package. Correct ABI marshaling, framework DLL/resource resolution and rendering on 14393 still require a real build and device test.

The workflow requires a trusted source URL and independently obtained SHA-256 for an ARM `Microsoft.VCLibs.120.00.Phone` APPX. It checks its package identity, version, architecture and Microsoft signature; it does not replace this dependency with a newer VC runtime. It downloads the audited WebKit package, builds the app with MSBuild, signs using a temporary per-run self-signed certificate, checks signatures and package content, and assembles a ZIP. This workflow has not run. A certificate generated on each run changes the signing identity; builds are for isolated testing only. Never commit private keys.

Before redistributing runtime binaries, obtain all applicable third-party licence texts and corresponding sources/offer; the preserved upstream licence and third-party notice are a starting point, not the full component licence bundle. This is a release blocker. Review the upstream PGO/ANGLE provenance notes in [the milestone 2 audit](audit/README.md).

Current blockers: the connected GitHub account lacks push permission for `truehenry/osmosis`, this macOS host has no Windows SDK/MSBuild, and a verified distributable copy of the Phone VC++ dependency has not been supplied. Consequently the workflow, package signatures, dependency closure, package sizes and installation instructions remain unvalidated. No device execution is claimed.
