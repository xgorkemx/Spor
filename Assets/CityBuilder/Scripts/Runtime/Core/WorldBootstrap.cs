using CityBuilder.Vegetation;
using CityBuilder.World;
using UnityEngine;

namespace CityBuilder.Core
{
    /// <summary>
    /// Entry point of the world scene: frame pacing, start-up diagnostics written to
    /// Player.log (so problems on other PCs can be reported), periodic performance log,
    /// Esc to quit.
    /// </summary>
    [DefaultExecutionOrder(-200)]
    public class WorldBootstrap : MonoBehaviour
    {
        public int targetFrameRate = -1;
        public bool vSync = true;
        [Tooltip("Seconds between performance lines in Player.log (0 = off).")]
        public float perfLogInterval = 15f;

        float _timer, _frames, _worst;

        void Awake()
        {
            Application.targetFrameRate = targetFrameRate;
            QualitySettings.vSyncCount = vSync ? 1 : 0;
            Debug.Log($"[World] Unity {Application.unityVersion}, {SystemInfo.operatingSystem}\n" +
                      $"[World] GPU {SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsDeviceType} {SystemInfo.graphicsDeviceVersion}), " +
                      $"VRAM {SystemInfo.graphicsMemorySize} MB, CPU {SystemInfo.processorType} x{SystemInfo.processorCount}, " +
                      $"RAM {SystemInfo.systemMemorySize} MB, screen {Screen.width}x{Screen.height}");
        }

        void Start()
        {
            var wi = WorldInfo.Instance;
            var grid = TerrainGrid.Instance;
            string size = wi != null && wi.description != null
                ? $"{wi.description.playableHalfExtent * 2f / 1000f:0.#} km playable, {wi.description.worldSize / 1000f:0.#} km total"
                : "unknown size";
            int tiles = 0;
            if (grid != null) foreach (var _ in grid.AllTiles()) tiles++;
            Debug.Log($"[World] ready: {size}, {tiles} terrain tiles, {VegetationRenderer.TotalInstances} vegetation instances");
        }

        void Update()
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                Debug.Log("[World] quit requested");
                Application.Quit();
            }
            if (perfLogInterval <= 0f) return;
            float dt = Time.unscaledDeltaTime;
            _timer += dt;
            _frames++;
            _worst = Mathf.Max(_worst, dt);
            if (_timer >= perfLogInterval)
            {
                var cam = Camera.main;
                Vector3 p = cam != null ? cam.transform.position : Vector3.zero;
                Debug.Log($"[Perf] avg {_frames / _timer:0.0} fps, worst {_worst * 1000f:0.0} ms, " +
                          $"veg {VegetationRenderer.VisibleInstances}/{VegetationRenderer.TotalInstances} ({VegetationRenderer.DrawCalls} draws), " +
                          $"cam ({p.x:0},{p.y:0},{p.z:0})");
                _timer = 0f;
                _frames = 0f;
                _worst = 0f;
            }
        }
    }
}
