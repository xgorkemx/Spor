using System.IO;
using UnityEditor;
using UnityEngine;

namespace CityBuilder.EditorTools
{
    /// <summary>File locations shared by the world build steps.</summary>
    public static class BuildPaths
    {
        public static string ProjectRoot => Directory.GetParent(Application.dataPath).FullName;
        public static string WorldData => Path.Combine(ProjectRoot, "WorldData");
        public static string UnityData => Path.Combine(WorldData, "unity");
        public static string Models => Path.Combine(WorldData, "models");

        public const string Generated = "Assets/CityBuilder/Generated";
        public const string GeneratedSettings = Generated + "/Settings";
        public const string GeneratedTerrain = Generated + "/Terrain";
        public const string GeneratedVegetation = Generated + "/Vegetation";
        public const string GeneratedWater = Generated + "/Water";
        public const string GeneratedScenes = Generated + "/Scenes";
        public const string WorldScene = GeneratedScenes + "/World.unity";

        public const string GroundTextures = Generated + "/Textures/Ground";
        public const string BarkTextures = Generated + "/Textures/Bark";
        public const string Cards = "Assets/CityBuilder/Art/Vegetation/Cards";

        public const string FoliageShaderPath = "Assets/CityBuilder/Shaders/Foliage.shader";
        public const string WaterShaderPath = "Assets/CityBuilder/Shaders/Water.shader";

        public const string UrpPackage = "Packages/com.unity.render-pipelines.universal";
    }

    public static class AssetUtil
    {
        /// <summary>Creates every missing folder of an "Assets/..." path.</summary>
        public static void EnsureFolder(string assetPath)
        {
            assetPath = assetPath.Replace('\\', '/').TrimEnd('/');
            if (AssetDatabase.IsValidFolder(assetPath)) return;
            string parent = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(assetPath));
        }

        /// <summary>Saves a new asset, replacing any existing asset at the path.</summary>
        public static T Save<T>(T obj, string assetPath) where T : Object
        {
            EnsureFolder(Path.GetDirectoryName(assetPath));
            if (AssetDatabase.LoadAssetAtPath<Object>(assetPath) != null)
                AssetDatabase.DeleteAsset(assetPath);
            AssetDatabase.CreateAsset(obj, assetPath);
            return obj;
        }

        public enum TexKind { Color, ColorAlpha, Normal, Linear, LinearAlpha }

        /// <summary>
        /// Applies import settings explicitly (does not rely on an AssetPostprocessor having run)
        /// and returns the texture. Reimports only when something changed.
        /// </summary>
        public static Texture2D Texture(string assetPath, TexKind kind, int maxSize = 2048,
            TextureWrapMode wrap = TextureWrapMode.Repeat, float alphaCoverageRef = -1f)
        {
            var imp = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (imp == null)
            {
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                imp = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            }
            if (imp == null)
            {
                Debug.LogError("[Build] texture not found: " + assetPath);
                return null;
            }
            bool changed = false;
            void Set<TV>(TV current, TV wanted, System.Action<TV> setter)
            {
                if (!Equals(current, wanted)) { setter(wanted); changed = true; }
            }
            var type = kind == TexKind.Normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            Set(imp.textureType, type, v => imp.textureType = v);
            bool srgb = kind == TexKind.Color || kind == TexKind.ColorAlpha;
            Set(imp.sRGBTexture, srgb, v => imp.sRGBTexture = v);
            bool alpha = kind == TexKind.ColorAlpha || kind == TexKind.LinearAlpha;
            Set(imp.alphaSource, alpha ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None, v => imp.alphaSource = v);
            Set(imp.alphaIsTransparency, kind == TexKind.ColorAlpha, v => imp.alphaIsTransparency = v);
            Set(imp.mipmapEnabled, true, v => imp.mipmapEnabled = v);
            Set(imp.wrapMode, wrap, v => imp.wrapMode = v);
            Set(imp.maxTextureSize, maxSize, v => imp.maxTextureSize = v);
            Set(imp.anisoLevel, 8, v => imp.anisoLevel = v);
            Set(imp.textureCompression, TextureImporterCompression.CompressedHQ, v => imp.textureCompression = v);
            Set(imp.isReadable, false, v => imp.isReadable = v);
            bool coverage = alphaCoverageRef > 0f;
            Set(imp.mipMapsPreserveCoverage, coverage, v => imp.mipMapsPreserveCoverage = v);
            if (coverage) Set(imp.alphaTestReferenceValue, alphaCoverageRef, v => imp.alphaTestReferenceValue = v);
            if (changed) imp.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        /// <summary>Loads a shader and reports compile errors found at import (with a fallback).</summary>
        public static Shader ShaderChecked(string assetPath, string fallbackName)
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(assetPath);
            if (shader == null)
            {
                Debug.LogError($"[Build] shader missing: {assetPath}, using {fallbackName}");
                return Shader.Find(fallbackName);
            }
            var messages = ShaderUtil.GetShaderMessages(shader);
            bool hasError = ShaderUtil.ShaderHasError(shader);
            foreach (var m in messages)
            {
                string line = $"[Build] shader {shader.name} ({m.platform}) {m.file}:{m.line}: {m.message} {m.messageDetails}";
                if (m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error) Debug.LogError(line);
                else Debug.LogWarning(line);
            }
            // In batch mode with -nographics the device is Null and isSupported can be false for every
            // shader, so only real compile errors trigger the fallback there.
            bool nullDevice = SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null;
            if (!hasError && !shader.isSupported && nullDevice)
                Debug.LogWarning($"[Build] shader {shader.name}: isSupported=false on the Null graphics device (batch mode) - keeping it");
            if (hasError || (!shader.isSupported && !nullDevice))
            {
                Debug.LogError($"[Build] shader {shader.name} has errors or is unsupported - falling back to {fallbackName}");
                return Shader.Find(fallbackName);
            }
            Debug.Log($"[Build] shader OK: {shader.name}");
            return shader;
        }
    }
}
