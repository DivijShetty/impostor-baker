# Changelog

## [2.1.0] - 2026-12-25
- **Match Source**: after each bake, the tool compares the impostor with the real object at the switch distance and adjusts its alpha cutoff and tint until leaf cover and colour match.
- **Fade Range**: the dissolve now follows distance instead of time, so it also works on terrain trees. Before, they swapped at once.
- Parallax for multi-angle billboards. Leaves line up with the real object between the baked angles.
- **Sharpness** keeps thin leaves crisp at a distance on billboards with parallax.
- Tree and Prop presets changed. Balanced has 16 angles and High has 32, both with parallax instead of blending.
- LOD Groups that are switched off, have empty levels or have the wrong size are repaired in the baked prefab. Before, the baked object could be invisible.
- Meshes with Unity's Mesh LODs bake only their full-detail level. Before, trunks and branches came out too thick.
- Leaves keep their own normals on both sides, matching URP Lit and Simple Lit. Before, distant leaves could be too dark or too bright.
- The window follows the new presets when it remembers settings from an older version.
- Warnings when the real object's own import settings make its leaves vanish at a distance.
- Impostors made with 2.0.0 keep working. Bake again to get the improvements.

## [2.0.0] - 2026-12-22
- **Aerial** preset: hemi-octahedral impostors that also hold up from above, with optional parallax.
- Pictures line up exactly when they do not divide the atlas evenly.
- Baking uses less memory.
- Bake again to update impostors made with an older version. The shader needs new values.

## [1.1.0] - 2026-12-22
- Package renamed to `com.impostor-baker`.
- New window with Tree, Bush and Prop presets for Mobile, Balanced and High. Settings are remembered per project.
- Right-click **Bake Impostor** in the Project window.
- Replace placed prefabs in the open scenes, with Undo.
- Tighter meshes that draw fewer transparent pixels.
- Simple 1-angle billboard, lit correctly from every side.
- Clear message when the project does not use URP.
- PDF guide.

## [1.0.0] - 2026-12-22
- Crossed-plane and multi-angle billboard impostors for URP.
- Colour and object-space normal atlases, fog, LOD cross-fade and optional shadows.
- Batch baking window and a scripting API.
