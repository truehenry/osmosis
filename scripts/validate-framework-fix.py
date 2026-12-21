#!/usr/bin/env python3
"""Check the fixed framework graph and that engine bytes were reused."""
import hashlib, json, sys, zipfile
import xml.etree.ElementTree as ET
from pathlib import Path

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
    for name in ('webkit.dll','libEGL.dll','libGLESv2.dll','icudt77l.dat','cacert.pem'):
        assert hashlib.sha256(z.read(name)).hexdigest() == hashes[name]['sha256'], name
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
