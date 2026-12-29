# Impostor Baker

Turns static prefabs into cheap billboard impostors for Unity 6 and URP. It photographs a prefab from several angles, then creates a **new prefab variant** with the impostor as its last LOD. The source prefab is never changed.

Made by Divij Shetty. A step-by-step guide with pictures is in [Documentation~/Impostor Baker Guide.pdf](Documentation~/Impostor%20Baker%20Guide.pdf).

## Install

Open **Window > Package Manager**, then click **+** and choose *Install package from git URL*. Paste this link:

```text
https://github.com/DivijShetty/impostor-baker.git
```

This needs [Git](https://git-scm.com) on your computer. Without it, download the repository as a ZIP, unzip it, then choose *Install package from disk* and pick `package.json`.

## Use

1. Open **Tools > Impostor Baker** and drag prefabs in. Or right-click prefabs in the Project window and choose **Bake Impostor** to bake with your last settings.
2. Pick what it is (**Tree**, **Bush**, **Prop**, **Aerial**) and where it runs (**Mobile**, **Balanced**, **High**).
3. Click **Bake**, then **Replace in open scenes** to swap the placed copies. Undo works, and the scene is not saved for you.

Results go to `Assets/Impostors` as `<name>_Impostor`. Baking again updates the same files.

| Preset | Makes | Shape |
| --- | --- | --- |
| Tree, Prop | A billboard that turns to the camera, with 8, 16 or 32 angles | One flat outline, at most 6 triangles |
| Bush | 2 or 3 fixed crossing planes | At most 6 triangles per picture, 4 or 6 pictures |
| Aerial | A hemi-octahedral impostor: 49, 81 or 169 pictures from the horizon to straight above, blending the closest three | One flat outline, at most 6 triangles |

Use **Aerial** only for things players see from above, such as from hills or flying cameras. It reads 9 textures per pixel (6 with **Parallax** off), against 2 for **Tree** on Mobile and 4 on Balanced and High, and its pictures are smaller, so it needs a larger atlas to look as sharp.

**Advanced** has every setting, including a simple 1-angle billboard. **Transition Height** sets when the impostor takes over, as a fraction of the screen height.

After each bake, **Match Source** compares the impostor with the real object at the switch distance and adjusts its cutoff and tint until leaf cover and colour match. The window shows the result. If you tune the material by hand, turn it off or baking again will replace your values.

**Fade Range** sets how long the mesh dissolves into the impostor as the camera moves away. Both are drawn during the fade, so a shorter one is cheaper.

Terrain trees: use the baked prefab as the terrain's tree prefab. Its LOD Group must be on the prefab root.

From a script:

```csharp
using ImpostorBaker;

var settings = ImpostorBakeSettings.For(ImpostorPreset.Tree, ImpostorQuality.Mobile);
var result = Baker.Bake(prefab, settings);
ImpostorScene.Replace(prefab, result.prefab); // optional
```

## Limits

- URP only. Static meshes only: skinned meshes, particles and SpeedTree `BillboardRenderer`s are skipped with a warning.
- The bake reads the colour texture, tint, normal map and alpha cutoff from each material. Vertex colours and effects made inside a custom shader are not captured. If a custom shader is not recognised, add its texture property names under **Advanced**.
- Impostors use the main light, ambient light and fog. They do not receive shadows, reflections or additional lights.
- Tree, Bush and Prop pictures are taken from the side. Trees hold up to about 25 degrees above, such as from a gentle hill, then start to break apart. Use Aerial for higher views. No type has pictures from below.
- The object must stay upright.
- The dissolve needs a source shader that supports LOD cross-fade, such as URP Lit. Other shaders switch at once.
- Match Source uses one neutral daylight setup. Unusual lighting in your scene can still show a small difference.
- One LOD Group per prefab is supported.
- Crossed planes show a leaning trunk twice from diagonal angles. Use a billboard for those.
- Transparent pixels cost GPU time on mobile. Profile on a device before using impostors everywhere.

## Tested

- Unity 6000.4, 6000.6 and 6000.7 Editors on Windows: automated tests.
- Unity 6000.6: Forward, Forward+, Deferred, GPU Resident Drawer, shadows, terrain trees and a Windows player.
- Android: an IL2CPP ARM64 build with Vulkan and OpenGL ES 3 completes. **It has not been run on a phone.**

## Licence

[MIT](LICENSE.md)
