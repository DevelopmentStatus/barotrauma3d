"""Build the LocalMods starter ZIP from the project's exported GLBs."""

import argparse
import sys
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

EXAMPLE = Path(__file__).resolve().parent
WORKSPACE = EXAMPLE.parents[1]
MODELS = WORKSPACE / "ModFiles" / "Models"
PACKAGE = Path("Barotrauma 3D Model Starter")

sys.path.insert(0, str(WORKSPACE / "Tools"))
from split_model_batches import glb_bytes, read_glb


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, nargs="?", default=EXAMPLE / "ModelStarter.zip")
    args = parser.parse_args()

    # Assign a different stock hairstyle to slot 0,0, preserving its skin and transforms.
    hair, hair_data = read_glb(MODELS / "Characters/Hair_Female/1_0.glb")
    hair_node = next(node for node in hair["nodes"] if node.get("extras", {}).get("sheet_index") == [1, 0])
    hair_node["extras"]["sheet_index"] = [0, 0]
    hair_node["extras"]["sprite_rect"] = [0, 0, 128, 128]

    generator, generator_data = read_glb(MODELS / "Props/Machines/OxygenGenerator.glb")
    generator_node = next(node for node in generator["nodes"] if node.get("name") == "OxygenGenerator")
    generator_node["name"] = "StarterOxygenGenerator"
    generator["materials"][0]["pbrMetallicRoughness"]["baseColorFactor"] = [0.45, 0.8, 1.0, 1.0]

    with ZipFile(args.output, "w", compression=ZIP_DEFLATED) as archive:
        source = EXAMPLE / "Source"
        for path in sorted(source.rglob("*")):
            if path.is_file():
                archive.write(path, PACKAGE / path.relative_to(source))

        root = PACKAGE / "Barotrauma3D/Models"
        archive.writestr((root / "Characters/Hair_Female/0_0.glb").as_posix(), glb_bytes(hair, hair_data))
        archive.writestr((root / "Props/Machines/StarterOxygenGenerator.glb").as_posix(),
                         glb_bytes(generator, generator_data))
        archive.write(MODELS / "Items/crowbar/crowbar.glb", root / "StarterCrowbar.glb")
        archive.write(MODELS / "Items/weldingtool/weldingtool.glb", root / "Items/weldingtool/weldingtool.glb")

    print(f"Built {args.output}")


if __name__ == "__main__":
    main()
