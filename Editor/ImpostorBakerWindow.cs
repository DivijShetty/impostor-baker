using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ImpostorBaker
{
    public sealed class ImpostorBakerWindow : EditorWindow
    {
        [SerializeField] List<GameObject> prefabs = new List<GameObject>();
        [SerializeField] ImpostorBakeSettings settings = new ImpostorBakeSettings();
        [SerializeField] bool showCustom;
        [NonSerialized] readonly List<(MessageType type, string text, UnityEngine.Object asset)> log = new List<(MessageType, string, UnityEngine.Object)>();
        SerializedObject serialized;
        Vector2 scroll;

        static readonly int[] Sizes = { 256, 512, 1024, 2048, 4096 };
        static readonly int[] Angles = { 4, 6, 8, 12, 16 };

        [MenuItem("Tools/Impostor Baker")]
        static void Open() => GetWindow<ImpostorBakerWindow>("Impostor Baker").minSize = new Vector2(360, 420);

        void OnEnable() => serialized = new SerializedObject(this);

        void OnGUI()
        {
            serialized.Update();
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.PropertyField(serialized.FindProperty(nameof(prefabs)), true);
            if (GUILayout.Button("Add selected prefabs"))
            {
                serialized.ApplyModifiedProperties();
                Undo.RecordObject(this, "Add prefabs");
                prefabs.AddRange(Selection.gameObjects.Where(g => PrefabUtility.IsPartOfPrefabAsset(g) && !prefabs.Contains(g)));
                prefabs.RemoveAll(p => p == null);
                serialized.Update();
            }

            EditorGUILayout.Space();
            Draw("type");
            bool crossed = settings.type == ImpostorType.CrossedPlanes;
            if (crossed) EditorGUILayout.IntSlider(Property("planes"), 2, 4);
            else { Popup("angles", Angles); Draw("blendAngles"); }
            Popup("atlasSize", Sizes);
            EditorGUILayout.IntSlider(Property("padding"), 0, 32);
            Draw("alphaCutoff");
            Draw("castShadows");

            EditorGUILayout.Space();
            Draw("transitionHeight");
            Draw("cullHeight");
            Draw("crossFade");
            Draw("outputFolder");
            showCustom = EditorGUILayout.Foldout(showCustom, "Custom shaders", true);
            if (showCustom) { Draw("colourProperties"); Draw("normalProperties"); }
            serialized.ApplyModifiedProperties();

            EditorGUILayout.Space();
            var targets = prefabs.Where(p => p != null).Distinct().ToList();
            using (new EditorGUI.DisabledScope(targets.Count == 0 || EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button(targets.Count > 1 ? $"Bake {targets.Count} prefabs" : "Bake", GUILayout.Height(30)))
                {
                    BakeAll(targets);
                    GUIUtility.ExitGUI();
                }

            foreach (var entry in log)
            {
                EditorGUILayout.HelpBox(entry.text, entry.type);
                if (entry.asset != null) EditorGUILayout.ObjectField(entry.asset, typeof(GameObject), false);
            }
            EditorGUILayout.EndScrollView();
        }

        SerializedProperty Property(string name) => serialized.FindProperty(nameof(settings)).FindPropertyRelative(name);
        void Draw(string name) => EditorGUILayout.PropertyField(Property(name), true);

        void Popup(string name, int[] values)
        {
            var p = Property(name);
            EditorGUILayout.IntPopup(p, values.Select(v => new GUIContent(v.ToString())).ToArray(), values);
        }

        void BakeAll(List<GameObject> targets)
        {
            log.Clear();
            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Impostor Baker", targets[i].name, i / (float)targets.Count))
                    {
                        log.Add((MessageType.Warning, $"Cancelled. {targets.Count - i} prefabs were not baked.", null));
                        break;
                    }
                    try
                    {
                        var r = Baker.Bake(targets[i], settings);
                        log.Add((MessageType.Info, $"{r.source.name}: {settings.FrameCount} pictures, {r.fill:P0} of the atlas is solid.", r.prefab));
                        foreach (var w in r.warnings) log.Add((MessageType.Warning, $"{r.source.name}: {w}", null));
                    }
                    catch (Exception e)
                    {
                        log.Add((MessageType.Error, $"{targets[i].name}: {e.Message}", null));
                        Debug.LogException(e, targets[i]);
                    }
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
        }
    }
}
