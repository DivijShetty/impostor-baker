using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ImpostorBaker.Tests
{
    public class BakerTests
    {
        const string Root = "Assets/ImpostorBakerTests";
        const int View = 256;
        static readonly Color Background = new Color(1, 0, 1, 1);

        [SetUp] public void SetUp() { Clean(); AssetDatabase.CreateFolder("Assets", "ImpostorBakerTests"); }
        [TearDown] public void Clean() => AssetDatabase.DeleteAsset(Root);

        static ImpostorBakeSettings Settings(ImpostorType type = ImpostorType.MultiAngleBillboard) => new ImpostorBakeSettings
        { type = type, angles = 4, planes = 2, atlasSize = 512, blendAngles = false, outputFolder = Root + "/Out", tightMesh = false, matchSource = false };

        static Material Lit(string name, Color colour)
        {
            var m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name };
            m.SetColor("_BaseColor", colour);
            m.SetFloat("_Smoothness", 0);
            m.SetFloat("_SpecularHighlights", 0);
            m.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
            AssetDatabase.CreateAsset(m, $"{Root}/{name}.mat");
            return m;
        }

        // Grey trunk, red block on +X, blue block on +Z, green block on top. Nothing is symmetric.
        static GameObject MakePrefab(string folder = Root)
        {
            var root = new GameObject("Thing");
            Block("Trunk", new Vector3(0, 1, 0), new Vector3(0.6f, 2, 0.6f), Color.grey);
            Block("Red", new Vector3(1, 0.5f, 0), new Vector3(0.6f, 0.6f, 0.6f), Color.red);
            Block("Blue", new Vector3(0, 1, 1), new Vector3(0.6f, 0.6f, 0.6f), Color.blue);
            Block("Green", new Vector3(0, 2.4f, 0), new Vector3(0.8f, 0.8f, 0.8f), Color.green);
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, folder + "/Thing.prefab");
            Object.DestroyImmediate(root);
            return prefab;

            void Block(string name, Vector3 position, Vector3 scale, Color colour)
            {
                var g = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Object.DestroyImmediate(g.GetComponent<Collider>());
                g.name = name;
                g.transform.SetParent(root.transform);
                g.transform.localPosition = position;
                g.transform.localScale = scale;
                g.GetComponent<Renderer>().sharedMaterial = Lit(name, colour);
            }
        }

        static Texture2D Load(Texture2D asset)
        {
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            t.LoadImage(File.ReadAllBytes(AssetDatabase.GetAssetPath(asset)));
            return t;
        }

        static Vector2 CentreOf(Texture2D t, ImpostorBakeResult r, int frame, Func<Color, bool> match)
        {
            int w = t.width / r.grid.x, h = t.height / r.grid.y, n = 0;
            var sum = Vector2.zero;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var c = t.GetPixel(frame % r.grid.x * w + x, frame / r.grid.x * h + y);
                    if (c.a > 0.9f && match(c)) { sum += new Vector2(x / (float)w, y / (float)h); n++; }
                }
            Assert.Greater(n, 20, $"colour not found in picture {frame}");
            return sum / n;
        }

        static bool IsRed(Color c) => c.r > 0.8f && c.g < 0.2f && c.b < 0.2f;
        static bool IsBlue(Color c) => c.b > 0.8f && c.g < 0.2f && c.r < 0.2f;
        static bool IsGreen(Color c) => c.g > 0.8f && c.r < 0.2f && c.b < 0.2f;

        [Test]
        public void PicturesHaveTheRightOrientationAndNormals()
        {
            var r = Baker.Bake(MakePrefab(), Settings());
            var t = Load(r.colour);
            // Seen from +Z, the +X side is on the left. Seen from -Z it is on the right.
            Assert.Less(CentreOf(t, r, 0, IsRed).x, 0.4f);
            Assert.Greater(CentreOf(t, r, 2, IsRed).x, 0.6f);
            // Seen from +X, the +Z side is on the right.
            Assert.Greater(CentreOf(t, r, 1, IsBlue).x, 0.6f);
            Assert.Greater(CentreOf(t, r, 0, IsGreen).y, CentreOf(t, r, 0, IsRed).y + 0.3f);

            var n = Load(r.normal);
            int w = t.width / r.grid.x, h = t.height / r.grid.y;
            for (int f = 0; f < 4; f++)
            {
                var at = CentreOf(t, r, f, IsGreen);
                var c = n.GetPixel(f % r.grid.x * w + (int)(at.x * w), f / r.grid.x * h + (int)(at.y * h));
                var normal = new Vector3(c.r * 2 - 1, c.g * 2 - 1, c.b * 2 - 1);
                Assert.Greater(Vector3.Dot(normal.normalized, Baker.Direction(f, 4)), 0.97f, $"normal in picture {f}: {normal}");
            }
        }

        [Test]
        public void CreatesAVariantAndLeavesTheSourceAlone()
        {
            var source = MakePrefab();
            string path = AssetDatabase.GetAssetPath(source), before = File.ReadAllText(path);
            var r = Baker.Bake(source, Settings());
            Assert.AreEqual(before, File.ReadAllText(path));
            Assert.AreEqual(source, PrefabUtility.GetCorrespondingObjectFromSource(r.prefab));
            var lods = r.prefab.GetComponent<LODGroup>().GetLODs();
            Assert.AreEqual(2, lods.Length);
            Assert.AreEqual(4, lods[0].renderers.Length);
            Assert.AreEqual(Baker.ChildName, lods[1].renderers.Single().name);
            Assert.AreEqual(0, Object.FindObjectsByType<LODGroup>(FindObjectsInactive.Include).Length, "an instance was left in the scene");
        }

        [Test]
        public void BakingAgainKeepsAssetReferences()
        {
            var source = MakePrefab();
            string[] Ids(ImpostorBakeResult r) => new Object[] { r.prefab, r.mesh, r.material, r.colour, r.normal }
                .Select(o => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(o))).ToArray();
            var first = Ids(Baker.Bake(source, Settings()));
            var again = Baker.Bake(source, Settings(ImpostorType.CrossedPlanes));
            CollectionAssert.AreEqual(first, Ids(again));
            Assert.AreEqual(2, again.prefab.GetComponent<LODGroup>().lodCount);
            Assert.AreEqual(1, again.prefab.GetComponentsInChildren<Transform>(true).Count(t => t.name == Baker.ChildName));
            Assert.AreEqual(8, AssetDatabase.LoadAssetAtPath<Mesh>(AssetDatabase.GetAssetPath(again.mesh)).triangles.Length / 3);
            Assert.IsFalse(again.material.IsKeywordEnabled("_IMPOSTOR_BILLBOARD"));
        }

        [Test]
        public void RefusesUnsafeInput()
        {
            var source = MakePrefab();
            var baked = Baker.Bake(source, Settings());
            Assert.Throws<ArgumentException>(() => Baker.Bake(baked.prefab, Settings()), "already an impostor");
            AssetDatabase.CreateFolder(Root, "Other");
            var sameName = MakePrefab(Root + "/Other");
            Assert.Throws<InvalidOperationException>(() => Baker.Bake(sameName, Settings()), "same output name");
            var outside = Settings();
            outside.outputFolder = "Assets/../Elsewhere";
            Assert.Throws<ArgumentException>(() => Baker.Bake(source, outside));
            var scene = new GameObject("Scene object");
            try { Assert.Throws<ArgumentException>(() => Baker.Bake(scene, Settings())); }
            finally { Object.DestroyImmediate(scene); }
        }

        [Test]
        public void AlphaClippedMaterialsKeepTheirHoles()
        {
            var texture = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            texture.SetPixels(Enumerable.Range(0, 64 * 64).Select(i => new Color(1, 1, 1, i % 64 < 32 ? 1 : 0)).ToArray());
            AssetDatabase.CreateAsset(texture, Root + "/Half.asset");
            var material = Lit("Clip", Color.white);
            material.SetTexture("_BaseMap", texture);
            material.SetFloat("_AlphaClip", 1);
            material.EnableKeyword("_ALPHATEST_ON");
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Object.DestroyImmediate(quad.GetComponent<Collider>());
            quad.GetComponent<Renderer>().sharedMaterial = material;
            var prefab = PrefabUtility.SaveAsPrefabAsset(quad, Root + "/Quad.prefab");
            Object.DestroyImmediate(quad);
            var r = Baker.Bake(prefab, Settings());
            // Visible from two of four sides, half of it cut away.
            Assert.That(r.fill, Is.InRange(0.18f, 0.26f));
        }

        [Test]
        public void SupportsALodGroupOnAChild()
        {
            var inner = (GameObject)PrefabUtility.InstantiatePrefab(MakePrefab());
            var root = new GameObject("Outer");
            inner.transform.SetParent(root.transform);
            inner.transform.SetPositionAndRotation(new Vector3(1, 2, 3), Quaternion.Euler(-90, 20, 0));
            inner.transform.localScale = Vector3.one * 3;
            inner.AddComponent<LODGroup>().SetLODs(new[] { new LOD(0.02f, inner.GetComponentsInChildren<Renderer>()) });
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, Root + "/Outer.prefab");
            Object.DestroyImmediate(root);

            var r = Baker.Bake(prefab, Settings());
            var groups = r.prefab.GetComponentsInChildren<LODGroup>(true);
            Assert.AreEqual(1, groups.Length);
            var lods = groups[0].GetLODs();
            Assert.AreEqual(2, lods.Length);
            var impostor = lods[1].renderers.Single().transform;
            Assert.IsTrue(impostor.IsChildOf(groups[0].transform));
            // The bake is relative to the prefab root, so the impostor must stay upright there.
            var m = r.prefab.transform.worldToLocalMatrix * impostor.localToWorldMatrix;
            for (int i = 0; i < 16; i++) Assert.AreEqual(Matrix4x4.identity[i], m[i], 1e-3f);
        }

        [Test]
        public void TheWindowDrawsWithoutErrors([Values] ImpostorType type)
        {
            string saved = EditorPrefs.GetString(ImpostorBakerWindow.SettingsKey, null);
            var window = ScriptableObject.CreateInstance<ImpostorBakerWindow>();
            try
            {
                var data = new SerializedObject(window);
                data.FindProperty("settings.type").enumValueIndex = (int)type;
                data.FindProperty("showAdvanced").boolValue = true;
                data.ApplyModifiedProperties();
                window.Show();
                window.SendEvent(new Event { type = EventType.Layout });
                window.SendEvent(new Event { type = EventType.Repaint });
                UnityEngine.TestTools.LogAssert.NoUnexpectedReceived();
            }
            finally
            {
                window.Close(); // saves the settings, so put the user's own back
                if (string.IsNullOrEmpty(saved)) EditorPrefs.DeleteKey(ImpostorBakerWindow.SettingsKey);
                else EditorPrefs.SetString(ImpostorBakerWindow.SettingsKey, saved);
            }
        }

        [Test]
        public void TightMeshesDrawLessAndKeepEveryPixel([Values(ImpostorType.CrossedPlanes, ImpostorType.MultiAngleBillboard)] ImpostorType type)
        {
            var source = MakePrefab();
            var loose = Baker.Bake(source, Settings(type)).fill;
            var settings = Settings(type);
            settings.tightMesh = true;
            var r = Baker.Bake(source, settings);
            Assert.Greater(r.fill, loose * 1.1f);

            var t = Load(r.colour);
            var pixels = t.GetPixels32();
            int quads = type == ImpostorType.CrossedPlanes ? 4 : 1, w = t.width / r.grid.x, h = t.height / r.grid.y;
            for (int q = 0; q < quads; q++)
            {
                var outline = TightMesh.Outline(pixels, t.width, r.grid, quads == 1 ? Enumerable.Range(0, 4) : new[] { q }, 2);
                Assert.LessOrEqual(outline.Count, 8);
                foreach (int f in quads == 1 ? new[] { 0, 1, 2, 3 } : new[] { q })
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                            if (pixels[(f / r.grid.x * h + y) * t.width + f % r.grid.x * w + x].a > 127)
                                for (int i = 0; i < outline.Count; i++)
                                {
                                    Vector2 a = outline[i], b = outline[(i + 1) % outline.Count] - a, p = new Vector2((x + 0.5f) / w, (y + 0.5f) / h) - a;
                                    if (b.x * p.y - b.y * p.x < 0) Assert.Fail($"pixel {x},{y} of picture {f} was cut off");
                                }
            }
        }

        [Test]
        public void EveryPresetBakes([Values] ImpostorPreset preset, [Values] ImpostorQuality quality)
        {
            var settings = ImpostorBakeSettings.For(preset, quality);
            settings.outputFolder = Root + "/Out";
            var r = Baker.Bake(MakePrefab(), settings);
            Assert.IsNotNull(r.prefab);
            Assert.AreEqual(settings.atlasSize, r.colour.width);
        }

        [Test]
        public void ReplacingInTheSceneKeepsPlacementAndSupportsUndo()
        {
            var source = MakePrefab();
            var r = Baker.Bake(source, Settings());
            var parent = new GameObject("Parent");
            try
            {
                var placed = (GameObject)PrefabUtility.InstantiatePrefab(source, parent.transform);
                placed.name = "My tree";
                placed.transform.SetPositionAndRotation(new Vector3(4, 5, 6), Quaternion.Euler(0, 33, 0));
                placed.transform.localScale = Vector3.one * 1.5f;
                Undo.FlushUndoRecordObjects();

                Assert.AreEqual(1, ImpostorScene.Replace(source, r.prefab));
                var now = parent.transform.GetChild(0);
                Assert.AreEqual(r.prefab, PrefabUtility.GetCorrespondingObjectFromSource(now.gameObject));
                Assert.AreEqual("My tree", now.name);
                Assert.Less(Vector3.Distance(new Vector3(4, 5, 6), now.position), 1e-4f);
                Assert.Less(Quaternion.Angle(Quaternion.Euler(0, 33, 0), now.rotation), 0.1f);
                Assert.AreEqual(1.5f, now.localScale.x, 1e-4f);
                Assert.IsNotNull(now.GetComponent<LODGroup>());

                Undo.PerformUndo();
                Assert.AreEqual(source, PrefabUtility.GetCorrespondingObjectFromSource(parent.transform.GetChild(0).gameObject));
            }
            finally { Object.DestroyImmediate(parent); }
        }

        [Test]
        public void LodHeightsStayInOrder()
        {
            CollectionAssert.AreEqual(new[] { 0.5f, 0.15f, 0.01f }, Baker.AppendHeights(new[] { 0.5f, 0.02f }, 0.15f, 0.01f));
            var tight = Baker.AppendHeights(new[] { 0.5f, 0.1f, 0.01f }, 0.15f, 0.1f);
            CollectionAssert.IsOrdered(tight.Reverse());
            Assert.AreEqual(4, tight.Distinct().Count());
        }

        [Test]
        public void GridFitsTheShape([Values(1, 4, 6, 8, 12, 16)] int count, [Values(0.2f, 1f, 5f)] float aspect)
        {
            var g = Baker.ChooseGrid(count, aspect);
            Assert.GreaterOrEqual(g.x * g.y, count);
            if (count == 16) Assert.That(g.y / (float)g.x, Is.InRange(aspect / 2.5f, aspect * 2.5f));
        }

        [Test]
        public void LooksLikeTheSourceFromEveryBakedAngle([Values] ImpostorType type, [Values(false, true)] bool blend, [Values(false, true)] bool perspective, [Values(false, true)] bool parallax)
        {
            var settings = Settings(type);
            settings.blendAngles = blend;
            settings.parallax = parallax || type == ImpostorType.Octahedral;
            settings.atlasSize = type == ImpostorType.Octahedral ? 2048 : 1024;
            settings.tightMesh = true;
            Compare(MakePrefab(), settings, perspective);
        }

        [Test]
        public void OneAngleIsLitCorrectlyFromEverySide()
        {
            var pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Object.DestroyImmediate(pole.GetComponent<Collider>());
            pole.GetComponent<Renderer>().sharedMaterial = Lit("Pole", Color.white);
            var prefab = PrefabUtility.SaveAsPrefabAsset(pole, Root + "/Pole.prefab");
            Object.DestroyImmediate(pole);
            var settings = Settings();
            settings.angles = 1;
            Compare(prefab, settings, false);
        }

        [Test]
        public void ParallaxLinesUpBetweenBakedAngles()
        {
            var views = Enumerable.Range(0, 4).Select(i => Quaternion.Euler(0, i * 90 + 11, 0) * Vector3.forward).ToArray(); // almost halfway between two of 16 pictures
            var settings = Settings();
            settings.angles = 16;
            settings.atlasSize = 2048;
            var source = MakePrefab();
            float with = Compare(source, settings, true, views, 0.7f, 0.1f);
            settings.parallax = false;
            float without = Compare(source, settings, true, views, 0.5f, 0.2f);
            Debug.Log($"COMPARE between angles with parallax {with:F3}, without {without:F3}");
            Assert.Greater(with, without);
        }

        [Test]
        public void TwoSidedLeavesAreLitLikeTheSourceFromBehind()
        {
            var leaf = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Object.DestroyImmediate(leaf.GetComponent<Collider>());
            var material = Lit("Leaf", Color.white);
            material.SetFloat("_Cull", 0);
            leaf.GetComponent<Renderer>().sharedMaterial = material;
            var prefab = PrefabUtility.SaveAsPrefabAsset(leaf, Root + "/Leaf.prefab");
            Object.DestroyImmediate(leaf);
            Compare(prefab, Settings(), false, new[] { Vector3.right, Vector3.left }); // the stage turns it by 90 degrees
        }

        /// <summary>A bush of small cut-out cards, whose cover changes with distance and cutoff.</summary>
        static GameObject MakeLeafy()
        {
            var t = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            t.SetPixels(Enumerable.Range(0, 4096).Select(i => new Color(0.3f, 0.5f, 0.2f, new Vector2(i % 64 % 16 - 8, i / 64 % 16 - 8).magnitude < 5 ? 1 : 0)).ToArray());
            File.WriteAllBytes(Root + "/Leaf.png", t.EncodeToPNG());
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(Root + "/Leaf.png");
            var m = Lit("Leaves", Color.white);
            m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Root + "/Leaf.png"));
            m.SetFloat("_AlphaClip", 1);
            m.SetFloat("_Cull", 0);
            m.EnableKeyword("_ALPHATEST_ON");
            m.renderQueue = (int)RenderQueue.AlphaTest;
            var root = new GameObject("Leafy");
            for (int i = 0; i < 12; i++)
            {
                var card = GameObject.CreatePrimitive(PrimitiveType.Quad);
                Object.DestroyImmediate(card.GetComponent<Collider>());
                card.transform.SetParent(root.transform);
                card.transform.localPosition = Quaternion.Euler(0, i * 30, 0) * Vector3.forward * 0.5f + Vector3.up * (i % 4) * 0.5f;
                card.transform.localRotation = Quaternion.Euler(i * 13 % 40, i * 77, 0);
                card.GetComponent<Renderer>().sharedMaterial = m;
            }
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, Root + "/Leafy.prefab");
            Object.DestroyImmediate(root);
            return prefab;
        }

        [Test]
        public void MatchingBringsCoverAndBrightnessClose([Values] ImpostorType type)
        {
            var settings = Settings(type);
            settings.angles = 16;
            settings.atlasSize = 1024;
            settings.matchSource = true;
            var r = Baker.Bake(MakeLeafy(), settings);
            Debug.Log($"MATCH {type} cover {r.cover:F3} brightness {r.brightness:F3} cutoff {r.material.GetFloat("_Cutoff"):F2} tint {r.material.GetColor("_BaseColor")}");
            Assert.That(r.cover, Is.InRange(0.85f, 1.15f));
            Assert.That(r.brightness, Is.InRange(0.93f, 1.07f));
            Assert.IsTrue(r.warnings.Any(w => w.Contains("Preserve Coverage")), "should explain how to keep the source's leaves");
            Assert.AreEqual(0, UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects().Count(g => g.name.StartsWith("Leafy")), "nothing may be left in the scene");
            float cutoff = r.material.GetFloat("_Cutoff");
            Assert.AreEqual(cutoff, Baker.Bake(r.source, settings).material.GetFloat("_Cutoff"), 0.011f, "baking again should give the same match");
        }

        [Test]
        public void RepairsUnitysDefaultLodGroup([Values(false, true)] bool enabled)
        {
            // Add Component > LOD Group gives three levels, and people often leave two empty or switch it off.
            var root = PrefabUtility.LoadPrefabContents(AssetDatabase.GetAssetPath(MakePrefab()));
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(0.6f, root.GetComponentsInChildren<Renderer>()), new LOD(0.3f, new Renderer[0]), new LOD(0.1f, new Renderer[0]) });
            group.size = 1;
            group.localReferencePoint = Vector3.zero;
            group.enabled = enabled;
            var source = PrefabUtility.SaveAsPrefabAsset(root, Root + "/Default.prefab");
            PrefabUtility.UnloadPrefabContents(root);
            var settings = Settings();
            settings.transitionHeight = 0.35f;
            settings.matchSource = true;
            settings.angles = 16;
            var r = Baker.Bake(source, settings);
            var baked = r.prefab.GetComponent<LODGroup>();
            Assert.IsTrue(baked.enabled);
            Assert.AreEqual(2, baked.lodCount);
            Assert.AreEqual(0.35f, baked.GetLODs()[0].screenRelativeTransitionHeight, 1e-4f);
            Assert.Greater(baked.size, 2.5f);
            Assert.That(r.cover, Is.InRange(0.9f, 1.1f));
            Assert.AreEqual(enabled, r.warnings.Any(w => w.Contains("LOD Group's size")));
            Assert.AreEqual(1, source.GetComponent<LODGroup>().size, "the source must not change");
        }

        [Test]
        public void RememberedSettingsFollowNewPresets()
        {
            string key = ImpostorBakerWindow.SettingsKey, before = EditorPrefs.GetString(key, "");
            try
            {
                // What version 2.0.0 saved for Tree and Balanced.
                EditorPrefs.SetString(key, "{\"MonoBehaviour\":{\"settings\":{\"angles\":8,\"blendAngles\":true,\"outputFolder\":\"Assets/Mine\"},\"preset\":0,\"quality\":1}}");
                var window = ScriptableObject.CreateInstance<ImpostorBakerWindow>();
                var settings = (ImpostorBakeSettings)typeof(ImpostorBakerWindow).GetField("settings", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(window);
                Object.DestroyImmediate(window);
                Assert.AreEqual(16, settings.angles);
                Assert.IsFalse(settings.blendAngles);
                Assert.AreEqual("Assets/Mine", settings.outputFolder);
            }
            finally { if (before.Length > 0) EditorPrefs.SetString(key, before); else EditorPrefs.DeleteKey(key); }
        }

        [Test]
        public void TheFadeFollowsDistance()
        {
            var settings = Settings();
            settings.transitionHeight = 0.2f;
            settings.fadeRange = 0.75f;
            var group = Baker.Bake(MakePrefab(), settings).prefab.GetComponent<LODGroup>();
            Assert.AreEqual(LODFadeMode.CrossFade, group.fadeMode);
            Assert.IsFalse(group.animateCrossFading, "terrain trees would swap at once");
            float width = group.GetLODs()[0].fadeTransitionWidth;
            Assert.AreEqual(0.35f, 0.2f + (1 - 0.2f) * width, 1e-3f, "should start when 75% larger than at the switch");
            Assert.AreEqual(1, Baker.FadeWidth(0.25f, 0.2f, 0.75f), "cannot be longer than the level itself");
            settings.fadeRange = 0;
            Assert.IsTrue(Baker.Bake(AssetDatabase.LoadAssetAtPath<GameObject>(Root + "/Thing.prefab"), settings).prefab.GetComponent<LODGroup>().animateCrossFading);
        }

#if UNITY_6000_2_OR_NEWER
        [Test]
        public void MeshLodsBakeOnlyFullDetail()
        {
            var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Object.DestroyImmediate(sphere.GetComponent<Collider>());
            sphere.GetComponent<Renderer>().sharedMaterial = Lit("Ball", Color.white);
            var mesh = Object.Instantiate(sphere.GetComponent<MeshFilter>().sharedMesh);
            AssetDatabase.CreateAsset(mesh, Root + "/Ball.asset");
            sphere.GetComponent<MeshFilter>().sharedMesh = mesh;
            var prefab = PrefabUtility.SaveAsPrefabAsset(sphere, Root + "/Ball.prefab");
            Object.DestroyImmediate(sphere);
            var plain = Load(Baker.Bake(prefab, Settings()).normal).GetPixels32();
            MeshLodUtility.GenerateMeshLods(mesh);
            Assert.Greater(mesh.lodCount, 1);
            var levels = Load(Baker.Bake(prefab, Settings()).normal).GetPixels32();
            CollectionAssert.AreEqual(plain, levels);
        }
#endif

        static readonly Vector3[] SkyViews = // horizon, hills, steep and straight down, mostly between baked pictures
        {
            Quaternion.Euler(-10, 17, 0) * Vector3.forward, Quaternion.Euler(-35, 77, 0) * Vector3.forward,
            Quaternion.Euler(-50, 200, 0) * Vector3.forward, Quaternion.Euler(-75, 300, 0) * Vector3.forward,
            Quaternion.Euler(-89.9f, 40, 0) * Vector3.forward
        };

        [Test]
        public void OctahedralHoldsUpFromAbove([Values(false, true)] bool perspective)
        {
            var settings = ImpostorBakeSettings.For(ImpostorPreset.Aerial);
            settings.outputFolder = Root + "/Out";
            var source = MakePrefab();
            float with = Compare(source, settings, perspective, SkyViews, 0.88f, 0.08f);
            settings.parallax = false;
            float without = Compare(source, settings, perspective, SkyViews, 0.7f, 0.12f);
            Debug.Log($"COMPARE shape match with parallax {with:F3}, without {without:F3}");
            Assert.Greater(with, without, "parallax should line the pictures up better");
        }

        [Test]
        public void HemiGridCoversTheHorizonAndTheTop([Values(3, 6, 8, 9)] int side)
        {
            for (int row = 0; row < side; row++)
                for (int column = 0; column < side; column++)
                {
                    var d = Baker.HemiDirection(column, row, side);
                    Assert.GreaterOrEqual(d.y, -1e-5f);
                    if (row == 0 || column == 0 || row == side - 1 || column == side - 1) Assert.AreEqual(0, d.y, 1e-4f);
                    Baker.Basis(d, out var right, out var up);
                    Assert.AreEqual(1, up.magnitude, 1e-4f);
                    Assert.GreaterOrEqual(up.y, -1e-4f);
                    Assert.AreEqual(0, Vector3.Dot(right, d), 1e-4f);
                }
            if (side % 2 == 1) Assert.AreEqual(1, Baker.HemiDirection(side / 2, side / 2, side).y, 1e-4f);
        }

        /// <summary>Returns the average shape match, from 0 to 1.</summary>
        static float Compare(GameObject source, ImpostorBakeSettings settings, bool perspective, Vector3[] views = null, float minShape = 0.93f, float maxColour = 0.03f)
        {
            views = views ?? Enumerable.Range(0, 4).Select(i => Baker.Direction(i, 4)).ToArray();
            float total = 0;
            var r = Baker.Bake(source, settings);

            bool async = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false;
            var otherLights = Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude).Where(l => l.enabled).ToArray();
            Debug.Log("OTHER LIGHTS " + string.Join(", ", otherLights.Select(l => l.name + l.transform.eulerAngles)));
            foreach (var l in otherLights) l.enabled = false; // impostors only use the main light
            var stage = new GameObject("Stage");
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(r.prefab, stage.transform);
            var before = (RenderSettings.ambientMode, RenderSettings.ambientProbe, RenderSettings.fog, RenderSettings.reflectionIntensity);
            try
            {
                var probe = new SphericalHarmonicsL2();
                probe.AddAmbientLight(Color.grey * 0.5f);
                RenderSettings.ambientMode = AmbientMode.Custom;
                RenderSettings.ambientProbe = probe;
                RenderSettings.fog = false;
                RenderSettings.reflectionIntensity = 0; // impostors have no sky reflection
                Object.DestroyImmediate(instance.GetComponent<LODGroup>());
                instance.transform.SetPositionAndRotation(new Vector3(3, -2, 5), Quaternion.Euler(0, 90, 0));
                instance.transform.localScale = Vector3.one * 2;
                var sun = new GameObject("Sun").AddComponent<Light>();
                sun.transform.SetParent(stage.transform);
                sun.type = LightType.Directional;
                sun.transform.rotation = Quaternion.Euler(35, 30, 0);
                var camera = new GameObject("Camera").AddComponent<Camera>();
                camera.transform.SetParent(stage.transform);
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Background;
                camera.orthographic = !perspective;
                camera.orthographicSize = 4;
                camera.fieldOfView = 4;
                camera.farClipPlane = 500;
                var renderers = instance.GetComponentsInChildren<MeshRenderer>();
                var centre = instance.transform.TransformPoint(r.mesh.bounds.center);

                Shoot(camera); // the first render after a lighting change can miss the ambient light
                for (int i = 0; i < views.Length; i++)
                {
                    var dir = views[i];
                    camera.transform.SetPositionAndRotation(centre + dir * 110, Quaternion.LookRotation(-dir));
                    foreach (var q in renderers) q.enabled = q.name != Baker.ChildName;
                    var a = Shoot(camera);
                    foreach (var q in renderers) q.enabled = q.name == Baker.ChildName;
                    var b = Shoot(camera);

                    int both = 0, either = 0;
                    float difference = 0;
                    Color sumA = Color.clear, sumB = Color.clear;
                    for (int p = 0; p < a.Length; p++)
                    {
                        bool ina = !IsBackground(a[p]), inb = !IsBackground(b[p]);
                        if (ina || inb) either++;
                        if (!ina || !inb) continue;
                        both++;
                        // Linear light. URP Lit also adds a faint sheen that impostors leave out.
                        Color x = a[p].linear, y = b[p].linear;
                        sumA += x;
                        sumB += y;
                        difference += (Mathf.Abs(x.r - y.r) + Mathf.Abs(x.g - y.g) + Mathf.Abs(x.b - y.b)) / 3;
                    }
                    Assert.Greater(either, 2000, "nothing was drawn");
                    Assert.Greater(both / (float)either, minShape, $"shape differs from side {i}");
                    total += both / (float)either;
                    Debug.Log($"COMPARE {settings.type} side {i}: shape {both / (float)either:F3} colour {difference / both:F4} source {sumA / both} impostor {sumB / both}");
                    Assert.Less(difference / both, maxColour, $"colour differs from side {i}: source {sumA / both}, impostor {sumB / both}");
                }
            }
            finally
            {
                Object.DestroyImmediate(stage);
                ShaderUtil.allowAsyncCompilation = async;
                foreach (var l in otherLights) l.enabled = true;
                (RenderSettings.ambientMode, RenderSettings.ambientProbe, RenderSettings.fog, RenderSettings.reflectionIntensity) = before;
            }
            return total / views.Length;
        }

        [Test]
        public void FirstDrawOfTheShaderIsCorrect([Values] ImpostorType type)
        {
            var r = Baker.Bake(MakePrefab(), Settings(type));
            // A copy with a new name has never been drawn, like the real shader in a new session.
            string code = File.ReadAllText(AssetDatabase.GetAssetPath(r.material.shader)).Replace(Baker.ShaderName, "Hidden/Tests/" + Guid.NewGuid());
            var shader = ShaderUtil.CreateShaderAsset(code);
            var material = new Material(r.material) { shader = shader };
            bool async = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false;
            var stage = new GameObject("Stage");
            try
            {
                var thing = new GameObject("Impostor", typeof(MeshFilter), typeof(MeshRenderer));
                thing.transform.SetParent(stage.transform);
                thing.GetComponent<MeshFilter>().sharedMesh = r.mesh;
                thing.GetComponent<MeshRenderer>().sharedMaterial = material;
                var camera = new GameObject("Camera").AddComponent<Camera>();
                camera.transform.SetParent(stage.transform);
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Background;
                camera.orthographic = true;
                camera.orthographicSize = 2;
                camera.transform.SetPositionAndRotation(new Vector3(0, 1.4f, -20), Quaternion.identity);
                thing.SetActive(false);
                Shoot(camera); // settles the lighting without drawing the impostor
                thing.SetActive(true);
                var first = Shoot(camera);
                var second = Shoot(camera);
                float worst = first.Zip(second, (x, y) => Mathf.Max(Mathf.Abs(x.r - y.r), Mathf.Abs(x.g - y.g), Mathf.Abs(x.b - y.b))).Max();
                Assert.Greater(second.Count(c => !IsBackground(c)), 2000, "nothing was drawn");
                Assert.Less(worst, 0.02f);
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = async;
                Object.DestroyImmediate(stage);
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(shader);
            }
        }

        static bool IsBackground(Color c) => c.r > 0.95f && c.g < 0.05f && c.b > 0.95f;

        static Color[] Shoot(Camera camera)
        {
            var target = new RenderTexture(View, View, 24, RenderTextureFormat.ARGB32);
            camera.targetTexture = target;
            camera.Render();
            RenderTexture.active = target;
            var t = new Texture2D(View, View, TextureFormat.RGBA32, false);
            t.ReadPixels(new Rect(0, 0, View, View), 0, 0);
            var pixels = t.GetPixels();
            camera.targetTexture = null;
            RenderTexture.active = null;
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(t);
            return pixels;
        }
    }
}
