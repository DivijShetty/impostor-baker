using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImpostorBaker
{
    /// <summary>Tunes an impostor's alpha cutoff and tint until it covers as many pixels, in the same colour, as the real object at the switch distance.</summary>
    static class SourceMatch
    {
        const float ViewHeight = 1080, HalfFov = 30; // matches a 60 degree camera on a 1080p screen
        const float MinCutoff = 0.3f, MaxCutoff = 0.6f, MinTint = 0.7f, MaxTint = 1.4f;
        static readonly Color Background = new Color(1, 0, 1, 1);

        struct Look
        {
            public float pixels;
            public Vector3 light;
            public Vector3 Average => light / Mathf.Max(pixels, 1);
        }

        public static void Apply(ImpostorBakeSettings settings, ImpostorBakeResult result)
        {
            bool async = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false; // a placeholder shader would be measured otherwise
            var preview = new PreviewRenderUtility();
            var instance = Object.Instantiate(result.prefab);
            try
            {
                preview.AddSingleGO(instance);
                Tune(preview, instance, settings, result);
            }
            finally
            {
                Object.DestroyImmediate(instance);
                preview.Cleanup();
                ShaderUtil.allowAsyncCompilation = async;
            }
        }

        static void Tune(PreviewRenderUtility preview, GameObject instance, ImpostorBakeSettings settings, ImpostorBakeResult result)
        {
            var group = instance.GetComponentInChildren<LODGroup>();
            var lods = group.GetLODs();
            var impostor = lods[lods.Length - 1].renderers;
            var real = lods[lods.Length - 2].renderers;
            float height = lods[lods.Length - 2].screenRelativeTransitionHeight;
            if (settings.crossFade) height *= 1 + settings.fadeRange * 0.5f; // the middle of the fade is where a difference shows most
            height = Mathf.Min(height / Mathf.Max(QualitySettings.lodBias, 0.01f), 1);

            var scale = group.transform.lossyScale;
            float size = group.size * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
            var centre = group.transform.TransformPoint(group.localReferencePoint);
            Object.DestroyImmediate(group);
            foreach (var r in instance.GetComponentsInChildren<Renderer>(true)) r.enabled = false;

            float tan = Mathf.Tan(HalfFov * Mathf.Deg2Rad), distance = size * 0.5f / tan / height;
            int pixels = Mathf.Clamp(Mathf.CeilToInt(height * ViewHeight * 1.4f), 48, 768);
            var camera = preview.camera;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Background;
            camera.fieldOfView = 2 * Mathf.Atan(tan * pixels / ViewHeight) * Mathf.Rad2Deg; // the middle of the full screen, at the same pixel size
            camera.nearClipPlane = distance * 0.01f;
            camera.farClipPlane = distance + size * 4;
            preview.ambientColor = new Color(0.45f, 0.45f, 0.45f);
            preview.lights[0].intensity = 1;
            preview.lights[0].transform.rotation = Quaternion.Euler(35, 30, 0);
            preview.lights[1].intensity = 0; // impostors only use the main light

            var target = new RenderTexture(pixels, pixels, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var read = new Texture2D(pixels, pixels, TextureFormat.RGBA32, false);
            var material = result.material;
            try
            {
                Measure(real); // the first render after a lighting change can miss the ambient light
                var want = Measure(real);
                if (want.pixels == 0) { result.warnings.Add("The real object drew nothing, so its colour and leaf cover could not be matched. Check that its materials and shaders work, then bake again."); return; }
                if (want.pixels < 40) { result.warnings.Add("The object is too small on screen at the switch to match its colour and leaf cover."); return; }

                material.SetColor("_BaseColor", Color.white);
                Measure(impostor);
                float low = MinCutoff, high = MaxCutoff, cutoff = settings.alphaCutoff;
                for (int i = 0; i < 6; i++)
                {
                    cutoff = (low + high) * 0.5f;
                    material.SetFloat("_Cutoff", cutoff);
                    if (Measure(impostor).pixels > want.pixels) low = cutoff; else high = cutoff;
                }

                var tint = Vector3.one;
                for (int i = 0; i < 2; i++)
                {
                    Vector3 have = Measure(impostor).Average, goal = want.Average;
                    for (int c = 0; c < 3; c++) tint[c] = Mathf.Clamp(tint[c] * (goal[c] + 0.001f) / (have[c] + 0.001f), MinTint, MaxTint);
                    material.SetColor("_BaseColor", new Color(tint.x, tint.y, tint.z).gamma);
                }

                var end = Measure(impostor);
                result.cover = end.pixels / want.pixels;
                result.brightness = Brightness(end) / Mathf.Max(Brightness(want), 1e-4f);
                if (result.cover < 0.8f || result.cover > 1.25f)
                    result.warnings.Add($"The impostor covers {result.cover:P0} of what the real object covers at the switch, so the change may be visible. Try a larger atlas, more angles or a lower Transition Height.");
                EditorUtility.SetDirty(material);
                AssetDatabase.SaveAssetIfDirty(material);
            }
            finally
            {
                camera.targetTexture = null;
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(read);
            }

            float Brightness(Look look) => Vector3.Dot(look.Average, new Vector3(0.2126f, 0.7152f, 0.0722f));

            Look Measure(Renderer[] shown)
            {
                foreach (var r in shown) if (r != null) r.enabled = true;
                var look = new Look();
                for (int view = 0; view < 4; view++)
                    foreach (float near in new[] { 0.8f, 1.25f })
                    {
                        // Uneven steps, so billboards are judged between their pictures too.
                        var turn = Quaternion.Euler(settings.type == ImpostorType.Octahedral ? 25 : 0, 10 + view * 95, 0);
                        camera.transform.SetPositionAndRotation(centre + turn * Vector3.back * distance * near, turn);
                        preview.BeginPreview(new Rect(0, 0, 16, 16), GUIStyle.none);
                        camera.targetTexture = target; // the preview's own texture is supersampled, which would pick sharper mips
                        preview.Render(true, false);
                        preview.EndPreview();
                        var previous = RenderTexture.active;
                        RenderTexture.active = target;
                        read.ReadPixels(new Rect(0, 0, pixels, pixels), 0, 0);
                        RenderTexture.active = previous;
                        foreach (var p in read.GetPixels32())
                        {
                            if (255 - p.r + p.g + (255 - p.b) < 20) continue;
                            look.pixels++;
                            look.light += new Vector3(Linear[p.r], Linear[p.g], Linear[p.b]);
                        }
                    }
                foreach (var r in shown) if (r != null) r.enabled = false;
                return look;
            }
        }

        static readonly float[] Linear = Enumerable.Range(0, 256).Select(i => Mathf.GammaToLinearSpace(i / 255f)).ToArray();
    }
}
