# Client art plan

Owner: `art-director`. Date: 20 Dec 2026. State: plan, no asset changed.

This file only summarizes the plan in text. By rule 9 of `CLAUDE.md`, the client assets (originals
or derived), the images, the full audit and the pack inventory stay in the client's private
workspace, which has no remote. No asset, image or code excerpt goes in here.

## Current state

- The client (Ulthar SF v2) has 28 packs, about 53 thousand files and 2 GB. Most of it is
  Granny 2 models and animations (`.gr2`), DDS and TGA textures, and text scripts (animations,
  models, effects, sound, UI in Python 2.7).
- It already has windows for sash, Dragon stones (with the Mythic grade), offline shops with search and
  a sales box. Of the elements, it only shows the monster's element in the target window; the page of
  elements in the character details is turned off.
- The PT locale exists, but the client starts in English. The texts of the systems added by
  Ulthar are almost all untranslated in PT.
- The UI has no scaling: Tahoma font at 12 px and windows with fixed sizes, drawn for 1024×768.

## UI/UX priorities

1. Put the client in PT and translate the texts of the new systems (offline shops, shop search,
   character details, sash, switchbot).
2. Fix the wrong meanings and the missing keys in PT (safe zone messages, options,
   elemental resistances with three different patterns, tooltips of the 4-page inventory).
3. Legibility at 1080p and 1440p: a larger font through the locale as a stopgap, and a global
   UI scale (100/125/150%) in the client, with the `client-engineer`, after Direct3D 9.
4. Element windows: page of attack and resistance per element in the character details and
   highlight of the elemental bonuses in the tooltips. Talismans only if the `game-designer` includes them.
5. Review the sash, Dragon stones and offline shops windows that already exist: texts, visual
   consistency and stone colors that do not depend on color alone.

The list of systems and the server rules are in [`docs/design/client-systems.md`](../design/client-systems.md).

## Tools

| Format | Tool | Clean path? |
|---|---|---|
| New models and animations | Blender (GPL-3.0), exporting glTF 2.0 | Yes |
| Textures and UI | GIMP 3.x and Krita (GPL-3.0); `texconv` from DirectXTex (MIT) for batch DDS | Yes |
| Animation, model, effect and UI scripts, `.sub`, locales | Text editor (locales in cp1252) | Yes |
| Sound | Audacity (GPL) | Yes |
| Existing `.gr2` (Granny 2) | Reading with opengr2 (MPL-2.0) or Knit (conversion to glTF) | Read only |
| New `.gr2` | RAD Granny SDK (commercial) | **No** without a license |
| Effect meshes `.mde`, SpeedTree trees `.spt`, terrain | No public tool, or tools without a license | **No** |

Decisions:

- **Do not produce new `.gr2`.** New models and animations are made in Blender and saved as
  glTF, for when the client reads glTF instead of Granny, which is already foreseen in the
  modernization plan for x64. The Granny exporter that circulates in the community is RAD's, unlicensed, and
  is not used.
- New effects only with particles and sprites. New trees and maps wait until the client drops
  SpeedTree and has a map editor of our own.
- Third-party tools that come in the packs (unpackers, `dump_proto`) are not run.

## Brand-new assets

- They start from our own working files (`.blend`, `.kra`, `.xcf`). Proportions and
  skeletons can be measured on the originals, but geometry, UVs and pixels are not copied.
- External resources only with a commercial and modification license: CC0 preferably (Poly Haven,
  ambientCG, Kenney), CC-BY with attribution, OFL fonts. The license is checked on the resource page on
  the day of the download.
- Each asset has a line in a private register: file, author, date, tool, origin (from scratch or
  derived from another asset of ours), license, external resources used and state.
- The UI is drawn at 2× the final size, so that the 150% and 200% scales stay sharp.

## Sources consulted (20 Dec 2026)

- opengr2: <https://github.com/arves100/opengr2>
- Knit: <https://codeberg.org/neptuwunium/Knit>
- LSLib: <https://github.com/Norbyte/lslib>
- Granny SDK (RAD): <https://www.radgametools.com/granny/sdk.html>
- DDS export in GIMP 3.2: <https://docs.gimp.org/3.2/pt/file-dds-export.html>
