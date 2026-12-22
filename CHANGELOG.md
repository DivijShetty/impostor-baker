# Changelog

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
