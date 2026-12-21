#!/usr/bin/env bash
# Run on Linux with the upstream-documented LLVM 21 and MSVC/SDK ARM sysroot installed.
set -Eeuo pipefail
: "${OSMOSIS_BUILD_ROOT:?Set OSMOSIS_BUILD_ROOT to an absolute persistent build directory}"
root=$(mkdir -p "$OSMOSIS_BUILD_ROOT" && cd "$OSMOSIS_BUILD_ROOT" && pwd)
upstream="$root/windowsphone8.1_revival"
source_commit=8033560ac7c2f5060c3de13d52a5ccb7fcf8ad46
webkit_commit=628d6ce1850e17225185a5807a9d0aa375bae2be
if [[ ! -d "$upstream/.git" ]]; then
    git init "$upstream"
    git -C "$upstream" remote add origin https://github.com/mcap0/windowsphone8.1_revival.git
fi
git -C "$upstream" fetch origin "$source_commit"
git -C "$upstream" checkout --detach "$source_commit"
engine="$upstream/engine"
[[ -d "$engine/sysroot/msvc/crt/include" && -d "$engine/sysroot/msvc/sdk/include/um" ]] || {
    echo 'Missing MSVC 14.44 / Windows SDK 10.0.22621 ARM sysroot; provision according to upstream docs.' >&2
    exit 1
}
for tool in clang-cl lld-link llvm-lib llvm-dlltool cmake ninja ruby perl python3 gperf; do
    command -v "$tool" >/dev/null || { echo "Missing build tool: $tool" >&2; exit 1; }
done
phone="$engine/sysroot/phone"
for def in "$phone"/*.def; do llvm-dlltool -m arm -d "$def" -l "${def%.def}.lib"; done
cp "$phone/kernelbase.lib" "$phone/advapi32.lib"
cp "$phone/kernelbase.lib" "$phone/synchronization.lib"
printf '\n' > "$phone/empty.c"
clang-cl --target=armv7-pc-windows-msvc -c "$phone/empty.c" "-Fo$phone/empty.obj"
for lib in dbghelp DbgHelp winmm WinMM; do llvm-lib /machine:arm "/out:$phone/$lib.lib" "$phone/empty.obj"; done
if [[ ${OSMOSIS_SKIP_DEPS:-0} != 1 ]]; then
    "$engine/deps/fetch.sh"
    "$engine/deps/build.sh"
    printf '%s\n' "$source_commit" > "$engine/out/deps/.osmosis-deps-complete"
else
    [[ -f "$engine/out/deps/.osmosis-deps-complete" ]] || { echo 'Dependency cache is incomplete' >&2; exit 1; }
fi
[[ ${OSMOSIS_DEPS_ONLY:-0} != 1 ]] || exit 0
if [[ ! -d "$engine/webkit/.git" ]]; then
    git init "$engine/webkit"
    git -C "$engine/webkit" remote add origin https://github.com/WebKit/WebKit.git
fi
git -C "$engine/webkit" fetch --depth=1 origin "$webkit_commit"
if [[ -f "$root/webkit-patch.sha256" ]]; then
    [[ $(git -C "$engine/webkit" rev-parse HEAD) == "$webkit_commit" ]] || { echo 'Cached WebKit revision mismatch' >&2; exit 1; }
    [[ $(git -C "$engine/webkit" diff --binary | sha256sum | cut -d' ' -f1) == "$(cat "$root/webkit-patch.sha256")" ]] || { echo 'Cached WebKit modifications changed' >&2; exit 1; }
else
    git -C "$engine/webkit" diff --quiet || { echo 'Refusing to overwrite modified WebKit checkout' >&2; exit 1; }
    git -C "$engine/webkit" checkout --detach "$webkit_commit"
    git -C "$engine/webkit" apply "$engine/patches/0001-metrosurf-overlay.patch"
    git -C "$engine/webkit" apply "$engine/patches/0002-lumia.patch"
    git -C "$engine/webkit" diff --binary | sha256sum | cut -d' ' -f1 > "$root/webkit-patch.sha256"
fi
# Explicitly prohibit profile-guided builds and inherited overrides.
unset ENGINE_OUT ENGINE_EXTRA_FLAGS ENGINE_CMAKE_ARGS
angle_include="$engine/out/deps/include"
angle_lib="$engine/out/deps/lib"
[[ -f "$angle_include/GLES2/gl2.h" && -f "$angle_include/EGL/egl.h" && -f "$angle_lib/libGLESv2.lib" && -f "$angle_lib/libEGL.lib" ]] || { echo 'ANGLE headers or import libraries missing' >&2; exit 1; }
"$engine/configure.sh" -DWP81_PGO=OFF -DWP81_LTO=OFF \
    -DOpenGLES2_INCLUDE_DIR="$angle_include" -DOpenGLES2_LIBRARY="$angle_lib/libGLESv2.lib" \
    -DEGL_INCLUDE_DIRS="$angle_include" -DEGL_LIBRARIES="$angle_lib/libEGL.lib"
"$upstream/tools/enginebuild" webkit
test -f "$engine/out/webkit/bin/webkit.dll"
printf 'Engine built: %s\n' "$engine/out/webkit/bin/webkit.dll"
