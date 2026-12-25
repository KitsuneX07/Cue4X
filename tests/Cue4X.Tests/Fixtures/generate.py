"""Write original, uncompressed UE4.27 packages in version 3 Paks."""
from hashlib import sha1
from pathlib import Path
from struct import pack


def ints(*values):
    return pack('<' + 'i' * len(values), *values)


def string(value):
    return ints(len(value) + 1) + value.encode('ascii') + b'\0'


def package(asset, colors, width=1, height=1, kind='Texture2D'):
    fmt = 'PF_B8G8R8A8'
    names = ['None', '/Script/CoreUObject', 'Package', '/Script/Engine',
             'Class', kind, asset, 'Score', 'IntProperty', fmt]

    if 50 in colors:
        names.extend(['Sibling', 'ObjectProperty'])

    def name(key):
        return ints(names.index(key), 0)

    # FName entries include space for the two optional hashes.
    table = b''.join(string(key) + ints(0) for key in names)
    imports = name(names[1]) + name('Package') + ints(0) + name(names[3])
    imports += name(names[1]) + name('Class') + ints(-1) + name(kind)
    import_offset = 256 + len(table)
    export_offset = import_offset + len(imports)
    header_size = export_offset + 104 * len(colors)
    summary = pack('<I', 0x9E2A83C1) + ints(-7, 0, 0, 0, 0, header_size)
    summary += string('None') + pack('<I', 0x80000200)
    summary += ints(len(names), 256, 0, 0, len(colors), export_offset, 2, import_offset)
    # Empty optional summary fields, including engine versions and chunk IDs.
    summary += bytes(24 + 16 + 4 + 28 + 16 + 4 + 8 + 4)
    summary += ints(-1, header_size)
    exports = payload = b''
    for red in colors:
        offset = header_size + len(payload)
        obj = b''
        for index in range(2):
            obj += name('Score') + name('IntProperty') + ints(4, index)
            obj += b'\0' + ints(red + index)
        if red == 50:
            obj += name('Sibling') + name('ObjectProperty') + ints(4, 0) + b'\0' + ints(1)
        # End tags, absent object GUID, two strip flags and cooked marker.
        obj += name('None') + ints(0) + bytes([1, 0, 1, 0]) + ints(1)
        obj += name(fmt)
        length = width * height * 4
        platform = ints(width, height, 1) + string(fmt) + ints(0, 1)
        # One inline cooked mip, then the virtual texture flag.
        platform += ints(1, 64, length, length) + pack('<q', 0) + bytes([3, 2, red, 255]) * (width * height)
        platform += ints(width, height, 1, 0)
        obj += pack('<q', offset + len(obj) + 8 + len(platform)) + platform + name('None')
        exports += ints(-2, 0, 0, 0) + name(asset) + ints(3)
        exports += pack('<qq', len(obj), offset) + bytes(40) + ints(-1, 0, 0, 0, 0)
        payload += obj
    return {asset + '.uasset': summary.ljust(256, b'\0') + table + imports + exports,
            asset + '.uexp': payload + pack('<I', 0x9E2A83C1)}


def pak(filename, files):
    data = b''
    index = string('../../../Fixture/Content/') + ints(len(files))
    for path, content in files.items():
        metadata = pack('<qqI', len(content), len(content), 0)
        metadata += sha1(content).digest() + bytes(5)
        index += string(path) + pack('<q', len(data)) + metadata
        data += bytes(8) + metadata + content
    footer = pack('<IIqq', 0x5A6F12E1, 3, len(data), len(index)) + sha1(index).digest()
    (Path(__file__).parent / filename).write_bytes(data + index + footer)


pak('Base.pak', package('Shield', [10, 20]) | package('Badge', [30]))
pak('Base_1_P.pak', package('Shield', [40, 50]))
Path(__file__).with_name('preview').mkdir(exist_ok=True)
pak('preview/Preview.pak', package('Banner', [90], 128, 64) | package('Other', [60], kind='Object'))
