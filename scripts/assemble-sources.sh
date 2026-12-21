#!/usr/bin/env bash
# Create corresponding-source material from the exact build inputs; do not include MSVC/Windows SDK files.
set -Eeuo pipefail
: "${OSMOSIS_BUILD_ROOT:?Set OSMOSIS_BUILD_ROOT to the source build root}"
: "${OSMOSIS_SOURCE_OUTPUT:?Set OSMOSIS_SOURCE_OUTPUT to a new output directory}"
: "${OSMOSIS_ANGLE_ARTIFACT:?Set OSMOSIS_ANGLE_ARTIFACT to the extracted ANGLE artifact directory}"
root=$(cd "$OSMOSIS_BUILD_ROOT" && pwd)
upstream="$root/windowsphone8.1_revival"
engine="$upstream/engine"
output="$OSMOSIS_SOURCE_OUTPUT"
[[ ! -e "$output" ]] || { echo "Output already exists: $output" >&2; exit 1; }
for path in "$engine/webkit/.git" "$engine/deps/src/archives" "$OSMOSIS_ANGLE_ARTIFACT/source/angle-e0a02ffc.zip" "$OSMOSIS_ANGLE_ARTIFACT/source/retarget.patch"; do
    [[ -e "$path" ]] || { echo "Missing source input: $path" >&2; exit 1; }
done
[[ $(git -C "$upstream" rev-parse HEAD) == 8033560ac7c2f5060c3de13d52a5ccb7fcf8ad46 ]] || { echo 'Unexpected upstream revision' >&2; exit 1; }
[[ $(git -C "$engine/webkit" rev-parse HEAD) == 628d6ce1850e17225185a5807a9d0aa375bae2be ]] || { echo 'Unexpected WebKit revision' >&2; exit 1; }
mkdir -p "$output/archives" "$output/notices"
git -C "$upstream" archive --format=tar HEAD engine tools/enginebuild LICENSE THIRD-PARTY.md docs/browser.md | gzip -n > "$output/archives/revival-source.tar.gz"
git -C "$engine/webkit" archive --format=tar HEAD | gzip -n > "$output/archives/webkit-628d6ce.tar.gz"
cp -a "$engine/deps/src/archives/." "$output/archives/"
cp "$OSMOSIS_ANGLE_ARTIFACT/source/angle-e0a02ffc.zip" "$OSMOSIS_ANGLE_ARTIFACT/source/retarget.patch" "$output/archives/"
cp "$OSMOSIS_ANGLE_ARTIFACT/LICENSE" "$output/notices/ANGLE-LICENSE"
repo=$(cd "$(dirname "$0")/.." && pwd)
git -C "$repo" archive --format=tar HEAD | gzip -n > "$output/archives/osmosis-build-source.tar.gz"
cp "$upstream/LICENSE" "$output/notices/UPSTREAM-LICENSE"
cp "$upstream/THIRD-PARTY.md" "$output/notices/UPSTREAM-THIRD-PARTY.md"
# Keep all named notices in the WebKit and unpacked dependency trees with their relative paths.
python3 - "$engine" "$output/notices" <<'PY'
import os, shutil, sys
from pathlib import Path
engine, output = map(Path, sys.argv[1:])
for label, root in [('webkit', engine / 'webkit'), ('dependencies', engine / 'deps/src'), ('port', engine / 'port')]:
    for directory, subdirs, files in os.walk(root):
        subdirs[:] = [d for d in subdirs if d not in ('.git', 'archives', 'node_modules')]
        for name in files:
            if not name.upper().startswith(('LICENSE', 'LICENCE', 'COPYING', 'NOTICE', 'COPYRIGHT')):
                continue
            source = Path(directory) / name
            if source.is_symlink() or not source.is_file(): continue
            destination = output / label / source.relative_to(root)
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source, destination)
PY
python3 - "$OSMOSIS_ANGLE_ARTIFACT/source/angle-e0a02ffc.zip" "$output/notices/angle" <<'PY'
import sys, zipfile
from pathlib import Path
archive, output = sys.argv[1], Path(sys.argv[2])
with zipfile.ZipFile(archive) as z:
    for item in z.infolist():
        path = Path(item.filename)
        if item.is_dir() or path.is_absolute() or '..' in path.parts: continue
        if not path.name.upper().startswith(('LICENSE', 'LICENCE', 'COPYING', 'NOTICE', 'COPYRIGHT')): continue
        target = output / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(z.read(item))
PY
cat > "$output/README.txt" <<'TEXT'
Source inputs for the OsmosisView runtime. revival-source contains the upstream build scripts, port and patches;
webkit archive is the pinned unmodified WebKit base, with the two applied patches in revival-source/engine/patches.
Dependency archives are the upstream fetch.sh inputs and their checksums are in revival-source/engine/deps/SHA256SUMS.
ANGLE source and its build retarget changes are in angle-e0a02ffc.zip and retarget.patch. The notices directory is a
collection of named notices from source trees; review it together with the source for complete applicable obligations.
Microsoft SDK, compiler and CRT are obtained separately under Microsoft's terms and are not included here.
TEXT
(cd "$output" && find archives notices -type f -print0 | sort -z | xargs -0 sha256sum > SHA256SUMS)
echo "Source inputs and named notices staged in $output; licence completeness remains to be verified."
