r"""Power props: build_prop_group.py with GROUP = "power" (see its docstring).

Run inside Blender:
    exec(open(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props\build_prop_power.py").read())
"""
import os

GROUP = "power"
exec(open(os.path.join(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props", "build_prop_group.py"),
          encoding="utf-8").read())
