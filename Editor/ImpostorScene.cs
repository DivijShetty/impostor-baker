using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ImpostorBaker
{
    /// <summary>Swaps placed prefabs in the open scenes. Supports Undo and never saves the scene.</summary>
    public static class ImpostorScene
    {
        /// <summary>Finds placed copies of a prefab. Copies nested inside other prefabs are left out, because they belong to that prefab.</summary>
        public static List<GameObject> FindInstances(GameObject prefab)
        {
            var found = new List<GameObject>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var t in scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Transform>(true)))
                    if (PrefabUtility.IsOutermostPrefabInstanceRoot(t.gameObject) && PrefabUtility.GetCorrespondingObjectFromSource(t.gameObject) == prefab)
                        found.Add(t.gameObject);
            }
            return found;
        }

        /// <summary>Replaces placed copies of one prefab with another. Keeps position, name, parent and overrides.</summary>
        public static int Replace(GameObject from, GameObject to)
        {
            var instances = FindInstances(from);
            if (instances.Count == 0) return 0;
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Replace with impostors");
            int group = Undo.GetCurrentGroup();
            var options = new PrefabReplacingSettings
            {
                objectMatchMode = ObjectMatchMode.ByHierarchy,
                prefabOverridesOptions = PrefabOverridesOptions.KeepAllPossibleOverrides,
                changeRootNameToAssetName = false,
                logInfo = false
            };
            foreach (var instance in instances)
                PrefabUtility.ReplacePrefabAssetOfPrefabInstance(instance, to, options, InteractionMode.UserAction);
            Undo.CollapseUndoOperations(group);
            return instances.Count;
        }
    }
}
