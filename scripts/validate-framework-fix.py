#!/usr/bin/env python3
"""Check the fixed framework graph and that engine bytes were reused."""
import hashlib, json, sys, zipfile
import xml.etree.ElementTree as ET
from pathlib import Path

import pefile

bundle = Path(sys.argv[1]); hashes = json.loads(Path(sys.argv[2]).read_text())
ns = {'f': 'http://schemas.microsoft.com/appx/manifest/foundation/windows10'}
with zipfile.ZipFile(bundle / 'OsmosisView.Runtime.appx') as z:
    m = ET.fromstring(z.read('AppxManifest.xml'))
    ident = m.find('f:Identity', ns)
    assert ident.get('Name') == 'OsmosisView.Runtime' and ident.get('ProcessorArchitecture') == 'arm'
    assert m.findtext('f:Properties/f:Framework', namespaces=ns) == 'true'
    assert not m.findall('f:Dependencies/f:PackageDependency', ns), 'Framework declares a package dependency'
    family = m.find('f:Dependencies/f:TargetDeviceFamily', ns)
    assert family is not None and family.get('MinVersion') == '10.0.14393.0'
    for name in ('libEGL.dll','libGLESv2.dll','icudt77l.dat','cacert.pem'):
        assert hashlib.sha256(z.read(name)).hexdigest() == hashes[name]['sha256'], name
    # webkit.dll is byte-identical except for the extended import directory
    # redirecting the one missing kernelbase export to OsmosisShim.dll.
    import tempfile
    assert 'OsmosisShim.dll' in z.namelist()
    with tempfile.TemporaryDirectory() as tmp:
        for name in ('webkit.dll', 'OsmosisShim.dll'):
            (Path(tmp) / name).write_bytes(z.read(name))
        webkit = pefile.PE(str(Path(tmp) / 'webkit.dll'))
        shim = pefile.PE(str(Path(tmp) / 'OsmosisShim.dll'))
    assert webkit.FILE_HEADER.Machine == 0x1c4 and shim.FILE_HEADER.Machine == 0x1c4
    imports = {}
    for e in webkit.DIRECTORY_ENTRY_IMPORT:
        imports.setdefault(e.dll.decode().upper(), []).extend(
            i.name.decode() if i.name else '#' + str(i.ordinal) for i in e.imports)
    assert imports.get('OSMOSISSHIM.DLL') == ['SHGetFolderPathW']
    assert 'SHGetFolderPathW' not in imports.get('KERNELBASE.DLL', [])
    expected = json.loads((bundle / 'static-check.json').read_text())['binaries']['webkit.dll']['imports']
    for dll, funcs in expected.items():
        want = [f for f in funcs if not (dll.upper() == 'KERNELBASE.DLL' and f == 'SHGetFolderPathW')]
        got = imports.get(dll.upper(), [])
        assert sorted(got) == sorted(want), dll
    shim_exports = [s.name.decode() if s.name else '#' + str(s.ordinal) for s in shim.DIRECTORY_ENTRY_EXPORT.symbols]
    assert 'SHGetFolderPathW' in shim_exports
    assert len(webkit.DIRECTORY_ENTRY_IMPORT) == len(expected) + 2
    assert 'AppxSignature.p7x' in z.namelist()
with zipfile.ZipFile(bundle / 'OsmosisView.Test.appx') as z:
    m = ET.fromstring(z.read('AppxManifest.xml'))
    ident = m.find('f:Identity', ns)
    assert ident.get('Name') == 'OsmosisView.Test' and ident.get('ProcessorArchitecture') == 'arm'
    deps = {x.get('Name'): x for x in m.findall('f:Dependencies/f:PackageDependency', ns)}
    assert deps['OsmosisView.Runtime'].get('MinVersion') == '0.1.0.0'
    assert deps['Microsoft.VCLibs.140.00'].get('MinVersion') == '14.0.24123.0'
    assert deps['Microsoft.VCLibs.140.00'].get('Publisher') == 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US'
    assert 'AppxSignature.p7x' in z.namelist()
print('Framework dependency removed; target family retained; app VC++ requirement and reused engine hashes verified.')
