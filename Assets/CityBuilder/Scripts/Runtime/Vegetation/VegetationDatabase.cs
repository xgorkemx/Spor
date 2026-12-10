using System;
using UnityEngine;

namespace CityBuilder.Vegetation
{
    [Serializable]
    public class VegetationLod
    {
        public Mesh mesh;
        [Tooltip("One material per submesh.")]
        public Material[] materials;
        [Tooltip("This LOD is used while the instance is closer than this distance (m).")]
        public float maxDistance = 100f;
        public bool castShadows = true;
    }

    [Serializable]
    public class VegetationPrototype
    {
        public string name;
        public string category;      // conifer, broadleaf, shrub, rock, boulder
        public VegetationLod[] lods;
        [Tooltip("Height of the unscaled model, used for chunk bounds.")]
        public float height = 10f;
        public int triangleCountLod0;
    }

    /// <summary>
    /// Prototypes (meshes per LOD + materials) and the baked instance transforms of all
    /// trees, shrubs and rocks. Instance data is a binary TextAsset (see VegetationRenderer).
    /// </summary>
    [CreateAssetMenu(menuName = "CityBuilder/Vegetation Database")]
    public class VegetationDatabase : ScriptableObject
    {
        public VegetationPrototype[] prototypes = new VegetationPrototype[0];
        public TextAsset instanceData;
        [Tooltip("Chunk size (m) used for culling and LOD selection.")]
        public float chunkSize = 128f;
    }
}
