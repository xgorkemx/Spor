using System;
using System.Collections.Generic;
using UnityEngine;

namespace CityBuilder.World
{
    /// <summary>
    /// Plain data mirror of WorldData/unity/world_unity.json (written by Tools/worldgen/export_unity.py).
    /// Unity space: +X east, +Z north, Y up, metres. Field names match the JSON keys (JsonUtility).
    /// </summary>
    [Serializable]
    public class WorldDescription
    {
        public int seed;
        public int gridSize;
        public float spacing;
        public float origin;
        public float heightMin;
        public float heightMax;
        public float playableHalfExtent;
        public float worldSize;
        public float seaLevel;
        public string[] textureSlots;
        public RiverPath[] rivers;
        public LakeInfo[] lakes;
        public ZoneInfo[] zones;
        public WorldStats stats;
        public VegetationCount[] vegetation;

        public static WorldDescription FromJson(string json) => JsonUtility.FromJson<WorldDescription>(json);
    }

    [Serializable]
    public class RiverPath
    {
        public string name;
        public float[] x;
        public float[] z;
        public float[] level;
        public float[] width;
        public int Count => x != null ? x.Length : 0;
    }

    [Serializable]
    public class LakeInfo
    {
        public string name;
        public float centerX;
        public float centerZ;
        public float radius;
        public float discRadius;
        public float level;
        public Vector2 Center => new Vector2(centerX, centerZ);
    }

    /// <summary>Flat areas reserved for later city systems (PART 2+): centre, industry, suburbs.</summary>
    [Serializable]
    public class ZoneInfo
    {
        public string name;
        public float centerX;
        public float centerZ;
        public float radius;
        public float height;
        public Vector2 Center => new Vector2(centerX, centerZ);
    }

    [Serializable]
    public class WorldStats
    {
        public float buildableKm2Playable;
        public float forestKm2Playable;
        public float waterKm2Playable;
    }

    [Serializable]
    public class VegetationCount
    {
        public string name;
        public int count;
    }

    /// <summary>
    /// Scene-side container for the world description, so runtime systems (and later the
    /// city builder) can query zones, water bodies and map extents without parsing files.
    /// </summary>
    public class WorldInfo : MonoBehaviour
    {
        public WorldDescription description;
        public List<Terrain> terrains = new List<Terrain>();

        public static WorldInfo Instance { get; private set; }

        public float PlayableHalfExtent => description != null ? description.playableHalfExtent : 2048f;
        public float SeaLevel => description != null ? description.seaLevel : 0f;

        void OnEnable() => Instance = this;
        void OnDisable() { if (Instance == this) Instance = null; }

        public bool IsInsidePlayableArea(Vector3 p)
        {
            float h = PlayableHalfExtent;
            return Mathf.Abs(p.x) <= h && Mathf.Abs(p.z) <= h;
        }

        /// <summary>Name of the zone containing the point, or null.</summary>
        public string ZoneAt(Vector3 p)
        {
            if (description?.zones == null) return null;
            string best = null;
            float bestD = float.MaxValue;
            foreach (var z in description.zones)
            {
                float d = Vector2.Distance(new Vector2(p.x, p.z), z.Center) / Mathf.Max(1f, z.radius);
                if (d < 1f && d < bestD) { bestD = d; best = z.name; }
            }
            return best;
        }

        public ZoneInfo FindZone(string zoneName)
        {
            if (description?.zones == null) return null;
            foreach (var z in description.zones)
                if (z.name == zoneName) return z;
            return null;
        }
    }
}
