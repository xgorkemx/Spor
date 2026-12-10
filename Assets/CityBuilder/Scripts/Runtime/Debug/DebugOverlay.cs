using System.IO;
using System.Text;
using CityBuilder.Environment;
using CityBuilder.Vegetation;
using CityBuilder.World;
using UnityEngine;
using UnityEngine.Profiling;

namespace CityBuilder.DebugTools
{
    /// <summary>
    /// On-screen debug HUD (IMGUI, no UI assets needed) and debug hotkeys.
    ///   F1 help   F3 statistics   F12 screenshot   T day/night cycle   [ ] time of day
    ///   L vegetation LOD distance   O occlusion culling   G grass   V vsync
    /// Also counts errors/warnings from the log so problems are visible in the build.
    /// </summary>
    public class DebugOverlay : MonoBehaviour
    {
        public bool showStats = true;
        public bool showHelp = true;
        public DebugFlyCamera flyCamera;
        public VegetationRenderer vegetation;

        float _fpsSmoothed = 60f;
        float _worst, _worstShown;
        float _windowTimer;
        int _errors, _warnings;
        string _lastError = "";
        string _toast = "";
        float _toastUntil;
        GUIStyle _box, _label;
        readonly StringBuilder _sb = new StringBuilder(1024);
        static readonly float[] LodScales = { 0.5f, 0.75f, 1f, 1.5f };
        int _lodIndex = 2;

        void OnEnable() => Application.logMessageReceived += OnLog;
        void OnDisable() => Application.logMessageReceived -= OnLog;

        void OnLog(string condition, string stackTrace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
            {
                _errors++;
                _lastError = condition.Length > 160 ? condition.Substring(0, 160) + "..." : condition;
            }
            else if (type == LogType.Warning)
            {
                _warnings++;
            }
        }

        void Toast(string msg)
        {
            _toast = msg;
            _toastUntil = Time.unscaledTime + 3f;
            Debug.Log("[Debug] " + msg);
        }

        void Update()
        {
            float dt = Mathf.Max(1e-5f, Time.unscaledDeltaTime);
            _fpsSmoothed = Mathf.Lerp(_fpsSmoothed, 1f / dt, 0.05f);
            _worst = Mathf.Max(_worst, dt * 1000f);
            _windowTimer += dt;
            if (_windowTimer > 1f)
            {
                _worstShown = _worst;
                _worst = 0f;
                _windowTimer = 0f;
            }

            if (Input.GetKeyDown(KeyCode.F1)) showHelp = !showHelp;
            if (Input.GetKeyDown(KeyCode.F3)) showStats = !showStats;
            if (Input.GetKeyDown(KeyCode.F12)) TakeScreenshot();

            var env = EnvironmentController.Instance;
            if (env != null)
            {
                if (Input.GetKeyDown(KeyCode.T))
                {
                    env.autoCycle = !env.autoCycle;
                    Toast("Gun dongusu: " + (env.autoCycle ? "acik" : "kapali"));
                }
                if (Input.GetKey(KeyCode.LeftBracket)) env.timeOfDay = Mathf.Repeat(env.timeOfDay - Time.unscaledDeltaTime * 2f, 24f);
                if (Input.GetKey(KeyCode.RightBracket)) env.timeOfDay = Mathf.Repeat(env.timeOfDay + Time.unscaledDeltaTime * 2f, 24f);
            }
            if (vegetation != null)
            {
                if (Input.GetKeyDown(KeyCode.L))
                {
                    _lodIndex = (_lodIndex + 1) % LodScales.Length;
                    vegetation.lodDistanceScale = LodScales[_lodIndex];
                    Toast($"Bitki LOD mesafesi x{LodScales[_lodIndex]:0.##}");
                }
                if (Input.GetKeyDown(KeyCode.O))
                {
                    vegetation.occlusionCulling = !vegetation.occlusionCulling;
                    Toast("Arazi okluzyon ayiklama: " + (vegetation.occlusionCulling ? "acik" : "kapali"));
                }
            }
            if (Input.GetKeyDown(KeyCode.G) && TerrainGrid.Instance != null)
            {
                bool on = false;
                foreach (var t in TerrainGrid.Instance.AllTiles())
                {
                    t.drawTreesAndFoliage = !t.drawTreesAndFoliage;
                    on = t.drawTreesAndFoliage;
                }
                Toast("Cimen: " + (on ? "acik" : "kapali"));
            }
            if (Input.GetKeyDown(KeyCode.V))
            {
                QualitySettings.vSyncCount = QualitySettings.vSyncCount > 0 ? 0 : 1;
                Toast("VSync: " + (QualitySettings.vSyncCount > 0 ? "acik" : "kapali"));
            }
        }

        public void TakeScreenshot()
        {
            string dir = Path.Combine(Application.persistentDataPath, "Screenshots");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "citybuilder_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png");
            ScreenCapture.CaptureScreenshot(file);
            Toast("Ekran goruntusu: " + file);
        }

        void EnsureStyles()
        {
            if (_box != null) return;
            var bg = new Texture2D(1, 1);
            bg.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.55f));
            bg.Apply();
            _box = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 13, richText = true };
            _box.normal.background = bg;
            _box.normal.textColor = Color.white;
            _box.padding = new RectOffset(8, 8, 6, 6);
            _label = new GUIStyle(GUI.skin.label) { fontSize = 13, richText = true };
            _label.normal.textColor = Color.white;
        }

        void OnGUI()
        {
            EnsureStyles();
            float y = 8f;
            if (showStats)
            {
                _sb.Clear();
                var cam = Camera.main;
                _sb.AppendFormat("<b>CityBuilder - PART 1 dunya</b>   {0:0} FPS  ({1:0.0} ms, en kotu {2:0.0} ms)\n",
                    _fpsSmoothed, 1000f / Mathf.Max(1f, _fpsSmoothed), _worstShown);
                if (cam != null)
                {
                    var p = cam.transform.position;
                    float ground = TerrainGrid.Instance != null ? TerrainGrid.Instance.HeightAt(p.x, p.z, float.NaN) : float.NaN;
                    _sb.AppendFormat("Kamera: x {0:0} y {1:0} z {2:0}   zemin {3:0.0} m", p.x, p.y, p.z, ground);
                    var wi = WorldInfo.Instance;
                    if (wi != null)
                    {
                        string zone = wi.ZoneAt(p);
                        _sb.Append(wi.IsInsidePlayableArea(p) ? "   (oynanabilir alan)" : "   (arka plan)");
                        if (zone != null) _sb.Append("   bolge: ").Append(zone);
                    }
                    _sb.Append('\n');
                }
                var env = EnvironmentController.Instance;
                if (env != null)
                {
                    int hh = Mathf.FloorToInt(env.timeOfDay);
                    int mm = Mathf.FloorToInt((env.timeOfDay - hh) * 60f);
                    _sb.AppendFormat("Saat {0:00}:{1:00}  gunes {2:0} derece  dongu {3}\n", hh, mm, env.SunElevationDeg, env.autoCycle ? "acik" : "kapali");
                }
                _sb.AppendFormat("Bitki ornekleri: {0:N0} gorunur / {1:N0} toplam, {2} cizim, parca {3}/{4} (oklude {5})\n",
                    VegetationRenderer.VisibleInstances, VegetationRenderer.TotalInstances, VegetationRenderer.DrawCalls,
                    VegetationRenderer.VisibleChunks, VegetationRenderer.ChunkCount, VegetationRenderer.OccludedChunks);
                _sb.AppendFormat("Bellek: {0:0} MB ayrilmis, {1:0} MB GC   GPU: {2} ({3})\n",
                    Profiler.GetTotalAllocatedMemoryLong() / 1048576f, System.GC.GetTotalMemory(false) / 1048576f,
                    SystemInfo.graphicsDeviceName, SystemInfo.graphicsDeviceType);
                _sb.AppendFormat("Hatalar: {0}  Uyarilar: {1}", _errors, _warnings);
                if (_errors > 0) _sb.Append("\n<color=#ff8080>Son hata: ").Append(_lastError).Append("</color>");
                var content = new GUIContent(_sb.ToString());
                float h = _box.CalcHeight(content, 640f);
                GUI.Box(new Rect(8f, y, 640f, h), content, _box);
                y += h + 6f;
            }
            if (showHelp)
            {
                const string help =
                    "<b>Kontroller</b>\n" +
                    "Sag tik (basili): etrafa bak    WASD: hareket    Q/E: asagi/yukari\n" +
                    "Shift: hizli    Ctrl: yavas    Fare tekerlegi: hiz\n" +
                    "1 Sehir merkezi  2 Sanayi  3 Gol  4 Daglar  5 Sahil  6 Genel bakis\n" +
                    "[ ] saat    T gun dongusu    L bitki LOD    O okluzyon    G cimen    V vsync\n" +
                    "F1 yardim    F3 istatistik    F12 ekran goruntusu    Esc cikis";
                var c = new GUIContent(help);
                float h = _box.CalcHeight(c, 560f);
                GUI.Box(new Rect(8f, y, 560f, h), c, _box);
            }
            if (Time.unscaledTime < _toastUntil)
            {
                var c = new GUIContent(_toast);
                var size = _label.CalcSize(c);
                GUI.Box(new Rect((Screen.width - size.x) * 0.5f - 10f, Screen.height - 60f, size.x + 20f, 30f), c, _box);
            }
        }
    }
}
