Carrier Operations module icons

co_hangar.png
  New hangar doorway and aircraft emblem.
  Used for CO_HangarT1..T4 and the paired CO_HangarServiceT1..T4.
  Tier is communicated by the game's module name rather than tiny icon lettering.

co_aviation_command.png
  New aircraft and radar/data-link emblem.
  Used for CO_AviationCommandBridge.

co_orbital_airbase.png (added 2026-10-21)
  New orbital station and aircraft emblem for planned CO_OrbitalAirbaseT1..T3.
  Built-in image_gen; exact prompt is in station-icon-generation.json.
  1254 x 1254 RGBA, transparent outside the badge; original generation preserved.
  Prepared artwork only: station templates/gameplay and station UI binding are
  not yet implemented. Do not confuse this with the existing ship utility icon.

Created with the built-in image_gen tool. Exact prompts are in generation-prompts.json.
All three PNGs are 1254 x 1254, RGBA with real transparent pixels outside the badge.
The original files are preserved; the game scales them for its fixed UI controls.
ModuleIcons.cs currently assigns the two ship icons at a 256-pixel logical size.

Vanilla module sprites were inspected locally to match the blue-teal clipped badge,
pale cyan silhouette and low-detail composition. Those reference images are not
included in this package. These images are newly generated project assets.
