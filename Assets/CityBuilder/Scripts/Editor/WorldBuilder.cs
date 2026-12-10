using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using CityBuilder.Core;
using CityBuilder.DebugTools;
using CityBuilder.Environment;
using CityBuilder.Vegetation;
using CityBuilder.World;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Debug = UnityEngine.Debug;

namespace CityBuilder.EditorTools
{
    /// <summary>
    /// Generates the whole PART 1 world inside Unity from WorldData/ (produced by Tools/)
    /// and builds the Windows player. Used by CI (GitHub Actions, GameCI) through
    /// -executeMethod CityBuilder.EditorTools.WorldBuilder.BuildWindowsCI, and from the
    /// editor menu "CityBuilder".
    /// </summary>
    public static class WorldBuilder
    {
        public class Report
        {
            public string sceneSummary;
            public int terrainTiles;
            public float worldSize, playable;
            public VegetationBuilder.Result vegetation;
            public double seconds;
        }

        [MenuItem("CityBuilder/1 - Dunyayi olustur (World.unity)")]
        public static void BuildWorldMenu()
        {
            var r = BuildWorld();
            EditorUtility.DisplayDialog("CityBuilder", r.sceneSummary, "Tamam");
        }

        [MenuItem("CityBuilder/2 - Windows .exe derle")]
        public static void BuildWindowsMenu()
        {
            string path = EditorUtility.SaveFilePanel("Windows build", "Build", "CityBuilder", "exe");
            if (string.IsNullOrEmpty(path)) return;
            BuildWorld();
            BuildPlayer(path);
        }

        /// <summary>CI entry point (GameCI unity-builder 'buildMethod').</summary>
        public static void BuildWindowsCI()
        {
            try
            {
                string exe = Arg("-customBuildPath");
                if (string.IsNullOrEmpty(exe)) exe = Path.Combine(BuildPaths.ProjectRoot, "Build", "Windows", "CityBuilder.exe");
                if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    exe = Path.Combine(exe, "CityBuilder.exe");
                var report = BuildWorld();
                bool ok = BuildPlayer(exe, report);
                EditorApplication.Exit(ok ? 0 : 1);
            }
            catch (Exception e)
            {
                Debug.LogError("[Build] FAILED: " + e);
                EditorApplication.Exit(1);
            }
        }

        /// <summary>Linux player of the already generated world (used to take in-game screenshots on a Linux machine).</summary>
        public static void BuildLinuxCI()
        {
            try
            {
                string path = Arg("-customBuildPath");
                if (string.IsNullOrEmpty(path)) path = Path.Combine(BuildPaths.ProjectRoot, "Build", "Linux", "CityBuilder.x86_64");
                Report report = null;
                if (AssetDatabase.LoadAssetAtPath<SceneAsset>(BuildPaths.WorldScene) == null) report = BuildWorld();
                bool ok = BuildPlayer(path, report, BuildTarget.StandaloneLinux64);
                EditorApplication.Exit(ok ? 0 : 1);
            }
            catch (Exception e)
            {
                Debug.LogError("[Build] FAILED: " + e);
                EditorApplication.Exit(1);
            }
        }

        static string Arg(string name)
        {
            var args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            return null;
        }

        public static Report BuildWorld()
        {
            var sw = Stopwatch.StartNew();
            Debug.Log("[Build] ===== CityBuilder PART 1 world build =====");
            if (!Directory.Exists(BuildPaths.UnityData))
                throw new DirectoryNotFoundException("WorldData/unity not found. Run Tools/worldgen/generate_world.py and export_unity.py first.");

            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            ProjectConfigurator.Configure();
            var foliage = AssetUtil.ShaderChecked(BuildPaths.FoliageShaderPath, "Universal Render Pipeline/Lit");
            var water = AssetUtil.ShaderChecked(BuildPaths.WaterShaderPath, "Universal Render Pipeline/Lit");

            var world = TerrainBuilder.LoadDescription();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // ---- lighting settings (no baking needed: tri-light ambient + realtime sun) ----
            AssetUtil.EnsureFolder(BuildPaths.GeneratedSettings);
            var ls = new LightingSettings { name = "WorldLighting", bakedGI = false, realtimeGI = false };
            AssetUtil.Save(ls, BuildPaths.GeneratedSettings + "/WorldLighting.lighting");
            Lightmapping.lightingSettings = ls;

            // ---- world root ----
            var worldGo = new GameObject("World");
            var info = worldGo.AddComponent<WorldInfo>();
            info.description = world;
            worldGo.AddComponent<WorldBootstrap>();
            var grid = worldGo.AddComponent<TerrainGrid>();

            var terrainRoot = new GameObject("Terrain");
            terrainRoot.transform.SetParent(worldGo.transform, false);
            var terrain = TerrainBuilder.Build(world, terrainRoot.transform, foliage);
            grid.tileSize = terrain.tileSize;
            grid.gridOrigin = terrain.origin;
            grid.tilesX = terrain.tilesX;
            grid.tilesZ = terrain.tilesZ;
            grid.tiles = terrain.tiles.ToArray();
            info.terrains = terrain.tiles.ToList();

            WaterBuilder.Build(world, worldGo.transform, water);

            var veg = VegetationBuilder.Build(foliage);
            var vegGo = new GameObject("Vegetation");
            vegGo.transform.SetParent(worldGo.transform, false);
            var vr = vegGo.AddComponent<VegetationRenderer>();
            vr.database = veg.database;

            // ---- environment ----
            var envGo = new GameObject("Environment");
            var sunGo = new GameObject("Sun");
            sunGo.transform.SetParent(envGo.transform, false);
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.92f;
            sun.intensity = 2f;

            var sky = new Material(Shader.Find("Skybox/Procedural")) { name = "Sky_Procedural" };
            sky.SetFloat("_SunDisk", 2f);
            sky.SetFloat("_SunSize", 0.035f);
            sky.SetFloat("_SunSizeConvergence", 6f);
            sky.SetFloat("_AtmosphereThickness", 1f);
            sky.SetColor("_SkyTint", new Color(0.5f, 0.5f, 0.52f));
            sky.SetColor("_GroundColor", new Color(0.36f, 0.38f, 0.40f));
            sky.SetFloat("_Exposure", 1.25f);
            AssetUtil.Save(sky, BuildPaths.GeneratedSettings + "/Sky_Procedural.mat");

            var volumeGo = new GameObject("PostProcessVolume");
            volumeGo.transform.SetParent(envGo.transform, false);
            var volume = volumeGo.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 0;
            volume.sharedProfile = BuildVolumeProfile();

            var probeGo = new GameObject("SkyReflectionProbe");
            probeGo.transform.SetParent(envGo.transform, false);
            probeGo.transform.position = new Vector3(0f, 200f, 0f);
            var probe = probeGo.AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Realtime;
            probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
            probe.cullingMask = 0;            // sky only: cheap, updated when the time of day changes
            probe.clearFlags = ReflectionProbeClearFlags.Skybox;
            probe.size = new Vector3(30000f, 8000f, 30000f);
            probe.resolution = 128;
            probe.hdr = true;
            probe.importance = 0;

            var env = envGo.AddComponent<EnvironmentController>();
            env.sun = sun;
            env.skybox = sky;
            env.postVolume = volume;
            env.skyProbe = probe;
            env.sunIntensity = 2.1f;
            env.timeOfDay = 10.5f;
            RenderSettings.skybox = sky;
            RenderSettings.sun = sun;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            env.Apply();

            // ---- camera ----
            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.5f;
            cam.farClipPlane = 14000f;
            cam.fieldOfView = 60f;
            cam.allowHDR = true;
            cam.allowMSAA = false;
            cam.useOcclusionCulling = true;
            camGo.AddComponent<AudioListener>();
            var camData = cam.GetUniversalAdditionalCameraData();
            camData.renderPostProcessing = true;
            camData.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            camData.antialiasingQuality = AntialiasingQuality.High;
            camData.renderShadows = true;
            var fly = camGo.AddComponent<DebugFlyCamera>();
            var overlay = camGo.AddComponent<CityBuilder.DebugTools.DebugOverlay>();
            overlay.flyCamera = fly;
            overlay.vegetation = vr;
            camGo.transform.position = new Vector3(150f, 110f, -1000f);
            camGo.transform.LookAt(new Vector3(150f, 25f, -252f));
            vr.targetCamera = cam;

            AssetUtil.EnsureFolder(BuildPaths.GeneratedScenes);
            if (!EditorSceneManager.SaveScene(scene, BuildPaths.WorldScene))
                throw new Exception("could not save " + BuildPaths.WorldScene);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(BuildPaths.WorldScene, true) };
            AssetDatabase.SaveAssets();

            sw.Stop();
            var report = new Report
            {
                terrainTiles = terrain.tiles.Count,
                worldSize = world.worldSize,
                playable = world.playableHalfExtent * 2f,
                vegetation = veg,
                seconds = sw.Elapsed.TotalSeconds,
            };
            var sb = new StringBuilder();
            sb.AppendLine($"World: {world.worldSize / 1000f:0.###} km x {world.worldSize / 1000f:0.###} km " +
                          $"({world.playableHalfExtent * 2f / 1000f:0.###} km playable), {terrain.tiles.Count} terrain tiles");
            sb.AppendLine($"Heights {world.heightMin:0.0} .. {world.heightMax:0.0} m, sea level {world.seaLevel} m");
            sb.AppendLine($"Buildable {world.stats.buildableKm2Playable:0.00} km2, forest {world.stats.forestKm2Playable:0.00} km2, " +
                          $"water {world.stats.waterKm2Playable:0.00} km2 (playable area)");
            sb.AppendLine($"Vegetation: {veg.total} instances (" + string.Join(", ", veg.placed.Select(kv => $"{kv.Key} {kv.Value}")) + ")");
            sb.AppendLine($"Rivers: {world.rivers?.Length ?? 0}, lakes: {world.lakes?.Length ?? 0}, zones: " +
                          string.Join(", ", (world.zones ?? new ZoneInfo[0]).Select(z => z.name)));
            sb.AppendLine($"Generated in {sw.Elapsed.TotalSeconds:0.0} s");
            report.sceneSummary = sb.ToString();
            Debug.Log("[Build] world done:\n" + report.sceneSummary);
            return report;
        }

        static VolumeProfile BuildVolumeProfile()
        {
            string path = BuildPaths.GeneratedSettings + "/PostProcessProfile.asset";
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetUtil.Save(profile, path);

            var tm = profile.Add<Tonemapping>(true);
            tm.mode.Override(TonemappingMode.ACES);
            var bloom = profile.Add<Bloom>(true);
            bloom.intensity.Override(0.3f);
            bloom.threshold.Override(1.1f);
            bloom.scatter.Override(0.6f);
            var ca = profile.Add<ColorAdjustments>(true);
            ca.postExposure.Override(0.2f);
            ca.contrast.Override(8f);
            ca.saturation.Override(6f);
            var vig = profile.Add<Vignette>(true);
            vig.intensity.Override(0.16f);
            vig.smoothness.Override(0.45f);
            var wb = profile.Add<WhiteBalance>(true);
            wb.temperature.Override(3f);

            foreach (var c in profile.components)
            {
                c.name = c.GetType().Name;
                AssetDatabase.AddObjectToAsset(c, profile);
            }
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            return profile;
        }

        public static bool BuildPlayer(string exePath, Report world = null, BuildTarget target = BuildTarget.StandaloneWindows64)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(exePath));
            var opts = new BuildPlayerOptions
            {
                scenes = new[] { BuildPaths.WorldScene },
                locationPathName = exePath,
                target = target,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.None,
            };
            Debug.Log("[Build] building player: " + exePath);
            var report = BuildPipeline.BuildPlayer(opts);
            var s = report.summary;
            Debug.Log($"[Build] player result: {s.result}, {s.totalSize / (1024 * 1024)} MB, {s.totalTime.TotalSeconds:0} s, " +
                      $"errors {s.totalErrors}, warnings {s.totalWarnings}");
            if (s.result != BuildResult.Succeeded) return false;

            var txt = new StringBuilder();
            txt.AppendLine("CityBuilder - PART 1 dunya (Windows build)");
            txt.AppendLine($"Derleme: {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC, Unity {Application.unityVersion}");
            if (world != null) txt.AppendLine().Append(world.sceneSummary);
            txt.AppendLine();
            txt.AppendLine("Calistir: CityBuilder.exe");
            txt.AppendLine("Hata bildirmek icin log dosyasi:");
            txt.AppendLine("  %USERPROFILE%\\AppData\\LocalLow\\CityBuilder\\CityBuilder World\\Player.log");
            txt.AppendLine("Kontroller: oyunda F1 (yardim), F3 (istatistik), F12 (ekran goruntusu).");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(exePath), "BUILD_INFO.txt"), txt.ToString());
            return true;
        }
    }
}
