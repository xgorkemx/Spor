using System;
using System.Collections.Generic;
using System.IO;
using CityBuilder.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace CityBuilder.EditorTools
{
    /// <summary>
    /// Builds the terrain tiles from WorldData/unity:
    ///  * 6 x 6 tiles of 1024 m, 513^2 heightmap each (2 m spacing, shared edge samples => no seams)
    ///  * 8 PBR terrain layers (albedo / normal / mask) blended by the generated splat weights
    ///  * terrain detail grass (GPU instanced cross-card meshes) from the grass density maps
    ///  * TerrainCollider on every tile
    /// </summary>
    public static class TerrainBuilder
    {
        public const int TileSamples = 512;              // heightmap intervals per tile
        public const int HeightmapResolution = TileSamples + 1;
        public const int AlphamapResolution = 512;
        public const int DetailResolution = 512;

        // texture repeat in metres per layer slot (same as the Godot prototype)
        static readonly Dictionary<string, float> Repeat = new Dictionary<string, float>
        {
            { "grass_meadow", 3.5f }, { "grass_sparse", 4f }, { "forest_floor", 4f }, { "rock_cliff", 14f },
            { "beach_sand", 5f }, { "river_mud", 4f }, { "rocky_ground", 9f }, { "soil_dirt", 3.5f },
        };

        public class Result
        {
            public List<Terrain> tiles = new List<Terrain>();
            public int tilesX, tilesZ;
            public float tileSize;
            public Vector2 origin;
            public float minHeight, heightRange;
        }

        public static WorldDescription LoadDescription()
        {
            string path = Path.Combine(BuildPaths.UnityData, "world_unity.json");
            if (!File.Exists(path))
                throw new FileNotFoundException("world_unity.json missing - run Tools/worldgen first", path);
            return WorldDescription.FromJson(File.ReadAllText(path));
        }

        public static Result Build(WorldDescription world, Transform parent, Shader foliageShader)
        {
            int n = world.gridSize;
            float spacing = world.spacing;
            float tileSize = TileSamples * spacing;
            int tiles = n / TileSamples;
            if (tiles * TileSamples != n) throw new InvalidDataException($"grid size {n} is not a multiple of {TileSamples}");

            Debug.Log($"[Build] terrain: {tiles}x{tiles} tiles of {tileSize} m, heightmap {n}^2 at {spacing} m");
            float[] height = ReadFloats(Path.Combine(BuildPaths.UnityData, "height.r32"), n * n);
            byte[] splat = File.ReadAllBytes(Path.Combine(BuildPaths.UnityData, "splat.u8"));
            byte[] grass = File.ReadAllBytes(Path.Combine(BuildPaths.UnityData, "grass.u8"));
            int layerCount = world.textureSlots.Length;
            if (splat.Length != layerCount * n * n) throw new InvalidDataException("splat.u8 size mismatch");

            float minH = float.MaxValue, maxH = float.MinValue;
            foreach (var h in height) { if (h < minH) minH = h; if (h > maxH) maxH = h; }
            minH = Mathf.Floor(minH - 1f);
            float range = Mathf.Ceil(maxH - minH + 2f);

            AssetUtil.EnsureFolder(BuildPaths.GeneratedTerrain);
            var layers = BuildLayers(world.textureSlots);
            var material = BuildMaterial();
            var detailProtos = BuildGrass(foliageShader);

            var result = new Result
            {
                tilesX = tiles, tilesZ = tiles, tileSize = tileSize,
                origin = new Vector2(world.origin, world.origin), minHeight = minH, heightRange = range,
            };

            var heights = new float[HeightmapResolution, HeightmapResolution];
            var alpha = new float[AlphamapResolution, AlphamapResolution, layerCount];
            var detailA = new int[DetailResolution, DetailResolution];
            var detailB = new int[DetailResolution, DetailResolution];
            var rng = new System.Random(1923);

            for (int tz = 0; tz < tiles; tz++)
            {
                for (int tx = 0; tx < tiles; tx++)
                {
                    int x0 = tx * TileSamples, z0 = tz * TileSamples;
                    for (int y = 0; y < HeightmapResolution; y++)
                    {
                        int gz = Math.Min(z0 + y, n - 1);
                        for (int x = 0; x < HeightmapResolution; x++)
                        {
                            int gx = Math.Min(x0 + x, n - 1);
                            heights[y, x] = (height[gz * n + gx] - minH) / range;
                        }
                    }
                    for (int y = 0; y < AlphamapResolution; y++)
                    {
                        int gz = z0 + y * TileSamples / AlphamapResolution;
                        for (int x = 0; x < AlphamapResolution; x++)
                        {
                            int gx = x0 + x * TileSamples / AlphamapResolution;
                            int idx = gz * n + gx;
                            float sum = 0f;
                            for (int k = 0; k < layerCount; k++)
                            {
                                float w = splat[k * n * n + idx] / 255f;
                                alpha[y, x, k] = w;
                                sum += w;
                            }
                            if (sum <= 0f) alpha[y, x, 0] = 1f;
                            else if (Mathf.Abs(sum - 1f) > 1e-3f)
                                for (int k = 0; k < layerCount; k++) alpha[y, x, k] /= sum;
                        }
                    }
                    for (int y = 0; y < DetailResolution; y++)
                    {
                        int gz = z0 + y * TileSamples / DetailResolution;
                        for (int x = 0; x < DetailResolution; x++)
                        {
                            int gx = x0 + x * TileSamples / DetailResolution;
                            int idx = gz * n + gx;
                            detailA[y, x] = Dither(grass[idx] / 255f * 5f, rng);
                            detailB[y, x] = Dither(grass[n * n + idx] / 255f * 2.5f, rng);
                        }
                    }

                    var td = new TerrainData();
                    td.name = $"TerrainData_{tx}_{tz}";
                    td.heightmapResolution = HeightmapResolution;   // must be set before size
                    td.size = new Vector3(tileSize, range, tileSize);
                    td.SetHeights(0, 0, heights);
                    td.alphamapResolution = AlphamapResolution;
                    td.baseMapResolution = 1024;
                    td.terrainLayers = layers;
                    td.SetAlphamaps(0, 0, alpha);
                    td.SetDetailResolution(DetailResolution, 32);
                    td.SetDetailScatterMode(DetailScatterMode.InstanceCountMode);
                    td.detailPrototypes = detailProtos;
                    td.SetDetailLayer(0, 0, 0, detailA);
                    td.SetDetailLayer(0, 0, 1, detailB);
                    td.wavingGrassAmount = 0f;
                    AssetUtil.Save(td, $"{BuildPaths.GeneratedTerrain}/{td.name}.asset");

                    var go = Terrain.CreateTerrainGameObject(td);
                    go.name = $"Terrain_{tx}_{tz}";
                    go.transform.SetParent(parent, false);
                    go.transform.position = new Vector3(world.origin + tx * tileSize, minH, world.origin + tz * tileSize);
                    GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);
                    var t = go.GetComponent<Terrain>();
                    t.materialTemplate = material;
                    t.drawInstanced = true;
                    t.heightmapPixelError = 3f;
                    t.basemapDistance = 1400f;
                    t.shadowCastingMode = ShadowCastingMode.TwoSided;
                    t.detailObjectDistance = 140f;
                    t.detailObjectDensity = 1f;
                    t.treeDistance = 0f;
                    t.drawTreesAndFoliage = true;
                    t.allowAutoConnect = true;
                    t.groupingID = 1;
                    t.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    result.tiles.Add(t);
                }
                Debug.Log($"[Build] terrain row {tz + 1}/{tiles} done");
            }

            // verification: compare a few world samples against the source heights
            float maxErr = 0f;
            for (int k = 0; k < 16; k++)
            {
                int px = 97 + k * 181, pz = 61 + k * 187;
                float wx = world.origin + px * spacing, wz = world.origin + pz * spacing;
                int tx = Mathf.Min(tiles - 1, (int)((wx - world.origin) / tileSize));
                int tz = Mathf.Min(tiles - 1, (int)((wz - world.origin) / tileSize));
                var t = result.tiles[tz * tiles + tx];
                float got = t.SampleHeight(new Vector3(wx, 0f, wz)) + t.transform.position.y;
                maxErr = Mathf.Max(maxErr, Mathf.Abs(got - height[pz * n + px]));
            }
            Debug.Log($"[Build] terrain height verification: max |terrain - source| = {maxErr:0.000} m over 16 probes " +
                      $"(16-bit quantisation step {range / 65535f:0.0000} m)");
            return result;
        }

        static int Dither(float v, System.Random rng)
        {
            int i = Mathf.FloorToInt(v);
            if (rng.NextDouble() < v - i) i++;
            return i;
        }

        static float[] ReadFloats(string path, int count)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length != count * 4) throw new InvalidDataException($"{path}: expected {count * 4} bytes, got {bytes.Length}");
            var f = new float[count];
            Buffer.BlockCopy(bytes, 0, f, 0, bytes.Length);
            return f;
        }

        static TerrainLayer[] BuildLayers(string[] slots)
        {
            var layers = new TerrainLayer[slots.Length];
            for (int i = 0; i < slots.Length; i++)
            {
                string s = slots[i];
                string b = $"{BuildPaths.GroundTextures}/{s}";
                var layer = new TerrainLayer
                {
                    name = "Layer_" + s,
                    diffuseTexture = AssetUtil.Texture(b + "_albedo.png", AssetUtil.TexKind.Color),
                    normalMapTexture = AssetUtil.Texture(b + "_normal.png", AssetUtil.TexKind.Normal),
                    maskMapTexture = AssetUtil.Texture(b + "_mask.png", AssetUtil.TexKind.LinearAlpha),
                    tileSize = Vector2.one * (Repeat.TryGetValue(s, out var r) ? r : 4f),
                    normalScale = s == "rock_cliff" ? 1.3f : 1f,
                    smoothness = 1f,
                    metallic = 0f,
                };
                layer.maskMapRemapMin = Vector4.zero;
                layer.maskMapRemapMax = new Vector4(1f, 1f, 1f, s == "river_mud" ? 1f : 0.85f);
                if (s == "beach_sand") layer.diffuseRemapMax = new Vector4(1f, 0.97f, 0.92f, 1f);
                if (layer.diffuseTexture == null) Debug.LogError("[Build] missing ground texture " + b + "_albedo.png");
                layers[i] = AssetUtil.Save(layer, $"{BuildPaths.GeneratedTerrain}/Layer_{s}.terrainlayer");
            }
            return layers;
        }

        static Material BuildMaterial()
        {
            var shader = Shader.Find("Universal Render Pipeline/Terrain/Lit");
            if (shader == null) throw new Exception("URP Terrain/Lit shader not found - is URP installed?");
            var m = new Material(shader) { name = "TerrainLit_World" };
            m.SetFloat("_EnableInstancedPerPixelNormal", 1f);
            m.EnableKeyword("_TERRAIN_INSTANCED_PERPIXEL_NORMAL");
            m.EnableKeyword("_NORMALMAP");
            m.EnableKeyword("_MASKMAP");
            m.enableInstancing = true;
            return AssetUtil.Save(m, $"{BuildPaths.GeneratedTerrain}/TerrainLit_World.mat");
        }

        // ------------------------------------------------------------------
        // Grass (terrain details)
        // ------------------------------------------------------------------
        static DetailPrototype[] BuildGrass(Shader foliage)
        {
            var defs = new[]
            {
                new { name = "GrassMeadow", tex = "grass_strip", width = 0.9f, height = 0.42f },
                new { name = "GrassTall", tex = "grass_strip_tall", width = 0.8f, height = 0.55f },
            };
            var protos = new DetailPrototype[defs.Length];
            for (int i = 0; i < defs.Length; i++)
            {
                var d = defs[i];
                var mesh = GrassMesh(d.width, d.height);
                mesh.name = d.name + "_Mesh";
                AssetUtil.Save(mesh, $"{BuildPaths.GeneratedTerrain}/{mesh.name}.asset");

                var tex = AssetUtil.Texture($"{BuildPaths.Cards}/{d.tex}.png", AssetUtil.TexKind.ColorAlpha, 1024,
                    TextureWrapMode.Clamp, 0.35f);
                var mat = new Material(foliage) { name = d.name + "_Mat", enableInstancing = true };
                mat.SetTexture("_BaseMap", tex);
                mat.SetColor("_BaseColor", new Color(0.92f, 1f, 0.86f, 1f));
                mat.SetFloat("_Cutoff", 0.35f);
                mat.SetFloat("_AlphaClip", 1f);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.SetFloat("_Cull", (float)CullMode.Off);
                mat.SetFloat("_ObjectHeight", d.height);
                mat.SetFloat("_WindStrength", 1.4f);
                mat.SetFloat("_WindFlutter", 0.4f);
                mat.SetFloat("_Translucency", 0.6f);
                mat.SetFloat("_AOFromHeight", 0.45f);
                mat.SetFloat("_ColorVariation", 0.08f);
                mat.SetFloat("_Smoothness", 0.15f);
                mat.SetFloat("_FadeStart", 105f);
                mat.SetFloat("_FadeEnd", 138f);
                mat.renderQueue = (int)RenderQueue.AlphaTest;
                AssetUtil.Save(mat, $"{BuildPaths.GeneratedTerrain}/{mat.name}.mat");

                var go = new GameObject(d.name);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                string prefabPath = $"{BuildPaths.GeneratedTerrain}/{d.name}.prefab";
                AssetUtil.EnsureFolder(BuildPaths.GeneratedTerrain);
                var prefab = PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
                UnityEngine.Object.DestroyImmediate(go);

                var p = new DetailPrototype
                {
                    prototype = prefab,
                    usePrototypeMesh = true,
                    useInstancing = true,
                    renderMode = DetailRenderMode.VertexLit,
                    minWidth = 0.8f, maxWidth = 1.35f,
                    minHeight = 0.7f, maxHeight = 1.45f,
                    noiseSpread = 0.2f,
                    healthyColor = Color.white,
                    dryColor = new Color(0.9f, 0.85f, 0.7f),
                    useDensityScaling = true,
                };
                if (!p.Validate(out string err)) Debug.LogError($"[Build] grass prototype {d.name} invalid: {err}");
                protos[i] = p;
            }
            return protos;
        }

        /// <summary>Three crossed vertical cards (same layout as the Godot grass card mesh).</summary>
        public static Mesh GrassMesh(float width, float height)
        {
            var v = new List<Vector3>();
            var nrm = new List<Vector3>();
            var uv = new List<Vector2>();
            var col = new List<Color>();
            var tri = new List<int>();
            for (int k = 0; k < 3; k++)
            {
                float a = Mathf.PI * k / 3f;
                Vector3 d = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (width * 0.5f);
                int b = v.Count;
                v.Add(-d); v.Add(d); v.Add(d + Vector3.up * height); v.Add(-d + Vector3.up * height);
                uv.Add(new Vector2(0, 0)); uv.Add(new Vector2(1, 0)); uv.Add(new Vector2(1, 1)); uv.Add(new Vector2(0, 1));
                for (int i = 0; i < 4; i++) nrm.Add(Vector3.up);
                col.Add(new Color(0.7f, 0.7f, 0.7f)); col.Add(new Color(0.7f, 0.7f, 0.7f)); col.Add(Color.white); col.Add(Color.white);
                tri.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 });
            }
            var m = new Mesh();
            m.SetVertices(v);
            m.SetNormals(nrm);
            m.SetUVs(0, uv);
            m.SetColors(col);
            m.SetTriangles(tri, 0);
            m.RecalculateTangents();
            m.RecalculateBounds();
            return m;
        }
    }
}
