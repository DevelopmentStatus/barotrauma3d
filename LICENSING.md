# Licensing

Barotrauma 3D is open source. Different parts of the repository use different licenses:

| Part | License | File |
| --- | --- | --- |
| Source code (C#, HLSL shaders, PowerShell, Python, Blender add-on, site scripts) | GPL-3.0-only, with the additional permission and terms below | [LICENSE](LICENSE) |
| Original 3D models and textures made for this mod (shipped in the Steam Workshop item, not in this repository) | CC BY-SA 4.0 | [LICENSE-ASSETS.md](LICENSE-ASSETS.md) |
| Documentation (`docs/`, READMEs, guides) | CC BY 4.0 | [LICENSE-DOCS.md](LICENSE-DOCS.md) |
| The Barotrauma 3D logo and "official" status | Not licensed (reserved) | [BRANDING.md](BRANDING.md) |
| Third-party files under `Extras/site/vendor/` | Their own licenses | The license file next to each |

Copyright (C) 2026 the Barotrauma 3D authors.

## What this project cannot license

Barotrauma, its code, art, characters, creatures, items and names belong to their owners (FakeFish and Undertow Games). This repository does not contain the game's binaries, assemblies, sprites or other game files, and none of the licenses above apply to them.

This repository also does not contain the mod's models, textures or images. They are distributed only through the official Steam Workshop item, where a build picks them up.

Several of the mod's models are 3D versions of characters, creatures and items designed for Barotrauma. CC BY-SA 4.0 covers only the original work added for this mod, such as the modeling, topology, rigging and new texture work. It does not cover the underlying designs, which stay with their owners. Anyone reusing these models outside a Barotrauma mod has to account for that.

## Additional permission under GPL-3.0 section 7

Barotrauma 3D is a plugin for Barotrauma, which is not free software. So that the mod can be built, run and shared as intended, the copyright holders give this additional permission:

> If you modify this program, or any covered work, by linking or combining it with Barotrauma (or a modified version of it), or with the libraries, assemblies, content and runtime that Barotrauma uses and distributes (including MonoGame/XNA-derived libraries, LuaCsForBarotrauma and Steamworks), containing parts covered by terms other than the GPL, the licensors of this program grant you additional permission to convey the resulting work. Corresponding Source for a non-source form of such a combination does not need to include the source code of those parts, but it must include the source code of the parts of this program that are used.

You may remove this permission from your own modified version, but code you take from a version that keeps it stays available to you under it.

## Additional terms under GPL-3.0 section 7

These terms apply to every distributed copy and modified version, under sections 7(b), 7(c) and 7(e) of the GPL:

1. **Keep the notices (7b).** Keep this file, the copyright notices and the credit to the original Barotrauma 3D project in any copy or modified version.
2. **Mark modified versions (7c).** A modified version you distribute, including a Steam Workshop upload, must say it is unofficial and modified. It must not be presented as the official Barotrauma 3D release. Use a different title, such as "Barotrauma 3D (Linux port)" or "Barotrauma 3D – YourName's fork", with a note in its description that it is an unofficial version.
3. **No rights to the branding (7e).** The GPL does not grant rights to use the Barotrauma 3D logo or to present a version as official. See [BRANDING.md](BRANDING.md).

## Sharing your own version on the Steam Workshop

The GPL requires anyone who distributes a compiled version (a Workshop upload includes the compiled plugin) to also provide its full corresponding source code.

The simplest way to do that is a public repository, such as a GitHub fork. Link to it in your Workshop description. This is how we ask everyone to comply, for transparency: it lets players see what changed and lets fixes flow back to the main project.

We would rather receive fixes as pull requests to the main repository, so the main Workshop page stays current. Independent versions are welcome too.
