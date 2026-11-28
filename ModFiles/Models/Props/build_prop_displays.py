r"""Text display: build_prop_group.py with GROUP = "displays" (see its docstring).

Run `python Refs/groups/prep_group.py displays` first, then inside Blender:
    exec(open(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props\build_prop_displays.py").read())
"""
import os

GROUP = "displays"
exec(open(os.path.join(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props", "build_prop_group.py"),
          encoding="utf-8").read())
