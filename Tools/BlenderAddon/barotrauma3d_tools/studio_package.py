"""Coordinate conversion and data-only companion packaging shared by Studio authoring."""

from pathlib import Path
import shutil
import tempfile

import bpy

from . import _write_xml, prefs, register_files, update_manifest
from .studio_host import host_command

PROFILE = "Barotrauma3D/Constraints"
MANIFEST = "Barotrauma3D/Barotrauma3D.xml"


def preview_command():
    path = (Path(bpy.path.abspath(prefs().studio_host)) if getattr(prefs(), "studio_host", "") else
            Path(__file__).parent / "studio_preview" / "StudioPreviewHost.dll")
    return host_command(path)


def glb_coordinates(value):
    return value[0], value[2], -value[1]


def xyz(values):
    return ",".join(f"{value:.8g}" if value else "0" for value in values)


def export_package(folder, name, prefab, model, kind="propPose", extra_documents=(), native_path=None):
    """Stage the profile and its dependencies with existing package metadata, then install the filelist last."""
    suffix = {"itemMotion":"_motion", "itemBehavior":"_behavior"}.get(kind, "")
    relative = native_path or f"{PROFILE}/{prefab}{suffix}.xml"
    documents = ((relative, model), *extra_documents)
    metadata_paths = ("filelist.xml",) if native_path else (MANIFEST, "filelist.xml")
    paths = (*(path for path, _ in documents), *metadata_paths)
    folder.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".b3d-studio-", dir=folder.parent) as scratch:
        stage = Path(scratch)
        for metadata in metadata_paths:
            source = folder / metadata
            if source.is_file():
                copy = stage / metadata
                copy.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(source, copy)
        for path, document in documents:
            if isinstance(document, str):
                (stage / path).parent.mkdir(parents=True, exist_ok=True)
                (stage / path).write_bytes(document.encode("utf-8"))
            else:
                _write_xml(document, stage / path)
        if not native_path:
            update_manifest(stage, "VisualDefinition", {"kind": kind, "key": prefab}, {"file": relative}, 3)
        register_files(stage, name, paths[:-1], "Item" if native_path else "Other")

        installed = []
        try:
            for entry in paths:
                destination = folder / entry
                destination.parent.mkdir(parents=True, exist_ok=True)
                backup = stage / "previous" / entry
                if destination.is_file():
                    backup.parent.mkdir(parents=True, exist_ok=True)
                    shutil.copyfile(destination, backup)
                (stage / entry).replace(destination)
                installed.append((destination, backup))
        except OSError:
            for destination, backup in reversed(installed):
                if backup.is_file():
                    backup.replace(destination)
                else:
                    destination.unlink()
            raise
    return relative


