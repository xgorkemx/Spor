using System.Collections.Generic;
using UnityEngine;

namespace CityBuilder.World
{
    /// <summary>
    /// Owns the grid of terrain tiles (36 x 1 km by default) and answers height / normal
    /// queries in world space. Also keeps a coarse max-height field that the vegetation
    /// renderer uses for terrain (horizon) occlusion culling.
    /// The grid is extensible: tiles are looked up by integer coordinates, so more tiles can
    /// be added around the current map later without changing callers.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class TerrainGrid : MonoBehaviour
    {
        public float tileSize = 1024f;
        public Vector2 gridOrigin = new Vector2(-3072f, -3072f);
        public int tilesX = 6;
        public int tilesZ = 6;
        public Terrain[] tiles = new Terrain[0];

        [Header("Occlusion field")]
        [Tooltip("Cell size (m) of the coarse max-height field used for horizon occlusion.")]
        public float occlusionCell = 32f;

        public static TerrainGrid Instance { get; private set; }

        float[] _occluderField;
        int _fieldW, _fieldH;

        void OnEnable()
        {
            Instance = this;
            foreach (var t in tiles)
            {
                if (t == null) continue;
                t.allowAutoConnect = true;
                t.groupingID = 1;
            }
            Terrain.SetConnectivityDirty();
            BuildOcclusionField();
        }

        void OnDisable()
        {
            if (Instance == this) Instance = null;
        }

        public Terrain TileAt(float x, float z)
        {
            int ix = Mathf.FloorToInt((x - gridOrigin.x) / tileSize);
            int iz = Mathf.FloorToInt((z - gridOrigin.y) / tileSize);
            if (ix < 0 || iz < 0 || ix >= tilesX || iz >= tilesZ) return null;
            int i = iz * tilesX + ix;
            return i < tiles.Length ? tiles[i] : null;
        }

        /// <summary>World-space terrain height (metres). Returns 'fallback' outside the map.</summary>
        public float HeightAt(float x, float z, float fallback = 0f)
        {
            var t = TileAt(x, z);
            if (t == null) return fallback;
            return t.SampleHeight(new Vector3(x, 0f, z)) + t.transform.position.y;
        }

        public Vector3 NormalAt(float x, float z)
        {
            var t = TileAt(x, z);
            if (t == null) return Vector3.up;
            var p = t.transform.position;
            var size = t.terrainData.size;
            return t.terrainData.GetInterpolatedNormal((x - p.x) / size.x, (z - p.z) / size.z);
        }

        public float MinX => gridOrigin.x;
        public float MinZ => gridOrigin.y;
        public float MaxX => gridOrigin.x + tilesX * tileSize;
        public float MaxZ => gridOrigin.y + tilesZ * tileSize;

        // ------------------------------------------------------------------
        // Horizon occlusion
        // ------------------------------------------------------------------
        void BuildOcclusionField()
        {
            _fieldW = Mathf.CeilToInt(tilesX * tileSize / occlusionCell);
            _fieldH = Mathf.CeilToInt(tilesZ * tileSize / occlusionCell);
            _occluderField = new float[_fieldW * _fieldH];
            for (int j = 0; j < _fieldH; j++)
            {
                for (int i = 0; i < _fieldW; i++)
                {
                    // minimum of a few samples => conservative (never occludes something visible)
                    float x0 = gridOrigin.x + i * occlusionCell;
                    float z0 = gridOrigin.y + j * occlusionCell;
                    float m = float.MaxValue;
                    for (int s = 0; s < 3; s++)
                        for (int r = 0; r < 3; r++)
                            m = Mathf.Min(m, HeightAt(x0 + (s + 0.5f) * occlusionCell / 3f, z0 + (r + 0.5f) * occlusionCell / 3f, -100f));
                    _occluderField[j * _fieldW + i] = m;
                }
            }
        }

        float FieldAt(float x, float z)
        {
            int i = Mathf.FloorToInt((x - gridOrigin.x) / occlusionCell);
            int j = Mathf.FloorToInt((z - gridOrigin.y) / occlusionCell);
            if (i < 0 || j < 0 || i >= _fieldW || j >= _fieldH) return -1000f;
            return _occluderField[j * _fieldW + i];
        }

        /// <summary>
        /// True if the terrain blocks every line from 'eye' to the top of the target box
        /// (sampled at its centre and at two top corners). Conservative: uses the lowest
        /// terrain height per cell, so it only culls what is clearly behind a ridge.
        /// </summary>
        public bool IsOccluded(Vector3 eye, Bounds target)
        {
            if (_occluderField == null) return false;
            Vector3 c = target.center; c.y = target.max.y;
            if (!IsRayBlocked(eye, c)) return false;
            Vector3 a = new Vector3(target.min.x, target.max.y, target.min.z);
            if (!IsRayBlocked(eye, a)) return false;
            Vector3 b = new Vector3(target.max.x, target.max.y, target.max.z);
            return IsRayBlocked(eye, b);
        }

        bool IsRayBlocked(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            float len = new Vector2(d.x, d.z).magnitude;
            if (len < occlusionCell * 3f) return false;
            int steps = Mathf.Clamp(Mathf.CeilToInt(len / (occlusionCell * 1.5f)), 4, 96);
            // skip the first and last cells (camera cell / target cell)
            for (int s = 1; s < steps - 1; s++)
            {
                float t = (float)s / steps;
                Vector3 p = from + d * t;
                if (FieldAt(p.x, p.z) > p.y + 2f) return true;
            }
            return false;
        }

        public IEnumerable<Terrain> AllTiles()
        {
            foreach (var t in tiles)
                if (t != null) yield return t;
        }
    }
}
