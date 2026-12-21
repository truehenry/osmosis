#!/usr/bin/env python3
"""Check staged ANGLE's MSVC imports against a candidate ARM VCLibs APPX.

This checks PE metadata and static imports only; it does not verify signatures or OS compatibility.
"""
import sys
import zipfile
from pathlib import Path
import pefile

appx, angle = Path(sys.argv[1]), Path(sys.argv[2])
with zipfile.ZipFile(appx) as z:
    names = {Path(n).name.lower(): n for n in z.namelist() if n.lower().endswith('.dll')}
    for dll in ('libEGL.dll', 'libGLESv2.dll'):
        pe = pefile.PE(str(angle / dll))
        if pe.FILE_HEADER.Machine != 0x1c4: raise SystemExit(dll + ': not ARM32')
        for entry in pe.DIRECTORY_ENTRY_IMPORT:
            name = entry.dll.decode('ascii').lower()
            if not (name.startswith('vcruntime140') or name.startswith('msvcp140')): continue
            if name not in names: raise SystemExit(dll + ': missing framework DLL ' + name)
            target = pefile.PE(data=z.read(names[name]))
            if target.FILE_HEADER.Machine != 0x1c4: raise SystemExit(name + ': not ARM32')
            exports = getattr(getattr(target, 'DIRECTORY_ENTRY_EXPORT', None), 'symbols', [])
            byname = {e.name for e in exports if e.name}
            byordinal = {e.ordinal for e in exports}
            missing = [i.name.decode('ascii', 'replace') if i.name else '#' + str(i.ordinal)
                       for i in entry.imports if (i.name not in byname if i.name else i.ordinal not in byordinal)]
            if missing: raise SystemExit(f'{dll}: {name} lacks {", ".join(missing)}')
            print(f'{dll}: {len(entry.imports)} static imports present in {name}')
print('MSVC runtime imports resolved; verify framework signature, OS DLLs and device behavior separately.')
