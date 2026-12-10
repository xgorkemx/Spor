using UnityEngine;
using UnityEngine.Rendering;

namespace CityBuilder.Environment
{
    /// <summary>
    /// Sun, sky, ambient light, fog and wind from a single 'time of day' value.
    /// The day/night cycle itself is off by default (PART 1 only needs a fixed, good-looking
    /// time), but everything is driven from timeOfDay so a cycle can be switched on later.
    /// Ambient light uses the tri-light mode, which works without any baked lighting data.
    /// </summary>
    [ExecuteAlways]
    [DefaultExecutionOrder(-50)]
    public class EnvironmentController : MonoBehaviour
    {
        public Light sun;
        public Material skybox;
        public Volume postVolume;
        [Tooltip("Sky-only realtime reflection probe, re-rendered when the time of day changes.")]
        public ReflectionProbe skyProbe;

        [Header("Time")]
        [Range(0f, 24f)] public float timeOfDay = 10.5f;
        public bool autoCycle;
        [Tooltip("Real minutes for a full 24 h cycle when autoCycle is on.")]
        public float dayLengthMinutes = 24f;
        [Tooltip("Highest sun elevation at noon (degrees).")]
        [Range(10f, 89f)] public float maxSunElevation = 58f;
        [Tooltip("Rotates the sun path around the vertical axis (degrees).")]
        public float sunPathYaw = 12f;

        [Header("Light")]
        public float sunIntensity = 2.6f;
        public Gradient sunColorByElevation;
        public Color skyAmbientDay = new Color(0.56f, 0.66f, 0.80f);
        public Color equatorAmbientDay = new Color(0.47f, 0.50f, 0.50f);
        public Color groundAmbientDay = new Color(0.24f, 0.22f, 0.18f);
        public Color nightAmbient = new Color(0.035f, 0.045f, 0.07f);

        [Header("Fog")]
        public bool fog = true;
        public float fogDensity = 0.00011f;
        public Color fogColorDay = new Color(0.66f, 0.74f, 0.82f);
        public Color fogColorNight = new Color(0.03f, 0.04f, 0.06f);

        [Header("Wind")]
        public Vector2 windDirection = new Vector2(0.8f, 0.6f);
        [Range(0f, 2f)] public float windStrength = 0.6f;
        public float windSpeed = 1.2f;

        public static readonly int WindId = Shader.PropertyToID("_CBWind");
        static readonly int SkyZenithId = Shader.PropertyToID("_CBSkyZenith");
        static readonly int SkyHorizonId = Shader.PropertyToID("_CBSkyHorizon");
        public static EnvironmentController Instance { get; private set; }

        public Vector3 SunDirection { get; private set; } = Vector3.down;
        public float SunElevationDeg { get; private set; }

        void OnEnable()
        {
            Instance = this;
            if (sunColorByElevation == null || sunColorByElevation.colorKeys.Length < 2)
                sunColorByElevation = DefaultSunGradient();
            Apply();
        }

        void OnDisable()
        {
            if (Instance == this) Instance = null;
        }

        float _probeTime = -100f;

        void Update()
        {
            if (Application.isPlaying && autoCycle && dayLengthMinutes > 0.01f)
                timeOfDay = Mathf.Repeat(timeOfDay + Time.deltaTime * 24f / (dayLengthMinutes * 60f), 24f);
            Apply();
            if (Application.isPlaying && skyProbe != null && Mathf.Abs(Mathf.DeltaAngle(_probeTime * 15f, timeOfDay * 15f)) > 3f)
            {
                _probeTime = timeOfDay;
                skyProbe.RenderProbe();
            }
        }

        void OnValidate() => Apply();

        public static Gradient DefaultSunGradient()
        {
            var g = new Gradient();
            g.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(1.0f, 0.42f, 0.22f), 0.0f),
                    new GradientColorKey(new Color(1.0f, 0.72f, 0.48f), 0.08f),
                    new GradientColorKey(new Color(1.0f, 0.90f, 0.78f), 0.25f),
                    new GradientColorKey(new Color(1.0f, 0.97f, 0.92f), 1.0f),
                },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            return g;
        }

        public void Apply()
        {
            // ---- sun position: rises in the east (+X), south (-Z) at noon, sets in the west
            float a = Mathf.PI * (timeOfDay - 6f) / 12f;
            float elev = Mathf.Sin(a) * maxSunElevation * Mathf.Deg2Rad;
            Vector3 toSun = new Vector3(Mathf.Cos(elev) * Mathf.Cos(a), Mathf.Sin(elev), -Mathf.Cos(elev) * Mathf.Sin(a));
            toSun = Quaternion.Euler(0f, sunPathYaw, 0f) * toSun;
            SunDirection = -toSun;
            SunElevationDeg = elev * Mathf.Rad2Deg;
            float day = Mathf.Clamp01((SunElevationDeg + 4f) / 10f);      // 0 at night, 1 by 6 deg elevation
            float high = Mathf.Clamp01(SunElevationDeg / 45f);

            if (sun != null)
            {
                // below the horizon the same light acts as a dim, cold moon light from the opposite side
                bool night = SunElevationDeg < -2f;
                Vector3 dir = night ? new Vector3(-toSun.x, Mathf.Abs(toSun.y) * 0.6f + 0.35f, -toSun.z) : toSun;
                sun.transform.rotation = Quaternion.LookRotation(-dir.normalized, Vector3.up);
                var grad = sunColorByElevation ?? DefaultSunGradient();
                sun.color = night ? new Color(0.55f, 0.65f, 0.9f) : grad.Evaluate(high);
                sun.intensity = night ? 0.12f : sunIntensity * Mathf.SmoothStep(0f, 1f, day);
                sun.shadows = LightShadows.Soft;
            }

            RenderSettings.sun = sun;
            if (skybox != null)
            {
                RenderSettings.skybox = skybox;
                if (skybox.HasProperty("_Exposure"))
                    skybox.SetFloat("_Exposure", Mathf.Lerp(0.12f, 1.25f, day));
                if (skybox.HasProperty("_AtmosphereThickness"))
                    skybox.SetFloat("_AtmosphereThickness", Mathf.Lerp(1.25f, 0.95f, high));
            }

            RenderSettings.ambientMode = AmbientMode.Trilight;
            Color warm = Color.Lerp(new Color(1f, 0.75f, 0.6f), Color.white, high);
            RenderSettings.ambientSkyColor = Color.Lerp(nightAmbient, skyAmbientDay * warm, day);
            RenderSettings.ambientEquatorColor = Color.Lerp(nightAmbient * 0.8f, equatorAmbientDay * warm, day);
            RenderSettings.ambientGroundColor = Color.Lerp(nightAmbient * 0.5f, groundAmbientDay, day);
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.reflectionIntensity = Mathf.Lerp(0.2f, 1f, day);

            RenderSettings.fog = fog;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = fogDensity;
            Color fogDay = Color.Lerp(new Color(0.85f, 0.68f, 0.55f), fogColorDay, high);
            RenderSettings.fogColor = Color.Lerp(fogColorNight, fogDay, day);

            // analytic sky for water reflections (alpha = 1 marks the values as valid)
            Color zenith = Color.Lerp(new Color(0.01f, 0.015f, 0.03f), new Color(0.22f, 0.42f, 0.78f), day);
            Color horizon = Color.Lerp(new Color(0.03f, 0.04f, 0.06f), Color.Lerp(new Color(0.95f, 0.68f, 0.5f), new Color(0.72f, 0.80f, 0.88f), high), day);
            zenith.a = 1f;
            horizon.a = 1f;
            Shader.SetGlobalColor(SkyZenithId, zenith);
            Shader.SetGlobalColor(SkyHorizonId, horizon);

            Vector2 wd = windDirection.sqrMagnitude > 1e-4f ? windDirection.normalized : Vector2.right;
            Shader.SetGlobalVector(WindId, new Vector4(wd.x, wd.y, windStrength, windSpeed));
        }
    }
}
