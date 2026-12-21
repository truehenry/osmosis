# ANGLE fallback provenance

The upstream Browser 0.1.0.64 APPX contains the MetroSurf 2.0.1 prebuilt ANGLE DLLs. Upstream identifies them as Microsoft's WinRT ANGLE fork version 2.1.8, commit `e0a02ffcdaa58405c7660a552e723606f5ae12a9`, and says the DLLs were taken from MetroSurf, not built by the revival project. Its documented MD5s match the files (MD5 identifies the upstream-recorded files, not their origin cryptographically):

- `libEGL.dll`: MD5 `afcfd089ca7f1f6ddf409c60ac9d1719`; SHA-256 `155bd02c713a5e6c271e92cd53d56b8a926594514badfbf84eaf164dd8fdc01c`.
- `libGLESv2.dll`: MD5 `049562367df75f93bb55d0bec789fb5f`; SHA-256 `8f6646af4f4decbeb477588d6ba9c0c90e3e84979920f8e45535117985f22497`.

Upstream provenance: [browser.md](https://github.com/mcap0/windowsphone8.1_revival/blob/8033560ac7c2f5060c3de13d52a5ccb7fcf8ad46/docs/browser.md), [THIRD-PARTY.md](https://github.com/mcap0/windowsphone8.1_revival/blob/8033560ac7c2f5060c3de13d52a5ccb7fcf8ad46/THIRD-PARTY.md). Its statement about source version is not proof that these binaries were built from precisely that commit without patches. `LICENSE` is the licence from that commit; check for additional embedded third-party notices before distribution. This fallback does not replace the separate licence and corresponding-source requirements of the newly built WebKit runtime.
