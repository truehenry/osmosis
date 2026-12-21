#!/usr/bin/env python3
"""Fail if packaged framework contents or dependency identities diverge from the audited input."""
import hashlib
import json
import sys
import zipfile
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent

N = {'f': 'http://schemas.microsoft.com/appx/manifest/foundation/windows10'}
FILES = ['webkit.dll', 'libEGL.dll', 'libGLESv2.dll', 'icudt77l.dat', 'cacert.pem']

def fail(message): raise SystemExit(message)
def manifest(z): return ET.fromstring(z.read('AppxManifest.xml'))
def identity(root): return root.find('f:Identity', N)
def dep(root, name):
    return next((x for x in root.findall('f:Dependencies/f:PackageDependency', N) if x.get('Name') == name), None)

def main(folder, hashes, vc_name):
    with zipfile.ZipFile(folder / 'OsmosisView.Runtime.appx') as z:
        root = manifest(z); ident = identity(root)
        if ident.get('Name') != 'OsmosisView.Runtime' or ident.get('ProcessorArchitecture') != 'arm': fail('Invalid framework identity')
        if root.findtext('f:Properties/f:Framework', namespaces=N) != 'true': fail('Not declared a framework')
        if dep(root, vc_name) is None: fail('Missing expected VC++ dependency')
        for name in FILES:
            if hashlib.sha256(z.read(name)).hexdigest() != hashes[name]['sha256']: fail('Runtime hash mismatch: ' + name)
        if 'AppxSignature.p7x' not in z.namelist(): fail('Unsigned framework')
    with zipfile.ZipFile(folder / 'OsmosisView.Test.appx') as z:
        root = manifest(z); ident = identity(root)
        if ident.get('Name') != 'OsmosisView.Test' or ident.get('ProcessorArchitecture') != 'arm': fail('Invalid test identity')
        d = dep(root, 'OsmosisView.Runtime')
        if d is None or d.get('Publisher') != 'CN=OsmosisView Development' or d.get('MinVersion') != '0.1.0.0': fail('Missing test framework dependency')
        if any(Path(n).name.lower() in {f.lower() for f in FILES} for n in z.namelist()): fail('Engine file duplicated in test package')
        if 'AppxSignature.p7x' not in z.namelist(): fail('Unsigned test package')
    print('Package identities, signature entries, dependencies, and staged runtime file hashes present.')
    print('Cryptographic signatures must also be verified by SignTool; installation and execution are not verified.')

if __name__ == '__main__':
    if len(sys.argv) == 2:
        main(Path(sys.argv[1]), json.loads((ROOT / 'audit/package.json').read_text())['files'], 'Microsoft.VCLibs.120.00.Phone')
    elif len(sys.argv) == 4:
        main(Path(sys.argv[1]), json.loads(Path(sys.argv[2]).read_text()), sys.argv[3])
    else:
        raise SystemExit('Usage: validate_packages.py BUNDLE [RUNTIME-FILES.JSON VCLIBS-NAME]')
