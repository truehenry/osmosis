#!/usr/bin/env python3
"""Range-read selected installation files from the existing Actions artifact."""
import collections, io, os, struct, sys, urllib.error, urllib.request, zipfile
from pathlib import Path

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args): return None
headers = {'Authorization': 'Bearer ' + os.environ['GITHUB_TOKEN'], 'Accept': 'application/vnd.github+json', 'User-Agent': 'OsmosisView'}
try:
    urllib.request.build_opener(NoRedirect()).open(urllib.request.Request('https://api.github.com/repos/truehenry/osmosis/actions/artifacts/17433658220/zip', headers=headers))
    raise SystemExit('Expected artifact redirect')
except urllib.error.HTTPError as e:
    if e.code not in (301, 302, 303, 307, 308): raise
    url = e.headers['Location']
with urllib.request.urlopen(urllib.request.Request(url, method='HEAD')) as r:
    outer_size = int(r.headers['Content-Length'])
class Remote(io.RawIOBase):
    cache = collections.OrderedDict()
    block = 4 * 1024 * 1024
    def __init__(self, base, size): self.base, self.size, self.pos = base, size, 0
    def readable(self): return True
    def seekable(self): return True
    def tell(self): return self.pos
    def seek(self, offset, whence=0):
        self.pos = (0 if whence == 0 else self.pos if whence == 1 else self.size) + offset
        return self.pos
    def read(self, n=-1):
        if n < 0: n = self.size - self.pos
        n = max(0, min(n, self.size - self.pos)); result = bytearray()
        while n:
            absolute = self.base + self.pos; index = absolute // self.block
            if index not in self.cache:
                start = index * self.block; end = min(start + self.block, outer_size) - 1
                req = urllib.request.Request(url, headers={'Range': f'bytes={start}-{end}'})
                with urllib.request.urlopen(req, timeout=90) as r: data = r.read()
                if len(data) != end - start + 1: raise ValueError('Bad range response')
                self.cache[index] = data
                if len(self.cache) > 4: self.cache.popitem(last=False)
            else: self.cache.move_to_end(index)
            block = self.cache[index]; offset = absolute % self.block
            take = min(n, len(block) - offset)
            result.extend(block[offset:offset + take]); self.pos += take; n -= take
        return bytes(result)
outer = zipfile.ZipFile(Remote(0, outer_size))
entries = outer.infolist()
if len(entries) != 1 or entries[0].compress_type != zipfile.ZIP_STORED: raise SystemExit('Unexpected outer artifact layout')
entry = entries[0]; outer.fp.seek(entry.header_offset)
hdr = struct.unpack('<IHHHHHIIIHH', outer.fp.read(30))
base = entry.header_offset + 30 + hdr[-2] + hdr[-1]
inner = zipfile.ZipFile(Remote(base, entry.file_size))
out = Path(sys.argv[1]); out.mkdir(parents=True, exist_ok=True)
selected = {'OsmosisView.Runtime.appx', 'OsmosisView.Test.appx', 'runtime-files.json', 'static-check.json', 'README.txt'}
for entry in inner.infolist():
    path = Path(entry.filename)
    if path.is_absolute() or '..' in path.parts: raise SystemExit('Unsafe archive path')
    if entry.is_dir() or not (entry.filename in selected or entry.filename.startswith('Dependencies/') or entry.filename.startswith('notices/')): continue
    dest = out / path; dest.parent.mkdir(parents=True, exist_ok=True)
    with inner.open(entry) as src, dest.open('wb') as dst:
        while True:
            chunk = src.read(1024 * 1024)
            if not chunk: break
            dst.write(chunk)
print('Extracted installation files and notices; source archives remain in artifact 17427396235.')
