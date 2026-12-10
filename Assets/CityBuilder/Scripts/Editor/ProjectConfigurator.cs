using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace CityBuilder.EditorTools
{
    /// <summary>
    /// Player settings, URP pipeline asset (created from code, so no hand-written YAML is
    /// needed) and quality settings.
    /// </summary>
    public static class ProjectConfigurator
    {
        public static UniversalRenderPipelineAsset Configure()
        {
            // ---- player ----
            PlayerSettings.companyName = "CityBuilder";
            PlayerSettings.productName = "CityBuilder World";
            if (PlayerSettings.colorSpace != ColorSpace.Linear)
                PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.fullScreenMode = FullScreenMode.FullScreenWindow;
            PlayerSettings.defaultIsNativeResolution = true;
            PlayerSettings.runInBackground = true;
            PlayerSettings.usePlayerLog = true;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,
                new[] { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.Direct3D12, GraphicsDeviceType.Vulkan });
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
            PlayerSettings.SetApiCompatibilityLevel(NamedBuildTarget.Standalone, ApiCompatibilityLevel.NET_Standard);
            PlayerSettings.gpuSkinning = true;

            // ---- URP asset ----
            AssetUtil.EnsureFolder(BuildPaths.GeneratedSettings);
            string rendererPath = BuildPaths.GeneratedSettings + "/URP_Renderer.asset";
            string assetPath = BuildPaths.GeneratedSettings + "/URP_Pipeline.asset";

            var rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
            rendererData.postProcessData = AssetDatabase.LoadAssetAtPath<PostProcessData>(
                BuildPaths.UrpPackage + "/Runtime/Data/PostProcessData.asset");
            if (rendererData.postProcessData == null)
                Debug.LogWarning("[Build] default URP PostProcessData not found - post processing may be disabled");
            AssetUtil.Save(rendererData, rendererPath);
            ResourceReloader.TryReloadAllNullIn(rendererData, BuildPaths.UrpPackage);

            var urp = UniversalRenderPipelineAsset.Create(rendererData);
            urp.supportsCameraDepthTexture = true;   // water absorption / shore foam
            urp.supportsCameraOpaqueTexture = true;  // water refraction
            urp.supportsHDR = true;
            urp.msaaSampleCount = 1;                 // SMAA on the camera instead (cheaper with dense foliage)
            urp.renderScale = 1f;
            urp.shadowDistance = 450f;
            urp.shadowCascadeCount = 4;
            urp.cascade4Split = new Vector3(0.045f, 0.13f, 0.36f);
            urp.mainLightShadowmapResolution = 4096;
            urp.shadowDepthBias = 1.0f;
            urp.shadowNormalBias = 0.8f;
            urp.additionalLightsRenderingMode = LightRenderingMode.PerPixel;
            urp.colorGradingMode = ColorGradingMode.HighDynamicRange;
            urp.useSRPBatcher = true;
            AssetUtil.Save(urp, assetPath);

            // properties with internal setters
            var so = new SerializedObject(urp);
            SetBool(so, "m_SoftShadowsSupported", true);
            SetBool(so, "m_MainLightShadowsSupported", true);
            SetBool(so, "m_AnyShadowsSupported", true);
            SetInt(so, "m_SoftShadowQuality", 3); // High
            SetBool(so, "m_SupportsTerrainHoles", false);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(urp);
            EditorUtility.SetDirty(rendererData);

            GraphicsSettings.defaultRenderPipeline = urp;
            var current = QualitySettings.GetQualityLevel();
            for (int i = 0; i < QualitySettings.names.Length; i++)
            {
                QualitySettings.SetQualityLevel(i, false);
                QualitySettings.renderPipeline = urp;
                QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
                QualitySettings.lodBias = 1.5f;
                QualitySettings.vSyncCount = 1;
            }
            QualitySettings.SetQualityLevel(current, false);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Build] URP asset ready: {assetPath} (quality levels: {QualitySettings.names.Length})");
            return urp;
        }

        static void SetBool(SerializedObject so, string name, bool v)
        {
            var p = so.FindProperty(name);
            if (p != null) p.boolValue = v;
            else Debug.LogWarning("[Build] URP property not found: " + name);
        }

        static void SetInt(SerializedObject so, string name, int v)
        {
            var p = so.FindProperty(name);
            if (p != null) p.intValue = v;
            else Debug.LogWarning("[Build] URP property not found: " + name);
        }
    }
}
