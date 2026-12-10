using System.Collections;
using System.IO;
using CityBuilder.World;
using UnityEngine;

namespace CityBuilder.DebugTools
{
    /// <summary>
    /// Unattended screenshot tour. Only active when the player is started with
    ///   -cbCapture &lt;folder&gt; [-cbFrames N]
    /// It visits the fly camera's points of interest (keys 1-6), lets streaming settle for N frames,
    /// saves one PNG per point plus an evening shot, logs the frame times, then quits.
    /// Normal play is unaffected.
    /// </summary>
    public class AutoCapture : MonoBehaviour
    {
        string _dir;
        int _settleFrames = 24;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Init()
        {
            string dir = Arg("-cbCapture");
            if (string.IsNullOrEmpty(dir)) return;
            var go = new GameObject("AutoCapture");
            var ac = go.AddComponent<AutoCapture>();
            ac._dir = dir;
            if (int.TryParse(Arg("-cbFrames"), out int f) && f > 0) ac._settleFrames = f;
        }

        static string Arg(string name)
        {
            var args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            return null;
        }

        IEnumerator Start()
        {
            Directory.CreateDirectory(_dir);
            var fly = FindFirstObjectByType<DebugFlyCamera>();
            var overlay = FindFirstObjectByType<DebugOverlay>();
            var env = FindFirstObjectByType<CityBuilder.Environment.EnvironmentController>();
            if (overlay != null) overlay.enabled = false;
            if (fly == null)
            {
                Debug.LogError("[Capture] DebugFlyCamera not found");
                Application.Quit(2);
                yield break;
            }
            fly.enabled = false; // keep the pose fixed while capturing

            for (int f = 0; f < _settleFrames; f++) yield return null;

            for (int i = 0; i < DebugFlyCamera.PoiNames.Length; i++)
            {
                yield return Shot(fly, env, i, 10.5f, $"{i + 1}_{Slug(DebugFlyCamera.PoiNames[i])}.png");
            }
            yield return Shot(fly, env, 0, 18.4f, "7_sehir_aksam.png");

            Debug.Log("[Capture] done");
            Application.Quit(0);
        }

        IEnumerator Shot(DebugFlyCamera fly, CityBuilder.Environment.EnvironmentController env, int poi, float hour, string file)
        {
            fly.JumpTo(poi);
            if (env != null) { env.timeOfDay = hour; env.Apply(); }
            float t0 = Time.realtimeSinceStartup;
            for (int f = 0; f < _settleFrames; f++) yield return null;
            float ms = (Time.realtimeSinceStartup - t0) * 1000f / _settleFrames;
            yield return new WaitForEndOfFrame();
            string path = Path.Combine(_dir, file);
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Destroy(tex);
            Debug.Log($"[Capture] {file}: {ms:0} ms/frame, vegetation visible {VegetationStats()}");
        }

        static string VegetationStats()
        {
            return $"{CityBuilder.Vegetation.VegetationRenderer.VisibleInstances}/{CityBuilder.Vegetation.VegetationRenderer.TotalInstances}, " +
                   $"draw calls {CityBuilder.Vegetation.VegetationRenderer.DrawCalls}";
        }

        static string Slug(string s) => s.ToLowerInvariant().Replace(' ', '_');
    }
}
