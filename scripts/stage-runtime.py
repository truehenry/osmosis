#!/usr/bin/env python3
"""Stage the source-built engine and ANGLE for framework packaging."""
import argparse
import hashlib
import json
import shutil
import struct
from pathlib import Path

p = argparse.ArgumentParser()
p.add_argument('--webkit', type=Path, required=True)
p.add_argument('--angle-dir', type=Path, required=True)
p.add_argument('--icu', type=Path, required=True)
p.add_argument('--ca', type=Path, required=True)
p.add_argument('--output', type=Path, required=True)
a = p.parse_args()
files = {'webkit.dll': a.webkit, 'libEGL.dll': a.angle_dir / 'libEGL.dll',
         'libGLESv2.dll': a.angle_dir / 'libGLESv2.dll', 'icudt77l.dat': a.icu, 'cacert.pem': a.ca}
for name, path in files.items():
    if not path.is_file(): raise SystemExit(f'Missing {name}: {path}')
    if name.endswith('.dll'):
        with path.open('rb') as f:
            if f.read(2) != b'MZ': raise SystemExit(f'Invalid PE: {path}')
            f.seek(0x3c); offset = struct.unpack('<I', f.read(4))[0]
            f.seek(offset)
            if f.read(4) != b'PE\0\0' or struct.unpack('<H', f.read(2))[0] != 0x1c4:
                raise SystemExit(f'Not ARM Thumb-2: {path}')
if a.output.exists(): raise SystemExit(f'Output already exists: {a.output}')
a.output.mkdir(parents=True)
manifest = {}
for name, path in files.items():
    dest = a.output / name
    shutil.copyfile(path, dest)
    manifest[name] = {'bytes': dest.stat().st_size, 'sha256': hashlib.sha256(dest.read_bytes()).hexdigest()}
(a.output / 'runtime-files.json').write_text(json.dumps(manifest, indent=2, sort_keys=True) + '\n')
print(f'Staged {len(files)} files in {a.output}; package with the required source and licence bundle.')
