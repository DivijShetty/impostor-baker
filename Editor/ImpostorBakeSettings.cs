using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImpostorBaker
{
    public enum ImpostorType
    {
        /// <summary>Fixed quads that cross in the middle. Cheapest shading, best for bushes and small plants.</summary>
        CrossedPlanes,
        /// <summary>One quad that turns around the vertical axis and shows the closest baked angle.</summary>
        MultiAngleBillboard,
        /// <summary>One quad that faces the camera from any side or from above, blending the three closest pictures.</summary>
        Octahedral
    }

    /// <summary>What is being baked.</summary>
    public enum ImpostorPreset { Tree, Bush, Prop, Aerial }

    /// <summary>What it has to run on.</summary>
    public enum ImpostorQuality { Mobile, Balanced, High }

    [Serializable]
    public sealed class ImpostorBakeSettings
    {
        public ImpostorType type = ImpostorType.MultiAngleBillboard;
        [Tooltip("Number of directions photographed around the object.")]
        public int angles = 16;
        [Tooltip("Number of crossing planes. Each plane is photographed from both sides.")]
        public int planes = 2;
        [Tooltip("Pictures along each side of the grid. 9 makes 81 pictures, from the horizon up. Odd numbers include one from straight above.")]
        public int gridSide = 9;
        [Tooltip("Uses baked depth to line the picture up with the real object. Reads more textures: 4 instead of 2 for billboards, 9 instead of 6 for octahedral.")]
        public bool parallax = true;
        [Tooltip("Keeps thin leaves crisp at a distance. Too much makes them shimmer.")]
        [Range(0f, 2f)] public float sharpness = 0.7f;
        [Tooltip("Width and height of each texture atlas, in pixels.")]
        public int atlasSize = 1024;
        [Tooltip("Empty pixels around every picture, so neighbours do not bleed into each other.")]
        public int padding = 4;
        [Range(0.05f, 0.95f)] public float alphaCutoff = 0.4f;
        [Tooltip("Blends the two closest angles. Smoother when the camera circles the object, but blurs thin leaves and turns parallax off. Reads twice as many textures.")]
        public bool blendAngles;
        [Tooltip("Cuts empty corners off the mesh. Uses a few more vertices to save many transparent pixels.")]
        public bool tightMesh = true;
        [Tooltip("Off is cheaper. Distant shadows are usually outside the shadow distance anyway.")]
        public bool castShadows;
        [Tooltip("The impostor takes over when the object is smaller than this fraction of the screen height.")]
        [Range(0.01f, 0.9f)] public float transitionHeight = 0.15f;
        [Tooltip("The object disappears below this fraction of the screen height.")]
        [Range(0f, 0.2f)] public float cullHeight = 0.01f;
        [Tooltip("Dissolves the mesh into the impostor. The source shader must support LOD cross-fade too.")]
        public bool crossFade = true;
        [Tooltip("How long the dissolve lasts as the camera moves away. 0.75 starts it when the object is 75% larger on screen than at the switch. Both versions are drawn meanwhile. 0 uses a short timed fade, which terrain trees skip.")]
        [Range(0f, 2f)] public float fadeRange = 0.75f;
        [Tooltip("Compares the impostor with the real object at the switch and adjusts its alpha cutoff and tint until leaf cover and colour match. Adds a second or two to each bake.")]
        public bool matchSource = true;
        public string outputFolder = "Assets/Impostors";
        [Tooltip("Colour texture property names to try first, for custom shaders.")]
        public List<string> colourProperties = new List<string>();
        [Tooltip("Normal map property names to try first, for custom shaders.")]
        public List<string> normalProperties = new List<string>();

        /// <summary>Good starting settings for one kind of object and target device.</summary>
        public static ImpostorBakeSettings For(ImpostorPreset preset, ImpostorQuality quality = ImpostorQuality.Balanced)
        {
            var s = new ImpostorBakeSettings();
            s.Apply(preset, quality);
            return s;
        }

        /// <summary>Applies a preset. Keeps the output folder and custom shader names.</summary>
        public void Apply(ImpostorPreset preset, ImpostorQuality quality)
        {
            bool bush = preset == ImpostorPreset.Bush;
            type = bush ? ImpostorType.CrossedPlanes : ImpostorType.MultiAngleBillboard;
            planes = quality == ImpostorQuality.High ? 3 : 2;
            angles = quality == ImpostorQuality.High ? 32 : quality == ImpostorQuality.Balanced ? 16 : 8;
            atlasSize = quality == ImpostorQuality.Mobile ? 512 : quality == ImpostorQuality.Balanced ? 1024 : 2048;
            if (bush) atlasSize /= 2;
            if (preset == ImpostorPreset.Aerial)
            {
                type = ImpostorType.Octahedral;
                atlasSize *= 2; // the same area holds many more pictures
                gridSide = quality == ImpostorQuality.Mobile ? 7 : quality == ImpostorQuality.Balanced ? 9 : 13;
            }
            padding = atlasSize >= 1024 ? 4 : 2;
            alphaCutoff = preset == ImpostorPreset.Prop ? 0.5f : 0.4f;
            blendAngles = false; // parallax matches the real object better for the same number of texture reads
            parallax = preset == ImpostorPreset.Aerial || quality != ImpostorQuality.Mobile;
            sharpness = 0.7f;
            castShadows = quality == ImpostorQuality.High;
            tightMesh = true;
            crossFade = true;
            fadeRange = 0.75f;
            matchSource = true;
            transitionHeight = bush ? 0.08f : quality == ImpostorQuality.High ? 0.1f : 0.15f;
            cullHeight = bush ? 0.02f : 0.01f;
        }

        public int FrameCount => type == ImpostorType.CrossedPlanes ? planes * 2 : type == ImpostorType.Octahedral ? gridSide * gridSide : angles;

        public void Validate()
        {
            if (type == ImpostorType.CrossedPlanes && (planes < 2 || planes > 4))
                throw new ArgumentException("Planes must be between 2 and 4.");
            if (type == ImpostorType.MultiAngleBillboard && (angles < 1 || angles > 32))
                throw new ArgumentException("Angles must be between 1 and 32.");
            if (type == ImpostorType.Octahedral && (gridSide < 3 || gridSide > 16))
                throw new ArgumentException("Grid side must be between 3 and 16.");
            if (atlasSize < 128 || atlasSize > 4096 || !Mathf.IsPowerOfTwo(atlasSize))
                throw new ArgumentException("Atlas size must be a power of two from 128 to 4096.");
            if (padding < 0 || padding > 32) throw new ArgumentException("Padding must be between 0 and 32.");
            if (cullHeight >= transitionHeight)
                throw new ArgumentException("Cull height must be smaller than transition height.");
            if (string.IsNullOrEmpty(outputFolder) || !(outputFolder == "Assets" || outputFolder.StartsWith("Assets/")) || outputFolder.Contains(".."))
                throw new ArgumentException("The output folder must be inside Assets.");
        }
    }

    public sealed class ImpostorBakeResult
    {
        public GameObject source;
        public GameObject prefab;
        public Mesh mesh;
        public Material material;
        public Texture2D colour;
        public Texture2D normal;
        /// <summary>Fraction of the drawn area that is solid. Low values mean more wasted transparent pixels.</summary>
        public float fill;
        public Vector2Int grid;
        /// <summary>Pixels the impostor covers at the switch, compared with the real object. 1 is a perfect match, 0 means it was not measured.</summary>
        public float cover;
        /// <summary>Brightness of the impostor at the switch, compared with the real object. 1 is a perfect match, 0 means it was not measured.</summary>
        public float brightness;
        public readonly List<string> warnings = new List<string>();
    }
}
