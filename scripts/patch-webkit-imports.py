#!/usr/bin/env python3
"""Redirect webkit.dll's SHGetFolderPathW import away from KERNELBASE.DLL.

Windows 10 Mobile 1607's kernelbase.dll does not export SHGetFolderPathW, so the
loader fails webkit.dll with STATUS_ENTRYPOINT_NOT_FOUND (0xC0000139). The import
table is extended in a new .imp section so that a single IAT slot is resolved
from OsmosisShim.dll while every existing IAT address stays unchanged. No code
is compiled or recompiled.
"""
import struct
import sys
from pathlib import Path

import pefile

MISSING_DLL = b'KERNELBASE.DLL'
MISSING_SYMBOL = b'SHGetFolderPathW'
SHIM_DLL = b'OsmosisShim.dll'
SECTION_ALIGN = 0x1000
FILE_ALIGN = 0x200


def align(value, alignment):
    return (value + alignment - 1) & ~(alignment - 1)


def main():
    if len(sys.argv) != 3:
        raise SystemExit('usage: patch-webkit-imports.py <input webkit.dll> <output webkit.dll>')
    src, dst = Path(sys.argv[1]), Path(sys.argv[2])
    pe = pefile.PE(str(src))
    if pe.FILE_HEADER.Machine != 0x1c4:
        raise SystemExit('input is not ARM32')

    imp_dir = pe.OPTIONAL_HEADER.DATA_DIRECTORY[1]
    descriptors = []
    target_index = None
    for idx, entry in enumerate(pe.DIRECTORY_ENTRY_IMPORT):
        descriptors.append(entry)
        if entry.dll.upper() == MISSING_DLL:
            if target_index is not None:
                raise SystemExit('multiple kernelbase descriptors')
            target_index = idx
    if target_index is None:
        raise SystemExit('kernelbase descriptor not found')
    target = descriptors[target_index]
    names = [(i.name.decode('ascii') if i.name else None, i.ordinal) for i in target.imports]
    hits = [i for i, (name, _) in enumerate(names) if name == MISSING_SYMBOL.decode('ascii')]
    if len(hits) != 1:
        raise SystemExit('expected exactly one SHGetFolderPathW import, found %d' % len(hits))
    slot = hits[0]
    if any(name is None for name, _ in names):
        raise SystemExit('kernelbase has ordinal imports; unsupported')

    old_oft = target.struct.OriginalFirstThunk
    old_ft = target.struct.FirstThunk
    old_name_rva = target.struct.Name
    if old_oft == 0:
        old_oft = old_ft

    def read_rva(rva, size):
        off = pe.get_offset_from_rva(rva)
        return pe.__data__[off:off + size]

    thunk_values = list(struct.unpack('<%dI' % len(names), read_rva(old_oft, 4 * len(names))))
    if any(v == 0 for v in thunk_values):
        raise SystemExit('unexpected null thunk')

    new_va = align(pe.OPTIONAL_HEADER.SizeOfImage, SECTION_ALIGN)
    new_raw = align(Path(src).stat().st_size, FILE_ALIGN)

    # Build the new section contents.
    buffer = bytearray()

    def append(data, alignment=4):
        while len(buffer) % alignment:
            buffer.append(0)
        rva = new_va + len(buffer)
        buffer.extend(data)
        return rva

    # Reserve space for descriptors first; fill after addresses are known.
    desc_count = len(descriptors) - 1 + 3
    desc_size = (desc_count + 1) * 20
    buffer.extend(b'\0' * desc_size)

    def make_thunks(values):
        return append(struct.pack('<%dI' % len(values), *values) + b'\0\0\0\0')

    k1_int = make_thunks(thunk_values[:slot])
    shim_import_name = append(struct.pack('<H', 0) + MISSING_SYMBOL + b'\0', alignment=2)
    shim_int = make_thunks([shim_import_name])
    k2_int = make_thunks(thunk_values[slot + 1:])
    shim_name = append(SHIM_DLL + b'\0', alignment=2)

    new_descriptors = []
    for idx, entry in enumerate(descriptors):
        if idx != target_index:
            new_descriptors.append(entry.struct.__pack__())
            continue
        # KERNELBASE imports before the missing slot.
        d = bytearray(20)
        struct.pack_into('<IIIII', d, 0, k1_int, 0, 0, old_name_rva, old_ft)
        new_descriptors.append(bytes(d))
        # The missing symbol now comes from the shim at the exact same IAT slot.
        d = bytearray(20)
        struct.pack_into('<IIIII', d, 0, shim_int, 0, 0, shim_name, old_ft + slot * 4)
        new_descriptors.append(bytes(d))
        # KERNELBASE imports after the missing slot.
        d = bytearray(20)
        struct.pack_into('<IIIII', d, 0, k2_int, 0, 0, old_name_rva, old_ft + (slot + 1) * 4)
        new_descriptors.append(bytes(d))
    new_descriptors.append(b'\0' * 20)
    desc_bytes = b''.join(new_descriptors)
    assert len(desc_bytes) == desc_size, (len(desc_bytes), desc_size)
    buffer[:desc_size] = desc_bytes
    desc_rva = new_va

    while len(buffer) % FILE_ALIGN:
        buffer.append(0)

    data = bytearray(Path(src).read_bytes())
    if new_raw + len(buffer) < len(data):
        raise SystemExit('append offset calculation error')
    if new_raw != len(data):
        data.extend(b'\0' * (new_raw - len(data)))
    data.extend(buffer)

    pe_header = pe.DOS_HEADER.e_lfanew
    num_sections = pe.FILE_HEADER.NumberOfSections
    sec_table = pe_header + 24 + pe.FILE_HEADER.SizeOfOptionalHeader
    new_header_off = sec_table + num_sections * 40
    headers_size = pe.OPTIONAL_HEADER.SizeOfHeaders
    if new_header_off + 40 > headers_size:
        raise SystemExit('no room for an additional section header')

    # Section header: .imp, initialized data, readable.
    name = b'.imp\0\0\0\0'
    characteristics = 0x40000040
    struct.pack_into('<8sIIIIIIHHI', data, new_header_off,
                     name, len(buffer), new_va, len(buffer), new_raw,
                     0, 0, 0, 0, characteristics)
    struct.pack_into('<H', data, pe_header + 6, num_sections + 1)
    new_size_of_image = align(new_va + len(buffer), SECTION_ALIGN)
    struct.pack_into('<I', data, pe_header + 24 + 56, new_size_of_image)

    # Point the import directory at the rebuilt descriptors.
    opt_off = pe_header + 24
    dd_off = opt_off + 96 + 8 * 1
    struct.pack_into('<II', data, dd_off, desc_rva, desc_size)

    # Recompute the optional header checksum.
    struct.pack_into('<I', data, opt_off + 64, 0)
    Path(dst).write_bytes(data)

    out = pefile.PE(str(dst))
    parsed = [(e.dll.decode().upper(), [i.name.decode() if i.name else '#' + str(i.ordinal) for i in e.imports])
              for e in out.DIRECTORY_ENTRY_IMPORT]
    shim = [names for dll, names in parsed if dll == 'OSMOSISSHIM.DLL']
    if shim != [[MISSING_SYMBOL.decode()]]:
        raise SystemExit('shim import missing after patch')
    kb = [names for dll, names in parsed if dll == 'KERNELBASE.DLL']
    if any(MISSING_SYMBOL.decode() in names for names in kb) or sum(len(x) for x in kb) != len(names) - 1:
        raise SystemExit('kernelbase imports changed unexpectedly')
    if len(out.DIRECTORY_ENTRY_IMPORT) != len(descriptors) + 2:
        raise SystemExit('descriptor count changed unexpectedly')
    print('Patched %s: redirected %s from %s to %s (IAT slot RVA 0x%x preserved)' % (
        dst, MISSING_SYMBOL.decode(), MISSING_DLL.decode(), SHIM_DLL.decode(), old_ft + slot * 4))


if __name__ == '__main__':
    main()
