using System;
using System.Collections.Generic;
using System.IO;
using CityBuilder.Vegetation;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace CityBuilder.EditorTools
{
    /// <summary>
    /// Builds the vegetation database: 6 procedural card trees (3 LODs incl. impostor),
    /// 4 scanned shrubs, 4 scanned rocks, 2 boulders (Poly Haven, CC0), and the instance
    /// transforms of every placed object (WorldData/unity/vegetation.bin).
    /// </summary>
    public static class VegetationBuilder
    {
        class TreeDef
        {
            public string name, kind, whorlTex;
            public float h, cb, rr, cr, ch;
            public int seed, cards;
            public Color tint;
        }

        static readonly TreeDef[] Trees =
        {
            new TreeDef { name = "spruce_a", kind = "conifer", h = 19f, seed = 11, cb = 0.16f, rr = 0.19f, whorlTex = "conifer_whorl", tint = new Color(0.86f, 0.95f, 0.86f) },
            new TreeDef { name = "spruce_b", kind = "conifer", h = 25f, seed = 23, cb = 0.22f, rr = 0.15f, whorlTex = "conifer_whorl", tint = new Color(0.8f, 0.9f, 0.85f) },
            new TreeDef { name = "pine_c", kind = "conifer", h = 14f, seed = 37, cb = 0.3f, rr = 0.24f, whorlTex = "pine_whorl", tint = new Color(0.95f, 1f, 0.88f) },
            new TreeDef { name = "oak_a", kind = "broadleaf", h = 15f, seed = 101, cr = 0.34f, ch = 0.3f, cards = 170, whorlTex = "leaf_cluster_a", tint = new Color(0.92f, 1f, 0.86f) },
            new TreeDef { name = "beech_b", kind = "broadleaf", h = 20f, seed = 202, cr = 0.27f, ch = 0.36f, cards = 200, whorlTex = "leaf_cluster_b", tint = new Color(0.98f, 1f, 0.84f) },
            new TreeDef { name = "maple_c", kind = "broadleaf", h = 11f, seed = 303, cr = 0.38f, ch = 0.32f, cards = 140, whorlTex = "leaf_cluster_a", tint = new Color(1f, 0.98f, 0.8f) },
        };

        class ScanDef
        {
            public string name, category;
            public float smin, smax, range;
        }

        static readonly ScanDef[] Scans =
        {
            new ScanDef { name = "shrub_tall", category = "shrub", smin = 0.8f, smax = 1.3f, range = 120f },
            new ScanDef { name = "shrub_round", category = "shrub", smin = 0.8f, smax = 1.4f, range = 120f },
            new ScanDef { name = "bush_low", category = "shrub", smin = 1.4f, smax = 2.4f, range = 90f },
            new ScanDef { name = "fern", category = "shrub", smin = 1.6f, smax = 2.6f, range = 70f },
            new ScanDef { name = "rock_moss_a", category = "rock", smin = 0.5f, smax = 1.6f, range = 220f },
            new ScanDef { name = "rock_moss_b", category = "rock", smin = 0.5f, smax = 1.6f, range = 220f },
            new ScanDef { name = "rock_moss_c", category = "rock", smin = 0.6f, smax = 1.8f, range = 220f },
            new ScanDef { name = "rock_moss_d", category = "rock", smin = 0.6f, smax = 1.8f, range = 220f },
            new ScanDef { name = "boulder_face_a", category = "boulder", smin = 1.5f, smax = 3.2f, range = 600f },
            new ScanDef { name = "boulder_face_b", category = "boulder", smin = 1.5f, smax = 3.2f, range = 600f },
        };

        public const float TreeLod0 = 85f, TreeLod1 = 260f, TreeImpostor = 3500f;

        [Serializable]
        class ModelJson
        {
            public string name, asset, node, category;
            public float height, width;
            public int triangles;
            public SubJson[] submeshes;
        }

        [Serializable]
        class SubJson
        {
            public string material, albedo, normal, mask;
            public bool alphaClip, doubleSided;
            public float cutoff;
        }

        public class Result
        {
            public VegetationDatabase database;
            public Dictionary<string, int> placed = new Dictionary<string, int>();
            public int total;
        }

        public static Result Build(Shader foliage)
        {
            string dir = BuildPaths.GeneratedVegetation;
            AssetUtil.EnsureFolder(dir + "/Meshes");
            AssetUtil.EnsureFolder(dir + "/Materials");

            var protos = new List<VegetationPrototype>();
            var byCategory = new Dictionary<string, List<int>>();
            var scale = new List<Vector2>();
            var sinkFactor = new List<float>();

            void Register(VegetationPrototype p, Vector2 scaleRange, float sink)
            {
                if (!byCategory.TryGetValue(p.category, out var list)) byCategory[p.category] = list = new List<int>();
                list.Add(protos.Count);
                protos.Add(p);
                scale.Add(scaleRange);
                sinkFactor.Add(sink);
            }

            // ---------------- trees ----------------
            var bark = new
            {
                albedo = AssetUtil.Texture(BuildPaths.BarkTextures + "/bark_albedo.png", AssetUtil.TexKind.Color, 1024),
                normal = AssetUtil.Texture(BuildPaths.BarkTextures + "/bark_normal.png", AssetUtil.TexKind.Normal, 1024),
                mask = AssetUtil.Texture(BuildPaths.BarkTextures + "/bark_mask.png", AssetUtil.TexKind.LinearAlpha, 1024),
            };
            Texture2D Card(string n) => AssetUtil.Texture($"{BuildPaths.Cards}/{n}.png", AssetUtil.TexKind.ColorAlpha, 1024,
                TextureWrapMode.Clamp, 0.4f);

            foreach (var d in Trees)
            {
                var barkMat = FoliageMat(foliage, $"{d.name}_bark", null, d.h, new Color(0.82f, 0.78f, 0.74f), 0.2f,
                    alphaClip: false, cull: CullMode.Back, translucency: 0f, wind: 1f, flutter: 0f);
                barkMat.SetTexture("_BaseMap", bark.albedo);
                barkMat.SetTexture("_BumpMap", bark.normal);
                barkMat.SetTexture("_MaskMap", bark.mask);
                barkMat.SetFloat("_UseNormalMap", 1f);
                barkMat.EnableKeyword("_NORMALMAP");
                barkMat.SetFloat("_Smoothness", 0.35f);
                barkMat.SetTextureScale("_BaseMap", Vector2.one);
                Save(barkMat, d.name + "_bark");

                Mesh lod0, lod1;
                Material[] mats;
                if (d.kind == "conifer")
                {
                    lod0 = ProceduralTrees.Conifer($"{d.name}_lod0", d.h, d.seed, 0, d.cb, d.rr);
                    lod1 = ProceduralTrees.Conifer($"{d.name}_lod1", d.h, d.seed, 1, d.cb, d.rr);
                    var whorl = Save(FoliageMat(foliage, $"{d.name}_whorl", Card(d.whorlTex), d.h, d.tint, 0.35f), d.name + "_whorl");
                    var side = Save(FoliageMat(foliage, $"{d.name}_side", Card("conifer_side"), d.h, d.tint * 0.92f, 0.35f), d.name + "_side");
                    mats = new[] { barkMat, whorl, side };
                }
                else
                {
                    lod0 = ProceduralTrees.Broadleaf($"{d.name}_lod0", d.h, d.seed, 0, d.cr, d.ch, 5, d.cards);
                    lod1 = ProceduralTrees.Broadleaf($"{d.name}_lod1", d.h, d.seed, 1, d.cr, d.ch, 5, d.cards);
                    var leaf = Save(FoliageMat(foliage, $"{d.name}_leaf", Card(d.whorlTex), d.h, d.tint, 0.45f), d.name + "_leaf");
                    mats = new[] { barkMat, leaf };
                }
                var imp = ProceduralTrees.Impostor($"{d.name}_lod2", lod0.bounds);
                var impSide = FoliageMat(foliage, $"{d.name}_impostor_side", Card($"{d.name}_impostor_side"), d.h, Color.white, 0.15f,
                    wind: 0.25f, flutter: 0f);
                impSide.SetFloat("_FadeStart", TreeImpostor * 0.86f);
                impSide.SetFloat("_FadeEnd", TreeImpostor);
                var impTop = FoliageMat(foliage, $"{d.name}_impostor_top", Card($"{d.name}_impostor_top"), d.h, Color.white, 0f,
                    wind: 0f, flutter: 0f);
                impTop.SetFloat("_FadeStart", TreeImpostor * 0.86f);
                impTop.SetFloat("_FadeEnd", TreeImpostor);
                Save(impSide, d.name + "_impostor_side");
                Save(impTop, d.name + "_impostor_top");

                SaveMesh(lod0); SaveMesh(lod1); SaveMesh(imp);
                var p = new VegetationPrototype
                {
                    name = d.name,
                    category = d.kind,
                    height = d.h,
                    triangleCountLod0 = ProceduralTrees.Triangles(lod0),
                    lods = new[]
                    {
                        new VegetationLod { mesh = lod0, materials = mats, maxDistance = TreeLod0, castShadows = true },
                        new VegetationLod { mesh = lod1, materials = mats, maxDistance = TreeLod1, castShadows = true },
                        new VegetationLod { mesh = imp, materials = new[] { impSide, impTop }, maxDistance = TreeImpostor, castShadows = false },
                    },
                };
                Register(p, new Vector2(0.68f, 1.22f), -1f);
                Debug.Log($"[Build] tree {d.name}: lod0 {ProceduralTrees.Triangles(lod0)} tris, lod1 {ProceduralTrees.Triangles(lod1)}, " +
                          $"impostor {ProceduralTrees.Triangles(imp)}");
            }

            // ---------------- scanned shrubs / rocks ----------------
            foreach (var s in Scans)
            {
                string jsonPath = Path.Combine(BuildPaths.Models, s.name + ".json");
                string meshPath = Path.Combine(BuildPaths.Models, s.name + ".cbmesh");
                if (!File.Exists(jsonPath) || !File.Exists(meshPath))
                {
                    Debug.LogError($"[Build] model {s.name} missing in WorldData/models - run Tools/assets/fetch_assets.py");
                    continue;
                }
                var mj = JsonUtility.FromJson<ModelJson>(File.ReadAllText(jsonPath));
                var mesh = ReadCbMesh(meshPath, s.name + "_lod0");
                SaveMesh(mesh);
                var mats = new Material[mj.submeshes.Length];
                for (int i = 0; i < mats.Length; i++)
                    mats[i] = Save(ScanMaterial(foliage, s, mj, mj.submeshes[i]), $"{s.name}_{i}");
                var p = new VegetationPrototype
                {
                    name = s.name,
                    category = s.category,
                    height = Mathf.Max(0.3f, mj.height),
                    triangleCountLod0 = ProceduralTrees.Triangles(mesh),
                    lods = new[] { new VegetationLod { mesh = mesh, materials = mats, maxDistance = s.range, castShadows = s.category != "shrub" || mj.height > 1f } },
                };
                Register(p, new Vector2(s.smin, s.smax), s.category == "shrub" ? 0.03f : 0.18f);
                Debug.Log($"[Build] {s.category} {s.name}: {p.triangleCountLod0} tris, h {mj.height:0.00} m");
            }

            // ---------------- instances ----------------
            var instances = new List<Matrix4x4>[protos.Count];
            for (int i = 0; i < instances.Length; i++) instances[i] = new List<Matrix4x4>();
            var result = new Result();
            var rng = new System.Random(4242);
            string vegPath = Path.Combine(BuildPaths.UnityData, "vegetation.bin");
            using (var br = new BinaryReader(File.OpenRead(vegPath)))
            {
                string magic = new string(br.ReadChars(4));
                if (magic != "CBVG") throw new InvalidDataException("vegetation.bin: bad magic");
                br.ReadInt32();
                int cats = br.ReadInt32();
                for (int c = 0; c < cats; c++)
                {
                    int nl = br.ReadInt32();
                    string cat = new string(br.ReadChars(nl));
                    int count = br.ReadInt32();
                    int stride = br.ReadInt32();
                    var rec = new float[stride];
                    byCategory.TryGetValue(cat, out var variants);
                    int placed = 0;
                    for (int i = 0; i < count; i++)
                    {
                        for (int k = 0; k < stride; k++) rec[k] = br.ReadSingle();
                        if (variants == null || variants.Count == 0) continue;
                        int vi = variants[Mathf.Min((int)(rec[5] * variants.Count), variants.Count - 1)];
                        var p = protos[vi];
                        Vector2 sr = scale[vi];
                        float sc = Mathf.Lerp(sr.x, sr.y, rec[4]);
                        var pos = new Vector3(rec[0], rec[1], rec[2]);
                        var rot = Quaternion.Euler(0f, rec[3] * Mathf.Rad2Deg, 0f);
                        if (cat == "conifer" || cat == "broadleaf")
                        {
                            pos.y -= 0.25f;
                        }
                        else if (cat == "shrub")
                        {
                            pos.y -= p.height * sc * sinkFactor[vi];
                        }
                        else
                        {
                            float nx = stride > 6 ? rec[6] : 0f, nz = stride > 7 ? rec[7] : 0f;
                            var nrm = new Vector3(nx, Mathf.Sqrt(Mathf.Max(0.05f, 1f - nx * nx - nz * nz)), nz).normalized;
                            var tilt = Quaternion.AngleAxis((float)rng.NextDouble() * 20f,
                                new Vector3((float)rng.NextDouble() - 0.5f, 0f, (float)rng.NextDouble() - 0.5f).normalized);
                            rot = Quaternion.FromToRotation(Vector3.up, nrm) * rot * tilt;
                            pos.y -= p.height * sc * sinkFactor[vi];
                        }
                        instances[vi].Add(Matrix4x4.TRS(pos, rot, Vector3.one * sc));
                        placed++;
                    }
                    result.placed[cat] = placed;
                    result.total += placed;
                    Debug.Log($"[Build] placed {placed} {cat}");
                }
            }

            string bytesPath = dir + "/vegetation_instances.bytes";
            string full = Path.Combine(BuildPaths.ProjectRoot, bytesPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            using (var bw = new BinaryWriter(File.Create(full)))
            {
                bw.Write(new[] { 'C', 'B', 'V', 'I' });
                bw.Write(1);
                bw.Write(protos.Count);
                foreach (var list in instances)
                {
                    bw.Write(list.Count);
                    foreach (var m in list)
                        for (int k = 0; k < 16; k++) bw.Write(m[k]);
                }
            }
            AssetDatabase.ImportAsset(bytesPath, ImportAssetOptions.ForceSynchronousImport);

            var db = ScriptableObject.CreateInstance<VegetationDatabase>();
            db.prototypes = protos.ToArray();
            db.instanceData = AssetDatabase.LoadAssetAtPath<TextAsset>(bytesPath);
            db.chunkSize = 128f;
            if (db.instanceData == null) Debug.LogError("[Build] vegetation instance data failed to import");
            result.database = AssetUtil.Save(db, dir + "/VegetationDatabase.asset");
            return result;
        }

        static Material Save(Material m, string name) => AssetUtil.Save(m, $"{BuildPaths.GeneratedVegetation}/Materials/{name}.mat");

        static void SaveMesh(Mesh m) => AssetUtil.Save(m, $"{BuildPaths.GeneratedVegetation}/Meshes/{m.name}.asset");

        static Material FoliageMat(Shader foliage, string name, Texture2D tex, float height, Color tint, float ao,
            bool alphaClip = true, CullMode cull = CullMode.Off, float translucency = 0.7f, float wind = 1f, float flutter = 1f)
        {
            var m = new Material(foliage) { name = name, enableInstancing = true };
            if (tex != null) m.SetTexture("_BaseMap", tex);
            tint.a = 1f;
            m.SetColor("_BaseColor", tint);
            m.SetFloat("_ObjectHeight", height);
            m.SetFloat("_AOFromHeight", ao);
            m.SetFloat("_Cutoff", 0.4f);
            m.SetFloat("_AlphaClip", alphaClip ? 1f : 0f);
            if (alphaClip) m.EnableKeyword("_ALPHATEST_ON"); else m.DisableKeyword("_ALPHATEST_ON");
            m.SetFloat("_Cull", (float)cull);
            m.SetFloat("_Translucency", translucency);
            m.SetFloat("_WindStrength", wind);
            m.SetFloat("_WindFlutter", flutter);
            m.SetFloat("_ColorVariation", 0.12f);
            m.SetFloat("_Smoothness", 0.22f);
            m.renderQueue = alphaClip ? (int)RenderQueue.AlphaTest : (int)RenderQueue.Geometry;
            return m;
        }

        static Material ScanMaterial(Shader foliage, ScanDef s, ModelJson mj, SubJson sub)
        {
            var albedo = AssetUtil.Texture(sub.albedo, sub.alphaClip ? AssetUtil.TexKind.ColorAlpha : AssetUtil.TexKind.Color, 1024,
                TextureWrapMode.Repeat, sub.alphaClip ? sub.cutoff : -1f);
            var normal = string.IsNullOrEmpty(sub.normal) ? null : AssetUtil.Texture(sub.normal, AssetUtil.TexKind.Normal, 1024);
            var mask = AssetUtil.Texture(sub.mask, AssetUtil.TexKind.LinearAlpha, 1024);
            if (s.category == "shrub")
            {
                var m = FoliageMat(foliage, $"{s.name}_{sub.material}", albedo, mj.height, Color.white, 0.3f,
                    alphaClip: sub.alphaClip, cull: sub.doubleSided ? CullMode.Off : CullMode.Back, translucency: 0.45f,
                    wind: 0.35f, flutter: 0.6f);
                m.SetFloat("_Cutoff", sub.cutoff);
                m.SetFloat("_BackfaceFlip", 1f);
                if (normal != null)
                {
                    m.SetTexture("_BumpMap", normal);
                    m.SetFloat("_UseNormalMap", 1f);
                    m.EnableKeyword("_NORMALMAP");
                }
                m.SetTexture("_MaskMap", mask);
                m.SetFloat("_Smoothness", 0.6f);
                m.SetFloat("_FadeStart", s.range * 0.8f);
                m.SetFloat("_FadeEnd", s.range);
                return m;
            }
            // rocks / boulders: standard URP Lit (opaque, no wind)
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            var r = new Material(lit) { name = $"{s.name}_{sub.material}", enableInstancing = true };
            r.SetTexture("_BaseMap", albedo);
            r.SetColor("_BaseColor", Color.white);
            if (normal != null)
            {
                r.SetTexture("_BumpMap", normal);
                r.SetFloat("_BumpScale", 1f);
                r.EnableKeyword("_NORMALMAP");
            }
            r.SetTexture("_MetallicGlossMap", mask);   // R metallic, A smoothness
            r.EnableKeyword("_METALLICSPECGLOSSMAP");
            r.SetTexture("_OcclusionMap", mask);       // G occlusion
            r.SetFloat("_OcclusionStrength", 1f);
            r.EnableKeyword("_OCCLUSIONMAP");
            r.SetFloat("_Smoothness", 1f);
            r.SetFloat("_GlossMapScale", 1f);
            r.SetFloat("_Metallic", 0f);
            return r;
        }

        /// <summary>Reads the simple binary mesh written by Tools/assets/fetch_assets.py.</summary>
        public static Mesh ReadCbMesh(string path, string name)
        {
            using (var br = new BinaryReader(File.OpenRead(path)))
            {
                if (new string(br.ReadChars(4)) != "CBMS") throw new InvalidDataException(path + ": bad magic");
                br.ReadInt32();
                int vc = br.ReadInt32();
                bool hasTan = br.ReadInt32() != 0;
                var pos = new Vector3[vc];
                var nrm = new Vector3[vc];
                var uv = new Vector2[vc];
                for (int i = 0; i < vc; i++) pos[i] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                for (int i = 0; i < vc; i++) nrm[i] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                for (int i = 0; i < vc; i++) uv[i] = new Vector2(br.ReadSingle(), br.ReadSingle());
                Vector4[] tan = null;
                if (hasTan)
                {
                    tan = new Vector4[vc];
                    for (int i = 0; i < vc; i++) tan[i] = new Vector4(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                }
                int subCount = br.ReadInt32();
                var mesh = new Mesh { name = name };
                if (vc > 65000) mesh.indexFormat = IndexFormat.UInt32;
                mesh.vertices = pos;
                mesh.normals = nrm;
                mesh.uv = uv;
                var colors = new Color[vc];
                for (int i = 0; i < vc; i++) colors[i] = Color.white;
                mesh.colors = colors;
                mesh.subMeshCount = subCount;
                for (int s = 0; s < subCount; s++)
                {
                    int ic = br.ReadInt32();
                    var idx = new int[ic];
                    for (int i = 0; i < ic; i++) idx[i] = (int)br.ReadUInt32();
                    mesh.SetTriangles(idx, s);
                }
                if (tan != null) mesh.tangents = tan;
                else mesh.RecalculateTangents();
                mesh.RecalculateBounds();
                return mesh;
            }
        }
    }
}
