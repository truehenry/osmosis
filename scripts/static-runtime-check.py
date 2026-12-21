#!/usr/bin/env python3
"""Record ARM PE imports and exports without claiming phone API compatibility."""
import json, sys
from pathlib import Path
import pefile
root = Path(sys.argv[1])
result = {'device_api_compatibility': 'unverified: target API set schema and DLL exports unavailable', 'binaries': {}}
for name in ('webkit.dll', 'libEGL.dll', 'libGLESv2.dll'):
    pe = pefile.PE(str(root / name))
    if pe.FILE_HEADER.Machine != 0x1c4: raise SystemExit(name + ' is not ARM32')
    imports = {e.dll.decode('ascii'): [i.name.decode('ascii') if i.name else '#%d' % i.ordinal for i in e.imports] for e in getattr(pe, 'DIRECTORY_ENTRY_IMPORT', [])}
    exports = [e.name.decode('ascii') if e.name else '#%d' % e.ordinal for e in getattr(getattr(pe, 'DIRECTORY_ENTRY_EXPORT', None), 'symbols', [])]
    result['binaries'][name] = {'machine': 'ARMNT (0x1c4)', 'imports': imports, 'exports': exports}
if 'lw_init' not in result['binaries']['webkit.dll']['exports'] or 'lw_view_create' not in result['binaries']['webkit.dll']['exports']:
    raise SystemExit('Required WebKit embedding exports absent')
(root / 'static-check.json').write_text(json.dumps(result, indent=2, sort_keys=True) + '\n')
print('ARM32 headers and embedding exports checked; device API compatibility unverified.')
