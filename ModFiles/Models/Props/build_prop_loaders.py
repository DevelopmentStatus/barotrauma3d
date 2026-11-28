r"""Loader props: build_prop_group.py with GROUP = "loaders" (see its docstring).

Run inside Blender:
    exec(open(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props\build_prop_loaders.py").read())
"""
import os

GROUP = "loaders"
exec(open(os.path.join(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props", "build_prop_group.py"),
          encoding="utf-8").read())
