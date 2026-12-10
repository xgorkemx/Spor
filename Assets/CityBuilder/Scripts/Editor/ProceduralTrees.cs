using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace CityBuilder.EditorTools
{
    /// <summary>
    /// Low-poly card trees (port of the Godot prototype's procedural_tree.gd).
    /// Foliage textures are cards baked from CC0 Poly Haven plant scans
    /// (Assets/CityBuilder/Art/Vegetation/Cards), so the trees look photographic at a
    /// few hundred triangles each, which is what lets 85k+ trees render with instancing.
    ///
    /// Submeshes: conifer = bark, whorls, side cards; broadleaf = bark, leaf cards;
    /// impostor = side cards, top card.
    /// </summary>
    public static class ProceduralTrees
    {
        const float BarkUvRepeat = 1.6f;

        public class Rng
        {
            readonly System.Random _r;
            public Rng(int seed) { _r = new System.Random(seed); }
            public float F() => (float)_r.NextDouble();
            public float Range(float a, float b) => a + (b - a) * F();
            public float Gauss()
            {
                float u1 = Mathf.Max(1e-7f, F()), u2 = F();
                return Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Cos(2f * Mathf.PI * u2);
            }
        }

        public class MeshBuilder
        {
            public readonly List<Vector3> v = new List<Vector3>();
            public readonly List<Vector3> n = new List<Vector3>();
            public readonly List<Vector2> uv = new List<Vector2>();
            public readonly List<Color> c = new List<Color>();
            public readonly List<List<int>> subs = new List<List<int>>();
            public List<int> Cur => subs[subs.Count - 1];
            public void BeginSubmesh() => subs.Add(new List<int>());

            public int Add(Vector3 p, Vector3 nrm, Vector2 t, Color col)
            {
                v.Add(p); n.Add(nrm.normalized); uv.Add(t); c.Add(col);
                return v.Count - 1;
            }

            public Mesh ToMesh(string name)
            {
                var m = new Mesh { name = name };
                if (v.Count > 65000) m.indexFormat = IndexFormat.UInt32;
                m.SetVertices(v);
                m.SetNormals(n);
                m.SetUVs(0, uv);
                m.SetColors(c);
                m.subMeshCount = subs.Count;
                for (int s = 0; s < subs.Count; s++) m.SetTriangles(subs[s], s);
                FixWinding(m);
                m.RecalculateTangents();
                m.RecalculateBounds();
                return m;
            }
        }

        /// <summary>
        /// Makes every submesh front-facing along its vertex normals (Unity: front face normal
        /// = Cross(b - a, c - a)). Decided per submesh by majority vote.
        /// </summary>
        public static void FixWinding(Mesh m)
        {
            var verts = m.vertices;
            var norms = m.normals;
            for (int s = 0; s < m.subMeshCount; s++)
            {
                var tri = m.GetTriangles(s);
                int agree = 0, disagree = 0;
                for (int i = 0; i < tri.Length; i += 3)
                {
                    Vector3 a = verts[tri[i]], b = verts[tri[i + 1]], c = verts[tri[i + 2]];
                    Vector3 fn = Vector3.Cross(b - a, c - a);
                    Vector3 vn = norms[tri[i]] + norms[tri[i + 1]] + norms[tri[i + 2]];
                    if (Vector3.Dot(fn, vn) >= 0f) agree++; else disagree++;
                }
                if (disagree > agree)
                {
                    for (int i = 0; i < tri.Length; i += 3)
                    {
                        int t = tri[i + 1]; tri[i + 1] = tri[i + 2]; tri[i + 2] = t;
                    }
                    m.SetTriangles(tri, s);
                }
            }
        }

        static void Ring(MeshBuilder mb, Vector3 center, Vector3 axis, float radius, int sides, float v, float uRepeat)
        {
            Vector3 refDir = Mathf.Abs(Vector3.Dot(axis, Vector3.forward)) < 0.9f ? Vector3.forward : Vector3.right;
            Vector3 side = Vector3.Cross(axis, refDir).normalized;
            Vector3 other = Vector3.Cross(axis, side).normalized;
            for (int i = 0; i <= sides; i++)
            {
                float a = 2f * Mathf.PI * i / sides;
                Vector3 nrm = (side * Mathf.Cos(a) + other * Mathf.Sin(a)).normalized;
                mb.Add(center + nrm * radius, nrm, new Vector2(uRepeat * i / sides, v), Color.white);
            }
        }

        public static void AddLimb(MeshBuilder mb, Vector3 a, Vector3 b, float r0, float r1, int sides, int segments, Vector3 bend)
        {
            int start = mb.v.Count;
            float length = Vector3.Distance(a, b);
            float circ = Mathf.Max(1f, Mathf.Round(2f * Mathf.PI * r0 / BarkUvRepeat));
            for (int s = 0; s <= segments; s++)
            {
                float t = (float)s / segments;
                Vector3 P(float tt) => Vector3.Lerp(a, b, tt) + bend * Mathf.Sin(tt * Mathf.PI);
                Vector3 p = P(t);
                Vector3 axis = (P(Mathf.Min(1f, t + 0.05f)) - P(Mathf.Max(0f, t - 0.05f))).normalized;
                Ring(mb, p, axis, Mathf.Lerp(r0, r1, t), sides, t * length / BarkUvRepeat, circ);
            }
            int row = sides + 1;
            for (int s = 0; s < segments; s++)
            {
                for (int i = 0; i < sides; i++)
                {
                    int i0 = start + s * row + i, i1 = i0 + 1, i2 = i0 + row, i3 = i2 + 1;
                    mb.Cur.AddRange(new[] { i0, i2, i1, i1, i2, i3 });
                }
            }
        }

        /// <summary>Quad card; corners p00 (bottom-left), p10, p11, p01; uv rect in Unity convention (v up).</summary>
        public static void AddCard(MeshBuilder mb, Vector3 p00, Vector3 p10, Vector3 p11, Vector3 p01,
            Vector3[] normals, Color col, bool mirrorU = false)
        {
            float u0 = mirrorU ? 1f : 0f, u1 = mirrorU ? 0f : 1f;
            int b0 = mb.Add(p00, normals[0], new Vector2(u0, 0f), col);
            int b1 = mb.Add(p10, normals[1], new Vector2(u1, 0f), col);
            int b2 = mb.Add(p11, normals[2], new Vector2(u1, 1f), col);
            int b3 = mb.Add(p01, normals[3], new Vector2(u0, 1f), col);
            mb.Cur.AddRange(new[] { b0, b1, b2, b0, b2, b3 });
        }

        static void AddWhorl(MeshBuilder mb, Vector3 center, float radius, float droop, float rot, Color col, Vector3 crownCenter)
        {
            const int res = 4;
            int b = mb.v.Count;
            var q = Quaternion.AngleAxis(rot * Mathf.Rad2Deg, Vector3.up);
            for (int j = 0; j <= res; j++)
            {
                for (int i = 0; i <= res; i++)
                {
                    float u = (float)i / res, v = (float)j / res;
                    float lx = (u - 0.5f) * 2f, lz = (v - 0.5f) * 2f;
                    float r = Mathf.Clamp(new Vector2(lx, lz).magnitude, 0f, 1.4f);
                    Vector3 p = center + q * new Vector3(lx * radius, -droop * r * r, lz * radius);
                    Vector3 nrm = ((p - crownCenter).normalized * 0.55f + Vector3.up * 0.6f).normalized;
                    mb.Add(p, nrm, new Vector2(u, 1f - v), col);
                }
            }
            for (int j = 0; j < res; j++)
            {
                for (int i = 0; i < res; i++)
                {
                    int i0 = b + j * (res + 1) + i, i1 = i0 + 1, i2 = i0 + res + 1, i3 = i2 + 1;
                    mb.Cur.AddRange(new[] { i0, i1, i3, i0, i3, i2 });
                }
            }
        }

        public static Mesh Conifer(string name, float height, int seed, int lod, float crownBase, float radiusRatio)
        {
            var rng = new Rng(seed);
            var mb = new MeshBuilder();
            float top = height * 0.985f;
            float crownR = height * radiusRatio;
            var crownCenter = new Vector3(0f, Mathf.Lerp(crownBase * height, top, 0.4f), 0f);

            mb.BeginSubmesh(); // bark
            AddLimb(mb, new Vector3(0f, -0.4f, 0f), new Vector3(0f, top, 0f), height * 0.017f, 0.03f,
                lod == 0 ? 7 : 5, lod == 0 ? 5 : 3, Vector3.zero);

            mb.BeginSubmesh(); // whorls
            float y = crownBase * height;
            float step = (lod == 0 ? 0.62f : 1.15f) * Mathf.Max(0.6f, height / 16f);
            while (y < top - 0.3f)
            {
                float t = (y - crownBase * height) / (top - crownBase * height);
                float r = (crownR * Mathf.Pow(1f - t, 0.9f) + 0.35f) * rng.Range(0.85f, 1.12f);
                float shade = Mathf.Lerp(0.72f, 1f, t);
                AddWhorl(mb, new Vector3(rng.Range(-0.05f, 0.05f), y, rng.Range(-0.05f, 0.05f)), r, r * 0.38f,
                    rng.F() * Mathf.PI * 2f, new Color(shade, shade, shade, 1f), crownCenter);
                y += step * rng.Range(0.8f, 1.2f);
            }
            AddWhorl(mb, new Vector3(0f, top - 0.2f, 0f), 0.45f, 0.25f, rng.F() * Mathf.PI * 2f, Color.white, crownCenter);

            mb.BeginSubmesh(); // side silhouette cards
            float y0 = crownBase * height * 0.8f;
            int count = lod == 0 ? 3 : 2;
            float rot0 = rng.F() * Mathf.PI;
            for (int k = 0; k < count; k++)
            {
                float a = rot0 + Mathf.PI * k / count;
                Vector3 d = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (crownR * 1.15f);
                Vector3 nrm = new Vector3(-Mathf.Sin(a), 0.35f, Mathf.Cos(a)).normalized;
                Vector3 dn = d.normalized;
                var ns = new[]
                {
                    (-dn * 0.6f + nrm * 0.4f + Vector3.up * 0.2f).normalized,
                    (dn * 0.6f + nrm * 0.4f + Vector3.up * 0.2f).normalized,
                    (dn * 0.4f + Vector3.up * 0.7f).normalized,
                    (-dn * 0.4f + Vector3.up * 0.7f).normalized,
                };
                AddCard(mb, new Vector3(0f, y0, 0f) - d, new Vector3(0f, y0, 0f) + d,
                    new Vector3(0f, top + 0.4f, 0f) + d, new Vector3(0f, top + 0.4f, 0f) - d, ns, new Color(0.9f, 0.9f, 0.9f, 1f));
            }
            return mb.ToMesh(name);
        }

        public static Mesh Broadleaf(string name, float height, int seed, int lod, float crownRatio, float crownHeightRatio,
            int branchCount, int cards)
        {
            var rng = new Rng(seed);
            var mb = new MeshBuilder();
            float trunkTop = height * 0.55f;
            var crownCenter = new Vector3(rng.Range(-0.3f, 0.3f), height * (1f - crownHeightRatio * 1.05f), rng.Range(-0.3f, 0.3f));
            float rx = height * crownRatio, ry = height * crownHeightRatio, rz = rx * rng.Range(0.85f, 1.05f);

            mb.BeginSubmesh(); // bark
            float r0 = height * 0.026f;
            AddLimb(mb, new Vector3(0f, -0.5f, 0f), new Vector3(0f, trunkTop, 0f), r0 * 1.15f, r0 * 0.7f,
                lod == 0 ? 7 : 5, lod == 0 ? 4 : 2, new Vector3(rng.Range(-0.25f, 0.25f), 0f, rng.Range(-0.25f, 0.25f)));
            int bcount = lod == 0 ? branchCount : 3;
            for (int b = 0; b < bcount; b++)
            {
                float a = 2f * Mathf.PI * (b + rng.Range(-0.2f, 0.2f)) / bcount;
                var start = new Vector3(0f, trunkTop * rng.Range(0.72f, 1f), 0f);
                var dir = new Vector3(Mathf.Cos(a), rng.Range(0.9f, 1.5f), Mathf.Sin(a)).normalized;
                var end = crownCenter + new Vector3(Mathf.Cos(a) * rx * 0.55f, ry * rng.Range(-0.1f, 0.45f), Mathf.Sin(a) * rz * 0.55f);
                end = start + (end - start) * rng.Range(0.85f, 1.05f);
                AddLimb(mb, start, end, r0 * 0.55f, r0 * 0.12f, lod == 0 ? 5 : 4, lod == 0 ? 3 : 2,
                    Vector3.Cross(dir, Vector3.up) * rng.Range(-0.6f, 0.6f));
            }

            mb.BeginSubmesh(); // leaf cards
            int nCards = lod == 0 ? cards : (int)(cards * 0.45f);
            float sizeMul = lod == 0 ? 1f : 1.35f;
            for (int i = 0; i < nCards; i++)
            {
                var dir = new Vector3(rng.Gauss(), rng.Gauss() * 0.8f, rng.Gauss()).normalized;
                float shell = Mathf.Pow(rng.F(), 0.35f) * 0.9f + 0.1f;
                Vector3 p = crownCenter + new Vector3(dir.x * rx, dir.y * ry, dir.z * rz) * shell;
                Vector3 outward = new Vector3((p.x - crownCenter.x) / rx, (p.y - crownCenter.y) / ry, (p.z - crownCenter.z) / rz).normalized;
                float s = rx * rng.Range(0.6f, 0.9f) * sizeMul;
                Vector3 face = (outward + new Vector3(rng.Gauss(), rng.Gauss(), rng.Gauss()) * 0.45f).normalized;
                Vector3 tangent = Vector3.Cross(face, Mathf.Abs(face.y) < 0.95f ? Vector3.up : Vector3.right).normalized;
                tangent = Quaternion.AngleAxis(rng.Range(-0.6f, 0.6f) * Mathf.Rad2Deg, face) * tangent;
                Vector3 bitan = Vector3.Cross(face, tangent).normalized;
                if (bitan.y < 0f) bitan = -bitan;
                float h = s * 0.5f;
                Vector3 nrm = (outward * 0.75f + Vector3.up * 0.35f).normalized;
                bool inner = shell < 0.55f;
                float shade = Mathf.Lerp(0.62f, 1f, Mathf.Clamp01((shell - 0.1f) / 0.9f)) * (inner ? 0.85f : 1f);
                bool mirror = rng.F() < 0.5f;
                AddCard(mb, p - tangent * h - bitan * h, p + tangent * h - bitan * h, p + tangent * h + bitan * h,
                    p - tangent * h + bitan * h, new[] { nrm, nrm, nrm, nrm }, new Color(shade, shade, shade, 1f), mirror);
            }
            return mb.ToMesh(name);
        }

        /// <summary>
        /// Impostor matching the capture frustum of the Godot bake (side capture is a square of
        /// 'sideSize' centred on the crown; top capture covers 'span').
        /// </summary>
        public static Mesh Impostor(string name, Bounds lod0Bounds)
        {
            var mb = new MeshBuilder();
            float span = Mathf.Max(lod0Bounds.size.x, lod0Bounds.size.z);
            float sideSize = Mathf.Max(span, lod0Bounds.size.y);
            float h = sideSize * 0.5f;
            float cy = lod0Bounds.min.y + lod0Bounds.size.y * 0.5f;
            float y0 = cy - h, y1 = cy + h;
            mb.BeginSubmesh();
            for (int k = 0; k < 2; k++)
            {
                float a = Mathf.PI * 0.5f * k;
                Vector3 d = new Vector3(Mathf.Cos(a), 0f, -Mathf.Sin(a)) * h;
                Vector3 nrm = (Vector3.up * 0.75f + new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * 0.25f).normalized;
                AddCard(mb, -d + Vector3.up * y0, d + Vector3.up * y0, d + Vector3.up * y1, -d + Vector3.up * y1,
                    new[] { nrm, nrm, nrm, nrm }, Color.white);
            }
            mb.BeginSubmesh();
            float s = span * 0.5f;
            float ty = lod0Bounds.min.y + lod0Bounds.size.y * 0.62f;
            var up = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            // top capture: image top (v = 1) is towards -Z
            AddCard(mb, new Vector3(-s, ty, s), new Vector3(s, ty, s), new Vector3(s, ty, -s), new Vector3(-s, ty, -s), up, Color.white);
            return mb.ToMesh(name);
        }

        public static int Triangles(Mesh m)
        {
            int t = 0;
            for (int s = 0; s < m.subMeshCount; s++) t += (int)m.GetIndexCount(s) / 3;
            return t;
        }
    }
}
