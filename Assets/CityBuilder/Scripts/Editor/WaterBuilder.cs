using System.Collections.Generic;
using System.IO;
using CityBuilder.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace CityBuilder.EditorTools
{
    /// <summary>
    /// Water surfaces from world_unity.json:
    ///  * rivers: ribbons along the centre line following the monotonic water level
    ///    (UV.x = metres along the flow, UV.y = metres across)
    ///  * lakes: flat discs at the lake level (the terrain rim hides the edge)
    ///  * sea: dense inner grid (Gerstner swell) + coarse skirt to the horizon
    /// Detail normal maps and foam noise are generated here as tileable textures.
    /// </summary>
    public static class WaterBuilder
    {
        public static GameObject Build(WorldDescription world, Transform parent, Shader waterShader)
        {
            string dir = BuildPaths.GeneratedWater;
            AssetUtil.EnsureFolder(dir);
            var nA = NoiseNormalTexture(dir + "/water_normal_a.png", 11, 6, 6f);
            var nB = NoiseNormalTexture(dir + "/water_normal_b.png", 29, 3, 4f);
            var foam = FoamTexture(dir + "/water_foam.png", 77);

            var root = new GameObject("Water");
            root.transform.SetParent(parent, false);
            int waterLayer = LayerMask.NameToLayer("Water");
            if (waterLayer < 0) waterLayer = 4;

            var river = Material(waterShader, "Water_River", nA, nB, foam);
            river.SetFloat("_FlowAlongUV", 1f);
            river.SetFloat("_FlowSpeed", 0.9f);
            river.SetFloat("_NormalStrength", 0.5f);
            river.SetFloat("_NormalScaleA", 0.07f);
            river.SetFloat("_NormalScaleB", 0.02f);
            river.SetVector("_Absorption", new Vector4(0.7f, 0.32f, 0.26f, 0f));
            river.SetColor("_ShallowTint", new Color(0.62f, 0.72f, 0.6f));
            river.SetColor("_DeepColor", new Color(0.035f, 0.07f, 0.06f));
            river.SetFloat("_FoamAmount", 0.35f);
            river.SetFloat("_FoamDepth", 0.6f);
            AssetUtil.Save(river, dir + "/Water_River.mat");

            var lake = Material(waterShader, "Water_Lake", nA, nB, foam);
            lake.SetFloat("_NormalStrength", 0.35f);
            lake.SetVector("_Absorption", new Vector4(0.5f, 0.2f, 0.16f, 0f));
            lake.SetColor("_DeepColor", new Color(0.02f, 0.07f, 0.07f));
            lake.SetFloat("_FoamAmount", 0.25f);
            AssetUtil.Save(lake, dir + "/Water_Lake.mat");

            var sea = Material(waterShader, "Water_Sea", nA, nB, foam);
            sea.SetFloat("_SwellHeight", 0.18f);
            sea.SetFloat("_SwellLength", 70f);
            sea.SetFloat("_NormalScaleA", 0.03f);
            sea.SetFloat("_NormalScaleB", 0.008f);
            sea.SetFloat("_NormalStrength", 0.7f);
            sea.SetVector("_Absorption", new Vector4(0.35f, 0.09f, 0.07f, 0f));
            sea.SetColor("_DeepColor", new Color(0.01f, 0.07f, 0.11f));
            sea.SetFloat("_FoamDepth", 1.4f);
            sea.SetFloat("_FoamAmount", 0.75f);
            AssetUtil.Save(sea, dir + "/Water_Sea.mat");

            if (world.rivers != null)
            {
                foreach (var r in world.rivers)
                {
                    if (r.Count < 2) continue;
                    var mesh = RiverMesh(r, 4);
                    mesh.name = "River_" + r.name;
                    AssetUtil.Save(mesh, $"{dir}/{mesh.name}.asset");
                    Add(root.transform, mesh, river, waterLayer, Vector3.zero);
                    Debug.Log($"[Build] river {r.name}: {r.Count} points, {mesh.vertexCount} vertices");
                }
            }
            if (world.lakes != null)
            {
                foreach (var l in world.lakes)
                {
                    var mesh = DiscMesh(l.Center, l.discRadius, l.level, 128, 6);
                    mesh.name = "Lake_" + l.name;
                    AssetUtil.Save(mesh, $"{dir}/{mesh.name}.asset");
                    Add(root.transform, mesh, lake, waterLayer, Vector3.zero);
                }
            }
            // sea: south / south-east. Generator (0, 2600) -> Unity (0, -2602)
            var seaMesh = SeaMesh(new Vector2(0f, -2602f), 1700f, 12f, 16000f);
            seaMesh.name = "Sea";
            AssetUtil.Save(seaMesh, dir + "/Sea.asset");
            Add(root.transform, seaMesh, sea, waterLayer, new Vector3(0f, world.seaLevel, 0f));
            return root;
        }

        static Material Material(Shader shader, string name, Texture2D nA, Texture2D nB, Texture2D foam)
        {
            var m = new Material(shader) { name = name, enableInstancing = true };
            m.SetTexture("_NormalA", nA);
            m.SetTexture("_NormalB", nB);
            m.SetTexture("_FoamTex", foam);
            m.renderQueue = (int)RenderQueue.Transparent - 10;
            return m;
        }

        static void Add(Transform parent, Mesh mesh, Material mat, int layer, Vector3 pos)
        {
            var go = new GameObject(mesh.name);
            go.layer = layer;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.BlendProbesAndSkybox;
        }

        // ------------------------------------------------------------------
        public static Mesh RiverMesh(RiverPath r, int across)
        {
            var v = new List<Vector3>();
            var uv = new List<Vector2>();
            var tri = new List<int>();
            int n = r.Count, cols = across + 1;
            float along = 0f;
            Vector2 prev = Vector2.zero;
            for (int i = 0; i < n; i++)
            {
                var p = new Vector2(r.x[i], r.z[i]);
                if (i > 0) along += Vector2.Distance(p, prev);
                prev = p;
                var a = new Vector2(r.x[Mathf.Max(i - 1, 0)], r.z[Mathf.Max(i - 1, 0)]);
                var b = new Vector2(r.x[Mathf.Min(i + 1, n - 1)], r.z[Mathf.Min(i + 1, n - 1)]);
                var t = (b - a).normalized;
                var nrm = new Vector2(-t.y, t.x);
                float half = r.width[i] * 0.5f;
                for (int c = 0; c < cols; c++)
                {
                    float f = (float)c / across * 2f - 1f;
                    var q = p + nrm * (f * half);
                    v.Add(new Vector3(q.x, r.level[i], q.y));
                    uv.Add(new Vector2(along, f * half));
                }
            }
            for (int i = 0; i < n - 1; i++)
            {
                for (int c = 0; c < across; c++)
                {
                    int i0 = i * cols + c, i1 = i0 + 1, i2 = i0 + cols, i3 = i2 + 1;
                    tri.AddRange(new[] { i0, i1, i2, i1, i3, i2 });
                }
            }
            return Finish(v, uv, tri);
        }

        public static Mesh DiscMesh(Vector2 center, float radius, float level, int segments, int rings)
        {
            var v = new List<Vector3> { new Vector3(center.x, level, center.y) };
            var uv = new List<Vector2> { center };
            var tri = new List<int>();
            for (int r = 1; r <= rings; r++)
            {
                float rr = radius * r / rings;
                for (int s = 0; s < segments; s++)
                {
                    float a = 2f * Mathf.PI * s / segments;
                    var p = center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * rr;
                    v.Add(new Vector3(p.x, level, p.y));
                    uv.Add(p);
                }
            }
            for (int s = 0; s < segments; s++)
                tri.AddRange(new[] { 0, 1 + (s + 1) % segments, 1 + s });
            for (int r = 1; r < rings; r++)
            {
                int o0 = 1 + (r - 1) * segments, o1 = 1 + r * segments;
                for (int s = 0; s < segments; s++)
                {
                    int s1 = (s + 1) % segments;
                    tri.AddRange(new[] { o0 + s, o0 + s1, o1 + s, o0 + s1, o1 + s1, o1 + s });
                }
            }
            return Finish(v, uv, tri);
        }

        public static Mesh SeaMesh(Vector2 center, float innerHalf, float innerStep, float outerHalf)
        {
            var v = new List<Vector3>();
            var uv = new List<Vector2>();
            var tri = new List<int>();
            int n = Mathf.RoundToInt(innerHalf * 2f / innerStep);
            for (int j = 0; j <= n; j++)
            {
                for (int i = 0; i <= n; i++)
                {
                    var p = center + new Vector2(-innerHalf + i * innerStep, -innerHalf + j * innerStep);
                    v.Add(new Vector3(p.x, 0f, p.y));
                    uv.Add(p);
                }
            }
            for (int j = 0; j < n; j++)
            {
                for (int i = 0; i < n; i++)
                {
                    int i0 = j * (n + 1) + i;
                    tri.AddRange(new[] { i0, i0 + 1, i0 + n + 1, i0 + 1, i0 + n + 2, i0 + n + 1 });
                }
            }
            // outer skirt: 4 quads around the inner grid
            var rects = new[]
            {
                new Rect(-outerHalf, -outerHalf, outerHalf * 2f, outerHalf - innerHalf + 1f),
                new Rect(-outerHalf, innerHalf - 1f, outerHalf * 2f, outerHalf - innerHalf + 1f),
                new Rect(-outerHalf, -innerHalf, outerHalf - innerHalf + 1f, innerHalf * 2f),
                new Rect(innerHalf - 1f, -innerHalf, outerHalf - innerHalf + 1f, innerHalf * 2f),
            };
            foreach (var r in rects)
            {
                int b = v.Count;
                var corners = new[] { r.min, new Vector2(r.xMax, r.yMin), r.max, new Vector2(r.xMin, r.yMax) };
                foreach (var c in corners)
                {
                    var p = center + c;
                    v.Add(new Vector3(p.x, -0.02f, p.y));
                    uv.Add(p);
                }
                tri.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
            }
            return Finish(v, uv, tri);
        }

        /// <summary>Normals up, triangles wound to face up (Unity: front normal = Cross(b-a, c-a)).</summary>
        static Mesh Finish(List<Vector3> v, List<Vector2> uv, List<int> tri)
        {
            for (int i = 0; i < tri.Count; i += 3)
            {
                Vector3 fn = Vector3.Cross(v[tri[i + 1]] - v[tri[i]], v[tri[i + 2]] - v[tri[i]]);
                if (fn.y < 0f) { int t = tri[i + 1]; tri[i + 1] = tri[i + 2]; tri[i + 2] = t; }
            }
            var m = new Mesh();
            if (v.Count > 65000) m.indexFormat = IndexFormat.UInt32;
            m.SetVertices(v);
            var nrm = new Vector3[v.Count];
            for (int i = 0; i < nrm.Length; i++) nrm[i] = Vector3.up;
            m.normals = nrm;
            m.SetUVs(0, uv);
            m.SetTriangles(tri, 0);
            m.RecalculateTangents();
            m.RecalculateBounds();
            // swell can lift vertices slightly above the flat bounds
            var b = m.bounds;
            b.Expand(new Vector3(0f, 2f, 0f));
            m.bounds = b;
            return m;
        }

        // ------------------------------------------------------------------
        // Tileable noise textures
        // ------------------------------------------------------------------
        static float Hash(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 2147483647);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / (float)0xFFFFFF;
            }
        }

        /// <summary>Periodic fractal value noise on [0,1)^2.</summary>
        static float TileNoise(float u, float v, int baseFreq, int octaves, int seed)
        {
            float sum = 0f, amp = 0.5f, norm = 0f;
            int f = baseFreq;
            for (int o = 0; o < octaves; o++)
            {
                float x = u * f, y = v * f;
                int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
                float fx = x - x0, fy = y - y0;
                fx = fx * fx * (3f - 2f * fx);
                fy = fy * fy * (3f - 2f * fy);
                int xa = ((x0 % f) + f) % f, xb = (xa + 1) % f, ya = ((y0 % f) + f) % f, yb = (ya + 1) % f;
                float a = Hash(xa, ya, seed + o), b = Hash(xb, ya, seed + o), c = Hash(xa, yb, seed + o), d = Hash(xb, yb, seed + o);
                sum += amp * Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
                norm += amp;
                amp *= 0.5f;
                f *= 2;
            }
            return sum / norm;
        }

        static Texture2D NoiseNormalTexture(string assetPath, int seed, int baseFreq, float bump)
        {
            const int size = 512;
            var h = new float[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    h[y * size + x] = TileNoise((float)x / size, (float)y / size, baseFreq, 5, seed);
            var tex = new Texture2D(size, size, TextureFormat.RGB24, false, true);
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = h[y * size + (x + 1) % size] - h[y * size + (x + size - 1) % size];
                    float dy = h[((y + 1) % size) * size + x] - h[((y + size - 1) % size) * size + x];
                    var n = new Vector3(-dx * bump * size / 64f, -dy * bump * size / 64f, 1f).normalized;
                    px[y * size + x] = new Color32((byte)((n.x * 0.5f + 0.5f) * 255f), (byte)((n.y * 0.5f + 0.5f) * 255f),
                        (byte)((n.z * 0.5f + 0.5f) * 255f), 255);
                }
            }
            tex.SetPixels32(px);
            WritePng(tex, assetPath);
            return AssetUtil.Texture(assetPath, AssetUtil.TexKind.Normal, 512);
        }

        static Texture2D FoamTexture(string assetPath, int seed)
        {
            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGB24, false, true);
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float v = TileNoise((float)x / size, (float)y / size, 5, 5, seed);
                    byte b = (byte)(Mathf.Clamp01((v - 0.25f) * 1.8f) * 255f);
                    px[y * size + x] = new Color32(b, b, b, 255);
                }
            }
            tex.SetPixels32(px);
            WritePng(tex, assetPath);
            return AssetUtil.Texture(assetPath, AssetUtil.TexKind.Linear, 256);
        }

        static void WritePng(Texture2D tex, string assetPath)
        {
            string full = Path.Combine(BuildPaths.ProjectRoot, assetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllBytes(full, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
        }
    }
}
