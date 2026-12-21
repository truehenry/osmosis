#!/usr/bin/env python3
"""Inspect the pinned upstream APPX without executing its contents (pip install pefile)."""
import hashlib, json, sys, zipfile
import pefile

EXPECTED = '0d612233560c3b3e5c289f1f31c265b229f8a9dc805aecbddd76295de27d140b'
def sha(data): return hashlib.sha256(data).hexdigest()
def name(value): return value.decode('ascii', 'replace') if value else None

def main(path):
    data = open(path, 'rb').read()
    if sha(data) != EXPECTED: raise SystemExit('APPX SHA-256 mismatch')
    with zipfile.ZipFile(path) as z:
        files = {i.filename: {'bytes': i.file_size, 'sha256': sha(z.read(i))} for i in sorted(z.infolist(), key=lambda x: x.filename) if not i.is_dir()}
        binaries = {}
        for filename in ('webkit.dll', 'libEGL.dll', 'libGLESv2.dll', 'Browser.exe'):
            pe = pefile.PE(data=z.read(filename))
            imports = {}
            for entry in getattr(pe, 'DIRECTORY_ENTRY_IMPORT', []):
                imports[name(entry.dll)] = [name(i.name) or '#%d' % i.ordinal for i in entry.imports]
            delay = {}
            for entry in getattr(pe, 'DIRECTORY_ENTRY_DELAY_IMPORT', []):
                delay[name(entry.dll)] = [name(i.name) or '#%d' % i.ordinal for i in entry.imports]
            exports = [{'name': name(e.name), 'ordinal': e.ordinal, 'forwarder': name(e.forwarder)} for e in getattr(getattr(pe, 'DIRECTORY_ENTRY_EXPORT', None), 'symbols', [])]
            o=pe.OPTIONAL_HEADER
            binaries[filename] = {'machine': hex(pe.FILE_HEADER.Machine), 'subsystem': o.Subsystem, 'os_version': [o.MajorOperatingSystemVersion,o.MinorOperatingSystemVersion], 'subsystem_version': [o.MajorSubsystemVersion,o.MinorSubsystemVersion], 'image_size_bytes': o.SizeOfImage, 'imports': imports, 'delay_imports': delay, 'exports': exports}
        result = {'appx_sha256': sha(data), 'appx_bytes': len(data), 'uncompressed_total_bytes': sum(f['bytes'] for f in files.values()), 'files': files, 'binaries': binaries}
        print(json.dumps(result, indent=2, sort_keys=True))
if __name__ == '__main__': main(sys.argv[1])
