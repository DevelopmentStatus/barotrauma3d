r"""Turret props: build_prop_group.py with GROUP = "turrets" (see its docstring).

Run inside Blender:
    exec(open(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props\build_prop_turrets.py").read())
"""
import os

GROUP = "turrets"
exec(open(os.path.join(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props", "build_prop_group.py"),
          encoding="utf-8").read())
