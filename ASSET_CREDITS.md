# Asset Kaynakları (Credits)

Bu projedeki tüm üçüncü taraf görsel asset'ler **CC0 1.0 (Public Domain)** lisanslıdır.
Asset'ler repoya gömülmez; derleme sırasında `Tools/assets/fetch_assets.py` tarafından
orijinal kaynaklarından indirilir. Her indirmenin kaynağı, yazarı ve dosya URL'leri
`WorldData/asset_sources.json` dosyasına yazılır.

CC0 atıf zorunlu kılmaz; yine de emeği geçenleri aşağıda listeliyoruz.

## Zemin malzemeleri (Terrain Layer, 2K PBR)

| Slot | Asset | Kaynak | Yazar | Lisans | Format | Kullanım |
|---|---|---|---|---|---|---|
| grass_meadow | Grass004 | https://ambientcg.com/view?id=Grass004 | ambientCG (Lennart Demes) | CC0 1.0 | 2K JPG (Color, NormalGL, Roughness, AO, Displacement) | Çayır / düz alan çimi |
| grass_sparse | sparse_grass | https://polyhaven.com/a/sparse_grass | Amal Kumar | CC0 1.0 | 2K JPG/PNG (diff, nor_gl, rough, ao, disp) | Seyrek çim, yamaçlar |
| forest_floor | forrest_ground_01 | https://polyhaven.com/a/forrest_ground_01 | Rob Tuytel | CC0 1.0 | 2K | Orman zemini |
| rock_cliff | aerial_rocks_02 | https://polyhaven.com/a/aerial_rocks_02 | Rob Tuytel | CC0 1.0 | 2K | Dik kayalık / dağ yüzeyi |
| beach_sand | coast_sand_01 | https://polyhaven.com/a/coast_sand_01 | Rob Tuytel | CC0 1.0 | 2K | Sahil kumu |
| river_mud | brown_mud_02 | https://polyhaven.com/a/brown_mud_02 | Rob Tuytel | CC0 1.0 | 2K | Nehir / göl kıyısı çamuru |
| rocky_ground | aerial_ground_rock | https://polyhaven.com/a/aerial_ground_rock | Rob Tuytel | CC0 1.0 | 2K | Taşlı zemin, yüksek bölgeler |
| soil_dirt | Ground037 | https://ambientcg.com/view?id=Ground037 | ambientCG (Lennart Demes) | CC0 1.0 | 2K JPG | Toprak, sanayi alanı |

## Ağaç kabuğu

| Asset | Kaynak | Yazar | Lisans | Format | Kullanım |
|---|---|---|---|---|---|
| bark_brown_02 | https://polyhaven.com/a/bark_brown_02 | Rob Tuytel | CC0 1.0 | 1K | Prosedürel ağaç gövde/dalları |

## 3D modeller (taranmış, glTF 1K → `.cbmesh`)

| Proje adı | Asset (node) | Kaynak | Yazar | Lisans | Format | Kullanım |
|---|---|---|---|---|---|---|
| shrub_tall | shrub_02 (shrub_02_a) | https://polyhaven.com/a/shrub_02 | Rico Cilliers | CC0 1.0 | glTF 1K | Çalı |
| shrub_round | shrub_02 (shrub_02_d) | https://polyhaven.com/a/shrub_02 | Rico Cilliers | CC0 1.0 | glTF 1K | Çalı |
| bush_low | wild_rooibos_bush (a) | https://polyhaven.com/a/wild_rooibos_bush | James Ray Cock, Jenelle van Heerden | CC0 1.0 | glTF 1K | Alçak çalı |
| fern | fern_02 (fern_02_b) | https://polyhaven.com/a/fern_02 | Rob Tuytel, Rico Cilliers | CC0 1.0 | glTF 1K | Eğrelti otu (orman altı) |
| rock_moss_a / b | rock_moss_set_01 (rock01, rock04) | https://polyhaven.com/a/rock_moss_set_01 | Kless Gyzen | CC0 1.0 | glTF 1K | Yosunlu kayalar |
| rock_moss_c / d | rock_moss_set_02 (rock10, rock11) | https://polyhaven.com/a/rock_moss_set_02 | Kless Gyzen | CC0 1.0 | glTF 1K | Yosunlu kayalar |
| boulder_face_a | rock_face_01 | https://polyhaven.com/a/rock_face_01 | Dario Barresi | CC0 1.0 | glTF 1K | Büyük kaya blokları |
| boulder_face_b | rock_face_02 | https://polyhaven.com/a/rock_face_02 | Dario Barresi, Rico Cilliers | CC0 1.0 | glTF 1K | Büyük kaya blokları |

## Bitki kartları (repoda: `Assets/CityBuilder/Art/Vegetation/Cards/`)

Bu PNG'ler proje içinde üretildi (türev çalışma). Kaynak olarak aşağıdaki CC0 Poly Haven
taramaları kullanıldı; türev kartlar da CC0 olarak sunulur.

| Dosya | Türetildiği kaynak | Lisans | Format | Kullanım |
|---|---|---|---|---|
| conifer_whorl.png, conifer_side.png | https://polyhaven.com/a/fir_sapling | CC0 1.0 | PNG 1024² RGBA | Ladin dal kartları |
| pine_whorl.png | https://polyhaven.com/a/pine_sapling_small | CC0 1.0 | PNG 1024² RGBA | Çam dal kartları |
| leaf_cluster_a.png, leaf_cluster_b.png | https://polyhaven.com/a/searsia_lucida | CC0 1.0 | PNG 1024² RGBA | Geniş yapraklı ağaç yaprak kümeleri |
| grass_strip.png, grass_strip_tall.png | https://polyhaven.com/a/grass_medium_01 , https://polyhaven.com/a/grass_medium_02 | CC0 1.0 | PNG 1024² RGBA | Terrain detay çimi |
| *_impostor_side.png, *_impostor_top.png (6 tür) | Projenin prosedürel ağaçlarından render | CC0 1.0 | PNG 512² RGBA | Uzak mesafe billboard (impostor) LOD |

## Proje içinde üretilenler (üçüncü taraf değil)

- Arazi yükseklik haritası, nehirler, göl, sahil, bölgeler ve bitki yerleşimi: `Tools/worldgen/generate_world.py` (seed 1923).
- Prosedürel ağaç meshleri (ladin ×2, çam, meşe, kayın, akçaağaç): `ProceduralTrees.cs`.
- Su normal ve köpük dokuları: `WaterBuilder.cs` (prosedürel gürültü).
- Gökyüzü: Unity'nin dahili `Skybox/Procedural` shader'ı.
