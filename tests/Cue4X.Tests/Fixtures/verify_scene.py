"""Run with uv run --python 3.12 --with usd-core python verify_scene.py OUT."""
from pathlib import Path
import sys
from pxr import Usd, UsdGeom, UsdUtils


def verify(name, root, expected):
    path = Path(sys.argv[1], name + '.usda').resolve()
    layers, assets, unresolved = UsdUtils.ComputeAllDependencies(str(path))
    assert not unresolved and not assets and len(layers) == 2
    assert {Path(layer.realPath) for layer in layers} == {path, path.with_suffix('.mesh0.usda')}
    stage = Usd.Stage.Open(str(path))
    assert not stage.GetCompositionErrors()
    assert stage.GetDefaultPrim().GetName() == root
    cache = UsdGeom.XformCache()
    meshes = [prim for prim in stage.Traverse() if prim.IsA(UsdGeom.Mesh)]
    assert len(meshes) == len(expected)
    for prim, (slot, x) in zip(meshes, expected):
        assert str(prim.GetPath()) == f'/{root}/Actor_{slot}/Root'
        assert cache.GetLocalToWorldTransform(prim).ExtractTranslation() == (x, -20, 0)
        mesh = UsdGeom.Mesh(prim)
        assert list(mesh.GetFaceVertexIndicesAttr().Get()) == [0, 1, 2]
        assert list(mesh.GetFaceVertexCountsAttr().Get()) == [3]
        assert list(map(tuple, mesh.GetPointsAttr().Get())) == [(0, 0, 0), (100, 0, 0), (0, -100, 0)]


verify('Stage', 'PersistentLevel', [(2, 30), (4, 50)])
verify('Block_C', 'Blueprint', [(1, 20)])
