r"""Signal logic modules: build_prop_group.py with GROUP = "logic" (see its docstring).

Run inside Blender:
    exec(open(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props\build_prop_logic.py").read())
"""
import os

GROUP = "logic"
exec(open(os.path.join(r"A:\gameassets\barotrauma3d\ModFiles\Models\Props", "build_prop_group.py"),
          encoding="utf-8").read())
