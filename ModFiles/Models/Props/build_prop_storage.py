r"""Storage props: build_prop_group.py with GROUP = "storage" (see its docstring).

Run inside Blender:
    exec(open(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props\build_prop_storage.py").read())
"""
import os

GROUP = "storage"
exec(open(os.path.join(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props", "build_prop_group.py"),
          encoding="utf-8").read())
