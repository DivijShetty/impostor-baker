using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImpostorBaker
{
    public sealed class ImpostorBakerWindow : EditorWindow
    {
        sealed class Entry { public string error; public ImpostorBakeResult result; public int placed; }

        [SerializeField] List<GameObject> prefabs = new List<GameObject>();
        [SerializeField] ImpostorBakeSettings settings = new ImpostorBakeSettings();
        [SerializeField] ImpostorPreset preset = ImpostorPreset.Tree;
        [SerializeField] ImpostorQuality quality = ImpostorQuality.Balanced;
        [SerializeField] bool showAdvanced;
        [SerializeField] int presetVersion; // raise PresetVersion when the presets change, so remembered settings follow
        const int PresetVersion = 1;
        [NonSerialized] readonly List<Entry> entries = new List<Entry>();
        SerializedObject serialized;
        Vector2 scroll;

        static readonly int[] Sizes = { 256, 512, 1024, 2048, 4096 };
        static readonly int[] GridSides = { 5, 7, 9, 11, 13, 15 };
        static readonly int[] Angles = { 1, 4, 6, 8, 12, 16, 24, 32 };
        static readonly GUIContent[] PresetNames =
        {
            new GUIContent("Tree", "Trees and palms. One quad that turns to the camera."),
            new GUIContent("Bush", "Bushes and small plants. Fixed crossing planes."),
            new GUIContent("Prop", "Rocks, statues and small buildings."),
            new GUIContent("Aerial", "Anything also seen from above, such as from hills or flying cameras. Uses larger textures.")
        };
        static readonly GUIContent[] QualityNames =
        {
            new GUIContent("Mobile", "Smallest textures and the cheapest shading."),
            new GUIContent("Balanced", "A good default."),
            new GUIContent("High", "For PC and console.")
        };

        internal static string SettingsKey => "ImpostorBaker." + Application.dataPath;

        [MenuItem("Tools/Impostor Baker")]
        static void Open() => GetWindow<ImpostorBakerWindow>("Impostor Baker").minSize = new Vector2(340, 360);

        [MenuItem("Assets/Bake Impostor", false, 2000)]
        static void BakeSelection()
        {
            var selected = SelectedPrefabs();
            var window = GetWindow<ImpostorBakerWindow>("Impostor Baker");
            window.prefabs = selected;
            window.serialized.Update();
            window.BakeAll(selected);
        }

        [MenuItem("Assets/Bake Impostor", true)]
        static bool CanBakeSelection() => SelectedPrefabs().Count > 0 && !EditorApplication.isPlayingOrWillChangePlaymode;

        static List<GameObject> SelectedPrefabs() => Selection.gameObjects.Where(IsPrefab).ToList();
        static bool IsPrefab(Object o) => o is GameObject g && PrefabUtility.IsPartOfPrefabAsset(g) && g.transform.parent == null;

        void OnEnable()
        {
            string saved = EditorPrefs.GetString(SettingsKey, "");
            if (saved.Length > 0)
            {
                var current = prefabs;
                EditorJsonUtility.FromJsonOverwrite(saved, this);
                prefabs = current; // object references are not remembered between sessions
            }
            if (presetVersion < PresetVersion) { settings.Apply(preset, quality); presetVersion = PresetVersion; }
            serialized = new SerializedObject(this);
        }

        void OnDisable()
        {
            var current = prefabs;
            prefabs = new List<GameObject>();
            EditorPrefs.SetString(SettingsKey, EditorJsonUtility.ToJson(this));
            prefabs = current;
        }

        void OnGUI()
        {
            serialized.Update();
            scroll = EditorGUILayout.BeginScrollView(scroll);
            if (!Baker.UsesUrp)
                EditorGUILayout.HelpBox("This project does not use URP. Assign a URP asset in Project Settings > Graphics first.", MessageType.Error);

            GUILayout.Label("1. Add prefabs", EditorStyles.boldLabel);
            DropArea();
            DrawPrefabList();

            EditorGUILayout.Space();
            GUILayout.Label("2. Choose what it is", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            var newPreset = (ImpostorPreset)GUILayout.Toolbar((int)preset, PresetNames);
            var newQuality = (ImpostorQuality)GUILayout.Toolbar((int)quality, QualityNames);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(this, "Change impostor preset");
                preset = newPreset;
                quality = newQuality;
                settings.Apply(preset, quality);
                serialized.Update();
            }
            GUILayout.Label($"{settings.FrameCount} pictures, two {settings.atlasSize} px textures", EditorStyles.miniLabel);

            showAdvanced = EditorGUILayout.Foldout(showAdvanced, "Advanced", true);
            if (showAdvanced) DrawAdvanced();
            serialized.ApplyModifiedProperties();

            EditorGUILayout.Space();
            GUILayout.Label("3. Bake", EditorStyles.boldLabel);
            var targets = prefabs.Where(p => p != null).Distinct().ToList();
            using (new EditorGUI.DisabledScope(targets.Count == 0 || !Baker.UsesUrp || EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button(targets.Count > 1 ? $"Bake {targets.Count} prefabs" : "Bake", GUILayout.Height(32)))
                {
                    BakeAll(targets);
                    GUIUtility.ExitGUI();
                }
            foreach (var entry in entries) DrawEntry(entry);
            EditorGUILayout.EndScrollView();
        }

        void DropArea()
        {
            var area = GUILayoutUtility.GetRect(0, 44, GUILayout.ExpandWidth(true));
            GUI.Box(area, "Drag prefabs or models here", new GUIStyle(EditorStyles.helpBox) { alignment = TextAnchor.MiddleCenter });
            var e = Event.current;
            if ((e.type == EventType.DragUpdated || e.type == EventType.DragPerform) && area.Contains(e.mousePosition))
            {
                var dropped = DragAndDrop.objectReferences.Where(IsPrefab).Cast<GameObject>().ToList();
                DragAndDrop.visualMode = dropped.Count > 0 ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
                if (e.type == EventType.DragPerform && dropped.Count > 0) { DragAndDrop.AcceptDrag(); Add(dropped); }
                e.Use();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Add selected")) Add(SelectedPrefabs());
                using (new EditorGUI.DisabledScope(prefabs.Count == 0))
                    if (GUILayout.Button("Clear")) { Undo.RecordObject(this, "Clear prefabs"); prefabs.Clear(); serialized.Update(); }
            }
        }

        void Add(List<GameObject> items)
        {
            Undo.RecordObject(this, "Add prefabs");
            prefabs.RemoveAll(p => p == null);
            prefabs.AddRange(items.Where(p => !prefabs.Contains(p)));
            serialized.Update();
        }

        void DrawPrefabList()
        {
            for (int i = 0; i < prefabs.Count; i++)
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(true)) EditorGUILayout.ObjectField(prefabs[i], typeof(GameObject), false);
                    if (!GUILayout.Button("Remove", GUILayout.Width(64))) continue;
                    Undo.RecordObject(this, "Remove prefab");
                    prefabs.RemoveAt(i);
                    serialized.Update();
                    GUIUtility.ExitGUI();
                }
        }

        void DrawAdvanced()
        {
            using (new EditorGUI.IndentLevelScope())
            {
                Draw("type");
                if (settings.type == ImpostorType.CrossedPlanes) EditorGUILayout.IntSlider(Property("planes"), 2, 4);
                else if (settings.type == ImpostorType.Octahedral) { Popup("gridSide", GridSides); Draw("parallax"); }
                else { Popup("angles", Angles); if (settings.angles > 1) { Draw("blendAngles"); if (!settings.blendAngles) { Draw("parallax"); if (settings.parallax) Draw("sharpness"); } } else EditorGUILayout.HelpBox("Simple billboard: looks the same from every side. Best for round or very distant things.", MessageType.None); }
                Popup("atlasSize", Sizes);
                EditorGUILayout.IntSlider(Property("padding"), 0, 32);
                Draw("alphaCutoff");
                Draw("tightMesh");
                Draw("castShadows");
                Draw("transitionHeight");
                Draw("cullHeight");
                Draw("crossFade");
                if (settings.crossFade) Draw("fadeRange");
                Draw("matchSource");
                using (new EditorGUILayout.HorizontalScope())
                {
                    Draw("outputFolder");
                    if (GUILayout.Button("...", GUILayout.Width(28))) ChooseFolder();
                }
                Draw("colourProperties");
                Draw("normalProperties");
            }
        }

        void ChooseFolder()
        {
            string start = Directory.Exists(settings.outputFolder) ? settings.outputFolder : "Assets";
            string chosen = EditorUtility.OpenFolderPanel("Impostor output folder", start, "");
            if (!string.IsNullOrEmpty(chosen))
            {
                string relative = FileUtil.GetProjectRelativePath(chosen.Replace('\\', '/'));
                if (relative == "Assets" || relative.StartsWith("Assets/")) Property("outputFolder").stringValue = relative;
                else EditorUtility.DisplayDialog("Impostor Baker", "Choose a folder inside this project's Assets folder.", "OK");
                serialized.ApplyModifiedProperties();
            }
            GUIUtility.ExitGUI();
        }

        SerializedProperty Property(string name) => serialized.FindProperty(nameof(settings)).FindPropertyRelative(name);
        void Draw(string name) => EditorGUILayout.PropertyField(Property(name), true);

        void Popup(string name, int[] values)
        {
            var p = Property(name);
            EditorGUILayout.IntPopup(p, values.Select(v => new GUIContent(v.ToString())).ToArray(), values);
        }

        void DrawEntry(Entry entry)
        {
            if (entry.error != null) { EditorGUILayout.HelpBox(entry.error, MessageType.Error); return; }
            var r = entry.result;
            if (r.source == null || r.prefab == null) return;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    var picture = GUILayoutUtility.GetRect(72, 72, GUILayout.Width(72));
                    if (r.colour != null) EditorGUI.DrawTextureTransparent(picture, r.colour, ScaleMode.ScaleToFit);
                    using (new EditorGUILayout.VerticalScope())
                    {
                        GUILayout.Label(r.prefab.name, EditorStyles.boldLabel);
                        GUILayout.Label($"{r.mesh.triangles.Length / 3} triangles, {r.fill:P0} of the drawn area is solid", EditorStyles.wordWrappedMiniLabel);
                        if (r.cover > 0) GUILayout.Label($"At the switch: {r.cover:P0} of the real cover, {r.brightness:P0} of the brightness", EditorStyles.wordWrappedMiniLabel);
                        if (GUILayout.Button("Show prefab")) { Selection.activeObject = r.prefab; EditorGUIUtility.PingObject(r.prefab); }
                        if (entry.placed > 0 && GUILayout.Button($"Replace {entry.placed} in open scenes"))
                        {
                            int done = ImpostorScene.Replace(r.source, r.prefab);
                            entry.placed = 0;
                            ShowNotification(new GUIContent($"Replaced {done}. Use Undo to go back."));
                        }
                    }
                }
                foreach (var w in r.warnings) EditorGUILayout.HelpBox(w, MessageType.Warning);
            }
        }

        void BakeAll(List<GameObject> targets)
        {
            entries.Clear();
            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Impostor Baker", targets[i].name, i / (float)targets.Count))
                    {
                        entries.Add(new Entry { error = $"Cancelled. {targets.Count - i} not baked." });
                        break;
                    }
                    try
                    {
                        var result = Baker.Bake(targets[i], settings);
                        entries.Add(new Entry { result = result, placed = ImpostorScene.FindInstances(targets[i]).Count });
                    }
                    catch (Exception e)
                    {
                        entries.Add(new Entry { error = $"{targets[i].name}: {e.Message}" });
                        Debug.LogException(e, targets[i]);
                    }
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            Repaint();
        }
    }
}
