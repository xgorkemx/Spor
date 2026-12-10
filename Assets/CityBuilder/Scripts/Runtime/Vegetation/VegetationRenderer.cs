using System;
using System.Collections.Generic;
using System.IO;
using CityBuilder.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace CityBuilder.Vegetation
{
    /// <summary>
    /// GPU-instanced vegetation (trees, shrubs, rocks) for very large instance counts.
    ///
    ///  * Instances are binned into square chunks (VegetationDatabase.chunkSize).
    ///  * Per frame: distance culling -> frustum culling -> terrain horizon occlusion
    ///    (TerrainGrid.IsOccluded, refreshed round-robin) per chunk.
    ///  * LOD is chosen per chunk when the whole chunk falls in one LOD band, otherwise
    ///    per instance. The last LOD of trees is an impostor (billboard cards).
    ///  * Visible matrices are gathered into reusable arrays and drawn with
    ///    Graphics.RenderMeshInstanced in batches of at most 1023 instances.
    ///
    /// Instance file format (little endian):
    ///   "CBVI", int version (1), int prototypeCount,
    ///   per prototype: int count, count * 16 floats (Matrix4x4, index order m[0..15]).
    /// </summary>
    [DefaultExecutionOrder(50)]
    public class VegetationRenderer : MonoBehaviour
    {
        public VegetationDatabase database;
        [Tooltip("Global multiplier for all LOD distances (quality setting).")]
        [Range(0.25f, 2f)] public float lodDistanceScale = 1f;
        public bool occlusionCulling = true;
        [Tooltip("Chunks whose occlusion state is re-evaluated per frame.")]
        public int occlusionChecksPerFrame = 48;
        public Camera targetCamera;

        const int MaxBatch = 1023;

        // ---- statistics (read by the debug overlay) ----
        public static int TotalInstances { get; private set; }
        public static int VisibleInstances { get; private set; }
        public static int DrawCalls { get; private set; }
        public static int VisibleChunks { get; private set; }
        public static int OccludedChunks { get; private set; }
        public static int ChunkCount { get; private set; }

        class Proto
        {
            public VegetationPrototype def;
            public Matrix4x4[] matrices;     // sorted by chunk
            public Vector3[] positions;
            public float[] lodMaxSq;
            public float[] lodMax;
            public float maxDistance;
            public Matrix4x4[][] buffers;    // per LOD
            public int[] counts;             // per LOD
            public RenderParams[][] rparams; // per LOD, per submesh
        }

        class Chunk
        {
            public Bounds bounds;
            public int[] start;   // per prototype
            public int[] count;   // per prototype
            public bool occluded;
            public int lastVisibleFrame;
        }

        Proto[] _protos = new Proto[0];
        Chunk[] _chunks = new Chunk[0];
        readonly Plane[] _planes = new Plane[6];
        int _occlusionCursor;
        bool _ready;

        void OnEnable()
        {
            try
            {
                Load();
            }
            catch (Exception e)
            {
                Debug.LogError("[Vegetation] failed to load instance data: " + e);
                _ready = false;
            }
        }

        void Load()
        {
            _ready = false;
            if (database == null || database.instanceData == null)
            {
                Debug.LogWarning("[Vegetation] no database / instance data assigned");
                return;
            }
            var defs = database.prototypes;
            var raw = new Matrix4x4[defs.Length][];
            using (var br = new BinaryReader(new MemoryStream(database.instanceData.bytes)))
            {
                var magic = new string(br.ReadChars(4));
                if (magic != "CBVI") throw new InvalidDataException("bad magic " + magic);
                int version = br.ReadInt32();
                if (version != 1) throw new InvalidDataException("unsupported version " + version);
                int pc = br.ReadInt32();
                if (pc != defs.Length) throw new InvalidDataException($"prototype count mismatch {pc} vs {defs.Length}");
                for (int p = 0; p < pc; p++)
                {
                    int n = br.ReadInt32();
                    var arr = new Matrix4x4[n];
                    for (int i = 0; i < n; i++)
                    {
                        var m = new Matrix4x4();
                        for (int k = 0; k < 16; k++) m[k] = br.ReadSingle();
                        arr[i] = m;
                    }
                    raw[p] = arr;
                }
            }

            // ---- chunk grid ----
            float cs = Mathf.Max(16f, database.chunkSize);
            Vector3 min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 max = -min;
            int total = 0;
            foreach (var arr in raw)
            {
                foreach (var m in arr)
                {
                    Vector3 p = m.GetColumn(3);
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                }
                total += arr.Length;
            }
            TotalInstances = total;
            if (total == 0) return;
            int gx = Mathf.Max(1, Mathf.CeilToInt((max.x - min.x + 1f) / cs));
            int gz = Mathf.Max(1, Mathf.CeilToInt((max.z - min.z + 1f) / cs));
            var chunkOf = new int[defs.Length][];
            var chunkPop = new int[gx * gz];
            for (int p = 0; p < defs.Length; p++)
            {
                chunkOf[p] = new int[raw[p].Length];
                for (int i = 0; i < raw[p].Length; i++)
                {
                    Vector3 pos = raw[p][i].GetColumn(3);
                    int cx = Mathf.Clamp((int)((pos.x - min.x) / cs), 0, gx - 1);
                    int cz = Mathf.Clamp((int)((pos.z - min.z) / cs), 0, gz - 1);
                    chunkOf[p][i] = cz * gx + cx;
                    chunkPop[cz * gx + cx]++;
                }
            }
            // keep only populated chunks
            var remap = new int[gx * gz];
            var chunks = new List<Chunk>();
            for (int c = 0; c < remap.Length; c++)
            {
                if (chunkPop[c] == 0) { remap[c] = -1; continue; }
                remap[c] = chunks.Count;
                chunks.Add(new Chunk { start = new int[defs.Length], count = new int[defs.Length], bounds = new Bounds() });
            }
            var hasBounds = new bool[chunks.Count];

            _protos = new Proto[defs.Length];
            for (int p = 0; p < defs.Length; p++)
            {
                var def = defs[p];
                var src = raw[p];
                // counting sort by chunk
                var order = new int[src.Length];
                var counts = new int[chunks.Count];
                for (int i = 0; i < src.Length; i++) counts[remap[chunkOf[p][i]]]++;
                var starts = new int[chunks.Count];
                for (int c = 1; c < chunks.Count; c++) starts[c] = starts[c - 1] + counts[c - 1];
                var fill = (int[])starts.Clone();
                for (int i = 0; i < src.Length; i++) order[fill[remap[chunkOf[p][i]]]++] = i;

                var pr = new Proto
                {
                    def = def,
                    matrices = new Matrix4x4[src.Length],
                    positions = new Vector3[src.Length],
                };
                float h = Mathf.Max(0.5f, def.height);
                for (int k = 0; k < order.Length; k++)
                {
                    var m = src[order[k]];
                    pr.matrices[k] = m;
                    Vector3 pos = m.GetColumn(3);
                    pr.positions[k] = pos;
                    float s = ((Vector3)m.GetColumn(1)).magnitude;
                    int c = remap[chunkOf[p][order[k]]];
                    var b = new Bounds(pos + Vector3.up * (h * s * 0.5f), new Vector3(h * s, h * s, h * s));
                    if (!hasBounds[c]) { chunks[c].bounds = b; hasBounds[c] = true; }
                    else chunks[c].bounds.Encapsulate(b);
                }
                for (int c = 0; c < chunks.Count; c++)
                {
                    chunks[c].start[p] = starts[c];
                    chunks[c].count[p] = counts[c];
                }
                SetupProto(pr);
                _protos[p] = pr;
            }
            _chunks = chunks.ToArray();
            ChunkCount = _chunks.Length;
            _ready = true;
            Debug.Log($"[Vegetation] {total} instances, {defs.Length} prototypes, {_chunks.Length} chunks of {cs} m");
        }

        void SetupProto(Proto pr)
        {
            var lods = pr.def.lods ?? new VegetationLod[0];
            int n = lods.Length;
            pr.lodMax = new float[n];
            pr.lodMaxSq = new float[n];
            pr.buffers = new Matrix4x4[n][];
            pr.counts = new int[n];
            pr.rparams = new RenderParams[n][];
            for (int l = 0; l < n; l++)
            {
                pr.buffers[l] = new Matrix4x4[256];
                var lod = lods[l];
                int subs = lod.mesh != null ? lod.mesh.subMeshCount : 0;
                pr.rparams[l] = new RenderParams[subs];
                for (int s = 0; s < subs; s++)
                {
                    var mat = (lod.materials != null && s < lod.materials.Length) ? lod.materials[s] : null;
                    if (mat == null) continue;
                    if (!mat.enableInstancing) mat.enableInstancing = true;
                    var rp = new RenderParams(mat)
                    {
                        shadowCastingMode = lod.castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
                        receiveShadows = true,
                        layer = gameObject.layer,
                        worldBounds = new Bounds(Vector3.zero, new Vector3(20000f, 4000f, 20000f)),
                    };
                    pr.rparams[l][s] = rp;
                }
            }
            ApplyLodScale(pr);
        }

        void ApplyLodScale(Proto pr)
        {
            var lods = pr.def.lods;
            for (int l = 0; l < pr.lodMax.Length; l++)
            {
                float d = lods[l].maxDistance * lodDistanceScale;
                pr.lodMax[l] = d;
                pr.lodMaxSq[l] = d * d;
            }
            pr.maxDistance = pr.lodMax.Length > 0 ? pr.lodMax[pr.lodMax.Length - 1] : 0f;
        }

        float _appliedScale = -1f;

        void Update()
        {
            if (!_ready) return;
            var cam = targetCamera != null ? targetCamera : Camera.main;
            if (cam == null) return;
            if (!Mathf.Approximately(_appliedScale, lodDistanceScale))
            {
                foreach (var pr in _protos) ApplyLodScale(pr);
                _appliedScale = lodDistanceScale;
            }

            Vector3 eye = cam.transform.position;
            GeometryUtility.CalculateFrustumPlanes(cam, _planes);
            foreach (var pr in _protos)
                for (int l = 0; l < pr.counts.Length; l++) pr.counts[l] = 0;

            float globalMax = 0f;
            foreach (var pr in _protos) globalMax = Mathf.Max(globalMax, pr.maxDistance);
            float globalMaxSq = globalMax * globalMax;

            // round-robin occlusion refresh
            var grid = TerrainGrid.Instance;
            bool occl = occlusionCulling && grid != null;
            if (occl && _chunks.Length > 0)
            {
                for (int k = 0; k < occlusionChecksPerFrame; k++)
                {
                    _occlusionCursor = (_occlusionCursor + 1) % _chunks.Length;
                    var ch = _chunks[_occlusionCursor];
                    ch.occluded = ch.bounds.SqrDistance(eye) > 250f * 250f && grid.IsOccluded(eye, ch.bounds);
                }
            }

            int visChunks = 0, occluded = 0, frame = Time.frameCount;
            for (int c = 0; c < _chunks.Length; c++)
            {
                var ch = _chunks[c];
                float dminSq = ch.bounds.SqrDistance(eye);
                if (dminSq > globalMaxSq) continue;
                if (!GeometryUtility.TestPlanesAABB(_planes, ch.bounds)) continue;
                if (occl && ch.occluded) { occluded++; continue; }
                visChunks++;
                ch.lastVisibleFrame = frame;
                float dmin = Mathf.Sqrt(dminSq);
                float dmax = FarthestDistance(ch.bounds, eye);
                for (int p = 0; p < _protos.Length; p++)
                {
                    int cnt = ch.count[p];
                    if (cnt == 0) continue;
                    var pr = _protos[p];
                    if (dmin > pr.maxDistance) continue;
                    int start = ch.start[p];
                    // whole chunk inside one LOD band?
                    int lodMin = LodFor(pr, dmin);
                    int lodMax = LodFor(pr, dmax);
                    if (lodMin == lodMax && lodMin >= 0)
                    {
                        Append(pr, lodMin, start, cnt);
                    }
                    else
                    {
                        var pos = pr.positions;
                        for (int i = start; i < start + cnt; i++)
                        {
                            float d2 = (pos[i] - eye).sqrMagnitude;
                            int l = LodForSq(pr, d2);
                            if (l >= 0) AppendOne(pr, l, i);
                        }
                    }
                }
            }
            VisibleChunks = visChunks;
            OccludedChunks = occluded;

            // ---- draw ----
            int visible = 0, calls = 0;
            foreach (var pr in _protos)
            {
                var lods = pr.def.lods;
                for (int l = 0; l < pr.counts.Length; l++)
                {
                    int n = pr.counts[l];
                    if (n == 0) continue;
                    visible += n;
                    var mesh = lods[l].mesh;
                    if (mesh == null) continue;
                    var rps = pr.rparams[l];
                    for (int s = 0; s < rps.Length; s++)
                    {
                        if (rps[s].material == null) continue;
                        for (int off = 0; off < n; off += MaxBatch)
                        {
                            int batch = Mathf.Min(MaxBatch, n - off);
                            Graphics.RenderMeshInstanced(rps[s], mesh, s, pr.buffers[l], batch, off);
                            calls++;
                        }
                    }
                }
            }
            VisibleInstances = visible;
            DrawCalls = calls;
        }

        static float FarthestDistance(Bounds b, Vector3 p)
        {
            Vector3 d = Vector3.Max(b.max - p, p - b.min);
            return d.magnitude;
        }

        static int LodFor(Proto pr, float d)
        {
            for (int l = 0; l < pr.lodMax.Length; l++)
                if (d < pr.lodMax[l]) return l;
            return -1;
        }

        static int LodForSq(Proto pr, float d2)
        {
            for (int l = 0; l < pr.lodMaxSq.Length; l++)
                if (d2 < pr.lodMaxSq[l]) return l;
            return -1;
        }

        static void Append(Proto pr, int lod, int start, int count)
        {
            int n = pr.counts[lod];
            EnsureCapacity(pr, lod, n + count);
            Array.Copy(pr.matrices, start, pr.buffers[lod], n, count);
            pr.counts[lod] = n + count;
        }

        static void AppendOne(Proto pr, int lod, int index)
        {
            int n = pr.counts[lod];
            if (n >= pr.buffers[lod].Length) EnsureCapacity(pr, lod, n + 1);
            pr.buffers[lod][n] = pr.matrices[index];
            pr.counts[lod] = n + 1;
        }

        static void EnsureCapacity(Proto pr, int lod, int needed)
        {
            var buf = pr.buffers[lod];
            if (buf.Length >= needed) return;
            int size = buf.Length;
            while (size < needed) size *= 2;
            Array.Resize(ref pr.buffers[lod], size);
        }
    }
}
