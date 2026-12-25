using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ImpostorBaker
{
    /// <summary>Bakes a static prefab into an impostor. Never changes the source prefab.</summary>
    public static class Baker
    {
        public const string ShaderName = "Impostor Baker/Impostor";
        public const string ChildName = "Impostor";
        const string CaptureShaderName = "Hidden/Impostor Baker/Capture";

        static readonly string[] ColourNames = { "_BaseMap", "_MainTex", "_BaseColorMap", "_ColorMap", "_BaseMapTexture", "_Albedo", "_AlbedoMap", "_BaseTexture", "_BaseColorTexture", "_Diffuse" };
        static readonly string[] NormalNames = { "_BumpMap", "_NormalMap", "_Normal", "_NormalTexture", "_BaseNormalMap" };
        static readonly string[] TintNames = { "_BaseColor", "_Color", "_Tint" };
        static readonly string[] CutoffNames = { "_Cutoff", "_AlphaCutoff", "_AlphaClipThreshold", "_AlphaClip_Threshold", "_AlphaCutoffValue" };

        struct Part { public Mesh mesh; public Matrix4x4 matrix; public Material[] materials; }

        internal struct Frame
        {
            public Vector3 centre;
            public float halfWidth, halfHeight;
            public float footprint; // widest reach from the vertical axis
        }

        /// <summary>True when the active render pipeline is URP.</summary>
        public static bool UsesUrp => GraphicsSettings.currentRenderPipeline != null && GraphicsSettings.currentRenderPipeline.GetType().Name == "UniversalRenderPipelineAsset";

        /// <summary>Where the impostor prefab for this source is, or will be, saved.</summary>
        public static string PrefabPath(GameObject source, ImpostorBakeSettings settings) => $"{settings.outputFolder.TrimEnd('/')}/{source.name}_Impostor.prefab";

        public static ImpostorBakeResult Bake(GameObject source, ImpostorBakeSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            settings.Validate();
            if (source == null || !PrefabUtility.IsPartOfPrefabAsset(source) || source.transform.parent != null)
                throw new ArgumentException("Choose a prefab or model from the Project window.");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                throw new InvalidOperationException("Baking needs a graphics device. Do not use -nographics.");
            if (!UsesUrp) throw new InvalidOperationException("This project does not use the Universal Render Pipeline. Assign a URP asset in Project Settings > Graphics first.");
            var shader = Shader.Find(ShaderName);
            var captureShader = Shader.Find(CaptureShaderName);
            if (shader == null || captureShader == null)
                throw new InvalidOperationException("The impostor shaders are missing. Reimport the package.");
            if (source.GetComponentsInChildren<MeshRenderer>(true).Any(r => r.sharedMaterials.Any(m => m != null && m.shader == shader)))
                throw new ArgumentException($"'{source.name}' already contains an impostor. Bake the original prefab instead.");

            string basePath = $"{settings.outputFolder.TrimEnd('/')}/{source.name}_Impostor";
            string prefabPath = PrefabPath(source, settings);
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (existing != null && PrefabUtility.GetCorrespondingObjectFromSource(existing) != source)
                throw new InvalidOperationException($"'{prefabPath}' belongs to a different prefab. Use another output folder.");
            if (existing == null)
                foreach (var suffix in new[] { "_Colour.png", "_Normal.png", ".mat", ".asset" })
                    if (File.Exists(basePath + suffix))
                        throw new InvalidOperationException($"'{basePath + suffix}' exists, but its impostor prefab does not. Move it or use another output folder.");

            var result = new ImpostorBakeResult { source = source };
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
            try
            {
                instance.hideFlags = HideFlags.DontSave;
                CheckLods(instance.GetComponentsInChildren<LODGroup>(true));
                var parts = CollectParts(instance, result.warnings);
                bool octahedral = settings.type == ImpostorType.Octahedral;
                var frame = Measure(parts, octahedral);
                int count = settings.FrameCount;
                result.grid = octahedral ? new Vector2Int(settings.gridSide, settings.gridSide) : ChooseGrid(count, frame.halfWidth / frame.halfHeight);
                int cellW = settings.atlasSize / result.grid.x, cellH = settings.atlasSize / result.grid.y;
                if (cellW <= settings.padding * 4 || cellH <= settings.padding * 4)
                    throw new ArgumentException("The pictures are too small. Use a larger atlas, fewer angles or less padding.");
                frame.halfWidth *= cellW / (float)(cellW - 2 * settings.padding);
                frame.halfHeight *= cellH / (float)(cellH - 2 * settings.padding);

                Capture(parts, frame, settings, result, captureShader, cellW, cellH, out var colour, out var normal);
                if (result.fill <= 0) throw new InvalidOperationException("Nothing was visible in the bake. Check the prefab's materials and alpha cutoff.");
                var mesh = BuildMesh(frame, settings, result.grid, colour, out float drawn);
                result.fill = Mathf.Min(1, result.fill / drawn);
                if (result.fill < 0.2f) result.warnings.Add($"Only {result.fill:P0} of the drawn area is solid. The rest still costs GPU time on mobile, so keep it small on screen.");

                CreateFolder(settings.outputFolder);
                result.colour = SaveTexture(basePath + "_Colour.png", colour, true, settings);
                result.normal = SaveTexture(basePath + "_Normal.png", normal, false, settings);
                result.mesh = SaveMesh(basePath + ".asset", mesh);
                result.material = SaveMaterial(basePath + ".mat", shader, settings, result, frame);
                AddImpostorLod(instance, settings, result);
                instance.hideFlags = HideFlags.None;
                result.prefab = PrefabUtility.SaveAsPrefabAsset(instance, prefabPath, out bool saved);
                if (!saved) throw new IOException($"Unity could not save '{prefabPath}'.");
                if (settings.matchSource) SourceMatch.Apply(settings, result);
            }
            finally { Object.DestroyImmediate(instance); }
            return result;
        }

        // ---------------------------------------------------------------- source

        static void CheckLods(LODGroup[] groups)
        {
            if (groups.Length > 1)
                throw new InvalidOperationException("The prefab has more than one LOD Group. Only one is supported.");
            if (groups.Any(g => UsedLods(g).Count >= 8))
                throw new InvalidOperationException("The prefab already uses all 8 LODs. Remove one first.");
        }

        /// <summary>LODs that hold at least one renderer. Unity's default LOD Group comes with empty ones, which would hide the object.</summary>
        static List<LOD> UsedLods(LODGroup group) => group.GetLODs().Where(l => l.renderers != null && l.renderers.Any(r => r != null)).ToList();

        static List<Part> CollectParts(GameObject root, List<string> warnings)
        {
            var group = root.GetComponentInChildren<LODGroup>(true);

            var all = root.GetComponentsInChildren<Renderer>(false).Where(r => r.enabled).ToList();
            IEnumerable<Renderer> renderers = all;
            var lods = group != null ? UsedLods(group) : new List<LOD>();
            if (lods.Count > 0)
            {
                var grouped = new HashSet<Renderer>(lods.SelectMany(l => l.renderers).Where(r => r != null));
                var first = new HashSet<Renderer>(lods[0].renderers.Where(r => r != null));
                renderers = all.Where(r => first.Contains(r) || !grouped.Contains(r));
                if (all.Any(r => !grouped.Contains(r)))
                    warnings.Add("Some renderers are outside the LOD Group. They are in the picture, but will also keep drawing at a distance.");
            }

            var toRoot = root.transform.worldToLocalMatrix;
            var parts = new List<Part>();
            foreach (var renderer in renderers)
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (renderer is MeshRenderer && filter != null && filter.sharedMesh != null)
                    parts.Add(new Part { mesh = filter.sharedMesh, matrix = toRoot * renderer.transform.localToWorldMatrix, materials = renderer.sharedMaterials });
                else
                    warnings.Add($"Skipped '{renderer.name}': {renderer.GetType().Name} is not a static mesh.");
            }
            if (parts.Count == 0) throw new InvalidOperationException("The prefab has no static meshes to bake.");
            return parts;
        }

        static Frame Measure(List<Part> parts, bool sphere)
        {
            var points = new List<Vector3>();
            foreach (var part in parts)
                using (var data = MeshUtility.AcquireReadOnlyMeshData(part.mesh)) // also works when Read/Write is off
                using (var vertices = new Unity.Collections.NativeArray<Vector3>(data[0].vertexCount, Unity.Collections.Allocator.Temp))
                {
                    data[0].GetVertices(vertices);
                    foreach (var v in vertices) points.Add(part.matrix.MultiplyPoint3x4(v));
                }
            if (points.Count == 0) throw new InvalidOperationException("The prefab's meshes are empty.");

            Vector3 min = points[0], max = points[0];
            foreach (var p in points) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
            var centre = (min + max) * 0.5f;
            float radius = 0;
            foreach (var p in points) radius = Mathf.Max(radius, new Vector2(p.x - centre.x, p.z - centre.z).magnitude);
            float height = (max.y - min.y) * 0.5f, footprint = radius;
            if (sphere) // the camera can be anywhere above, so every picture must fit the whole object
            {
                foreach (var p in points) radius = Mathf.Max(radius, (p - centre).magnitude);
                height = radius;
            }
            if (Mathf.Max(radius, height) < 1e-5f) throw new InvalidOperationException("The prefab has no size.");
            float smallest = Mathf.Max(radius, height) * 0.001f;
            return new Frame { centre = centre, halfWidth = Mathf.Max(radius, smallest), halfHeight = Mathf.Max(height, smallest), footprint = footprint };
        }

        /// <summary>Picks the columns and rows whose cells are closest to the object's shape.</summary>
        internal static Vector2Int ChooseGrid(int count, float aspect)
        {
            var best = new Vector2Int(count, 1);
            float bestError = float.MaxValue;
            for (int columns = 1; columns <= count; columns++)
            {
                int rows = (count + columns - 1) / columns;
                float waste = columns * rows / (float)count;
                float error = Mathf.Abs(Mathf.Log(rows / (float)columns / aspect)) + Mathf.Log(waste);
                if (error < bestError - 1e-4f) { bestError = error; best = new Vector2Int(columns, rows); }
            }
            return best;
        }

        // --------------------------------------------------------------- capture

        /// <summary>Direction from the object towards the camera for one picture.</summary>
        internal static Vector3 Direction(int index, int count)
        {
            float a = index * 2 * Mathf.PI / count;
            return new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a));
        }

        /// <summary>Direction towards the camera for one cell of a hemi-octahedral grid. The edges are the horizon and the middle is straight up.</summary>
        internal static Vector3 HemiDirection(int column, int row, int side)
        {
            float a = column / (side - 1f) * 2 - 1, b = row / (side - 1f) * 2 - 1;
            float x = (a + b) * 0.5f, z = (a - b) * 0.5f;
            return new Vector3(x, 1 - Mathf.Abs(x) - Mathf.Abs(z), z).normalized;
        }

        /// <summary>The picture's right and up for a direction. Must match the shader.</summary>
        internal static void Basis(Vector3 dir, out Vector3 right, out Vector3 up)
        {
            float length = new Vector2(dir.x, dir.z).magnitude;
            right = length > 1e-4f ? new Vector3(-dir.z / length, 0, dir.x / length) : Vector3.left;
            up = Vector3.Cross(-dir, right);
        }

        /// <summary>Octahedral impostors, and billboards that show one picture at a time, can shift leaves by their depth.</summary>
        static bool StoresDepth(ImpostorBakeSettings s) =>
            s.type == ImpostorType.Octahedral || (s.type == ImpostorType.MultiAngleBillboard && s.parallax && !s.blendAngles && s.angles > 1);

        static void Capture(List<Part> parts, Frame frame, ImpostorBakeSettings s, ImpostorBakeResult result, Shader captureShader,
            int cellW, int cellH, out Color32[] colour, out Color32[] normal)
        {
            int size = s.atlasSize, count = s.FrameCount;
            bool octahedral = s.type == ImpostorType.Octahedral, depth = StoresDepth(s);
            colour = new Color32[size * size];
            normal = new Color32[size * size];
            for (int i = 0; i < normal.Length; i++) normal[i] = new Color32(128, 128, 255, depth ? (byte)128 : (byte)255);

            var materials = new Dictionary<Material, Material>();
            var fallback = new Material(captureShader) { hideFlags = HideFlags.HideAndDontSave };
            var descriptor = new RenderTextureDescriptor(cellW, cellH, RenderTextureFormat.ARGBHalf, 24) { sRGB = false, msaaSamples = 8 };
            descriptor.msaaSamples = Mathf.Max(1, SystemInfo.GetRenderTextureSupportedMSAASampleCount(descriptor));
            var target = RenderTexture.GetTemporary(descriptor);
            var read = new Texture2D(cellW, cellH, TextureFormat.RGBAFloat, false, true);
            var previous = RenderTexture.active;
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            long solid = 0;
            var meshes = parts.Select(p => p.mesh).Distinct().ToDictionary(m => m, FullDetail);
            foreach (var part in parts.Where(p => meshes[p.mesh] != p.mesh && p.materials.Any(m => m != null && m.renderQueue >= (int)RenderQueue.AlphaTest)).GroupBy(p => p.mesh).Select(g => g.First()))
                result.warnings.Add($"'{part.mesh.name}' uses Unity's Mesh LODs, which can delete whole leaf cards. If the real object goes bare before the switch, turn off Generate Mesh LODs on the model.");
            try
            {
                foreach (var m in parts.SelectMany(p => p.materials).Where(m => m != null).Distinct())
                    materials[m] = CreateCaptureMaterial(m, captureShader, s, result.warnings);
                if (parts.Any(p => p.materials.Length == 0 || p.materials.Any(m => m == null)))
                    result.warnings.Add("A material is missing. That part was baked plain white.");

                for (int f = 0; f < count; f++)
                {
                    var c = Render(0, f);
                    var n = Render(1, f);
                    var heights = depth ? Render(2, f) : null;
                    solid += c.LongCount(p => p.a >= s.alphaCutoff);
                    for (int i = 0; i < c.Length; i++)
                    {
                        c[i] = Unpremultiply(c[i]);
                        if (linear) { float a = c[i].a; c[i] = c[i].gamma; c[i].a = a; }
                        float solidness = n[i].a;
                        n[i] = Unpremultiply(n[i]);
                        n[i].a = solidness;
                    }
                    Dilate(c, cellW, cellH);
                    Dilate(n, cellW, cellH);
                    if (depth)
                    {
                        for (int i = 0; i < heights.Length; i++) heights[i] = Unpremultiply(heights[i]);
                        Dilate(heights, cellW, cellH);
                    }
                    int x = f % result.grid.x * cellW, y = f / result.grid.x * cellH;
                    for (int row = 0; row < cellH; row++)
                    {
                        for (int col = 0; col < cellW; col++)
                        {
                            int from = row * cellW + col;
                            colour[(y + row) * size + x + col] = c[from];
                            var p = n[from];
                            p.a = depth ? heights[from].r : 1;
                            normal[(y + row) * size + x + col] = p;
                        }
                    }
                }
                result.fill = solid / (float)((long)cellW * cellH * count);
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(read);
                Object.DestroyImmediate(fallback);
                foreach (var m in materials.Values) Object.DestroyImmediate(m);
                foreach (var pair in meshes) if (pair.Value != pair.Key) Object.DestroyImmediate(pair.Value);
            }

            Color[] Render(int pass, int index)
            {
                var dir = octahedral ? HemiDirection(index % s.gridSide, index / s.gridSide, s.gridSide) : Direction(index, count);
                Basis(dir, out _, out var up);
                float distance = frame.halfWidth + 1;
                var cameraToRoot = Matrix4x4.TRS(frame.centre + dir * distance, Quaternion.LookRotation(-dir, up), Vector3.one);
                var view = Matrix4x4.Scale(new Vector3(1, 1, -1)) * cameraToRoot.inverse;
                var projection = Matrix4x4.Ortho(-frame.halfWidth, frame.halfWidth, -frame.halfHeight, frame.halfHeight, 0.5f, distance + frame.halfWidth + 0.5f);
                using (var cmd = new CommandBuffer { name = "Impostor capture" })
                {
                    cmd.SetRenderTarget(target);
                    cmd.ClearRenderTarget(true, true, Color.clear);
                    cmd.SetGlobalMatrix("_CaptureVP", GL.GetGPUProjectionMatrix(projection, true) * view);
                    cmd.SetGlobalVector("_CaptureViewDir", dir);
                    cmd.SetGlobalVector("_CaptureCentre", new Vector4(frame.centre.x, frame.centre.y, frame.centre.z, 1 / frame.halfWidth));
                    foreach (var part in parts)
                    {
                        cmd.SetGlobalMatrix("_CaptureM", part.matrix);
                        cmd.SetGlobalMatrix("_CaptureIM", part.matrix.inverse);
                        for (int sub = 0; sub < part.mesh.subMeshCount; sub++)
                        {
                            var m = sub < part.materials.Length ? part.materials[sub] : null;
                            cmd.DrawMesh(meshes[part.mesh], Matrix4x4.identity, m != null ? materials[m] : fallback, sub, pass);
                        }
                    }
                    Graphics.ExecuteCommandBuffer(cmd);
                }
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, cellW, cellH), 0, 0, false);
                return read.GetPixels();
            }
        }

        static Color Unpremultiply(Color c) =>
            c.a > 1e-4f ? new Color(c.r / c.a, c.g / c.a, c.b / c.a, c.a) : new Color(0, 0, 0, 0);

        /// <summary>Spreads colour into the empty area, so filtering and mipmaps do not create dark outlines. Alpha is unchanged.</summary>
        internal static void Dilate(Color[] pixels, int width, int height)
        {
            var done = new bool[pixels.Length];
            var queue = new Queue<int>();
            for (int i = 0; i < pixels.Length; i++) if (pixels[i].a > 1e-4f) { done[i] = true; queue.Enqueue(i); }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue(), x = i % width;
                if (x > 0) Spread(i, i - 1);
                if (x < width - 1) Spread(i, i + 1);
                if (i >= width) Spread(i, i - width);
                if (i < pixels.Length - width) Spread(i, i + width);
            }
            void Spread(int from, int to)
            {
                if (done[to]) return;
                done[to] = true;
                pixels[to] = new Color(pixels[from].r, pixels[from].g, pixels[from].b, pixels[to].a);
                queue.Enqueue(to);
            }
        }

        /// <summary>A mesh with Unity's Mesh LODs draws every level at once in a command buffer. This returns a copy with only full detail.</summary>
        static Mesh FullDetail(Mesh source)
        {
#if UNITY_6000_2_OR_NEWER
            if (source.lodCount <= 1) return source;
            using var data = MeshUtility.AcquireReadOnlyMeshData(source); // also works when Read/Write is off
            var from = data[0];
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            using (var positions = new Unity.Collections.NativeArray<Vector3>(from.vertexCount, Unity.Collections.Allocator.Temp)) { from.GetVertices(positions); mesh.SetVertices(positions); }
            if (from.HasVertexAttribute(VertexAttribute.Normal))
                using (var normals = new Unity.Collections.NativeArray<Vector3>(from.vertexCount, Unity.Collections.Allocator.Temp)) { from.GetNormals(normals); mesh.SetNormals(normals); }
            if (from.HasVertexAttribute(VertexAttribute.Tangent))
                using (var tangents = new Unity.Collections.NativeArray<Vector4>(from.vertexCount, Unity.Collections.Allocator.Temp)) { from.GetTangents(tangents); mesh.SetTangents(tangents); }
            if (from.HasVertexAttribute(VertexAttribute.TexCoord0))
                using (var uvs = new Unity.Collections.NativeArray<Vector2>(from.vertexCount, Unity.Collections.Allocator.Temp)) { from.GetUVs(0, uvs); mesh.SetUVs(0, uvs); }
            mesh.subMeshCount = source.subMeshCount;
            for (int sub = 0; sub < source.subMeshCount; sub++)
            {
                int start = (int)source.GetIndexStart(sub, 0), offset = (int)source.GetBaseVertex(sub);
                var indices = new int[source.GetIndexCount(sub, 0)];
                if (from.indexFormat == IndexFormat.UInt16) { var all = from.GetIndexData<ushort>(); for (int i = 0; i < indices.Length; i++) indices[i] = all[start + i] + offset; }
                else { var all = from.GetIndexData<uint>(); for (int i = 0; i < indices.Length; i++) indices[i] = (int)all[start + i] + offset; }
                mesh.SetIndices(indices, source.GetTopology(sub), sub, false);
            }
            return mesh;
#else
            return source;
#endif
        }

        static Material CreateCaptureMaterial(Material source, Shader shader, ImpostorBakeSettings s, List<string> warnings)
        {
            var m = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            string colour = FindTexture(source, s.colourProperties.Concat(ColourNames), ShaderPropertyFlags.MainTexture);
            string normal = FindTexture(source, s.normalProperties.Concat(NormalNames), ShaderPropertyFlags.Normal);
            string tint = TintNames.FirstOrDefault(n => HasType(source, n, ShaderPropertyType.Color));
            if (colour != null)
            {
                m.SetTexture("_Albedo", source.GetTexture(colour));
                var tiling = source.GetTextureScale(colour);
                var offset = source.GetTextureOffset(colour);
                m.SetVector("_TilingOffset", new Vector4(tiling.x, tiling.y, offset.x, offset.y));
            }
            else if (source.GetTexturePropertyNames().Any(n => source.GetTexture(n) != null))
                warnings.Add($"No colour texture was recognised on '{source.name}' ({source.shader.name}). Add its property name under Custom shaders.");
            else if (tint == null)
                warnings.Add($"No colour was recognised on '{source.name}' ({source.shader.name}). It was baked white.");

            if (normal != null) m.SetTexture("_Normal", source.GetTexture(normal));
            if (HasType(source, "_BumpScale", ShaderPropertyType.Float, ShaderPropertyType.Range)) m.SetFloat("_NormalScale", source.GetFloat("_BumpScale"));
            if (tint != null) m.SetColor("_Tint", source.GetColor(tint));

            bool clips = source.renderQueue >= (int)RenderQueue.AlphaTest || source.IsKeywordEnabled("_ALPHATEST_ON")
                || source.GetTag("RenderType", false) == "TransparentCutout";
            if (clips)
            {
                string cutoff = CutoffNames.FirstOrDefault(n => HasType(source, n, ShaderPropertyType.Float, ShaderPropertyType.Range));
                float clip = Mathf.Clamp(cutoff != null ? source.GetFloat(cutoff) : 0.5f, 0.01f, 0.99f);
                m.SetFloat("_Clip", clip);
                if (colour != null && AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(source.GetTexture(colour))) is TextureImporter importer
                    && importer.mipmapEnabled && !importer.mipMapsPreserveCoverage)
                    warnings.Add($"Thin parts of '{source.GetTexture(colour).name}' can vanish from the real object at a distance. To keep them, turn on Preserve Coverage in the texture's import settings, with Alpha Cutoff at {clip:0.##}.");
            }
            return m;
        }

        static bool HasType(Material m, string name, params ShaderPropertyType[] types)
        {
            int i = m.shader.FindPropertyIndex(name);
            return i >= 0 && types.Contains(m.shader.GetPropertyType(i));
        }

        static string FindTexture(Material m, IEnumerable<string> names, ShaderPropertyFlags flag)
        {
            bool Usable(string n) => HasType(m, n, ShaderPropertyType.Texture) && m.GetTexture(n) is Texture t && t.dimension == TextureDimension.Tex2D;
            var named = names.FirstOrDefault(n => !string.IsNullOrEmpty(n) && Usable(n));
            if (named != null) return named;
            return m.GetTexturePropertyNames().FirstOrDefault(n => Usable(n) && (m.shader.GetPropertyFlags(m.shader.FindPropertyIndex(n)) & flag) != 0);
        }

        // ---------------------------------------------------------------- output

        static Mesh BuildMesh(Frame f, ImpostorBakeSettings s, Vector2Int grid, Color32[] atlas, out float drawn)
        {
            drawn = 0;
            var cell = CellSize(s.atlasSize, grid);
            bool octahedral = s.type == ImpostorType.Octahedral;
            bool billboard = octahedral || s.type == ImpostorType.MultiAngleBillboard; // one quad that the shader turns
            int quads = billboard ? 1 : s.FrameCount;
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var centres = new List<Vector3>();
            var triangles = new List<int>();
            for (int q = 0; q < quads; q++)
            {
                var dir = Direction(q, quads);
                // The billboard is authored along +X. The shader turns it.
                var right = billboard ? Vector3.right : new Vector3(-dir.z, 0, dir.x);
                int first = vertices.Count;
                var outline = s.tightMesh
                    ? TightMesh.Outline(atlas, s.atlasSize, grid, billboard ? Enumerable.Range(0, s.FrameCount) : new[] { q }, Mathf.Max(2, s.padding), 8, octahedral ? Circle(f.footprint / f.halfWidth * 0.52f) : null)
                    : TightMesh.FullQuad;
                drawn += TightMesh.Area(outline) / quads;
                foreach (var uv in outline)
                {
                    vertices.Add(f.centre + right * ((uv.x * 2 - 1) * f.halfWidth) + Vector3.up * ((uv.y * 2 - 1) * f.halfHeight));
                    normals.Add(dir);
                    centres.Add(f.centre);
                    uvs.Add(billboard ? uv : new Vector2((q % grid.x + uv.x) * cell.x, (q / grid.x + uv.y) * cell.y));
                }
                for (int i = 1; i < outline.Count - 1; i++) triangles.AddRange(new[] { first, first + i + 1, first + i });
            }
            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetUVs(1, centres);
            mesh.SetTriangles(triangles, 0);
            mesh.bounds = new Bounds(f.centre, new Vector3(f.halfWidth, f.halfHeight, f.halfWidth) * 2); // covers every way the shader can turn it
            return mesh;
        }

        // Pictures are whole pixels, so they do not always fill the atlas exactly.
        static Vector2 CellSize(int atlas, Vector2Int grid) => new Vector2(atlas / grid.x / (float)atlas, atlas / grid.y / (float)atlas);

        // Seen from above, an object can be turned any way round, so the outline must hold its full circle.
        static IEnumerable<Vector2> Circle(float radius) => Enumerable.Range(0, 16)
            .Select(i => new Vector2(0.5f + Mathf.Cos(i * Mathf.PI / 8) * radius, 0.5f + Mathf.Sin(i * Mathf.PI / 8) * radius));

        static Texture2D SaveTexture(string path, Color32[] pixels, bool isColour, ImpostorBakeSettings s)
        {
            var texture = new Texture2D(s.atlasSize, s.atlasSize, TextureFormat.RGBA32, false, true);
            try
            {
                texture.SetPixels32(pixels);
                File.WriteAllBytes(path, texture.EncodeToPNG());
            }
            finally { Object.DestroyImmediate(texture); }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = isColour;
            importer.alphaSource = isColour || StoresDepth(s) ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
            importer.alphaIsTransparency = false;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.mipmapEnabled = true;
            importer.mipMapsPreserveCoverage = isColour;
            importer.alphaTestReferenceValue = s.alphaCutoff;
            importer.maxTextureSize = s.atlasSize;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        static Mesh SaveMesh(string path, Mesh mesh)
        {
            mesh.name = Path.GetFileNameWithoutExtension(path);
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing == null) { AssetDatabase.CreateAsset(mesh, path); return mesh; }
            EditorUtility.CopySerialized(mesh, existing); // keeps references from other assets
            Object.DestroyImmediate(mesh);
            AssetDatabase.SaveAssetIfDirty(existing);
            return existing;
        }

        static Material SaveMaterial(string path, Shader shader, ImpostorBakeSettings s, ImpostorBakeResult result, Frame frame)
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            bool isNew = m == null;
            if (isNew) m = new Material(shader) { enableInstancing = true };
            bool billboard = s.type == ImpostorType.MultiAngleBillboard, blend = billboard && s.blendAngles && s.angles > 1;
            m.SetTexture("_BaseMap", result.colour);
            m.SetTexture("_NormalMapOS", result.normal);
            m.SetFloat("_Cutoff", s.alphaCutoff);
            m.SetVector("_Grid", new Vector4(result.grid.x, result.grid.y, s.FrameCount, frame.halfWidth));
            var cell = (Vector4)CellSize(s.atlasSize, result.grid);
            cell.z = frame.halfHeight;
            m.SetVector("_Cell", cell);
            m.SetFloat("_Billboard", billboard ? 1 : 0);
            m.SetFloat("_Blend", blend ? 1 : 0);
            bool octahedral = s.type == ImpostorType.Octahedral, parallax = s.parallax && StoresDepth(s);
            m.SetFloat("_Octahedral", octahedral ? 1 : 0);
            m.SetFloat("_Parallax", parallax ? 1 : 0);
            m.SetFloat("_MipBias", -s.sharpness);
            m.SetColor("_BaseColor", Color.white);
            CoreKeyword(m, "_IMPOSTOR_BILLBOARD", billboard);
            CoreKeyword(m, "_IMPOSTOR_OCTAHEDRAL", octahedral);
            CoreKeyword(m, "_IMPOSTOR_PARALLAX", parallax);
            CoreKeyword(m, "_IMPOSTOR_BLEND", blend);
            if (isNew) AssetDatabase.CreateAsset(m, path);
            else { EditorUtility.SetDirty(m); AssetDatabase.SaveAssetIfDirty(m); }
            return m;
        }

        static void CoreKeyword(Material m, string keyword, bool on)
        {
            if (on) m.EnableKeyword(keyword); else m.DisableKeyword(keyword);
        }

        static void AddImpostorLod(GameObject root, ImpostorBakeSettings s, ImpostorBakeResult result)
        {
            var child = new GameObject(ChildName) { layer = root.layer };
            child.transform.SetParent(root.transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = result.mesh;
            var renderer = child.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = result.material;
            renderer.shadowCastingMode = s.castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            renderer.receiveShadows = false;

            var group = root.GetComponentInChildren<LODGroup>(true);
            if (group != null) child.transform.SetParent(group.transform, true); // imported models often keep it on a child
            var impostor = new Renderer[] { renderer };
            var lods = group != null ? UsedLods(group) : new List<LOD>();
            if (lods.Count == 0)
            {
                if (group == null) group = root.AddComponent<LODGroup>();
                var sources = root.GetComponentsInChildren<Renderer>(true).Where(r => r != renderer).ToArray();
                group.SetLODs(new[] { new LOD(s.transitionHeight, sources), new LOD(s.cullHeight, impostor) });
                group.RecalculateBounds();
            }
            else
            {
                var heights = AppendHeights(lods.Select(l => l.screenRelativeTransitionHeight).ToArray(), s.transitionHeight, s.cullHeight);
                lods.Add(new LOD(0, impostor));
                for (int i = 0; i < lods.Count; i++)
                {
                    var lod = lods[i];
                    lod.screenRelativeTransitionHeight = heights[i];
                    lods[i] = lod;
                }
                if (heights[lods.Count - 2] < s.transitionHeight - 1e-4f)
                    result.warnings.Add($"The impostor starts at {heights[lods.Count - 2]:P1} instead of {s.transitionHeight:P1}, to keep every existing LOD in use.");
                float before = group.size;
                group.SetLODs(lods.ToArray());
                group.RecalculateBounds();
                if (group.enabled && before > group.size * 0.67f && before < group.size * 1.5f) group.size = before; // keep a size that was set on purpose
                else if (group.enabled) result.warnings.Add($"The LOD Group's size was {before:0.##} but the object's is {group.size:0.##}, so it was corrected. Its LODs now switch at the right distance.");
            }
            group.enabled = true;
            if (s.crossFade) CrossFade(group, s.fadeRange);
        }

        static void CrossFade(LODGroup group, float range)
        {
            bool timed = group.fadeMode == LODFadeMode.CrossFade && group.animateCrossFading;
            group.fadeMode = LODFadeMode.CrossFade;
            group.animateCrossFading = range <= 0; // terrain trees ignore the timed fade and swap at once
            if (range <= 0) return;
            var lods = group.GetLODs();
            int last = lods.Length - 2; // the level just before the impostor
            for (int i = timed ? 0 : last; i <= last; i++)
                lods[i].fadeTransitionWidth = FadeWidth(i > 0 ? lods[i - 1].screenRelativeTransitionHeight : 1, lods[i].screenRelativeTransitionHeight, range);
            group.SetLODs(lods);
        }

        /// <summary>The fade as Unity stores it: a fraction of the level's own range, measured in screen height.</summary>
        internal static float FadeWidth(float from, float to, float range) => Mathf.Clamp01(to * range / Mathf.Max(from - to, 1e-4f));

        /// <summary>Adds one LOD height. The old last LOD now ends where the impostor starts.</summary>
        internal static float[] AppendHeights(float[] existing, float transition, float cull)
        {
            var heights = existing.Append(0f).ToArray();
            int last = existing.Length - 1;
            if (last > 0) transition = Mathf.Min(transition, existing[last - 1] * 0.8f);
            heights[last] = transition;
            heights[last + 1] = Mathf.Min(cull, transition * 0.5f);
            return heights;
        }

        static void CreateFolder(string folder)
        {
            string path = "Assets";
            foreach (var name in folder.Split('/').Skip(1).Where(n => n.Length > 0))
            {
                if (!AssetDatabase.IsValidFolder(path + "/" + name)) AssetDatabase.CreateFolder(path, name);
                path += "/" + name;
            }
        }
    }
}
