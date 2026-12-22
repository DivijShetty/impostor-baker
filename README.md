# Impostor Baker

Turns static prefabs into cheap billboard impostors for Unity 6 and URP. It photographs a prefab from several angles, then creates a **new prefab variant** with the impostor as its last LOD. The source prefab is never changed.

## Install

Package Manager > **+** > *Install package from disk*, then choose `package.json`. Or use *Install package from git URL* with this repository's address.

## Use

1. Open **Tools > Impostor Baker**.
2. Select prefabs in the Project window and click **Add selected prefabs**.
3. Choose a type and click **Bake**.
4. Use the new `<name>_Impostor` prefab from the output folder. Baking again updates the same files.

| Type | Good for | Geometry |
| --- | --- | --- |
| Multi Angle Billboard | Trees, palms, props seen from the ground | 2 triangles |
| Crossed Planes | Bushes and small plants | 8 triangles with 2 planes |

**Transition Height** sets when the impostor takes over, as a fraction of the screen height. **Blend Angles** makes camera movement smoother but reads twice as many textures; turn it off for low-end phones.

From a script:

```csharp
var result = ImpostorBaker.Baker.Bake(prefab, new ImpostorBaker.ImpostorBakeSettings { angles = 8 });
```

## Limits

- URP only. Static meshes only: skinned meshes, particles and SpeedTree `BillboardRenderer`s are skipped with a warning.
- The bake reads the colour texture, tint, normal map and alpha cutoff from each material. Vertex colours and effects made inside a custom shader are not captured. If a custom shader is not recognised, add its texture property names under **Custom shaders**.
- Impostors use the main light, ambient light and fog. They do not receive shadows, reflections or additional lights.
- Pictures are taken from the side, so impostors look wrong from high above.
- The object must stay upright. Billboards turn around its vertical axis.
- One LOD Group per prefab is supported.
- Crossed planes show a leaning trunk twice from diagonal angles. Use a multi-angle billboard for those.
- Tested in the Unity 6000.6 Editor on Windows. Not yet tested on a phone, in a player build or on older Unity 6 versions.
- Transparent pixels cost overdraw on mobile. Profile on a device before using impostors everywhere.

## Licence

[MIT](LICENSE.md): free to use, change and share, including in commercial projects.
