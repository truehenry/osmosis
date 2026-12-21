# Milestone 2: prebuilt engine audit

Static analysis only; no Lumia 735, Windows 10 Mobile 14393 system image, or execution was available. The package is a plausible ARM32 candidate, not a verified working runtime. In particular, this audit cannot establish a complete, exact runtime footprint including the OS, installed framework, RAM, GPU allocations, caches, or app host.

## Provenance and reproduction

Upstream commit: `8033560ac7c2f5060c3de13d52a5ccb7fcf8ad46`. Package: [Browser_0.1.0.64_ARM.appx](https://github.com/mcap0/windowsphone8.1_revival/blob/8033560ac7c2f5060c3de13d52a5ccb7fcf8ad46/builds/Browser_0.1.0.64_ARM.appx); SHA-256 `0d612233560c3b3e5c289f1f31c265b229f8a9dc805aecbddd76295de27d140b`. Header and upstream notices are retained in `third_party/upstream/`. Upstream warns that this binary was built with a phone-collected PGO profile and prebuilt MetroSurf ANGLE; its exact build is not yet reproducible from a release tag. See [upstream browser notes](https://github.com/mcap0/windowsphone8.1_revival/blob/8033560ac7c2f5060c3de13d52a5ccb7fcf8ad46/docs/browser.md).

On macOS, with Python 3 and pefile:

```sh
python3 -m pip install pefile==2024.8.26
curl -fL 'https://raw.githubusercontent.com/mcap0/windowsphone8.1_revival/8033560ac7c2f5060c3de13d52a5ccb7fcf8ad46/builds/Browser_0.1.0.64_ARM.appx' -o browser.appx
python3 tools/audit_appx.py browser.appx > package.json
cmp package.json audit/package.json
unzip browser.appx -d browser-extracted
```

`package.json` records every archive entry's uncompressed bytes and SHA-256, PE headers, named and ordinal static and delay imports, and exports. It checks the pinned package digest before inspection. It does not detect all dynamic loads, WinRT activation, API-set host mappings or runtime behavior.

## On-disk sizes

| Packaged runtime candidate | Uncompressed bytes |
| --- | ---: |
| webkit.dll | 60,162,048 |
| libEGL.dll | 29,336 |
| libGLESv2.dll | 1,164,440 |
| icudt77l.dat | 31,895,376 |
| cacert.pem | 223,752 |
| **Five-file subtotal** | **93,474,952** |

This is 89.1447 MiB, a concrete bundle subtotal, not a proved minimal or complete deployment or memory footprint. ICU and CA paths are passed through `lw_config.resource_directory`; the CA bundle is needed for the bundled TLS trust configuration. Optional content-blocking rules are referenced by the header but absent from the package. Full APPX contents, including the browser host and package metadata, total **95,089,470 bytes** uncompressed; the downloaded ZIP is **45,813,935 bytes**. Framework dependencies are not packaged and their sizes are unknown. PE image sizes in the JSON are virtual image reservations, not measurements of resident memory.

## Architecture, dependencies and compatibility

All four PE files (`webkit.dll`, both ANGLE DLLs, `Browser.exe`) have machine `0x1c4` (ARM Thumb-2), consistent with ARM32. WebKit exports 47 named `lw_*` functions; all function names in the pinned `lumiaweb.h` match these exports. This checks names, not calling convention, structure layout, or binary/source version equivalence. The header documents initialization, a `SwapChainPanel` view, callbacks and threading. The host must respect callback lifetimes, threading and input/UI integration.

The manifest targets ARM, Windows Phone 8.1 (minimum and max tested 6.3.1), and declares `Microsoft.VCLibs.120.00.Phone` >= `12.0.30113.0`; the package has no framework DLLs. ANGLE imports `msvcr120_app.dll`, `msvcp120_app.dll`, `d3d11.dll` and `D3DCOMPILER_47.dll`; Browser.exe additionally imports `vccorlib120_app.dll` and `PhoneAppModelHost.dll`. WebKit statically imports ANGLE, BCRYPT, COMBASE, CRYPT32, DWRITE, IPHLPAPI, KERNELBASE, NTDLL and WS2_32. API-set contracts and individual symbols are in the JSON. WebKit's empty delay-import table does not rule out runtime `LoadLibrary`/WinRT dependencies. The upstream documentation describes the WebKit C/C++ runtime as statically linked and its network, image and text libraries as linked into WebKit; ANGLE still needs the separate VC++ runtime.

The upstream reports import checking against a Windows Phone 8.1 device and testing on an interop-unlocked Lumia 1020; neither proves availability on this 14393.2551 device. No target-specific export inventory or API-set schema was available, so **missing Windows APIs and unsupported target dependencies are undetermined**, including whether D3DCOMPILER_47, each API-set mapping, graphics feature level and VC++ framework are present and usable. Comparing against desktop Windows is not an adequate substitute. Match each JSON import (including ordinals and forwarded exports) to the actual phone's DLL exports, resolving API sets with its own schema, then test loading, rendering, networking, TLS and memory on the phone. 1 GB RAM feasibility is unmeasured.

The supplied APPX has no `AppxSignature.p7x`; normal installation requires a properly signed package, matching publisher and trusted certificate, plus sideload/developer settings and the framework. [Microsoft sideload guidance](https://learn.microsoft.com/en-us/windows/application-management/sideload-apps-in-windows-10) describes signing and trust. The declared capabilities are internet, private network and location, with no explicit interop capability. **Interop unlock is not established as required** for this engine or ordinary signed app deployment; the upstream used an unlocked phone, and hidden runtime requirements remain unverified. Developer mode/sideloading and interop unlock are different.

## Changes for a future shared runtime

No binary patch is proven necessary at this stage. A future implementation must package the five files and the correct ARM VC++ framework dependency, expose the existing C ABI to a compatible in-process host, pass accessible resource/data directories and a SwapChainPanel, and handle callback threading, app lifecycle, permissions and signing. A Windows 10 UWP framework package's ability to host these Windows Phone 8.1 binaries, dependency resolution and cross-package resource paths require a device experiment before selecting packaging or patching. Do not patch or rebuild WebKit without evidence of an actual incompatibility.

Upstream's AGPL-3.0-or-later licence, third-party attribution and original header are preserved. Before redistributing binaries, obtain and include all component-specific licence texts, copyright notices and required corresponding source/offer as applicable; the upstream summary alone is not a complete redistribution licence bundle.
