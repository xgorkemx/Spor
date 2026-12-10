# Spor

## CityBuilder World — PART 1 (Unity 6, URP)

Modern bir şehir kurma oyunu için gerçekçi, büyük bir açık dünya temeli. Bu aşamada
yalnızca **dünya** var: kamera/yol/bina/ekonomi sistemleri PART 2+ içindir.

| | |
|---|---|
| Motor | Unity **6000.3.30f1** (Unity 6.3 LTS), Universal Render Pipeline 17.0.4 |
| Hedef | Windows 64-bit `.exe` (Mono), D3D11 / D3D12 / Vulkan |
| Harita | 4 km × 4 km oynanabilir alan, 6,144 km × 6,144 km toplam arazi (ufuk için) |
| Arazi | 6 × 6 = 36 Terrain tile (1024 m), 513² heightmap / tile (2 m çözünürlük), collider'lı |
| İçerik | dağlar (kuzey), tepeler, vadiler, 2 nehir (ana nehir + dere), göl, güneyde deniz kıyısı, orman, kayalar; şehir merkezi / sanayi / 2 banliyö için düz alanlar |
| Bitki | ~137 000 ağaç/çalı/kaya (GPU instancing, 128 m chunk, LOD + impostor, frustum + arazi oklüzyon culling) + terrain detay çimi |
| Su | nehir / göl / deniz: derinlik soğurması, kırılma, Fresnel yansıma, güneş parlaması, kıyı köpüğü, denizde Gerstner dalgası |
| Atmosfer | prosedürel gökyüzü, yumuşak gölge (4 cascade, 4096), üstel sis, ACES tonemapping, bloom, SMAA; gün/gece döngüsüne hazır |

> **Dürüstlük notu:** Kod Unity 6000.0.87 DLL'lerine karşı yerelde derlendi (0 hata), veri hattı
> yerelde çalıştırıldı. Shader'lar ve gerçek Unity derlemesi ilk kez GitHub Actions'ta çalışacak;
> ilk derlemenin log'unu kontrol edin (aşağıya bakın).

---

## 1. `.exe` nasıl alınır (bilgisayarınıza Unity kurmadan)

Derleme GitHub Actions üzerinde, GameCI'nin Unity Docker imajında yapılır. Unity ücretsiz de
olsa bir **Unity hesabı + Personal lisans** ister. Bunu bir kez kurmanız yeterli.

### 1.1 Unity lisans dosyası (`.ulf`) oluşturma — bir kerelik

1. https://id.unity.com adresinden ücretsiz Unity hesabı açın (varsa atlayın).
2. **Unity Hub**'ı kurun: https://unity.com/download (yalnızca Hub; Editor kurmanıza gerek yok).
3. Hub'da giriş yapın → sol alttaki dişli (**Settings / Preferences**) → **Licenses** →
   **Add** → **Get a free personal license**.
4. Oluşan dosyayı bulun:
   - Windows: `C:\ProgramData\Unity\Unity_lic.ulf`
   - macOS: `/Library/Application Support/Unity/Unity_lic.ulf`
5. Dosyayı Not Defteri ile açın, **tüm içeriği** kopyalayın.

### 1.2 GitHub secret'larını ekleme

GitHub'da bu repo → **Settings** → **Secrets and variables** → **Actions** →
**New repository secret** ile üç secret ekleyin:

| Ad | Değer |
|---|---|
| `UNITY_LICENSE` | `Unity_lic.ulf` dosyasının tam içeriği (`<?xml ...` ile başlar) |
| `UNITY_EMAIL` | Unity hesabınızın e-postası |
| `UNITY_PASSWORD` | Unity hesabınızın şifresi |

⚠️ Bu değerleri **asla** koda, issue'ya, sohbete veya commit'e yazmayın. Yalnızca GitHub
secret ekranına girin. (Hesabınızda 2 adımlı doğrulama açıksa GameCI giriş yapamayabilir;
o durumda GameCI dokümanına bakın: https://game-ci.github.io/docs/github/activation)

### 1.3 Derlemeyi çalıştırma ve indirme

1. Repo → **Actions** → **Build Windows** → **Run workflow** (ya da `main`'e push).
2. İlk derleme uzun sürer (~40–90 dk: dünya üretimi ~5 dk, asset indirme ~2 dk,
   Unity Docker imajı + import + derleme). Sonrakiler önbellek sayesinde daha hızlıdır.
3. Bitince çalıştırma sayfasının altındaki **Artifacts** bölümünden **CityBuilder-Windows**
   zip'ini indirin, bir klasöre çıkarın, `CityBuilder.exe`'yi çalıştırın.
   Windows SmartScreen uyarı verirse: **Ek bilgi → Yine de çalıştır** (imzasız exe).

Sistem: Windows 10/11 64-bit, DirectX 11 uyumlu ekran kartı (önerilen: 4 GB+ VRAM, 8 GB+ RAM).

---

## 2. Kontroller

| Tuş | İşlev |
|---|---|
| Sağ fare (basılı) + fare | Etrafa bak |
| W A S D | İleri / sol / geri / sağ |
| E / Q | Yukarı / aşağı |
| Shift / Ctrl | 5× hızlı / 5× yavaş |
| Fare tekerleği | Temel hızı değiştir (hız yükseklikle de artar) |
| 1 – 6 | Hazır noktalar: 1 şehir merkezi, 2 sanayi, 3 göl, 4 dağlar, 5 sahil, 6 genel bakış |
| F1 | Yardım |
| F3 | Performans / istatistik paneli (FPS, en kötü kare, bitki sayıları, bellek, hata sayısı) |
| F12 | Ekran görüntüsü (`%USERPROFILE%\AppData\LocalLow\CityBuilder\CityBuilder World\Screenshots`) |
| T | Gün döngüsünü aç/kapat |
| [ / ] | Saati geri / ileri al (Türkçe Q klavyede **Ğ / Ü** tuşları) |
| L | Bitki LOD mesafe ölçeği (0.5 / 0.75 / 1 / 1.5) |
| O | Arazi oklüzyon culling aç/kapat |
| G | Çim / bitki çizimini aç/kapat |
| V | VSync aç/kapat |
| Esc | Çıkış |

## 3. Hata bildirirken

Oyun her şeyi şu dosyaya yazar (sistem bilgisi, `[World] ready`, 15 sn'de bir `[Perf]` satırı, hatalar):

```
%USERPROFILE%\AppData\LocalLow\CityBuilder\CityBuilder World\Player.log
```

Bir sorun olursa bu dosyayı ve F3 panelinin ekran görüntüsünü (F12) paylaşın.
Derleme hatası olursa Actions sayfasındaki **"Unity ile sahneyi olustur..."** adımının log'u yeterli.

---

## 4. Proje yapısı

```
.github/workflows/build-windows.yml   CI: veri üret → asset indir → Unity derle → artifact
Tools/
  worldgen/generate_world.py          arazi, erozyon, nehir/göl/deniz, bölgeler, bitki yerleşimi (seed 1923)
  worldgen/export_unity.py            Unity formatı: height.r32, splat.u8, grass.u8, vegetation.bin, world_unity.json
  assets/fetch_assets.py              CC0 doku/model indirme + dönüştürme (Poly Haven, ambientCG)
  requirements.txt
Assets/CityBuilder/
  Art/Vegetation/Cards/               bitki kartları + impostor dokuları (CC0)
  Shaders/Foliage.shader              rüzgâr, translucency, dither fade, instancing
  Shaders/Water.shader                nehir / göl / deniz
  Scripts/Runtime/                    (asmdef CityBuilder.Runtime)
    Core/      WorldDescription, WorldInfo (bölge sorguları), WorldBootstrap
    World/     TerrainGrid (tile erişimi, yükseklik/normal, oklüzyon alanı)
    Vegetation/VegetationDatabase, VegetationRenderer (chunk + LOD + culling)
    Environment/EnvironmentController (güneş yolu, gün/gece, sis, ambient, rüzgâr)
    Debug/     DebugFlyCamera, DebugOverlay
  Scripts/Editor/                     (asmdef CityBuilder.Editor) sahneyi koddan üretir
    WorldBuilder (menü + CI giriş noktası), ProjectConfigurator (URP/Player ayarları),
    TerrainBuilder, VegetationBuilder, ProceduralTrees, WaterBuilder, BuildPaths
  Generated/                          (git'e girmez) derlemede üretilen sahne, terrain, materyal
WorldData/                            (git'e girmez) Python çıktıları + indirme önbelleği
ASSET_CREDITS.md / ASSET_LICENSES.md  tüm asset'lerin kaynak ve lisansları
```

### Kendi bilgisayarınızda Unity ile açmak (isteğe bağlı)

```
pip install -r Tools/requirements.txt
python3 -I Tools/worldgen/generate_world.py . --out WorldData/source
python3 -I Tools/worldgen/export_unity.py WorldData/source WorldData/unity
python3 -I Tools/assets/fetch_assets.py .
```

Sonra projeyi Unity 6000.3.30f1 ile açıp menüden **CityBuilder → 1 - Dunyayi olustur**, ardından
**CityBuilder → 2 - Windows .exe derle**.

## 5. PART 2 için hazır olanlar

- `WorldInfo.Instance`: `ZoneAt(pos)`, `FindZone("city_center")`, `IsInsidePlayableArea(pos)`, `SeaLevel`,
  nehir yolları ve göl bilgisi (`description.rivers`, `description.lakes`) → yol/köprü yerleşimi için.
- `TerrainGrid.Instance`: `HeightAt(x,z)`, `NormalAt(x,z)`, `TileAt(pos)` → bina/yol yerleştirme, eğim kontrolü.
- `EnvironmentController`: `timeOfDay`, `autoCycle` → oyun saati ile bağlanmaya hazır.
- Bitki sistemi chunk tabanlı; yol/bina alanından bitki temizleme PART 2'de chunk verisi üzerinden eklenecek.
- Kamera şu an yalnızca test amaçlı (`DebugFlyCamera`); şehir kurucu kamerası PART 2'de.
