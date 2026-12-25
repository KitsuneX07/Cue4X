"""Write original, uncompressed UE4.27 packages in version 3 Paks."""
import subprocess
from hashlib import sha1
from pathlib import Path
from struct import pack


def ints(*values):
    return pack('<' + 'i' * len(values), *values)


def string(value):
    return ints(len(value) + 1) + value.encode('ascii') + b'\0'


def wstring(value):
    data = value.encode('utf-16le')
    return ints(-(len(data) // 2 + 1)) + data + b'\0\0'


def rawstring(value):
    return ints(len(value) + 1) + value + b'\0'


def package(asset, colors, width=1, height=1, kind='Texture2D', wave=None, scene_mesh='Tile'):
    fmt = 'PF_FloatRGBA' if asset in ('Radiance', 'Truncated') else 'PF_B8G8R8A8'
    names = ['None', '/Script/CoreUObject', 'Package', '/Script/Engine',
             'Class', kind, asset, 'Score', 'IntProperty', fmt]

    if kind == 'Texture2D' and asset == 'Tiles':
        names.extend(['PaperSprite', 'PaperFlipbook', 'A', 'B', 'Loop', 'MissingSheet', 'Blank', 'BadRate', 'BadSize',
                      'Region',
                      'BakedSourceTexture', 'ObjectProperty', 'BakedSourceUV', 'BakedSourceDimension', 'StructProperty',
                      'Vector2D', 'FramesPerSecond', 'FloatProperty', 'KeyFrames', 'ArrayProperty',
                      'PaperFlipbookKeyFrame', 'Sprite', 'FrameRun'])
    if kind in ('World', 'BlueprintGeneratedClass'):
        if asset == 'Bend':
            names.extend(['SplineMeshComponent', 'SplineParams', 'SplineMeshParams', 'EndPos',
                          'EndTangent', 'SplineBoundaryMax', 'FloatProperty'])
        names.extend(['Level', 'StaticMeshActor', 'StaticMeshComponent', 'PersistentLevel',
                      'Default__Block_C', 'Left', 'Right', 'Part', 'RootComponent', 'StaticMesh', 'ObjectProperty',
                      'RelativeLocation', 'StructProperty', 'Vector', f'/Game/{scene_mesh}', scene_mesh])
        if asset in ('Painted', 'Painted_C'):
            names.extend(['OverrideMaterials', 'ArrayProperty', 'MaterialInstanceConstant', '/Game/Instances', 'Base'])
        if asset == 'Overridden':
            names.extend(['OverrideMaterials', 'ArrayProperty'])
    if kind == 'WwiseAssetLibrary':
        names.extend(['PackagingStrategy', 'ByteProperty', 'EWwisePackagingStrategy', 'EWwisePackagingStrategy::BulkData', 'PathName', 'NameProperty', 'Tone.wem', '../Escape.wem'])
    if kind == 'SvgAsset':
        names.extend(['SvgData', 'ArrayProperty', 'ByteProperty', 'SourceFile', 'StrProperty'])
    if kind == 'SwfMovie':
        names.extend(['RawData', 'ArrayProperty', 'ByteProperty'])
    if kind == 'LuaScript':
        names.extend(['Code', 'StrProperty'])
    if kind == 'VerseDigest':
        names.extend(['DigestCode', 'ArrayProperty', 'ByteProperty'])
    if kind == 'ScriptHost':
        names.extend(['Code', 'StrProperty'])
    if asset == 'Packed':
        names.extend(['Stride', 'Broken'])
    if kind == 'Skeleton':
        if asset == 'Rigs':
            names.extend(['AnimMontage', 'AnimComposite', 'Step', 'Duo', 'Repeat', 'Lost', 'Pair', 'Overlap',
                          'StructProperty', 'ArrayProperty', 'SlotAnimTracks', 'SlotAnimationTrack',
                          'AnimTrack', 'AnimationTrack', 'AnimSegments', 'AnimSegment', 'AnimReference',
                          'StartPos', 'AnimEndTime', 'AnimPlayRate', 'LoopingCount'])
        names.extend(['root', 'tip', 'AnimSequence', 'Move', 'Missing', 'NoCodec', 'ObjectProperty', 'NumFrames', 'SequenceLength', 'FloatProperty'])
    if asset in ('Bound', 'Similar'):
        names.extend(['MaterialInstanceConstant', '/Game/Instances', 'Child', '/Game/Twin'])
    if kind == 'SkeletalMesh':
        names.extend(['root', 'tip'])
    if kind == 'MaterialInstanceConstant':
        names.extend(['Parent', 'ObjectProperty', 'ScalarParameterValues', 'TextureParameterValues',
                      'ArrayProperty', 'StructProperty', 'ScalarParameterValue', 'TextureParameterValue',
                      'ParameterName', 'NameProperty', 'ParameterValue', 'FloatProperty',
                      'VectorParameterValues', 'VectorParameterValue', 'LinearColor', 'Tint', 'Opacity', 'Roughness', 'Mask', 'Alpha', 'Base', 'Child', 'Broken', 'Cycle',
                      'Texture2D', '/Game/Swatch', 'Swatch'])
    if kind == 'DataTable':
        names.extend(['RowStruct', 'ObjectProperty', 'First', 'Second'])
    if kind == 'StringTable':
        names.extend(['Context', 'Links', 'MapProperty', 'ObjectProperty', 'Numbers', 'ArrayProperty'])
    if wave:
        names.extend(['bStreaming', 'BoolProperty', *wave])
    if 50 in colors:
        names.extend(['Sibling', 'ObjectProperty'])

    def name(key):
        return ints(names.index(key), 0)

    # FName entries include space for the two optional hashes.
    table = b''.join(string(key) + ints(0) for key in names)
    imports = name(names[1]) + name('Package') + ints(0) + name(names[3])
    imports += name(names[1]) + name('Class') + ints(-1) + name(kind)
    if asset in ('Bound', 'Similar'):
        imports += name(names[1]) + name('Package') + ints(0) + name('/Game/Instances')
        imports += name(names[3]) + name('MaterialInstanceConstant') + ints(-3) + name('Child')
        if asset == 'Similar':
            imports += name(names[1]) + name('Package') + ints(0) + name('/Game/Twin')
            imports += name(names[3]) + name('MaterialInstanceConstant') + ints(-5) + name('Child')
    if kind == 'MaterialInstanceConstant':
        imports += name(names[1]) + name('Package') + ints(0) + name('/Game/Swatch')
        imports += name(names[3]) + name('Texture2D') + ints(-3) + name('Swatch')
    if kind == 'Skeleton':
        imports += name(names[1]) + name('Class') + ints(-1) + name('AnimSequence')
    if asset == 'Rigs':
        for cls in ('AnimMontage', 'AnimComposite'):
            imports += name(names[1]) + name('Class') + ints(-1) + name(cls)
    if kind in ('World', 'BlueprintGeneratedClass'):
        for cls in ['Level', 'StaticMeshActor', 'StaticMeshComponent']:
            if asset == 'Bend' and cls == 'StaticMeshComponent':
                cls = 'SplineMeshComponent'
            imports += name(names[1]) + name('Class') + ints(-1) + name(cls)
        imports += name(names[1]) + name('Package') + ints(0) + name(f'/Game/{scene_mesh}')
        imports += name(names[3]) + name('StaticMesh') + ints(-6) + name(scene_mesh)
        if asset in ('Painted', 'Painted_C'):
            imports += name(names[1]) + name('Package') + ints(0) + name('/Game/Instances')
            imports += name(names[3]) + name('MaterialInstanceConstant') + ints(-8) + name('Base')
    if asset == 'Tiles':
        for cls in ['PaperSprite', 'PaperFlipbook']:
            imports += name(names[1]) + name('Class') + ints(-1) + name(cls)
    if kind == 'GroomAsset':
        # UE5 optional resource marker per import
        imports = imports[:28] + bytes(4) + imports[28:] + bytes(4)
    import_offset = 256 + len(table)
    export_offset = import_offset + len(imports)
    header_size = export_offset + (112 if kind == 'GroomAsset' else 104) * len(colors)
    summary = pack('<I', 0x9E2A83C1) + ints(-7, 0, 0, 0, 0, header_size)
    summary += string('None') + pack('<I', 0x80002200 if kind == 'Probe' else 0x80000200)
    if kind == 'GroomAsset':
        summary += ints(len(names), 256, 0, 0)
    else:
        summary += ints(len(names), 256)
    summary += ints(0, 0, len(colors), export_offset, len(imports) // (32 if kind == 'GroomAsset' else 28), import_offset)
    # Empty optional summary fields, including engine versions and chunk IDs.
    summary += bytes(24 + 16 + 4 + 28 + 16 + 4 + 8 + 4)
    summary += ints(-1, header_size)
    exports = payload = b''

    def vertices(size):
        data = ints(12, 3, 12, 3)
        data += pack('<9f', 0, 0, 0, size, 0, 0, 0, 100, 0)
        data += bytes([1, 0]) + ints(1, 3, 0, 0, 8, 3)
        data += bytes([127, 0, 0, 127, 0, 0, 127, 127]) * 3
        data += ints(4, 3) + pack('<6e', 0, 0, 1, 0, 0, 1)
        return data

    for red in colors:
        offset = header_size + len(payload)
        if kind in ('World', 'BlueprintGeneratedClass'):
            cls, outer, label = [(-2, 0, asset), (-3, 1, 'PersistentLevel'), (-4, 2, 'Left'),
                                 (-5, 3, 'Part'), (-4, 2, 'Right'), (-5, 5, 'Part')][red]
            end = name('None') + ints(0)
            if kind == 'BlueprintGeneratedClass':
                cls, outer, label = [(-2, 0, asset), (1, 0, 'Default__Block_C'), (-5, 2, 'Part')][red]
            if kind == 'BlueprintGeneratedClass' and red == 0:
                obj = end + bytes(20) + bytes(40) + ints(1, 2)
            elif kind == 'BlueprintGeneratedClass' and red == 1:
                obj = name('RootComponent') + name('ObjectProperty') + ints(4, 0) + bytes(1) + ints(3) + end
            elif red == 0:
                obj = end + ints(2, 0, 0)
            elif red == 1:
                obj = end + ints(2, 3, 5) + bytes(112)
            elif kind == 'World' and red in (2, 4):
                obj = name('RootComponent') + name('ObjectProperty') + ints(4, 0) + bytes(1) + ints(red + 2) + end
            else:
                obj = name('StaticMesh') + name('ObjectProperty') + ints(4, 0) + bytes(1) + ints(-7)
                if asset in ('Painted', 'Painted_C'):
                    slots = [0, -9] if red == 3 else [-9]
                    obj += name('OverrideMaterials') + name('ArrayProperty') + ints(4 + 4 * len(slots), 0)
                    obj += name('ObjectProperty') + bytes(1) + ints(len(slots), *slots)
                if asset == 'Overridden' and red == 5:
                    obj += name('OverrideMaterials') + name('ArrayProperty') + ints(8, 0) + name('ObjectProperty') + bytes(1) + ints(1, -7)
                if asset == 'Bend':
                    params = b''
                    for key in ('EndPos', 'EndTangent'):
                        params += name(key) + name('StructProperty') + ints(12, 0) + name('Vector')
                        params += bytes(17) + pack('<3f', 100, 0, 100)
                    params += name('None')
                    obj += name('SplineParams') + name('StructProperty') + ints(len(params), 0)
                    obj += name('SplineMeshParams') + bytes(17) + params
                    if red == 5:
                        obj += name('SplineBoundaryMax') + name('FloatProperty') + ints(4, 0) + bytes(1) + pack('<f', 200)
                obj += name('RelativeLocation') + name('StructProperty') + ints(12, 0) + name('Vector')
                obj += bytes(17) + pack('<3f', red * 10, 20, 0) + end
            exports += ints(cls, 0, 0, outer) + name(label) + ints(49 if cls == 1 else 3)
            exports += pack('<qq', len(obj), offset) + bytes(40) + ints(-1, 0, 0, 0, 0)
            payload += obj
            continue
        obj = b''
        if kind == 'GroomAsset':
            obj = name('None') + ints(0) + bytes([1, 0, 1]) + ints(1)
            # UE5.3 guides, strands, interpolation, cluster and cards.
            obj += groom_bulk(red) + groom_bulk(0) + bytes(20 + 48 + 60 + 4)
        elif asset == 'Tiles' and red < 10:
            def field(key, tag, data, extra=b''):
                return name(key) + name(tag) + ints(len(data), 0) + extra + bytes(1) + data
            if red in (1, 2, 4, 7, 8):
                obj = field('BakedSourceTexture', 'ObjectProperty', ints(0 if red == 4 else 1))
                uv = (0, 1) if red == 8 else (red, 1)
                dimension = (4, 3) if red == 8 else (0 if red == 7 else 1, 2)
                obj += field('BakedSourceUV', 'StructProperty', pack('<ff', *uv), name('Vector2D') + bytes(16))
                obj += field('BakedSourceDimension', 'StructProperty', pack('<ff', *dimension), name('Vector2D') + bytes(16))
            else:
                obj = field('FramesPerSecond', 'FloatProperty', pack('<f', 0 if red == 6 else 10))
                rows = b''.join(field('Sprite', 'ObjectProperty', ints(sprite)) +
                                field('FrameRun', 'IntProperty', ints(run)) + name('None')
                                for sprite, run in [(2, 1), (0 if red == 5 else 3, 2), (2, 3)])
                struct = field('KeyFrames', 'StructProperty', rows, name('PaperFlipbookKeyFrame') + bytes(16))
                obj += field('KeyFrames', 'ArrayProperty', ints(3) + struct, name('StructProperty'))
            obj += name('None') + ints(0)
        elif kind == 'WwiseAssetLibrary':
            def entry(path):
                strategy = name('PackagingStrategy') + name('ByteProperty') + ints(8, 0) + name('EWwisePackagingStrategy') + bytes(1) + name('EWwisePackagingStrategy::BulkData')
                return strategy + name('PathName') + name('NameProperty') + ints(8, 0) + bytes(1) + name(path) + name('None')

            bank = b'BKHD' + ints(16, 72, 101, 0, 0)
            media = b'RIFF' + ints(4) + b'WAVE'
            obj = name('None') + ints(0) + name('None') + ints(3)
            obj += entry('Tone.wem') + entry('Tone.wem') + entry('../Escape.wem' if red == 1 else 'Tone.wem')
            for data in [bank, media, b'' if red == 2 else media + b'JUNK' + ints(0)]:
                obj += ints(64, len(data), len(data)) + bytes(8) + data
        elif kind == 'HoudiniAsset':
            obj = name('None') + ints(0, 1, red) + bytes([red]) * red + ints(0) + string('../ignored.hda')
        elif kind == 'AkMediaAssetData':
            obj = name('None') + ints(0, 3)
            for prefetch, data in [(1, b'skip'), (0, b'abc'), (0, b'\0xyz')]:
                obj += ints(prefetch, 64, len(data), len(data)) + bytes(8) + data
        elif kind == 'SvgAsset':
            data = b'<svg xmlns="http://www.w3.org/2000/svg"/>'
            obj = name('SvgData') + name('ArrayProperty') + ints(4 + len(data), 0) + name('ByteProperty')
            obj += bytes(1) + ints(len(data)) + data
            if red:
                source = string('art/Icon.svg')
                obj += name('SourceFile') + name('StrProperty') + ints(len(source), 0) + bytes(1) + source
            obj += name('None') + ints(0)
        elif kind == 'SwfMovie':
            obj = name('RawData') + name('ArrayProperty') + ints(4 + red, 0) + name('ByteProperty')
            obj += bytes(1) + ints(red) + bytes([red]) * red + name('None') + ints(0)
        elif kind == 'LuaScript':
            if red == 5:
                obj = name('None') + ints(0)
            else:
                data = {0: wstring('return "界🚀"\r\n'), 1: string('print("second")\n'),
                        2: rawstring(b'\x1bLua\x54\x00\x93\r\n\x1a\n'),
                        3: rawstring(b'local x = "a\x00b"'), 4: string('')}[red]
                obj = name('Code') + name('StrProperty') + ints(len(data), 0) + bytes(1) + data
                obj += name('None') + ints(0)
        elif kind == 'VerseDigest':
            if red == 5:
                obj = name('None') + ints(0)
            else:
                data = {0: b'\xef\xbb\xbf' + 'option { Message := "界🚀" }\r\n'.encode('utf-8'),
                        1: b'second := 2\n', 2: bytes([0xFF, 0xFE, 0x41]),
                        3: b'line\x00end', 4: b''}[red]
                obj = name('DigestCode') + name('ArrayProperty') + ints(4 + len(data), 0) + name('ByteProperty')
                obj += bytes(1) + ints(len(data)) + data + name('None') + ints(0)
        elif kind == 'ScriptHost':
            data = string('print("fake")')
            obj = name('Code') + name('StrProperty') + ints(len(data), 0) + bytes(1) + data + name('None') + ints(0)
        elif kind == 'MaterialInstanceConstant':
            def prop(key, tag, data, extra=b''):
                return name(key) + name(tag) + ints(len(data), 0) + extra + bytes(1) + data

            def array(prefix, values, tag):
                rows = b''.join(prop('ParameterName', 'NameProperty', name(key)) +
                                prop('ParameterValue', tag, value) + name('None') for key, value in values)
                key = prefix + 'ParameterValues'
                struct = prop(key, 'StructProperty', rows, name(key[:-1]) + bytes(16))
                return prop(key, 'ArrayProperty', ints(len(values)) + struct, name('StructProperty'))

            if red:
                obj += prop('Parent', 'ObjectProperty', ints(red))
            obj += array('Scalar', [('Opacity', pack('<f', .75))] if red else
                         [('Opacity', pack('<f', .25)), ('Roughness', pack('<f', .5))], 'FloatProperty')
            if not red:
                color = prop('ParameterValue', 'StructProperty', pack('<ffff', 1, .5, .25, .125),
                             name('LinearColor') + bytes(16))
                row = prop('ParameterName', 'NameProperty', name('Tint')) + color + name('None')
                vector = prop('VectorParameterValues', 'StructProperty', row, name('VectorParameterValue') + bytes(16))
                obj += prop('VectorParameterValues', 'ArrayProperty', ints(1) + vector, name('StructProperty'))
                obj += array('Texture', [('Mask', ints(-4)), ('Alpha', ints(-4))], 'ObjectProperty')
            obj += name('None') + ints(0) + bytes(32)
        elif kind == 'Probe':
            # Last fragment, one nonzero property, then absent object GUID.
            obj = pack('<Hii', 0x300, red, 0)
        elif kind == 'Skeleton' and red == 0:
            obj = name('None') + ints(0, 2) + name('root') + ints(-1) + name('tip') + ints(0, 2)
            for x in (0, 100):
                obj += pack('<10f', 0, 0, 0, 1, x, 0, 0, 1, 1, 1)
            obj += ints(2) + name('root') + ints(0) + name('tip') + ints(1, 0) + bytes(16) + ints(0, 1)
        elif asset == 'Rigs' and red >= 7:
            def field(key, tag, data, extra=b''):
                return name(key) + name(tag) + ints(len(data), 0) + extra + bytes(1) + data

            def struct(key, cls, data):
                return field(key, 'StructProperty', data, name(cls) + bytes(16))

            def segment(ref, start):
                return (field('AnimReference', 'ObjectProperty', ints(ref)) +
                        field('StartPos', 'FloatProperty', pack('<f', start)) +
                        field('AnimEndTime', 'FloatProperty', pack('<f', 1)) +
                        field('AnimPlayRate', 'FloatProperty', pack('<f', 1)) +
                        field('LoopingCount', 'IntProperty', ints(1)) + name('None'))

            second = {7: 3, 8: 2, 9: 0, 10: 3, 11: 3}[red]
            rows = segment(2, 0) + segment(second, 0 if red == 11 else 1)
            track = field('AnimSegments', 'ArrayProperty', ints(2) + struct('AnimSegments', 'AnimSegment', rows),
                          name('StructProperty')) + name('None')
            obj = field('Skeleton', 'ObjectProperty', ints(1))
            if red == 10:
                obj += struct('AnimationTrack', 'AnimTrack', track)
            else:
                slot = struct('AnimTrack', 'AnimTrack', track) + name('None')
                obj += field('SlotAnimTracks', 'ArrayProperty', ints(1) + struct('SlotAnimTracks', 'SlotAnimationTrack', slot),
                             name('StructProperty'))
            obj += name('None') + ints(0)
        elif kind == 'Skeleton':
            if red in (1, 3, 4, 5, 6):
                obj += name('Skeleton') + name('ObjectProperty') + ints(4, 0) + bytes(1) + ints(1)
            obj += name('NumFrames') + name('IntProperty') + ints(4, 0) + bytes(1) + ints(3)
            obj += name('SequenceLength') + name('FloatProperty') + ints(4, 0) + bytes(1) + pack('<f', 1)
            obj += name('None') + bytes(20) + bytes([int(3 <= red <= 5), 0])
            if red < 3 or red == 6:
                obj += ints(2)
                for x in ((20, 120) if red == 6 else (0, 100)):
                    obj += ints(12, 3) + pack('<9f', x, 0, 0, x+5, 0, 0, x+10, 0, 0)
                    obj += ints(16, 1) + pack('<4f', 0, 0, 0, 1) + ints(12, 1) + pack('<3f', 1, 1, 1)
                obj += ints(0)
            obj += ints(1, 0, 2, 0, 0 if red == 5 else 1)
            if red in (4, 5):
                # UE4.24 inline constant key lerp. Each track has three positions and one XYZ quaternion.
                stream = ints(0, 3, 36, 1, 48, 3, 84, 1)
                for x in (0, 100):
                    stream += pack('<12f', x, 0, 0, x+5, 0, 0, x+10, 0, 0, 0, 0, 0)
                obj += ints(0) + bytes([0, 0, 1, 0]) + ints(3) + ints(8, 0, 2, 96)
                obj += ints(len(stream), 0) + stream + bytes(12)
            else:
                obj += bytes(32)
        elif kind == 'SkeletalMesh':
            # Two bones with identity bind rotations, one section and two inline LODs.
            obj = name('None') + ints(0) + bytes([1, 0]) + pack('<7f', 50, 50, 0, 50, 50, 0, 71)
            obj += ints(1, 0) + name('None') + bytes(28)
            obj += ints(2) + name('root') + ints(-1) + name('tip') + ints(0, 2)
            for x in (0, 100):
                obj += pack('<10f', 0, 0, 0, 1, x, 0, 0, 1, 1, 1)
            obj += ints(2) + name('root') + ints(0) + name('tip') + ints(1, 1, 2)
            bones = pack('<iHH', 2, 0, 1)
            for size in (red, red // 2):
                obj += bytes([1, 1]) + ints(0, 1) + bones + ints(1)
                obj += bytes([1, 1]) + pack('<hiiiB', 0, 0, 1, 0, 0) + ints(1, 0, 0)
                obj += bones + ints(3, 1) + pack('<h', -1) + bytes(24) + bones
                buffers = bytes([1, 1, 2]) + ints(2, 3) + pack('<3H', 0, 1, 2) + vertices(size)
                buffers += bytes([1, 0]) + ints(0, 4, 12, 3, 0, 1, 24)
                for joint in (0, 1, 0):
                    buffers += bytes([joint, 0, 0, 0, 255, 0, 0, 0])
                # Empty lookup, weight profiles, ray tracing and object references.
                buffers += bytes([1, 0]) + ints(0, 4, 0, 0, 0)
                obj += ints(len(buffers)) + buffers
            obj += bytes([1, 1]) + ints(0)
        elif kind == 'StaticMesh':
            # Cooked UE4.27 triangle without body, navigation or sockets.
            obj = name('None') + ints(0) + bytes([1, 0]) + ints(1, 0, 0) + bytes(16) + ints(0)
            obj += ints(2)
            # Two inline LODs with different edge lengths and the same topology.
            for size in (red, red // 2):
                slot = 1 if asset in ('Bound', 'Similar') and size == red // 2 else 0
                obj += bytes([1, 0]) + ints(1, slot, 0, 1, 0, 2, 1, 1, 0, 1, 0, 0, 1)
                obj += bytes([1, 13]) + vertices(size)
                obj += bytes([1, 0]) + ints(0, 0)
                obj += (ints(0, 1, 6) + pack('<3H', 0, 1, 2) + ints(0)) * 2
                obj += bytes(36)  # Two samplers and buffer sizes.
            obj += bytes([2, 1, 1]) + pack('<7f', 50, 50, 0, 50, 50, 0, 71)
            obj += ints(0) + ints(1, 0) * 8 + ints(0, 0)
            if asset in ('Bound', 'Similar'):
                # Duplicate material, same-name distinct asset, or unresolved unused slot.
                obj += ints(3)
                for pointer in (-4, -4 if asset == 'Bound' else -6, 0):
                    obj += ints(pointer) + name('None') + bytes(24)
            else:
                obj += ints(1, 0) + name('None') + bytes(24)
        elif kind == 'DataTable':
            if red:
                obj += name('RowStruct') + name('ObjectProperty') + ints(4, 0) + b'\0' + ints(-2)
            obj += name('None') + ints(0, 2)
            for index, key in enumerate(['First', 'Second']):
                obj += name(key) + name('Score') + name('IntProperty') + ints(4, 0)
                obj += b'\0' + ints(red + index) + name('None')
        elif kind == 'StringTable':
            links = ints(0, 2, 9, 0, 3, 1)
            obj += name('Links') + name('MapProperty') + ints(len(links), 0)
            obj += name('IntProperty') + name('ObjectProperty') + b'\0' + links
            numbers = ints(120, *range(120))
            obj += name('Numbers') + name('ArrayProperty') + ints(len(numbers), 0)
            obj += name('IntProperty') + b'\0' + numbers
            obj += name('None') + ints(0) + string('Demo') + ints(2 if red else -1)
            obj += string('Greeting') + string('A' * 5000) + string('Farewell') + string('Bye')
            obj += ints(1) + string('Greeting') + ints(1) + name('Context') + string('Menu')
        elif wave:
            obj += name('bStreaming') + name('BoolProperty') + bytes(10)
            obj += name('None') + ints(0, 1, len(wave))
            for key, audio in wave.items():
                obj += name(key) + ints(64, len(audio), len(audio)) + bytes(8) + audio
            obj += bytes(16)
        else:
            for index in range(2):
                obj += name('Score') + name('IntProperty') + ints(4, index)
                obj += b'\0' + ints(red + index)
            if red == 50:
                obj += name('Sibling') + name('ObjectProperty') + ints(4, 0) + b'\0' + ints(1)
            # End tags, absent object GUID, two strip flags and cooked marker.
            obj += name('None') + ints(0) + bytes([1, 0, 1, 0]) + ints(1)
            obj += name(fmt)
            slices = {'TextureCube': 6, 'Texture2DArray': 2}.get(kind, 1)
            levels = 2 if asset in ('Radiance', 'Layers', 'Steps', 'Sky', 'Gap') else 1
            platform = ints(width, height, slices) + string(fmt) + ints(0, levels)
            for level in range(levels):
                w, h = width >> level, height >> level
                pixels = b''.join(bytes([3, 2, red + layer * 30 + level, 255]) * (w * h)
                                  for layer in range(slices))
                if fmt == 'PF_FloatRGBA':
                    pixels = b''.join(pack('<4e', 2 + x / 4, y / 2, 1 + level, 0.25)
                                      for y in range(h) for x in range(w))
                    if asset == 'Truncated':
                        pixels = pixels[:-8]
                if asset in ('Gradient', 'Tiles'):
                    pixels = bytes(c for y in range(height) for x in range(width)
                                   for c in (40, 20 + y * 8, x * 60 if asset == 'Tiles' else red + x * 5,
                                             255 if asset == 'Tiles' and y == 1 else min(255, x * 12)))
                if asset == 'Gap' and level == 0:
                    pixels = b''
                platform += ints(1, 64, len(pixels), len(pixels)) + pack('<q', 0) + pixels
                platform += ints(w, h, 1 if kind == 'TextureCube' else slices)
            platform += ints(0)
            obj += pack('<q', offset + len(obj) + 8 + len(platform)) + platform + name('None')
        label = ['Base', 'Child', 'Broken', 'Cycle'][len(exports) // 104] if kind == 'MaterialInstanceConstant' else asset
        sequence = kind == 'Skeleton' and red
        if asset == 'Rigs' and red >= 6:
            label = ['Step', 'Duo', 'Repeat', 'Lost', 'Pair', 'Overlap'][red - 6]
            cls = {6: -3, 10: -5}.get(red, -4)
            exports += ints(cls, 0, 0, 0) + name(label) + ints(3)
        elif asset == 'Tiles' and red < 10:
            label = ['', 'A', 'B', 'Loop', 'MissingSheet', 'Blank', 'BadRate', 'BadSize', 'Region'][red]
            exports += ints(-3 if red in (1, 2, 4, 7, 8) else -4, 0, 0, 0) + name(label) + ints(3)
        else:
            exports += ints(-3 if sequence else -2, 0, 0, 0) + name(['', 'Move', 'Missing', 'NoCodec', 'Stride', 'Broken'][red] if sequence else label) + ints(3)
        exports += pack('<qq', len(obj), offset)
        if kind == 'GroomAsset':
            # UE5 removes the GUID and adds inherited/hash flags and script offsets.
            exports += bytes(32) + ints(-1, 0, 0, 0, 0) + bytes(16)
        else:
            exports += bytes(40) + ints(-1, 0, 0, 0, 0)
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


def groom_bulk(count):
    # One guide with two half-float positions, or a deliberately inconsistent range.
    header = ints(int(bool(count)), 2 if count else 0) + pack('<ff', 4, 1) + bytes(49)
    header += ints(2, 2, 2, int(bool(count))) + ints(*([-1] * 8)) + ints(0, 0, 0)
    header += ints(8, 4, 4, 0, 0, 1, 1)
    if not count:
        return header

    def bulk(data):
        return ints(0x48, len(data), len(data)) + bytes(8) + data

    points = pack('<3eH3eH', 1, 2, 3, 252, 4, 5, 6, 252)
    return header + bulk(points) + bulk(b'') + bulk(ints(0, 0)) + bulk(ints(count << 24))


pak('meshes/Groom.pak', package('Lock', [2], kind='GroomAsset') |
    package('Bald', [0], kind='GroomAsset') | package('Fault', [3], kind='GroomAsset'))

Path(__file__).with_name('textures').mkdir(exist_ok=True)
Path(__file__).with_name('paper').mkdir(exist_ok=True)
pak('paper/Tiles.pak', package('Tiles', [100, 1, 2, 3, 4, 5, 6, 7, 8], 4, 4))
pak('textures/Radiance.pak', package('Radiance', [1], 16, 8) | package('Truncated', [1], 8, 8))
pak('textures/Levels.pak', package('Steps', [10], 16, 16) |
    package('Layers', [20], 16, 16, 'Texture2DArray') |
    package('Sky', [30], 16, 16, 'TextureCube') | package('Gap', [40], 16, 16))

Path(__file__).with_name('embedded').mkdir(exist_ok=True)
pak('embedded/Vector.pak', package('Vector', [1, 1], kind='SvgAsset') |
    package('MissingSource', [0], kind='SvgAsset'))
pak('embedded/Scripts.pak', package('LuaSource', [0, 1], kind='LuaScript') |
    package('LuaFailure', [2, 3, 4, 5], kind='LuaScript') |
    package('VerseSource', [0, 1], kind='VerseDigest') |
    package('VerseFailure', [2, 3, 4, 5], kind='VerseDigest') |
    package('FakeSource', [0], kind='ScriptHost'))
pak('embedded/Inside.pak', package('Toolbox', [3, 5, 0], kind='HoudiniAsset') |
    package('Movie', [7], kind='SwfMovie') | package('Chunks', [1], kind='AkMediaAssetData') |
    package('Library', [0], kind='WwiseAssetLibrary') | package('Unsafe', [1], kind='WwiseAssetLibrary') |
    package('Broken', [2], kind='WwiseAssetLibrary') |
    package('Empty', [0], kind='HoudiniAsset') | package('Other', [1], kind='Object'))

Path(__file__).with_name('meshes').mkdir(exist_ok=True)
pak('meshes/Block.pak', package('Block_C', range(3), kind='BlueprintGeneratedClass'))
pak('meshes/Tile.pak', package('Tile', [100], kind='StaticMesh'))
pak('meshes/Preview.pak', package('Gallery', range(6), kind='World', scene_mesh='Bound') |
    package('Preview_C', range(3), kind='BlueprintGeneratedClass', scene_mesh='Bound') |
    package('Overridden', range(6), kind='World', scene_mesh='Bound'))
pak('meshes/Painted.pak', package('Painted', range(6), kind='World', scene_mesh='Bound') |
    package('Painted_C', range(3), kind='BlueprintGeneratedClass', scene_mesh='Bound'))
pak('meshes/Bend.pak', package('Bend', range(6), kind='World'))
pak('meshes/Scene.pak', package('Stage', range(6), kind='World'))
pak('meshes/Packed.pak', package('Packed', [0, 4, 5], kind='Skeleton'))
pak('meshes/Segments.pak', package('Rigs', [0, 1, 6, 7, 8, 9, 10, 11], kind='Skeleton'))
pak('meshes/Motion.pak', package('Bones', [0, 1, 2, 3], kind='Skeleton'))
pak('meshes/Bound.pak', package('Bound', [100], kind='StaticMesh') |
    package('Similar', [100], kind='StaticMesh') |
    package('Twin', [0, 1], kind='MaterialInstanceConstant'))
pak('meshes/Meshes.pak', package('Rig', [100], kind='SkeletalMesh') |
    package('Triangle', [100, 200], kind='StaticMesh') |
    package('Other', [1], kind='Object'))

Path(__file__).with_name('materials').mkdir(exist_ok=True)
pak('materials/Instances.pak', package('Instances', [0, 1, 99, 4], kind='MaterialInstanceConstant'))
pak('materials/Swatch.pak', package('Swatch', [81]))
Path(__file__).with_name('materials').joinpath('duplicate').mkdir(exist_ok=True)
pak('materials/duplicate/Swatch.pak', package('Swatch', [81, 42]))

Path(__file__).with_name('tables').mkdir(exist_ok=True)
pak('tables/Tables.pak', package('Records', [71], kind='DataTable') |
    package('Damaged', [0], kind='DataTable') | package('Labels', [1], kind='StringTable') |
    package('Corrupt', [0], kind='StringTable'))

pak('Base.pak', package('Shield', [10, 20]) | package('Badge', [30]))
pak('Base_1_P.pak', package('Shield', [40, 50]))
Path(__file__).with_name('preview').mkdir(exist_ok=True)
pak('preview/Preview.pak', package('Banner', [90], 128, 64) | package('Other', [60], kind='Object'))

# A single impulse followed by silence. FFmpeg is only used to generate the fixture.

pcm = pack('<h', 16000) + bytes(1598)
wave = b'RIFF' + ints(36 + len(pcm)) + b'WAVEfmt ' + ints(16)
wave += pack('<HHIIHH', 1, 1, 8000, 16000, 2, 16) + b'data' + ints(len(pcm)) + pcm
ogg = subprocess.check_output(['ffmpeg', '-loglevel', 'error', '-f', 'wav', '-i', '-',
                               '-fflags', '+bitexact', '-c:a', 'libvorbis', '-f', 'ogg', '-'], input=wave)
pak('PairWave.pak', package('Duet', [0], kind='SoundWave', wave={'PCM_Main': wave, 'OGG_Alt': ogg}))
pak('Audio.pak', package('Pulse', [0], kind='SoundWave', wave={'PCM': wave}) | {
    'Click.wav': wave, 'Impulse.ogg': ogg, 'Broken.wav': wave[:-4],
    'Unsupported.wav': wave[:20] + pack('<H', 0x161) + wave[22:]})

(Path(__file__).parent / 'raw').mkdir(exist_ok=True)
pak('raw/Raw.pak', {
    'Solo.uasset': b'only', 'Set.uasset': b'base', 'Set.uexp': b'old', 'Read.me.txt': b'text',
    'LICENSE': b'opaque',
    'Glyphs.ufont': bytes([0x00, 0x55, 0x46, 0x4F, 0x4E, 0x54, 0xFF, 0x80, 0x7F, 0x0D, 0x0A, 0x00]),
    'Face.otf': bytes([0x4F, 0x54, 0x54, 0x4F, 0x00, 0x01, 0x02, 0xFE, 0xFF, 0x80]),
    'Text.ttf': bytes([0x00, 0x01, 0x00, 0x00, 0x00, 0x7F, 0x80, 0xFF, 0x0D, 0x0A]),
    'Blob': bytes(range(256)),
})
pak('raw/Raw_1_P.pak', {'Set.uasset': b'patch', 'Set.uexp': b'exports', 'Set.ubulk': b'bulk', 'Set.uptnl': b'optional'})

(Path(__file__).parent / 'images').mkdir(exist_ok=True)
pak('images/Gradient.pak', package('Gradient', [60], 32, 16))


# Version zero, uncompressed. One class with one scalar IntProperty.
Path(__file__).with_name('mapped').mkdir(exist_ok=True)
pak('mapped/Probe.pak', package('Mapped', [73], kind='Probe'))
schema = ints(2) + bytes([5]) + b'Probe' + bytes([5]) + b'Score' + ints(0, 1)
schema += ints(0, -1) + pack('<HHHBiB', 1, 1, 0, 1, 1, 2)
mapping = pack('<HBBII', 0x30C4, 0, 0, len(schema), len(schema)) + schema
(Path(__file__).parent / 'mapped/Probe.usmap').write_bytes(mapping)

Path(__file__).with_name('documents').mkdir(exist_ok=True)
meta = pack('<4IB', 0xA14CEE4F, 0x83554868, 0xBD464C6C, 0x7C50DA70, 2)
resource = pack('<4IB', 0x7574140E, 0xFC034A67, 0x9D90154A, 0x1B7F37C3, 3)
entries = ints(1, 1, 0) + string('Menu') + ints(1, 0) + string('Play') + ints(73, 0)
# Registry v6 with a trailing name table and one self-referencing node.
names = ['None', '/Game', 'Texture2D', '/Game/Star', 'Star', 'Color']
table = ints(len(names)) + b''.join(string(name) + bytes(4) for name in names)
asset = ints(4, 0, 1, 0, 2, 0, 3, 0, 4, 0, 1, 5, 0) + string('Blue') + ints(0, 0)
node = bytes([1]) + ints(3, 0, 1, 0, 0, 0, 0, 1, 0, 0)
body = ints(1) + asset + ints(1) + node + ints(0)
header = pack('<4Iiq', 0x717F9EE7, 0xE9B0493A, 0x88B39132, 0x1B388107, 6, 28 + len(body))
registry = header + body + table

# Ten known branches, one populated in-memory section.
section = string('Display') + ints(1) + string('Mode') + string('Night') + ints(0)
branch = ints(0, 1) + section + bytes(24 + 8 + 56) + string('Engine') + ints(0)
config = ints(0) + branch + bytes(104 * 9) + ints(0, 1) + bytes(1) + string('Win64') + bytes(12)
# UE5.8+ hierarchy paths are length-prefixed UTF-8 and omit KeyGen.
layer = ints(1, 7, 8) + b'Base.ini'
modern = ints(0, 0, 1) + section + bytes(24) + layer + bytes(56) + string('Engine') + ints(0)
modern += bytes(100 * 9) + ints(0, 1) + bytes(1) + string('Win64') + bytes(12)
pak('documents/Modern.pak', {
    'ModernBinaryConfig.ini': modern,
    'BrokenBinaryConfig.ini': modern[:8],
    'ShortAssetRegistry.bin': header[:16] + ints(24, 1, 2),
})

pak('documents/Pages.pak', {
    'SampleAssetRegistry.bin': registry,
    'FutureAssetRegistry.bin': header[:16] + ints(99),
    'ShortAssetRegistry.bin': registry[:32],
    'Other.bin': registry,
    'SampleBinaryConfig.ini': config,
    'BrokenBinaryConfig.ini': config[:8],
    'Guide.ini': ('界' * 300 + '🚀end').encode(),
    'Notes.txt': b'\xef\xbb\xbf' + 'first\r\n界面🚀\nlast'.encode(),
    'Sheet.csv': 'a,b'.encode('utf-16'),
    'Plain.yaml': b'a: null',
    'Settings.yml': 'mode: "中文"\r\nrocket: 🚀\n'.encode(),
    'Layout.xml': b'<root>&external;</root>',
    'Script.lua': ('界' * 254 + '\r\n🚀tail\nreturn 1\n').encode(),
    'Compiled.lua': b'\x1bLua\x54\x00\x19\x93\r\n\x1a\n' + bytes([0, 1, 2, 255]),
    'Compiled.luac': b'\x1bLua\x53\x00\x19\x93\r\n\x1a\n' + bytes([1, 2]),
    'Binary.lua': bytes([255, 0, 254]),
    'Options.json': '{"name":"中文","values":[null,42,true]}'.encode(),
    'Bad.json': b'{"key":',
    'Invalid.txt': bytes([255]),
    'Words.locres': resource + pack('<q', 25 + len(entries)) + entries + ints(1, -3) + '开始'.encode('utf-16le') + bytes(2) + ints(1),
    'Target.locmeta': meta + string('en') + string('en/Words.locres') + ints(2) + string('en') + string('zh') + ints(1),
    'Broken.locres': ints(1, 0, 2147483647),
})

pak('documents/Text.pak', {
    'Readme.md': ('界' * 255 + '🚀tail\n').encode(),
    'Server.log': b'log line\n',
    'Engine.cfg': '倍频=2\n'.encode('utf-16'),
    'Wide.log': b'\xfe\xff' + '界\n'.encode('utf-16-be'),
    'Config.json5': b'{ // note\n key: "value" }',
    'Module.verse': 'option { Message := "界🚀" }\n'.encode(),
    'Scene.usda': b'#usda 1.0\n',
    'Project.uproject': b'{"FileVersion":3}',
    'Plugin.uplugin': b'{"FileVersion":3}',
    'Tool.py': b'print("inert")\n',
    'Page.html': b'<p>&external;</p>',
    'Style.css': b'body { color: red; }\n',
    'Program.cs': b'class Demo {}\n',
    'Query.sql': b'select * from rows;',
    'Sheet.tsv': 'a\tb\n1\t2\n'.encode(),
    'Zero.log': b'a\x00b',
    'Broken.py': bytes([0xFF, 0x00, 0xFE]),
})

# Synthetic shader metadata documents for the pinned FShaderTypeHashes and
# FShaderCodeArchive readers. Shader code bytes are distinct sentinels.
def shader_types(groups):
    return ints(len(groups)) + b''.join(
        ints(len(group)) + b''.join(pack('<Q', value) for value in group)
        for group in groups)

shader_types_file = shader_types([[0x0123456789ABCDEF, 0xFEDCBA9876543210], [0xA5], []])

# Version 2 pak archive with 20-byte hashes for UE4.27 and pre-5.8 presets.
pak_old = ints(1) + bytes.fromhex('0102030405060708090A0B0C0D0E0F1011121314')
pak_old += ints(2) + bytes.fromhex('A0A1A2A3A4A5A6A7A8A9AAABACADAEAFB0B1B2B3')
pak_old += bytes.fromhex('C0C1C2C3C4C5C6C7C8C9CACBCCCDCECFD0D1D2D3')
pak_old += ints(2) + pack('<4I', 0, 2, 0, 1) + pack('<4I', 2, 1, 1, 1)
pak_old += ints(2) + pack('<QIIB', 0, 4, 8, 0) + pack('<QIIB', 4, 5, 5, 3)
pak_old += ints(2) + pack('<qq', 0, 4) + pack('<qq', 4, 5)
pak_old += ints(3) + ints(0, 1, 0)
pak_old_code = bytes.fromhex('DEADBEEF0102030405')
pak_old = ints(2) + pak_old + pak_old_code

# Version 2 archive with 8-byte hashes for UE5.8 and newer.
pak_new = ints(1) + bytes.fromhex('1122334455667788')
pak_new += ints(1) + bytes.fromhex('99AABBCCDDEEFF00')
pak_new += ints(1) + pack('<4I', 0, 1, 0, 0)
pak_new += ints(1) + pack('<QIIB', 0, 4, 4, 1)
pak_new += ints(0) + ints(1) + ints(0)
pak_new = ints(2) + pak_new + bytes.fromhex('CAFEBABE')

# Version 1 IoStore metadata with 8-byte hashes for UE5.8 and newer.
io8 = ints(1) + bytes.fromhex('0F1E2D3C4B5A6978')
io8 += ints(2) + bytes.fromhex('1020304050607080') + bytes.fromhex('90A0B0C0D0E0F001')
io8 += ints(1) + bytes.fromhex('0102030405060708090A0B08')
io8 += ints(1) + pack('<2I', 0, 2)
io8 += ints(2) + pack('<q', 0) + pack('<q', 3 | (5 << 4) | (7 << 34))
io8 += ints(1) + pack('<4I', 0, 2, 16, 12)
io8 += ints(2) + ints(0, 1)
io8 = ints(1) + io8

# Version 1 IoStore metadata with 20-byte hashes for UE5.0 through UE5.7.
io20 = ints(1) + bytes.fromhex('00112233445566778899AABBCCDDEEFF01234567')
io20 += ints(1) + bytes.fromhex('89ABCDEF0123456789ABCDEF0123456789ABCDEF')
io20 += ints(0) * 5
io20 = ints(1) + io20

# Synthetic PSO pipeline caches for the pinned FPipelineCacheFile reader.
# Only metadata and descriptor hashes are present; no shader code is included.
def pso_hash(start):
    return bytes((start + i) & 0xff for i in range(20))

def pso_payload(version, kind):
    if kind == 'raytracing':
        return pack('<I', 2) + pso_hash(0x40) + pack('<II', 0x1234, 5)
    if kind == 'compute':
        return pack('<I', 0) + pso_hash(0x00)
    data = pack('<I', 1) + pso_hash(0x10) + pso_hash(0x30) + pso_hash(0x50)
    if version < 21:
        data += pso_hash(0x70) + pso_hash(0x90)
    data += pso_hash(0xB0) + pso_hash(0xD0)
    data += ints(1) + pack('<BBBBHH', 1, 2, 3, 4, 5, 6)
    for i in range(8):
        data += bytes([1, 2, 3, 4, 5, 6, 7]) if i == 0 else bytes(7)
    data += pack('<2I', 1, 1) + pack('<ff', 1.5, -2.5) + bytes([2, 1])
    if version >= 25:
        data += bytes([1])
    data += pack('<I', 1)
    if version < 27:
        data += pack('<I', 1)
    data += pack('<I', 1) + bytes([2]) + pack('<I', 1) + bytes([3, 4, 5, 6])
    data += pack('<I', 1) + bytes([2, 3, 4, 5, 0x0F, 0xF0])
    for i in range(8):
        data += pack('<I', i + 1)
        data += pack('<Q', 1 << 25 if i == 0 else 0) if version >= 23 else pack('<I', 0)
        data += bytes(2)
    data += pack('<4I', 1, 4, 1, 2)
    data += pack('<Q', 5) if version >= 23 else pack('<I', 5)
    data += bytes([1, 2, 1, 2, 1, 2, 3]) + pack('<I', 1)
    if version >= 28:
        data += pack('<I', 1)
    return data

def pipeline_cache(version, specs, all_same_guid=False, sorted_order=2):
    header_guid = pack('<4I', 0x11223344, 0x55667788, 0x99AABBCC, 0xDDEEFF00)
    shared_guid = pack('<4I', 0x0A1B2C3D, 0x4E5F6071, 0x8293A4B5, 0xC6D7E8F9)
    payloads = [pso_payload(version, spec['kind']) for spec in specs]
    header_size = 8 + 4 + 4 + 1 + 16 + 8 + (8 if version >= 22 else 0)
    offset = header_size
    records = []
    for payload in payloads:
        records.append((offset, len(payload)))
        offset += len(payload)
    out = pack('<QIIB', 0x5049504543414348, version, 0x01020304, 7) + header_guid + pack('<Q', offset)
    if version >= 22:
        out += pack('<Q', 0x1122334455667788)
    out += b''.join(payloads)
    toc = pack('<Q', 0x544F435354415232)
    toc += bytes([1]) + shared_guid if all_same_guid else bytes([0])
    toc += pack('<I', sorted_order) + ints(len(specs))
    for index, (spec, (file_offset, file_size)) in enumerate(zip(specs, records)):
        guid = bytes(16) if all_same_guid else spec.get('guid', header_guid)
        stats = spec.get('stats', (10, 20, 30, 40, 0xAABBCCDD))
        shaders = spec.get('shaders', [pso_hash(0xE0)])
        toc += pack('<I', spec.get('key', index + 1)) + pack('<QQ', file_offset, file_size) + guid
        toc += pack('<qqQqI', *stats)
        toc += ints(len(shaders)) + b''.join(shaders)
        toc += pack('<Q', spec.get('usageMask', 0x1122334455667788)) + pack('<H', spec.get('engineFlags', 0))
        if version >= 22:
            toc += pack('<q', spec.get('lastUsed', 123456789))
    toc += pack('<Q', 0x454F462D4D41524B)
    return out + toc

compute24 = pipeline_cache(24, [{'key': 0x01020304, 'kind': 'compute', 'shaders': [pso_hash(0xA0)]}])
graphics28 = pipeline_cache(28, [{
    'key': 0x02030405, 'kind': 'graphics', 'shaders': [pso_hash(0xE0)],
    'stats': (11, 22, 33, 44, 0x12345678), 'usageMask': 0xF0E0D0C0B0A09080,
    'engineFlags': 0x0102, 'lastUsed': 0x0102030405060708,
}], all_same_guid=True, sorted_order=1)
empty_cache = pipeline_cache(28, [])
raytrace28 = pipeline_cache(28, [{'key': 7, 'kind': 'raytracing'}])

# Synthetic UE4.27 multi-class Blueprint package. It contains three generated
# classes, two same-named class-owned ClassCookedMetaData exports, function
# return bytecode and a third class without metadata.
def blueprint_package():
    names = ['None']

    def fname(value):
        if value not in names:
            names.append(value)
        return ints(names.index(value), 0)

    def prop(key, tag, data, extra=b''):
        return fname(key) + fname(tag) + ints(len(data), 0) + extra + b'\0' + data

    def map_value(entries, value_type):
        body = ints(0, len(entries)) + b''.join(fname(key) + value for key, value in entries)
        return body, fname('NameProperty') + fname(value_type)

    def struct_store(object_metadata):
        body, extra = map_value([(key, string(value)) for key, value in object_metadata.items()], 'StrProperty')
        inner = prop('ObjectMetaData', 'MapProperty', body, extra)
        empty, empty_extra = map_value([], 'StructProperty')
        inner += prop('PropertiesMetaData', 'MapProperty', empty, empty_extra)
        inner += fname('None')
        return prop('ObjectMetaData', 'StructProperty', inner, fname('ObjectCookedMetaDataStore') + bytes(16)) + fname('None')

    def function_payload(value):
        b = fname('None') + ints(0)  # End properties and absent object GUID.
        b += ints(0, 0)  # SuperStruct and Children.
        prop_serial = fname('IntProperty') + fname('ReturnValue') + ints(1, 1, 4)
        prop_serial += pack('<Q', 0x480) + pack('<H', 0) + fname('None') + b'\0'
        b += ints(1) + prop_serial
        code = bytes([0x04, 0x1D]) + pack('<i', value)  # EX_Return(EX_IntConst(value))
        b += ints(len(code), len(code)) + code
        b += pack('<I', 0x00020000) + ints(0, 0)  # FUNC_Public, event graph fields.
        return b

    def class_payload(funcmap):
        b = fname('None') + ints(0)
        b += ints(actor_import, 0, 0, 0, 0)
        b += ints(len(funcmap)) + b''.join(fname(name) + ints(target) for name, target in funcmap)
        b += ints(0, 0) + fname('None') + ints(0, 0)
        b += ints(0) + fname('None') + ints(1, 0)
        return b

    def metadata_payload(class_metadata, functions_metadata):
        b = prop('ClassMetaData', 'StructProperty', struct_store(class_metadata),
                 fname('StructCookedMetaDataStore') + bytes(16))
        entries = [(name, struct_store(metadata)) for name, metadata in functions_metadata.items()]
        body, extra = map_value(entries, 'StructProperty')
        b += prop('FunctionsMetaData', 'MapProperty', body, extra)
        return b + fname('None') + ints(0)

    imports = []

    def add_import(class_package, class_name, outer, object_name):
        imports.append(fname(class_package) + fname(class_name) + ints(outer) + fname(object_name))
        return -len(imports)

    engine_package = add_import('/Script/CoreUObject', 'Package', 0, '/Script/Engine')
    blueprint_class = add_import('/Script/CoreUObject', 'Class', engine_package, 'BlueprintGeneratedClass')
    function_class = add_import('/Script/CoreUObject', 'Class', engine_package, 'Function')
    actor_import = add_import('/Script/CoreUObject', 'Class', engine_package, 'Actor')
    core_package = add_import('/Script/CoreUObject', 'Package', 0, '/Script/CoreUObject')
    metadata_class = add_import('/Script/CoreUObject', 'Class', core_package, 'ClassCookedMetaData')

    # Exports: classes 0-2, metadata 3-4, functions 5-9. Positive indices are slot + 1.
    exports_spec = [
        (blueprint_class, 0, 0, 0, 'BP_First_C', 'first'),
        (blueprint_class, 0, 0, 0, 'BP_Second_C', 'second'),
        (blueprint_class, 0, 0, 0, 'BP_Third_C', 'third'),
        (metadata_class, 0, 0, 1, 'CookedClassMetaData', 'first_meta'),
        (metadata_class, 0, 0, 2, 'CookedClassMetaData', 'second_meta'),
        (function_class, 0, 0, 1, 'Run', 'first_run'),
        (function_class, 0, 0, 1, 'Reset', 'first_reset'),
        (function_class, 0, 0, 2, 'Run', 'second_run'),
        (function_class, 0, 0, 2, 'OnlySecond', 'second_only'),
        (function_class, 0, 0, 3, 'Run', 'third_run'),
    ]
    payloads = [
        class_payload([('Run', 6), ('Reset', 7)]),
        class_payload([('Run', 8), ('OnlySecond', 9)]),
        class_payload([('Run', 10)]),
        metadata_payload(
            {'DisplayName': 'First Display Class', 'ToolTip': 'First class tooltip'},
            {
                'Run': {'Category': 'FirstCategory', 'ToolTip': 'First tooltip line 1\nFirst tooltip line 2', 'ModuleRelativePath': 'Private/First.cpp'},
                'Reset': {'Category': 'FirstResetCategory', 'ToolTip': 'Reset tooltip'},
            }),
        metadata_payload(
            {'DisplayName': 'Second Display Class'},
            {
                'Run': {'Category': 'SecondCategory', 'ToolTip': 'Second tooltip', 'ModuleRelativePath': 'Private/Second.cpp'},
                'OnlySecond': {'Category': 'SecondOnlyCategory'},
            }),
        function_payload(111),
        function_payload(122),
        function_payload(211),
        function_payload(222),
        function_payload(333),
    ]
    for spec in exports_spec:
        fname(spec[4])

    table = b''.join(string(key) + ints(0) for key in names)
    import_table = b''.join(imports)
    import_offset = 256 + len(table)
    export_offset = import_offset + len(import_table)
    header_size = export_offset + 104 * len(exports_spec)
    exports = payload = b''
    for (cls, super_index, template, outer, label, _), obj in zip(exports_spec, payloads):
        offset = header_size + len(payload)
        exports += ints(cls, super_index, template, outer) + fname(label) + ints(3)
        exports += pack('<qq', len(obj), offset)
        exports += bytes(40) + ints(-1, 0, 0, 0, 0)
        payload += obj
    summary = pack('<I', 0x9E2A83C1) + ints(-7, 0, 0, 0, 0, header_size)
    summary += string('None') + pack('<I', 0x80000200)
    summary += ints(len(names), 256)
    summary += ints(0, 0, len(exports_spec), export_offset, len(imports), import_offset)
    summary += bytes(24 + 16 + 4 + 28 + 16 + 4 + 8 + 4)
    summary += ints(-1, header_size)
    return {'MultiClass.uasset': summary.ljust(256, b'\0') + table + import_table + exports,
            'MultiClass.uexp': payload + pack('<I', 0x9E2A83C1)}

Path(__file__).with_name('blueprints').mkdir(exist_ok=True)
pak('blueprints/Multi.pak', blueprint_package())
# Synthetic GameFeatureVersePaths.bin and Oodle dictionary header metadata.
# Only headers, tables and placeholder payload bytes are present; nothing is decompressed or executed.
def fstring(value):
    return string(value) if value.isascii() else wstring(value)

def lookup_tag_new(name, nodes, value):
    out = fstring(name)
    for node, inner in nodes:
        out += fstring(node) + ints(inner)
    return out + ints(len(value)) + bytes([0]) + value

def lookup_tag_old(name, kind, value, inner=None):
    out = fstring(name) + fstring(kind) + ints(len(value), 0)
    if kind == 'ArrayProperty':
        out += fstring(inner)
    return out + bytes([0]) + value

def gfp_info(uri, deps, implicit, legacy=False):
    if legacy:
        return (lookup_tag_old('GfpUri', 'StrProperty', fstring(uri)) +
                lookup_tag_old('Dependencies', 'ArrayProperty',
                               ints(len(deps)) + b''.join(fstring(x) for x in deps), 'NameProperty') +
                lookup_tag_old('ImplicitDependencies', 'ArrayProperty',
                               ints(len(implicit)) + b''.join(fstring(x) for x in implicit), 'NameProperty') +
                fstring('None'))
    return (lookup_tag_new('GfpUri', [('StrProperty', 0)], fstring(uri)) +
            lookup_tag_new('Dependencies', [('ArrayProperty', 1), ('NameProperty', 0)],
                           ints(len(deps)) + b''.join(fstring(x) for x in deps)) +
            lookup_tag_new('ImplicitDependencies', [('ArrayProperty', 1), ('NameProperty', 0)],
                           ints(len(implicit)) + b''.join(fstring(x) for x in implicit)) +
            fstring('None'))

def verse_lookup(paths, gfps):
    out = pack('<II', 0x50564647, 1) + ints(len(paths))
    for path, gfp in paths:
        out += fstring(path) + fstring(gfp)
    out += ints(len(gfps))
    for name, info in gfps:
        out += fstring(name) + info
    return out

new_paths = [('/Verse/Fixture/Alpha', 'GfpAlpha'), ('/Verse/Fixture/界', 'Gfp界')]
new_gfps = [('GfpAlpha', gfp_info('/Verse/Fixture/Alpha', ['Dep.One', 'Dep.Two'], [])),
            ('Gfp界', gfp_info('/Verse/Fixture/界', [], ['Imp.One']))]
verse_new = verse_lookup(new_paths, new_gfps)
legacy_paths = [('/Verse/Legacy/One', 'LegacyGfp')]
legacy_gfps = [('LegacyGfp', gfp_info('/Verse/Legacy/One', ['Dep.Legacy'], [], legacy=True))]
verse_legacy = verse_lookup(legacy_paths, legacy_gfps)
verse_duplicate = verse_lookup(
    [('/Verse/Fixture/Alpha', 'GfpAlpha'), ('/Verse/Fixture/Alpha', 'GfpAlpha')],
    [('GfpAlpha', gfp_info('/Verse/Fixture/Alpha', [], []))])
verse_unsupported = verse_lookup([], [('GfpUnsupported',
    lookup_tag_new('Count', [('IntProperty', 0)], ints(7)) + fstring('None'))])

def oodle_section(offset, compressed, decompressed):
    return pack('<III', offset, compressed, decompressed)

def oodle_dictionary(magic=0x1B1BACD4, version=1, major=9, hash_size=19,
                     dictionary=(40, 12, 24), compressor=(52, 4, 8)):
    header = pack('<4I', magic, version, major, hash_size)
    header += oodle_section(*dictionary) + oodle_section(*compressor)
    return header + bytes(range(1, 13)) + bytes([0xA1, 0xB2, 0xC3, 0xD4])

oodle_valid = oodle_dictionary()
oodle_zero = pack('<4I', 0x1B1BACD4, 1, 9, 19) + oodle_section(0, 0, 0) + oodle_section(0, 0, 0)

pak('documents/Metadata.pak', {
    'GameFeatureVersePaths.bin': verse_new,
    'LegacyGameFeatureVersePaths.bin': verse_legacy,
    'EmptyGameFeatureVersePaths.bin': b'',
    'BadMagicGameFeatureVersePaths.bin': pack('<I', 0x50564648) + verse_new[4:],
    'FutureGameFeatureVersePaths.bin': pack('<II', 0x50564647, 2),
    'TruncatedGameFeatureVersePaths.bin': verse_new[:-1],
    'TrailingGameFeatureVersePaths.bin': verse_new + b'\0',
    'HugeGameFeatureVersePaths.bin': pack('<II', 0x50564647, 1) + ints(100001),
    'DuplicateGameFeatureVersePaths.bin': verse_duplicate,
    'UnsupportedGameFeatureVersePaths.bin': verse_unsupported,
    'NoTarget.bin': verse_new,
    'Dictionary.udic': oodle_valid,
    'Empty.udic': b'',
    'Short.udic': oodle_valid[:39],
    'Truncated.udic': oodle_valid[:-1],
    'BadMagic.udic': oodle_dictionary(magic=0x1B1BACD5),
    'Future.udic': oodle_dictionary(version=2),
    'ZeroPayload.udic': oodle_zero,
    'Range.udic': oodle_dictionary(dictionary=(40, 100, 200)),
    'Overlap.udic': oodle_dictionary(dictionary=(40, 12, 24), compressor=(44, 4, 8)),
    'HeaderOffset.udic': oodle_dictionary(dictionary=(36, 4, 8), compressor=(52, 4, 8)),
    'Mismatch.udic': oodle_dictionary(dictionary=(40, 12, 0)),
    'Huge.udic': oodle_dictionary(dictionary=(40, 12, 0xFFFFFFFF)),
    'OodleHeader.bin': oodle_valid,
    'Verse.udic': verse_new,
})

# UE4.27 empty frozen hash table, four empty arrays, platform and hashed source name.
frozen_global = bytes(24 + 4 * 16 + 8 + 8)
global_map = ints(len(frozen_global)) + frozen_global + ints(0, 0, 0, 0, 0, 0, 1) + bytes(range(20))
pak('documents/Globals.pak', {
    'DemoGLOBALShaderCache-PCD3D_SM5.BIN': ints(1) + global_map,
    'EmptyGlobalShaderCache.bin': ints(0),
    'TrailingGlobalShaderCache.bin': ints(0, 1),
    'NegativeGlobalShaderCache.bin': ints(-1),
    'HugeGlobalShaderCache.bin': ints(100001),
    'ShortGlobalShaderCache.bin': bytes(3),
    'TruncatedGlobalShaderCache.bin': ints(2) + bytes(36),
    'OtherCache.bin': ints(0),
    'GlobalShaderCache.datx': ints(0),
})

pak('documents/Shaders.pak', {
    'ShaderTypes.stinfo': shader_types_file,
    'Empty.stinfo': b'',
    'Truncated.stinfo': ints(1) + ints(2) + pack('<Q', 0x11),
    'NegativeCount.stinfo': ints(-1),
    'HugeCount.stinfo': ints(100001),
    'Trailing.stinfo': shader_types_file + b'\0',
    'PakArchive.ushaderbytecode': pak_old,
    'PakTruncated.ushaderbytecode': pak_old[:-1],
    'PakHugeCount.ushaderbytecode': ints(2) + ints(100001),
    'PakVersion.ushaderbytecode': ints(3),
    'PakArchive8.ushadercode': pak_new,
    'PakTrailing.ushadercode': pak_new + b'\0',
    'StoreArchive.ushaderbytecode': io20,
    'StoreArchive8.ushadercode': io8,
    'StoreTruncated.ushadercode': io8[:-1],
    'StoreHugeCount.ushadercode': ints(1) + ints(100001),
    'StoreTrailing.ushaderbytecode': io8 + b'\0',
    'EmptyShaderArchive.ushaderbytecode': b'',
    'Compute24.upipelinecache': compute24,
    'Graphics28.upipelinecache': graphics28,
    'EmptyCache.upipelinecache': empty_cache,
    'RayTrace28.upipelinecache': raytrace28,
    'Old19.upipelinecache': pack('<QI', 0x5049504543414348, 19),
    'Future29.upipelinecache': pack('<QI', 0x5049504543414348, 29),
    'GlobalShaderCache-TEST.bin': shader_types_file,
    'Shader.upipelinecache': shader_types_file,
})
