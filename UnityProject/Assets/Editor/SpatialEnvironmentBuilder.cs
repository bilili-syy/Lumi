using System.Collections.Generic;
using System.IO;
using PhotonVR.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace PhotonVR.Editor
{
    /// <summary>
    /// Round 5 High-Resolution 3D Architectural & Nature Environment Builder (docs/quest3-round5-glass.md).
    /// Replaces all earlier procedural stripe/noise/disc environments with genuine metric 3D modeled geometry,
    /// Poly Haven CC0 4K graded equirectangular HDRI panoramas, 2K PBR wood maps (albedo/normal/roughness),
    /// baked vertex AO & grounded contact shadows, and offline-rendered 512x320 real scene thumbnails:
    ///   1. WarmLounge ("暮光木屋", V2 Benchmark, Default) — 3D dark-walnut plank floor, 3D beveled fluted timber
    ///      side walls, 3D raftered wood ceiling with thin warm cove, 3-bay panoramic window wall with deep sill
    ///      & dark steel mullions providing real stereo parallax against 4K twilight mountain valley, 2 asymmetrical
    ///      3D ribbed Washi paper floor lamps on wooden cross-stands, and 2 foreground upholstered lounge sofa wings.
    ///   2. DuskLake ("湖畔栈台", V3) — 3D individual beveled timber pier planks with gaps, rim fascia & pilings,
    ///      staggered 3D mooring bollards with warm amber collar lanterns & sagging catenary hemp ropes, distance-
    ///      filtered calm lake water surface, and 4K graded blue-hour twilight panorama.
    ///   3. MoonlitClouds ("月照雪岭", V3) — 3D sculpted undulating snowfield & alpine berms, faceted snow-dusted
    ///      granite boulders with grounded contact AO, 3D layered silhouetted alpine pine forest flanks, and 4K
    ///      graded nocturnal moonlit alpine panorama with single natural moon.
    /// </summary>
    public static partial class SpatialEnvironmentBuilder
    {
        private const string EnvAssetDir = "Assets/Materials/Environments";
        private const string EnvTexDir = "Assets/Textures/Environments";
        private const int ThumbCaptureLayer = 31;

        public struct BuiltEnvironments
        {
            public GameObject WarmLoungeRoot;
            public GameObject DuskLakeRoot;
            public GameObject MoonlitCloudsRoot;
            public GameObject MarsRoot;
            public GameObject HomeTheaterRoot;
            public Texture2D[] SceneThumbnails; // SpatialEnvironmentCatalog order
        }

        private struct PbrTexSet
        {
            public Texture2D WoodBase;
            public Texture2D WoodNormal;
            public Texture2D WoodRough;
            public Texture2D FabricBase;
            public Texture2D FabricNormal;
            public Texture2D SnowBase;
            public Texture2D SnowNormal;
            public Texture2D RockBase;
            public Texture2D RockNormal;
            public Texture2D SkyCabin;
            public Texture2D SkyLake;
            public Texture2D SkySnow;
            public Texture2D WhiteTex;
            public Texture2D FlatNormalTex;
        }

        private class MeshBuilder
        {
            private readonly List<Vector3> _verts = new List<Vector3>(2048);
            private readonly List<Vector3> _norms = new List<Vector3>(2048);
            private readonly List<Vector2> _uvs = new List<Vector2>(2048);
            private readonly List<Color> _cols = new List<Color>(2048);
            private readonly List<int> _tris = new List<int>(4096);

            public int AddVertex(Vector3 pos, Vector3 norm, Vector2 uv, float ao = 1f, float contact = 1f, float accent = 0f)
            {
                int idx = _verts.Count;
                _verts.Add(pos);
                _norms.Add(norm.normalized);
                _uvs.Add(uv);
                _cols.Add(new Color(Mathf.Clamp01(ao), Mathf.Clamp01(contact), Mathf.Clamp01(accent), 1f));
                return idx;
            }

            public void AddTri(int a, int b, int c)
            {
                _tris.Add(a);
                _tris.Add(b);
                _tris.Add(c);
            }

            public void AddQuad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 n,
                Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 uv3,
                float ao0, float ao1, float ao2, float ao3,
                float c0 = 1f, float c1 = 1f, float c2 = 1f, float c3 = 1f)
            {
                int i0 = AddVertex(p0, n, uv0, ao0, c0);
                int i1 = AddVertex(p1, n, uv1, ao1, c1);
                int i2 = AddVertex(p2, n, uv2, ao2, c2);
                int i3 = AddVertex(p3, n, uv3, ao3, c3);
                AddTri(i0, i1, i2);
                AddTri(i0, i2, i3);
            }

            public void AddTintedBox(Vector3 center, Vector3 size, Quaternion rotation, Color tint)
            {
                int start = _cols.Count;
                AddBox(center, size, rotation);
                for (int i = start; i < _cols.Count; ++i) _cols[i] = tint * _cols[i].r;
            }

            public void AddBox(Vector3 center, Vector3 size, Quaternion rot, float uvScale = 0.5f,
                float aoTop = 1f, float aoBot = 0.72f, float aoSide = 0.88f, float contactBot = 0.80f, Vector2 uvOffset = default)
            {
                Vector3 h = size * 0.5f;
                Vector3 c000 = center + rot * new Vector3(-h.x, -h.y, -h.z);
                Vector3 c100 = center + rot * new Vector3( h.x, -h.y, -h.z);
                Vector3 c110 = center + rot * new Vector3( h.x,  h.y, -h.z);
                Vector3 c010 = center + rot * new Vector3(-h.x,  h.y, -h.z);
                Vector3 c001 = center + rot * new Vector3(-h.x, -h.y,  h.z);
                Vector3 c101 = center + rot * new Vector3( h.x, -h.y,  h.z);
                Vector3 c111 = center + rot * new Vector3( h.x,  h.y,  h.z);
                Vector3 c011 = center + rot * new Vector3(-h.x,  h.y,  h.z);

                Vector3 nx = rot * Vector3.right;
                Vector3 ny = rot * Vector3.up;
                Vector3 nz = rot * Vector3.forward;

                float ux = size.x * uvScale;
                float uy = size.y * uvScale;
                float uz = size.z * uvScale;

                // +Y Top
                AddQuad(c010, c011, c111, c110, ny,
                    uvOffset + new Vector2(0, 0), uvOffset + new Vector2(0, uz), uvOffset + new Vector2(ux, uz), uvOffset + new Vector2(ux, 0),
                    aoTop, aoTop, aoTop, aoTop);
                // -Y Bottom
                AddQuad(c001, c000, c100, c101, -ny,
                    uvOffset + new Vector2(0, uz), uvOffset + new Vector2(0, 0), uvOffset + new Vector2(ux, 0), uvOffset + new Vector2(ux, uz),
                    aoBot, aoBot, aoBot, aoBot, contactBot, contactBot, contactBot, contactBot);
                // -Z Front (facing viewer at -Z)
                AddQuad(c000, c010, c110, c100, -nz,
                    uvOffset + new Vector2(0, 0), uvOffset + new Vector2(0, uy), uvOffset + new Vector2(ux, uy), uvOffset + new Vector2(ux, 0),
                    aoBot, aoSide, aoSide, aoBot, contactBot, 1f, 1f, contactBot);
                // +Z Back
                AddQuad(c101, c111, c011, c001, nz,
                    uvOffset + new Vector2(0, 0), uvOffset + new Vector2(0, uy), uvOffset + new Vector2(ux, uy), uvOffset + new Vector2(ux, 0),
                    aoBot, aoSide, aoSide, aoBot, contactBot, 1f, 1f, contactBot);
                // -X Left
                AddQuad(c001, c011, c010, c000, -nx,
                    uvOffset + new Vector2(0, 0), uvOffset + new Vector2(0, uy), uvOffset + new Vector2(uz, uy), uvOffset + new Vector2(uz, 0),
                    aoBot, aoSide, aoSide, aoBot, contactBot, 1f, 1f, contactBot);
                // +X Right
                AddQuad(c100, c110, c111, c101, nx,
                    uvOffset + new Vector2(0, 0), uvOffset + new Vector2(0, uy), uvOffset + new Vector2(uz, uy), uvOffset + new Vector2(uz, 0),
                    aoBot, aoSide, aoSide, aoBot, contactBot, 1f, 1f, contactBot);
            }

            public void AddCylinder(Vector3 bottomCenter, float botR, float topR, float height, int segs,
                float aoBot = 0.52f, float aoTop = 0.96f, bool capTop = true, bool capBottom = false)
            {
                int baseIdx = _verts.Count;
                for (int i = 0; i <= segs; i++)
                {
                    float u = (float)i / segs;
                    float a = u * Mathf.PI * 2f;
                    float c = Mathf.Cos(a);
                    float s = Mathf.Sin(a);
                    Vector3 radial = new Vector3(c, 0f, s);
                    Vector3 slopeN = new Vector3(c, (botR - topR) / Mathf.Max(height, 0.01f), s).normalized;
                    AddVertex(bottomCenter + radial * botR, slopeN, new Vector2(u * 2f, 0f), aoBot, aoBot);
                    AddVertex(bottomCenter + Vector3.up * height + radial * topR, slopeN, new Vector2(u * 2f, height * 0.8f), aoTop, 1f);
                }
                for (int i = 0; i < segs; i++)
                {
                    int b0 = baseIdx + i * 2;
                    int t0 = b0 + 1;
                    int b1 = b0 + 2;
                    int t1 = b0 + 3;
                    AddTri(b0, t0, b1);
                    AddTri(b1, t0, t1);
                }
                if (capTop && topR > 0.001f)
                {
                    int centerIdx = AddVertex(bottomCenter + Vector3.up * height, Vector3.up, new Vector2(0.5f, 0.5f), aoTop, 1f);
                    int ringStart = _verts.Count;
                    for (int i = 0; i <= segs; i++)
                    {
                        float a = (float)i / segs * Mathf.PI * 2f;
                        float c = Mathf.Cos(a);
                        float s = Mathf.Sin(a);
                        AddVertex(bottomCenter + new Vector3(c * topR, height, s * topR), Vector3.up, new Vector2(0.5f + c * 0.5f, 0.5f + s * 0.5f), aoTop, 1f);
                    }
                    for (int i = 0; i < segs; i++)
                    {
                        AddTri(centerIdx, ringStart + i + 1, ringStart + i);
                    }
                }
                if (capBottom && botR > 0.001f)
                {
                    int centerIdx = AddVertex(bottomCenter, Vector3.down, new Vector2(0.5f, 0.5f), aoBot, aoBot);
                    int ringStart = _verts.Count;
                    for (int i = 0; i <= segs; i++)
                    {
                        float a = (float)i / segs * Mathf.PI * 2f;
                        float c = Mathf.Cos(a);
                        float s = Mathf.Sin(a);
                        AddVertex(bottomCenter + new Vector3(c * botR, 0f, s * botR), Vector3.down, new Vector2(0.5f + c * 0.5f, 0.5f + s * 0.5f), aoBot, aoBot);
                    }
                    for (int i = 0; i < segs; i++)
                    {
                        AddTri(centerIdx, ringStart + i, ringStart + i + 1);
                    }
                }
            }

            public void AddTubeAlongCurve(Vector3[] points, float radius, int radialSegs, float ao = 0.85f)
            {
                if (points == null || points.Length < 2) return;
                int ringCount = points.Length;
                int stride = radialSegs + 1;
                int baseIdx = _verts.Count;

                for (int r = 0; r < ringCount; r++)
                {
                    Vector3 tang;
                    if (r == 0) tang = (points[1] - points[0]).normalized;
                    else if (r == ringCount - 1) tang = (points[r] - points[r - 1]).normalized;
                    else tang = (points[r + 1] - points[r - 1]).normalized;

                    Vector3 upRef = Mathf.Abs(Vector3.Dot(tang, Vector3.up)) > 0.92f ? Vector3.right : Vector3.up;
                    Vector3 right = Vector3.Cross(upRef, tang).normalized;
                    Vector3 up = Vector3.Cross(tang, right).normalized;
                    float v = (float)r / (ringCount - 1) * 4.5f;

                    for (int s = 0; s <= radialSegs; s++)
                    {
                        float u = (float)s / radialSegs;
                        float ang = u * Mathf.PI * 2f;
                        Vector3 n = right * Mathf.Cos(ang) + up * Mathf.Sin(ang);
                        AddVertex(points[r] + n * radius, n, new Vector2(u * 2f, v), ao, 1f);
                    }
                }

                for (int r = 0; r < ringCount - 1; r++)
                {
                    for (int s = 0; s < radialSegs; s++)
                    {
                        int a = baseIdx + r * stride + s;
                        int b = a + 1;
                        int c = a + stride;
                        int d = c + 1;
                        // Outward-facing clockwise winding matching outward tube normals (verified by quest3_cabin_check.py)
                        AddTri(a, b, c);
                        AddTri(b, d, c);
                    }
                }
            }

            public Mesh Build(string meshName)
            {
                var mesh = new Mesh { name = meshName };
                if (_verts.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
                mesh.SetVertices(_verts);
                mesh.SetNormals(_norms);
                mesh.SetUVs(0, _uvs);
                mesh.SetColors(_cols);
                mesh.SetTriangles(_tris, 0);
                mesh.RecalculateBounds();
                mesh.RecalculateTangents();
                return mesh;
            }
        }

        public static BuiltEnvironments BuildAllEnvironments()
        {
            EnsureDir("Assets/Materials");
            EnsureDir(EnvAssetDir);

            PbrTexSet tex = ConfigureAndLoadTextures();

            GameObject warmRoot = BuildTwilightCabin(tex);
            GameObject lakeRoot = BuildLakesidePier(tex);
            GameObject snowRoot = BuildMoonlitRidge(tex);
            GameObject marsRoot = BuildMars();
            GameObject homeRoot = BuildHomeTheater(tex);
            marsRoot.SetActive(false);

            // Capture real 512x320 thumbnails directly from our newly built 3D environments (zero room photo!)
            Texture2D thumbMr = GeneratePassthroughIconThumbnail();
            Texture2D thumbCabin = RenderEnvironmentThumbnail(warmRoot, SpatialSceneId.WarmLounge,
                new Vector3(0f, 1.38f, -0.35f), new Vector3(0f, 1.24f, 4.10f), 64f);
            Texture2D thumbLake = RenderEnvironmentThumbnail(lakeRoot, SpatialSceneId.DuskLake,
                new Vector3(0f, 1.34f, -0.25f), new Vector3(0f, 0.96f, 4.50f), 64f);
            Texture2D thumbSnow = RenderEnvironmentThumbnail(snowRoot, SpatialSceneId.MoonlitClouds,
                new Vector3(0f, 1.38f, -0.20f), new Vector3(0f, 1.15f, 6.00f), 64f);

            Texture2D thumbMars = RenderEnvironmentThumbnail(marsRoot, SpatialSceneId.Mars,
                new Vector3(0f, 1.35f, 0f), new Vector3(1.7f, 1.1f, 4f), 58f);
            Texture2D thumbHome = RenderEnvironmentThumbnail(homeRoot, SpatialSceneId.HomeTheater,
                new Vector3(0f, 1.40f, -0.45f), new Vector3(0f, 1.30f, 3.60f), 62f);
            homeRoot.SetActive(false);
            marsRoot.SetActive(false);
            warmRoot.SetActive(false);
            lakeRoot.SetActive(false);
            snowRoot.SetActive(false);

            return new BuiltEnvironments
            {
                WarmLoungeRoot = warmRoot,
                DuskLakeRoot = lakeRoot,
                MoonlitCloudsRoot = snowRoot,
                MarsRoot = marsRoot,
                HomeTheaterRoot = homeRoot,
                SceneThumbnails = new[] { thumbMr, thumbCabin, thumbLake, thumbSnow, thumbMars, thumbHome }
            };
        }

        // =====================================================================
        // Texture Import Configuration (Poly Haven CC0 4K Skies & 2K PBR Wood)
        // =====================================================================

        private static PbrTexSet ConfigureAndLoadTextures()
        {
            ConfigureTexImporter(EnvTexDir + "/DarkWood_BaseColor_2K.jpg", isNormal: false, sRGB: true, maxSize: 2048, aniso: 8, clampV: false, androidMaxSize: 1024);
            ConfigureTexImporter(EnvTexDir + "/DarkWood_Normal_2K.jpg", isNormal: true, sRGB: false, maxSize: 2048, aniso: 8, clampV: false, androidMaxSize: 1024);
            ConfigureTexImporter(EnvTexDir + "/DarkWood_Roughness_2K.jpg", isNormal: false, sRGB: false, maxSize: 2048, aniso: 8, clampV: false, androidMaxSize: 1024);
            ConfigureTexImporter(EnvTexDir + "/SofaFabric_BaseColor_512.png", isNormal: false, sRGB: true, maxSize: 512, aniso: 8, clampV: false, androidMaxSize: 512);
            ConfigureTexImporter(EnvTexDir + "/SofaFabric_Normal_512.png", isNormal: true, sRGB: false, maxSize: 512, aniso: 8, clampV: false, androidMaxSize: 512);
            ConfigureTexImporter(EnvTexDir + "/SnowDrift_BaseColor_512.png", isNormal: false, sRGB: true, maxSize: 512, aniso: 8, clampV: false, androidMaxSize: 512);
            ConfigureTexImporter(EnvTexDir + "/SnowDrift_Normal_512.png", isNormal: true, sRGB: false, maxSize: 512, aniso: 8, clampV: false, androidMaxSize: 512);
            ConfigureTexImporter(EnvTexDir + "/AlpineRock_BaseColor_512.png", isNormal: false, sRGB: true, maxSize: 512, aniso: 8, clampV: false, androidMaxSize: 512);
            ConfigureTexImporter(EnvTexDir + "/AlpineRock_Normal_512.png", isNormal: true, sRGB: false, maxSize: 512, aniso: 8, clampV: false, androidMaxSize: 512);

            ConfigureTexImporter(EnvTexDir + "/Sky_TwilightCabin_4K.png", isNormal: false, sRGB: true, maxSize: 4096, aniso: 4, clampV: true, androidMaxSize: 4096);
            ConfigureTexImporter(EnvTexDir + "/Sky_LakesidePier_4K.png", isNormal: false, sRGB: true, maxSize: 4096, aniso: 4, clampV: true, androidMaxSize: 4096);
            ConfigureTexImporter(EnvTexDir + "/Sky_MoonlitRidge_4K.png", isNormal: false, sRGB: true, maxSize: 4096, aniso: 4, clampV: true, androidMaxSize: 4096);

            return new PbrTexSet
            {
                WoodBase = AssetDatabase.LoadAssetAtPath<Texture2D>(EnvTexDir + "/DarkWood_BaseColor_2K.jpg"),
                WoodNormal = AssetDatabase.LoadAssetAtPath<Texture2D>(EnvTexDir + "/DarkWood_Normal_2K.jpg"),
                WoodRough = AssetDatabase.LoadAssetAtPath<Texture2D>(EnvTexDir + "/DarkWood_Roughness_2K.jpg"),
                FabricBase = AssetDatabase.LoadAssetAtPath<Texture2D>(EnvTexDir + "/SofaFabric_BaseColor_512.png"),
                FabricNormal = AssetDatabase.LoadAssetAtPath<Texture2D>(EnvTexDir + "/SofaFabric_Normal_512.png"),
                SnowBase = AssetDatabase.LoadAssetAtPath<Texture2D>(EnvTexDir + "/SnowDrift_BaseColor_512.png"),
                SnowNormal = AssetDatabase.LoadAssetAtPath<Texture2D>(EnvTexDir + "/SnowDrift_Normal_512.png"),
                RockBase = AssetDatabase.LoadAssetAtPath<Texture2D>(EnvTexDir + "/AlpineRock_BaseColor_512.png"),
                RockNormal = AssetDatabase.LoadAssetAtPath<Texture2D>(EnvTexDir + "/AlpineRock_Normal_512.png"),
                SkyCabin = AssetDatabase.LoadAssetAtPath<Texture2D>(EnvTexDir + "/Sky_TwilightCabin_4K.png"),
                SkyLake = AssetDatabase.LoadAssetAtPath<Texture2D>(EnvTexDir + "/Sky_LakesidePier_4K.png"),
                SkySnow = AssetDatabase.LoadAssetAtPath<Texture2D>(EnvTexDir + "/Sky_MoonlitRidge_4K.png"),
                WhiteTex = Texture2D.whiteTexture,
                FlatNormalTex = GetOrCreateFlatNormalTex()
            };
        }

        private static void ConfigureTexImporter(string path, bool isNormal, bool sRGB, int maxSize, int aniso, bool clampV, int androidMaxSize = -1)
        {
            if (!File.Exists(Path.GetFullPath(path))) return;
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                importer = AssetImporter.GetAtPath(path) as TextureImporter;
            }
            if (importer == null) return;

            bool dirty = false;
            TextureImporterType targetType = isNormal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            if (importer.textureType != targetType) { importer.textureType = targetType; dirty = true; }
            if (!isNormal && importer.sRGBTexture != sRGB) { importer.sRGBTexture = sRGB; dirty = true; }
            if (importer.maxTextureSize != maxSize) { importer.maxTextureSize = maxSize; dirty = true; }
            if (!importer.mipmapEnabled) { importer.mipmapEnabled = true; dirty = true; }
            if (importer.anisoLevel != aniso) { importer.anisoLevel = aniso; dirty = true; }
            if (importer.filterMode != FilterMode.Trilinear) { importer.filterMode = FilterMode.Trilinear; dirty = true; }
            TextureWrapMode targetU = TextureWrapMode.Repeat;
            TextureWrapMode targetV = clampV ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
            if (importer.wrapModeU != targetU) { importer.wrapModeU = targetU; dirty = true; }
            if (importer.wrapModeV != targetV) { importer.wrapModeV = targetV; dirty = true; }
            if (importer.textureCompression != TextureImporterCompression.CompressedHQ)
            {
                importer.textureCompression = TextureImporterCompression.CompressedHQ;
                dirty = true;
            }

            // Explicit Android ASTC 6x6 override keeps Quest 3 VRAM & APK size tight without harming visual quality.
            int targetAndroidSize = androidMaxSize > 0 ? androidMaxSize : maxSize;
            TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings("Android");
            if (!android.overridden || android.maxTextureSize != targetAndroidSize || android.format != TextureImporterFormat.ASTC_6x6)
            {
                android.name = "Android";
                android.overridden = true;
                android.maxTextureSize = targetAndroidSize;
                android.format = TextureImporterFormat.ASTC_6x6;
                android.compressionQuality = 50;
                importer.SetPlatformTextureSettings(android);
                dirty = true;
            }

            if (dirty) importer.SaveAndReimport();
        }

        private static Texture2D GetOrCreateFlatNormalTex()
        {
            string path = EnvAssetDir + "/Tex_FlatNormal.png";
            Texture2D existing = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (existing != null) return existing;

            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            var px = new Color[16];
            for (int i = 0; i < 16; i++) px[i] = new Color(0.5f, 0.5f, 1.0f, 1.0f);
            t.SetPixels(px);
            t.Apply();
            File.WriteAllBytes(Path.GetFullPath(path), t.EncodeToPNG());
            Object.DestroyImmediate(t);

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var imp = AssetImporter.GetAtPath(path) as TextureImporter;
            if (imp != null)
            {
                imp.textureType = TextureImporterType.NormalMap;
                imp.mipmapEnabled = false;
                imp.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        // =====================================================================
        // SCENE 01: 暮光木屋 (WarmLounge — V2 Benchmark, Default Virtual Scene)
        // =====================================================================

        private static GameObject BuildTwilightCabin(PbrTexSet tex)
        {
            var root = new GameObject("Env_WarmLounge");

            Shader skySh = Shader.Find("PhotonVR/EnvSkyboxPanorama");
            Shader pbrSh = Shader.Find("PhotonVR/EnvPbrSurface");
            Shader lanternSh = Shader.Find("PhotonVR/EnvPaperLantern");
            Shader haloSh = Shader.Find("PhotonVR/EnvLanternHalo");

            // Shared Cabin Lighting Parameters (Restrained twilight fill + warm ivory-amber Washi lanterns + side-focused cove!)
            Color ambSky = new Color(0.088f, 0.108f, 0.155f, 1f);
            Color ambGnd = new Color(0.042f, 0.036f, 0.032f, 1f);
            Vector4 keyDir = new Vector4(0.14f, 0.30f, 0.94f, 0.48f);
            Color keyCol = new Color(0.58f, 0.68f, 0.88f, 1f);
            Vector4 lampA = new Vector4(-2.34f, 0.72f, 3.22f, 6.4f);
            Color lampColA = new Color(1.00f, 0.74f, 0.44f, 2.35f);
            Vector4 lampB = new Vector4(2.46f, 0.65f, 3.36f, 5.8f);
            Color lampColB = new Color(1.00f, 0.72f, 0.42f, 1.95f);
            Vector4 coveParams = new Vector4(3.44f, 3.14f, 3.96f, 0.64f);
            Color coveColor = new Color(1.00f, 0.70f, 0.38f, 1f);

            // 1. 4K Graded Twilight Mountain Valley Panorama (calmed sky exposure preserves ridge depth & focus on video!)
            Material matSky = CreateEnvMat("Mat_Cabin_Sky4K.mat", skySh, 2010);
            matSky.SetTexture("_MainTex", tex.SkyCabin);
            matSky.SetFloat("_Exposure", 0.74f);
            matSky.SetColor("_HorizonTint", new Color(0.06f, 0.08f, 0.14f, 0.16f));
            matSky.SetFloat("_HorizonHeight", 0.08f);
            matSky.SetFloat("_YawOffset", 0.0f);
            matSky.SetColor("_SunsetGlow", new Color(0.46f, 0.26f, 0.15f, 0.18f));
            matSky.SetFloat("_EnvAlpha", 1f);

            Mesh skyMesh = SaveOrUpdateMesh("Mesh_Cabin_SkyDome.asset", CreateSkySphereMesh(56f, 48, 26));
            CreateMeshChild("TwilightMountainSky4K", root.transform, new Vector3(0f, 1.35f, 0f), Quaternion.identity, skyMesh, matSky);

            // 2. Materials (De-reddened Smoked Walnut PBR + Dedicated Warm-Bronze Pedestal + True Woven Matte Fabric + Restrained Cove)
            Material matFloor = ConfigurePbrMat("Mat_Cabin_FloorWood.mat", pbrSh, tex.WoodBase, tex.WoodNormal, tex.WoodRough,
                new Color(0.68f, 0.70f, 0.70f, 1f), 1.15f, 0.56f, 0.04f, new Vector2(3.2f, 3.8f),
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, lampB, lampColB, videoBounce: 0.055f);
            matFloor.SetVector("_CoveParams", new Vector4(3.44f, 3.14f, 3.96f, 0.12f));
            matFloor.SetColor("_CoveColor", coveColor);

            Material matFluted = ConfigurePbrMat("Mat_Cabin_FlutedWood.mat", pbrSh, tex.WoodBase, tex.WoodNormal, tex.WoodRough,
                new Color(0.50f, 0.54f, 0.56f, 1f), 1.05f, 0.72f, 0.02f, new Vector2(1.0f, 1.0f),
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, lampB, lampColB, videoBounce: 0.015f);
            matFluted.SetVector("_CoveParams", coveParams);
            matFluted.SetColor("_CoveColor", coveColor);

            Material matCeiling = ConfigurePbrMat("Mat_Cabin_CeilingWood.mat", pbrSh, tex.WoodBase, tex.WoodNormal, tex.WoodRough,
                new Color(0.46f, 0.50f, 0.52f, 1f), 0.95f, 0.74f, 0.02f, new Vector2(2.6f, 2.8f),
                ambSky * 1.05f, ambGnd * 1.25f, keyDir, keyCol, lampA, lampColA * 0.55f, lampB, lampColB * 0.55f, videoBounce: 0.0f);
            matCeiling.SetVector("_CoveParams", new Vector4(3.44f, 3.16f, 3.96f, 0.85f));
            matCeiling.SetColor("_CoveColor", coveColor);

            Material matSteel = ConfigurePbrMat("Mat_Cabin_SteelMullion.mat", pbrSh, tex.WhiteTex, tex.FlatNormalTex, tex.WhiteTex,
                new Color(0.055f, 0.058f, 0.064f, 1f), 0.1f, 0.36f, 0.78f, Vector2.one,
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, lampB, lampColB, videoBounce: 0.0f);
            matSteel.SetVector("_CoveParams", new Vector4(3.44f, 3.14f, 3.96f, 0.15f));
            matSteel.SetColor("_CoveColor", coveColor);

            // Dedicated dark smoked-walnut / brushed warm-bronze pedestal material:
            // Adds subtle warm indirect front-face bounce on dark 2K walnut (Linear ~0.025 albedo) while preserving grounded floor contact shadow (ZERO room exposure change!)
            Material matPedestal = ConfigurePbrMat("Mat_Cabin_LampPedestal.mat", pbrSh, tex.WoodBase, tex.WoodNormal, tex.WoodRough,
                new Color(0.95f, 0.86f, 0.78f, 1f), 0.78f, 0.42f, 0.16f, new Vector2(1.4f, 1.4f),
                new Color(0.72f, 0.54f, 0.38f, 1f), new Color(0.56f, 0.40f, 0.28f, 1f),
                keyDir, keyCol, lampA, lampColA * 1.65f, lampB, lampColB * 1.65f, videoBounce: 0.0f);

            // True seamless low-specular woven wool fabric material (ZERO wood texture on sofas!)
            Material matFabric = ConfigurePbrMat("Mat_Cabin_SofaFabric.mat", pbrSh, tex.FabricBase, tex.FabricNormal, tex.WhiteTex,
                new Color(0.84f, 0.82f, 0.80f, 1f), 0.85f, 0.94f, 0.0f, new Vector2(4.5f, 4.5f),
                ambSky * 1.40f, ambGnd * 1.55f, keyDir, keyCol, lampA, lampColA * 0.72f, lampB, lampColB * 0.72f, videoBounce: 0.025f);
            matFabric.SetVector("_CoveParams", new Vector4(3.44f, 3.14f, 3.96f, 0.08f));
            matFabric.SetColor("_CoveColor", coveColor);

            // Soft warm side-flank indirect cove (NO harsh blinding yellow line across center top!)
            Material matCove = ConfigurePbrMat("Mat_Cabin_WarmCove.mat", pbrSh, tex.WhiteTex, tex.FlatNormalTex, tex.WhiteTex,
                new Color(0.18f, 0.13f, 0.09f, 1f), 0.0f, 0.9f, 0.0f, Vector2.one,
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, lampB, lampColB, videoBounce: 0.0f);
            matCove.SetColor("_EmissiveColor", new Color(0.88f, 0.56f, 0.26f, 1f));

            Material matFrontCoveDim = ConfigurePbrMat("Mat_Cabin_WarmCoveFrontDim.mat", pbrSh, tex.WhiteTex, tex.FlatNormalTex, tex.WhiteTex,
                new Color(0.08f, 0.06f, 0.05f, 1f), 0.0f, 0.9f, 0.0f, Vector2.one,
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, lampB, lampColB, videoBounce: 0.0f);
            matFrontCoveDim.SetColor("_EmissiveColor", new Color(0.16f, 0.10f, 0.05f, 1f));

            Material matLantern = CreateEnvMat("Mat_Cabin_WashiLantern.mat", lanternSh, 2000);
            matLantern.SetColor("_CoreColor", new Color(1.00f, 0.82f, 0.54f, 1f));
            matLantern.SetColor("_EdgeColor", new Color(0.68f, 0.40f, 0.18f, 1f));
            matLantern.SetFloat("_RibCount", 24f);
            matLantern.SetFloat("_EnvAlpha", 1f);

            Material matHalo = CreateEnvMat("Mat_Cabin_LanternHalo.mat", haloSh, 2900);
            matHalo.SetColor("_GlowColor", new Color(1.00f, 0.68f, 0.34f, 0.28f));
            matHalo.SetFloat("_EnvAlpha", 1f);

            // 3. Subdivided 2K PBR Dark Walnut Floor (horizontal plank orientation + baked wall/lamp/sofa contact shadows)
            Mesh floorMesh = SaveOrUpdateMesh("Mesh_Cabin_Floor.asset", BuildCabinFloorMesh(7.06f, 7.65f, 28, 28));
            CreateMeshChild("CabinWalnutFloor", root.transform, Vector3.zero, Quaternion.identity, floorMesh, matFloor);

            // 4. 3D Beveled Fluted Wood Side Walls (at +-3.50m -> visible at +-40° even with 16:9 video!) + Rear Wall + Window Sill
            Mesh woodArchMesh = SaveOrUpdateMesh("Mesh_Cabin_WoodArchitecture.asset", BuildCabinWoodArchitectureMesh());
            CreateMeshChild("CabinFlutedWallsAndSill", root.transform, Vector3.zero, Quaternion.identity, woodArchMesh, matFluted);

            // 5. 3D Planked Ceiling (y = 3.22m) + Exposed Transverse Walnut Rafters illuminated by warm perimeter cove
            Mesh ceilMesh = SaveOrUpdateMesh("Mesh_Cabin_Ceiling.asset", BuildCabinCeilingMesh());
            CreateMeshChild("CabinTimberCeiling", root.transform, Vector3.zero, Quaternion.identity, ceilMesh, matCeiling);

            // 6. Soft Side-Wall Cove Strips + Deeply Dimmed Front Header Reveal (NO bright center yellow bar!)
            Mesh coveMesh = SaveOrUpdateMesh("Mesh_Cabin_CoveStrips.asset", BuildCabinCoveMesh());
            CreateMeshChild("CabinPerimeterCove", root.transform, Vector3.zero, Quaternion.identity, coveMesh, matCove);
            Mesh frontCoveMesh = SaveOrUpdateMesh("Mesh_Cabin_CoveFrontDim.asset", BuildCabinFrontCoveMesh());
            CreateMeshChild("CabinFrontCoveDim", root.transform, Vector3.zero, Quaternion.identity, frontCoveMesh, matFrontCoveDim);

            // 7. Sleek 3-Bay Panoramic Window Dark-Bronze Steel Mullions (NO horizontal upper transom bar!)
            Mesh mullionMesh = SaveOrUpdateMesh("Mesh_Cabin_Mullions.asset", BuildCabinMullionMesh());
            CreateMeshChild("CabinWindowMullions", root.transform, Vector3.zero, Quaternion.identity, mullionMesh, matSteel);

            // 8. 2 Asymmetrical Luminous Ribbed Washi Paper Floor Lamps at +-36.0°-36.2° + Dedicated Smoked-Walnut/Bronze Pedestals
            Mesh lampStandMesh = SaveOrUpdateMesh("Mesh_Cabin_LampStands.asset", BuildCabinLampStandsMesh());
            CreateMeshChild("WashiLampWoodStands", root.transform, Vector3.zero, Quaternion.identity, lampStandMesh, matPedestal);

            Mesh lampGlobeL = SaveOrUpdateMesh("Mesh_Cabin_LanternGlobeL.asset", CreateRibbedLanternMesh(0.34f, 0.32f, 32, 20));
            Mesh lampGlobeR = SaveOrUpdateMesh("Mesh_Cabin_LanternGlobeR.asset", CreateRibbedLanternMesh(0.27f, 0.255f, 28, 18));
            CreateMeshChild("WashiLanternL", root.transform, new Vector3(-2.34f, 0.70f, 3.22f), Quaternion.identity, lampGlobeL, matLantern);
            CreateMeshChild("WashiLanternR", root.transform, new Vector3( 2.46f, 0.635f, 3.36f), Quaternion.identity, lampGlobeR, matLantern);

            // Soft additive atmospheric lantern aura quads (facing viewer, seated behind lantern center!)
            Mesh haloQuadL = SaveOrUpdateMesh("Mesh_Cabin_HaloL.asset", CreateFacingHaloQuad(1.42f));
            Mesh haloQuadR = SaveOrUpdateMesh("Mesh_Cabin_HaloR.asset", CreateFacingHaloQuad(1.16f));
            CreateMeshChild("WashiHaloL", root.transform, new Vector3(-2.34f, 0.70f, 3.36f), Quaternion.Euler(0f, -24f, 0f), haloQuadL, matHalo);
            CreateMeshChild("WashiHaloR", root.transform, new Vector3( 2.46f, 0.635f, 3.50f), Quaternion.Euler(0f,  24f, 0f), haloQuadR, matHalo);

            // 9. 2 Foreground Sculpted Upholstered Lounge Sofa Wings framing lower-left & lower-right corners cleanly!
            Mesh sofaWoodMesh = SaveOrUpdateMesh("Mesh_Cabin_SofaPlinths.asset", BuildCabinSofaPlinthsMesh());
            Mesh sofaCushMesh = SaveOrUpdateMesh("Mesh_Cabin_SofaCushions.asset", BuildCabinSofaCushionsMesh());
            CreateMeshChild("LoungeSofaPlinths", root.transform, Vector3.zero, Quaternion.identity, sofaWoodMesh, matFluted);
            CreateMeshChild("LoungeSofaCushions", root.transform, Vector3.zero, Quaternion.identity, sofaCushMesh, matFabric);

            root.SetActive(false);
            return root;
        }

        private static Mesh CreateFacingHaloQuad(float size)
        {
            var mb = new MeshBuilder();
            float h = size * 0.5f;
            mb.AddQuad(
                new Vector3(-h, -h, 0f),
                new Vector3(-h,  h, 0f),
                new Vector3( h,  h, 0f),
                new Vector3( h, -h, 0f),
                Vector3.back,
                new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f),
                1f, 1f, 1f, 1f);
            return mb.Build("LanternHaloQuad");
        }

        private static Mesh BuildCabinFloorMesh(float width, float depth, int segX, int segZ)
        {
            var mb = new MeshBuilder();
            float xMin = -width * 0.5f;
            float zMin = -3.45f;
            float zMax = zMin + depth; // +4.20m

            int cols = segX + 1;
            int rows = segZ + 1;
            for (int r = 0; r < rows; r++)
            {
                float vz = (float)r / segZ;
                float z = Mathf.Lerp(zMin, zMax, vz);
                for (int c = 0; c < cols; c++)
                {
                    float ux = (float)c / segX;
                    float x = Mathf.Lerp(xMin, -xMin, ux);

                    // Baked architectural wall-corner AO
                    float wallDistX = Mathf.Min(Mathf.Abs(x - xMin), Mathf.Abs(x + xMin));
                    float wallDistZ = Mathf.Min(Mathf.Abs(z - zMin), Mathf.Abs(z - zMax));
                    float wallAo = Mathf.SmoothStep(0.42f, 1.0f, Mathf.Clamp01(Mathf.Min(wallDistX, wallDistZ) / 0.72f));

                    // Grounded contact shadows beneath both pedestal lanterns & both foreground lounge sofas
                    float dLampL = Vector2.Distance(new Vector2(x, z), new Vector2(-2.34f, 3.22f));
                    float dLampR = Vector2.Distance(new Vector2(x, z), new Vector2( 2.46f, 3.36f));
                    float dSofaL = Vector2.Distance(new Vector2((x + 1.52f) * 0.72f, (z - 1.20f) * 0.85f), Vector2.zero);
                    float dSofaR = Vector2.Distance(new Vector2((x - 1.52f) * 0.72f, (z - 1.20f) * 0.85f), Vector2.zero);

                    float contact = 1.0f;
                    contact *= Mathf.SmoothStep(0.34f, 1.0f, Mathf.Clamp01(dLampL / 0.55f));
                    contact *= Mathf.SmoothStep(0.36f, 1.0f, Mathf.Clamp01(dLampR / 0.48f));
                    contact *= Mathf.SmoothStep(0.28f, 1.0f, Mathf.Clamp01(dSofaL / 0.92f));
                    contact *= Mathf.SmoothStep(0.28f, 1.0f, Mathf.Clamp01(dSofaR / 0.92f));

                    // Standard (ux, vz) UV orientation so walnut planks run horizontally left-to-right like quest3-glass-target.jpg!
                    mb.AddVertex(new Vector3(x, 0f, z), Vector3.up, new Vector2(ux, vz), wallAo, contact);
                }
            }
            for (int r = 0; r < segZ; r++)
            {
                for (int c = 0; c < segX; c++)
                {
                    int i0 = r * cols + c;
                    mb.AddTri(i0, i0 + cols, i0 + 1);
                    mb.AddTri(i0 + 1, i0 + cols, i0 + cols + 1);
                }
            }
            return mb.Build("CabinWalnutFloor");
        }

        private static Mesh BuildCabinWoodArchitectureMesh()
        {
            var mb = new MeshBuilder();
            const float halfW = 3.50f;
            const float zBack = -3.45f;
            const float zFront = 4.15f;
            const float wallH = 3.22f;

            // Acoustic dark walnut backing behind fluted ribs on left & right walls
            mb.AddBox(new Vector3(-halfW - 0.05f, wallH * 0.5f, (zBack + zFront) * 0.5f),
                new Vector3(0.10f, wallH, zFront - zBack + 0.1f), Quaternion.identity, 0.35f, 0.58f, 0.45f, 0.54f, 0.58f);
            mb.AddBox(new Vector3(halfW + 0.05f, wallH * 0.5f, (zBack + zFront) * 0.5f),
                new Vector3(0.10f, wallH, zFront - zBack + 0.1f), Quaternion.identity, 0.35f, 0.58f, 0.45f, 0.54f, 0.58f);

            // Real 3D fluted vertical walnut slats (42 fine architectural ribs per side wall -> true stereo parallax!)
            int slatCount = 42;
            float slatSpan = (zFront - 0.16f) - (zBack + 0.16f);
            float stepZ = slatSpan / slatCount;
            for (int i = 0; i < slatCount; i++)
            {
                float z = zBack + 0.16f + (i + 0.5f) * stepZ;
                Vector2 uvo = new Vector2((i * 0.17f) % 1f, (i * 0.11f) % 1f);
                mb.AddBox(new Vector3(-halfW + 0.022f, 1.58f, z),
                    new Vector3(0.046f, 2.94f, stepZ * 0.60f), Quaternion.identity, 0.50f,
                    aoTop: 0.96f, aoBot: 0.72f, aoSide: 1.00f, contactBot: 0.76f, uvOffset: uvo);
                mb.AddBox(new Vector3(halfW - 0.022f, 1.58f, z),
                    new Vector3(0.046f, 2.94f, stepZ * 0.60f), Quaternion.identity, 0.50f,
                    aoTop: 0.96f, aoBot: 0.72f, aoSide: 1.00f, contactBot: 0.76f, uvOffset: uvo + new Vector2(0.31f, 0.19f));
            }

            // Grounded wooden baseboards along left & right walls
            mb.AddBox(new Vector3(-halfW + 0.032f, 0.065f, (zBack + zFront) * 0.5f),
                new Vector3(0.064f, 0.13f, zFront - zBack), Quaternion.identity, 0.5f, 0.88f, 0.45f, 0.80f, 0.52f);
            mb.AddBox(new Vector3(halfW - 0.032f, 0.065f, (zBack + zFront) * 0.5f),
                new Vector3(0.064f, 0.13f, zFront - zBack), Quaternion.identity, 0.5f, 0.88f, 0.45f, 0.80f, 0.52f);

            // Front panoramic window low knee wall (y: 0..0.52m) + deep cantilevered wooden window sill
            mb.AddBox(new Vector3(0f, 0.26f, zFront - 0.06f),
                new Vector3(halfW * 2f + 0.1f, 0.52f, 0.24f), Quaternion.identity, 0.45f, 0.76f, 0.44f, 0.84f, 0.52f);
            mb.AddBox(new Vector3(0f, 0.55f, zFront - 0.15f),
                new Vector3(halfW * 2f + 0.08f, 0.065f, 0.40f), Quaternion.identity, 0.55f, 1.0f, 0.50f, 0.94f, 0.60f);

            // Sleek corner timber framing columns (frame the 3-bay panoramic window cleanly)
            mb.AddBox(new Vector3(-halfW + 0.10f, 1.66f, zFront - 0.06f),
                new Vector3(0.20f, 3.16f, 0.24f), Quaternion.identity, 0.45f, 0.88f, 0.58f, 0.96f, 0.68f);
            mb.AddBox(new Vector3(halfW - 0.10f, 1.66f, zFront - 0.06f),
                new Vector3(0.20f, 3.16f, 0.24f), Quaternion.identity, 0.45f, 0.88f, 0.58f, 0.96f, 0.68f);

            // Upper window header soffit fascia (y: 2.84..3.22m, recessed cove lip underneath!)
            mb.AddBox(new Vector3(0f, 3.03f, zFront - 0.06f),
                new Vector3(halfW * 2f + 0.1f, 0.38f, 0.30f), Quaternion.identity, 0.42f, 0.85f, 0.82f, 0.90f, 0.82f);

            // Cozy rear paneled wall (z = -3.45m) so turning 180° is fully enclosed
            mb.AddBox(new Vector3(0f, wallH * 0.5f, zBack - 0.08f),
                new Vector3(halfW * 2f + 0.2f, wallH + 0.05f, 0.16f), Quaternion.identity, 0.38f, 0.76f, 0.55f, 0.80f, 0.58f);
            for (int p = -3; p <= 3; p++)
            {
                mb.AddBox(new Vector3(p * 1.02f, wallH * 0.5f, zBack + 0.025f),
                    new Vector3(0.08f, wallH, 0.055f), Quaternion.identity, 0.5f, 0.82f, 0.58f, 0.90f, 0.66f);
            }

            return mb.Build("CabinWoodArchitecture");
        }

        private static Mesh BuildCabinCeilingMesh()
        {
            var mb = new MeshBuilder();
            const float halfW = 3.54f;
            const float zBack = -3.48f;
            const float zFront = 4.20f;
            const float ceilY = 3.22f;

            // Main planked timber ceiling slab (horizontal plank grain running left-to-right like quest3-glass-target.jpg!)
            mb.AddQuad(
                new Vector3(-halfW, ceilY, zBack),
                new Vector3( halfW, ceilY, zBack),
                new Vector3( halfW, ceilY, zFront),
                new Vector3(-halfW, ceilY, zFront),
                Vector3.down,
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f),
                0.86f, 0.86f, 0.96f, 0.96f);

            // 4 Sleek recessed architectural transverse ceiling rafters
            float[] beamZs = { -2.20f, -0.55f, 1.15f, 2.85f };
            for (int i = 0; i < beamZs.Length; i++)
            {
                mb.AddBox(new Vector3(0f, ceilY - 0.055f, beamZs[i]),
                    new Vector3(halfW * 2f - 0.12f, 0.11f, 0.12f), Quaternion.identity, 0.45f,
                    aoTop: 0.75f, aoBot: 0.92f, aoSide: 0.88f, contactBot: 0.92f, uvOffset: new Vector2(0.19f * i, 0.13f * i));
            }
            return mb.Build("CabinTimberCeiling");
        }

        private static Mesh BuildCabinCoveMesh()
        {
            var mb = new MeshBuilder();
            // Soft warm architectural cove concentrated on left & right walls (never crossing directly above the video center!)
            mb.AddBox(new Vector3(-3.44f, 3.165f, 0.25f), new Vector3(0.022f, 0.020f, 7.34f), Quaternion.identity, 1f, 1f, 1f, 1f, 1f);
            mb.AddBox(new Vector3( 3.44f, 3.165f, 0.25f), new Vector3(0.022f, 0.020f, 7.34f), Quaternion.identity, 1f, 1f, 1f, 1f, 1f);
            return mb.Build("CabinPerimeterCove");
        }

        private static Mesh BuildCabinFrontCoveMesh()
        {
            var mb = new MeshBuilder();
            // Deeply recessed, softly dimmed front soffit shadow reveal (replaces distracting center yellow line!)
            mb.AddBox(new Vector3(0.00f, 3.175f, 3.92f), new Vector3(6.88f, 0.014f, 0.018f), Quaternion.identity, 1f, 1f, 1f, 1f, 1f);
            return mb.Build("CabinFrontCoveDim");
        }

        private static Mesh BuildCabinMullionMesh()
        {
            var mb = new MeshBuilder();
            const float zWin = 4.09f;
            // 2 Sleek vertical dark-bronze steel mullions at x = +-1.66m (3-bay panoramic view, NO distracting upper transom!)
            mb.AddBox(new Vector3(-1.66f, 1.70f, zWin), new Vector3(0.082f, 2.30f, 0.16f), Quaternion.identity, 0.5f, 0.9f, 0.8f, 0.95f, 0.85f);
            mb.AddBox(new Vector3( 1.66f, 1.70f, zWin), new Vector3(0.082f, 2.30f, 0.16f), Quaternion.identity, 0.5f, 0.9f, 0.8f, 0.95f, 0.85f);
            // Perimeter dark steel window frame (bottom sill channel, top header track, side jambs)
            mb.AddBox(new Vector3(0f, 0.595f, zWin + 0.02f), new Vector3(6.72f, 0.044f, 0.14f), Quaternion.identity, 0.5f, 0.9f, 0.7f, 0.9f, 0.8f);
            mb.AddBox(new Vector3(0f, 2.835f, zWin + 0.02f), new Vector3(6.72f, 0.048f, 0.14f), Quaternion.identity, 0.5f, 0.9f, 0.7f, 0.9f, 0.8f);
            mb.AddBox(new Vector3(-3.32f, 1.70f, zWin + 0.02f), new Vector3(0.060f, 2.26f, 0.14f), Quaternion.identity, 0.5f, 0.9f, 0.8f, 0.9f, 0.85f);
            mb.AddBox(new Vector3( 3.32f, 1.70f, zWin + 0.02f), new Vector3(0.060f, 2.26f, 0.14f), Quaternion.identity, 0.5f, 0.9f, 0.8f, 0.9f, 0.85f);
            return mb.Build("CabinWindowMullions");
        }

        private static Mesh BuildCabinLampStandsMesh()
        {
            var mb = new MeshBuilder();
            // Sculptural architectural stepped dark-walnut/bronze pedestal bases matching quest3-glass-target.jpg!
            AddLanternStand(mb, new Vector3(-2.34f, 0f, 3.22f), 0.34f, 0.32f, 0.38f);
            AddLanternStand(mb, new Vector3( 2.46f, 0f, 3.36f), 0.27f, 0.255f, 0.38f);
            return mb.Build("CabinLampStands");
        }

        private static void AddLanternStand(MeshBuilder mb, Vector3 floorPos, float rx, float ry, float baseLift)
        {
            // Wide grounded square plinth + recessed architectural waist + upper cradle collar + clean top finial ring
            float plinthW = rx * 0.88f;
            float waistW = rx * 0.50f;
            mb.AddBox(floorPos + Vector3.up * 0.06f, new Vector3(plinthW, 0.12f, plinthW), Quaternion.identity, 0.8f, 0.92f, 0.42f, 0.86f, 0.45f);
            mb.AddBox(floorPos + Vector3.up * 0.21f, new Vector3(waistW, 0.20f, waistW), Quaternion.identity, 0.8f, 0.88f, 0.62f, 0.84f, 0.68f);
            mb.AddBox(floorPos + Vector3.up * 0.34f, new Vector3(plinthW * 0.84f, 0.07f, plinthW * 0.84f), Quaternion.identity, 0.8f, 0.96f, 0.65f, 0.90f, 0.72f);

            // Clean bottom & top dark-bronze collars cradling the glowing Washi paper globe
            float centerY = baseLift + ry;
            mb.AddCylinder(floorPos + Vector3.up * (centerY - ry - 0.010f), rx * 0.34f, rx * 0.38f, 0.028f, 20, 0.68f, 0.92f, true, true);
            mb.AddCylinder(floorPos + Vector3.up * (centerY + ry - 0.012f), rx * 0.24f, rx * 0.20f, 0.018f, 20, 0.78f, 0.96f, true, false);
        }

        private static Mesh CreateRibbedLanternMesh(float rx, float ry, int segLon, int segLat)
        {
            var mb = new MeshBuilder();
            int cols = segLon + 1;
            int rows = segLat + 1;
            for (int y = 0; y < rows; y++)
            {
                float v = (float)y / segLat;
                float phi = (v - 0.5f) * Mathf.PI;
                float cosP = Mathf.Cos(phi);
                float sinP = Mathf.Sin(phi);
                // Delicate geometric bamboo rib corrugation
                float ribBump = 1.0f + 0.008f * Mathf.Sin(v * 20f * Mathf.PI * 2f) * cosP;
                for (int x = 0; x < cols; x++)
                {
                    float u = (float)x / segLon;
                    float theta = u * Mathf.PI * 2f;
                    Vector3 n = new Vector3(Mathf.Sin(theta) * cosP, sinP, Mathf.Cos(theta) * cosP);
                    Vector3 pos = new Vector3(n.x * rx * ribBump, n.y * ry, n.z * rx * ribBump);
                    mb.AddVertex(pos, n, new Vector2(u, v), 1f, 1f);
                }
            }
            for (int y = 0; y < segLat; y++)
            {
                for (int x = 0; x < segLon; x++)
                {
                    int i0 = y * cols + x;
                    // Outward-facing clockwise winding matching outward sphere normals (verified by quest3_cabin_check.py)
                    mb.AddTri(i0, i0 + 1, i0 + cols);
                    mb.AddTri(i0 + 1, i0 + cols + 1, i0 + cols);
                }
            }
            return mb.Build("WashiPaperLantern");
        }

        private static Mesh BuildCabinSofaPlinthsMesh()
        {
            var mb = new MeshBuilder();
            // Low walnut plinths for foreground corner lounge wings (framing bottom-left & bottom-right like quest3-glass-target.jpg!)
            Quaternion rotL = Quaternion.Euler(0f, 26f, 0f);
            Quaternion rotR = Quaternion.Euler(0f, -26f, 0f);
            mb.AddBox(new Vector3(-1.52f, 0.10f, 1.18f), new Vector3(1.52f, 0.14f, 0.96f), rotL, 0.55f, 0.88f, 0.42f, 0.80f, 0.45f);
            mb.AddBox(new Vector3( 1.52f, 0.10f, 1.18f), new Vector3(1.52f, 0.14f, 0.96f), rotR, 0.55f, 0.88f, 0.42f, 0.80f, 0.45f);
            return mb.Build("CabinSofaPlinths");
        }

        private static Mesh BuildCabinSofaCushionsMesh()
        {
            var mb = new MeshBuilder();
            AddSculptedLoungeWing(mb, new Vector3(-1.52f, 0f, 1.18f), Quaternion.Euler(0f, 26f, 0f), isLeft: true);
            AddSculptedLoungeWing(mb, new Vector3( 1.52f, 0f, 1.18f), Quaternion.Euler(0f, -26f, 0f), isLeft: false);
            return mb.Build("CabinSofaCushions");
        }

        private static void AddSculptedLoungeWing(MeshBuilder mb, Vector3 origin, Quaternion rot, bool isLeft)
        {
            // Soft beveled upholstered lounge sofa wing (rounded pillowed top/edges, matte woven fabric, low grounded framing!)
            AddBeveledCushion(mb, origin + rot * new Vector3(0f, 0.26f, 0.04f), new Vector3(1.46f, 0.24f, 0.90f), rot, bevel: 0.048f, crown: 0.022f);
            Quaternion slopeRot = rot * Quaternion.Euler(11f, 0f, isLeft ? -6f : 6f);
            AddBeveledCushion(mb, origin + rot * new Vector3(isLeft ? -0.05f : 0.05f, 0.43f, -0.07f), new Vector3(1.38f, 0.17f, 0.68f), slopeRot, bevel: 0.052f, crown: 0.028f);
            float armX = isLeft ? -0.66f : 0.66f;
            AddBeveledCushion(mb, origin + rot * new Vector3(armX, 0.40f, 0.02f), new Vector3(0.22f, 0.32f, 0.88f), rot, bevel: 0.045f, crown: 0.018f);
        }

        private static void AddBeveledCushion(MeshBuilder mb, Vector3 center, Vector3 size, Quaternion rot, float bevel, float crown)
        {
            // Smooth multi-ring lofted pillowed cushion with chamfered corners & soft upper crown (outward clockwise normals!)
            const int segPerSide = 6;
            const int ringSegs = segPerSide * 4;
            const int vRings = 5; // bottom, lower-bevel, mid, upper-bevel, crowned-top

            float hx = size.x * 0.5f;
            float hy = size.y * 0.5f;
            float hz = size.z * 0.5f;
            float b = Mathf.Min(bevel, Mathf.Min(hx, Mathf.Min(hy, hz)) * 0.45f);

            var ringY = new[] { -hy, -hy + b * 0.72f, 0f, hy - b * 0.72f, hy };
            var ringScale = new[] { 0.88f, 0.985f, 1.0f, 0.975f, 0.84f };
            var ringAo = new[] { 0.54f, 0.76f, 0.88f, 0.96f, 1.00f };

            var gridPos = new Vector3[vRings * (ringSegs + 1)];
            var gridUv = new Vector2[vRings * (ringSegs + 1)];
            int stride = ringSegs + 1;

            for (int r = 0; r < vRings; r++)
            {
                float ry = ringY[r];
                float sc = ringScale[r];
                float vCoord = (float)r / (vRings - 1);
                for (int s = 0; s <= ringSegs; s++)
                {
                    float u = (float)s / ringSegs;
                    float ang = u * Mathf.PI * 2f;
                    // Superellipse (n=4.2) rounded rectangle cross-section -> organic upholstered cushion corners!
                    float ca = Mathf.Cos(ang);
                    float sa = Mathf.Sin(ang);
                    float sx = Mathf.Sign(ca) * Mathf.Pow(Mathf.Abs(ca), 0.42f) * hx * sc;
                    float sz = Mathf.Sign(sa) * Mathf.Pow(Mathf.Abs(sa), 0.42f) * hz * sc;
                    float yCrown = (r == vRings - 1) ? crown * 0.35f : 0f;
                    Vector3 lp = new Vector3(sx, ry + yCrown, sz);
                    gridPos[r * stride + s] = center + rot * lp;
                    gridUv[r * stride + s] = new Vector2(u * 2.5f, vCoord * 1.2f);
                }
            }

            // Compute smooth normals via outward radial/vertical weighting
            int baseIdx = -1;
            for (int r = 0; r < vRings; r++)
            {
                float ao = ringAo[r];
                float nyBias = (r == 0) ? -0.75f : (r == vRings - 1 ? 0.82f : (r == 3 ? 0.35f : 0f));
                for (int s = 0; s <= ringSegs; s++)
                {
                    int k = r * stride + s;
                    float ang = (float)s / ringSegs * Mathf.PI * 2f;
                    Vector3 nLocal = new Vector3(Mathf.Cos(ang), nyBias, Mathf.Sin(ang)).normalized;
                    int idx = mb.AddVertex(gridPos[k], rot * nLocal, gridUv[k], ao, r == 0 ? 0.65f : 1f);
                    if (baseIdx < 0) baseIdx = idx;
                }
            }
            for (int r = 0; r < vRings - 1; r++)
            {
                for (int s = 0; s < ringSegs; s++)
                {
                    int a = baseIdx + r * stride + s;
                    int bIdx = a + 1;
                    int c = a + stride;
                    int d = c + 1;
                    mb.AddTri(a, c, bIdx);
                    mb.AddTri(bIdx, c, d);
                }
            }

            // Softly crowned top cap
            Vector3 topCenter = center + rot * new Vector3(0f, hy + crown, 0f);
            int topCenterIdx = mb.AddVertex(topCenter, rot * Vector3.up, new Vector2(0.5f, 0.5f), 1.0f, 1.0f);
            int topRingStart = baseIdx + (vRings - 1) * stride;
            for (int s = 0; s < ringSegs; s++)
            {
                mb.AddTri(topCenterIdx, topRingStart + s + 1, topRingStart + s);
            }
        }

        // =====================================================================
        // SCENE 02: 湖畔栈台 (DuskLake — V3)
        // =====================================================================

        private static GameObject BuildLakesidePier(PbrTexSet tex)
        {
            var root = new GameObject("Env_DuskLake");

            Shader skySh = Shader.Find("PhotonVR/EnvSkyboxPanorama");
            Shader pbrSh = Shader.Find("PhotonVR/EnvPbrSurface");
            Shader waterSh = Shader.Find("PhotonVR/EnvLakeWater");
            Shader haloSh = Shader.Find("PhotonVR/EnvLanternHalo");

            // Independent base twilight illumination (fully readable even with Ambilight OFF & HUD hidden!)
            Color ambSky = new Color(0.115f, 0.152f, 0.235f, 1f);
            Color ambGnd = new Color(0.042f, 0.050f, 0.068f, 1f);
            Vector4 keyDir = new Vector4(-0.22f, 0.36f, 0.90f, 0.54f);
            Color keyCol = new Color(0.60f, 0.70f, 0.92f, 1f);
            Vector4 bollardA = new Vector4(-2.42f, 0.84f, 3.25f, 5.6f);
            Color bollardColA = new Color(1.00f, 0.72f, 0.40f, 1.75f);
            Vector4 bollardB = new Vector4(2.42f, 0.84f, 3.25f, 5.6f);
            Color bollardColB = new Color(1.00f, 0.72f, 0.40f, 1.75f);

            // 1. 4K Graded Blue-Hour Lakeside Panorama (calm balanced dusk sky, never overpowering video!)
            Material matSky = CreateEnvMat("Mat_Pier_Sky4K.mat", skySh, 2010);
            matSky.SetTexture("_MainTex", tex.SkyLake);
            matSky.SetFloat("_Exposure", 0.90f);
            matSky.SetColor("_HorizonTint", new Color(0.052f, 0.075f, 0.132f, 0.18f));
            matSky.SetFloat("_HorizonHeight", 0.07f);
            matSky.SetFloat("_YawOffset", 0.0f);
            matSky.SetColor("_SunsetGlow", Color.clear);
            matSky.SetFloat("_EnvAlpha", 1f);

            Mesh skyMesh = SaveOrUpdateMesh("Mesh_Pier_SkyDome.asset", CreateSkySphereMesh(56f, 48, 26));
            CreateMeshChild("LakesideSky4K", root.transform, new Vector3(0f, 1.35f, 0f), Quaternion.identity, skyMesh, matSky);

            // 2. Pre-Filtered Calm Dusk Lake Surface (y = -0.38m, zero moire shimmer, reflects 4K sky + warm bollards)
            Material matWater = CreateEnvMat("Mat_Pier_LakeWater.mat", waterSh, 2005);
            matWater.SetTexture("_SkyTex", tex.SkyLake);
            matWater.SetColor("_DeepColor", new Color(0.014f, 0.024f, 0.044f, 1f));
            matWater.SetVector("_BollardLightA", new Vector4(-2.42f, 0.84f, 3.25f, 0.40f));
            matWater.SetVector("_BollardLightB", new Vector4( 2.42f, 0.84f, 3.25f, 0.40f));
            matWater.SetColor("_LanternColor", new Color(1.0f, 0.72f, 0.38f, 1f));
            matWater.SetFloat("_EnvAlpha", 1f);

            Mesh waterMesh = SaveOrUpdateMesh("Mesh_Pier_LakeWater.asset", CreateWaterDiscMesh(52f, 56));
            CreateMeshChild("CalmDuskLakeWater", root.transform, new Vector3(0f, -0.38f, 0f), Quaternion.identity, waterMesh, matWater);

            // 3. De-reddened Weathered Driftwood-Cedar Pier Timber + Warm Bollard Wood + Forged Bronze-Iron Caps + Hemp Rope
            Material matWood = ConfigurePbrMat("Mat_Pier_WoodPlanks.mat", pbrSh, tex.WoodBase, tex.WoodNormal, tex.WoodRough,
                new Color(0.60f, 0.62f, 0.64f, 1f), 1.25f, 0.62f, 0.03f, new Vector2(1.0f, 1.0f),
                ambSky * 1.45f, ambGnd * 1.65f, keyDir, keyCol, bollardA, bollardColA, bollardB, bollardColB, videoBounce: 0.05f);

            Material matBollardWood = ConfigurePbrMat("Mat_Pier_BollardWood.mat", pbrSh, tex.WoodBase, tex.WoodNormal, tex.WoodRough,
                new Color(1.15f, 1.06f, 0.96f, 1f), 1.05f, 0.52f, 0.05f, new Vector2(1.2f, 1.2f),
                new Color(0.62f, 0.66f, 0.78f, 1f), new Color(0.48f, 0.44f, 0.42f, 1f),
                keyDir, keyCol, bollardA, bollardColA * 1.15f, bollardB, bollardColB * 1.15f, videoBounce: 0.0f);

            Material matIron = ConfigurePbrMat("Mat_Pier_IronCaps.mat", pbrSh, tex.WhiteTex, tex.FlatNormalTex, tex.WhiteTex,
                new Color(0.14f, 0.15f, 0.17f, 1f), 0.1f, 0.38f, 0.72f, Vector2.one,
                ambSky * 1.5f, ambGnd * 1.6f, keyDir, keyCol, bollardA, bollardColA, bollardB, bollardColB, videoBounce: 0.0f);

            Material matCollar = ConfigurePbrMat("Mat_Pier_LanternCollar.mat", pbrSh, tex.WhiteTex, tex.FlatNormalTex, tex.WhiteTex,
                new Color(0.35f, 0.24f, 0.12f, 1f), 0.0f, 0.45f, 0.0f, Vector2.one,
                ambSky, ambGnd, keyDir, keyCol, bollardA, bollardColA, bollardB, bollardColB, videoBounce: 0.0f);
            matCollar.SetColor("_EmissiveColor", new Color(0.62f, 0.44f, 0.22f, 1f));

            Material matRope = ConfigurePbrMat("Mat_Pier_HempRope.mat", pbrSh, tex.FabricBase, tex.FabricNormal, tex.WhiteTex,
                new Color(0.76f, 0.68f, 0.56f, 1f), 1.15f, 0.92f, 0.0f, new Vector2(3.0f, 3.0f),
                ambSky * 1.55f, ambGnd * 1.50f, keyDir, keyCol, bollardA, bollardColA * 1.1f, bollardB, bollardColB * 1.1f, videoBounce: 0.0f);

            Material matShoreRock = ConfigurePbrMat("Mat_Pier_ShoreRock.mat", pbrSh, tex.RockBase, tex.RockNormal, tex.WhiteTex,
                new Color(0.32f, 0.36f, 0.42f, 1f), 1.15f, 0.88f, 0.02f, new Vector2(2.4f, 2.4f),
                ambSky * 1.15f, ambGnd * 1.25f, keyDir, keyCol, bollardA, bollardColA * 0.2f, bollardB, bollardColB * 0.2f, videoBounce: 0.0f);

            Material matBollardHalo = CreateEnvMat("Mat_Pier_BollardHalo.mat", haloSh, 2900);
            matBollardHalo.SetColor("_GlowColor", new Color(1.00f, 0.68f, 0.32f, 0.14f));
            matBollardHalo.SetFloat("_EnvAlpha", 1f);

            // 4. Real 3D Beveled Timber Pier Planks + Rim Fascia + Sub-Joists + Wet Pilings + Dedicated Bollards
            Mesh pierWoodMesh = SaveOrUpdateMesh("Mesh_Pier_TimberStructure.asset", BuildPierTimberMesh());
            CreateMeshChild("PierTimberStructure", root.transform, Vector3.zero, Quaternion.identity, pierWoodMesh, matWood);

            Mesh bollardWoodMesh = SaveOrUpdateMesh("Mesh_Pier_Bollards.asset", BuildPierBollardsMesh());
            CreateMeshChild("PierBollardPosts", root.transform, Vector3.zero, Quaternion.identity, bollardWoodMesh, matBollardWood);

            Mesh ironMesh = SaveOrUpdateMesh("Mesh_Pier_IronCaps.asset", BuildPierIronCapsMesh());
            CreateMeshChild("PierBollardCaps", root.transform, Vector3.zero, Quaternion.identity, ironMesh, matIron);

            Mesh collarMesh = SaveOrUpdateMesh("Mesh_Pier_LanternCollars.asset", BuildPierLanternCollarsMesh());
            CreateMeshChild("PierBollardLanterns", root.transform, Vector3.zero, Quaternion.identity, collarMesh, matCollar);

            // Soft additive warm atmospheric halos around the twin front bollard lanterns
            Mesh haloQuad = SaveOrUpdateMesh("Mesh_Pier_BollardHaloQuad.asset", CreateFacingHaloQuad(0.72f));
            CreateMeshChild("PierLanternHaloL", root.transform, new Vector3(-2.42f, 0.805f, 3.25f), Quaternion.Euler(0f, -24f, 0f), haloQuad, matBollardHalo);
            CreateMeshChild("PierLanternHaloR", root.transform, new Vector3( 2.42f, 0.805f, 3.25f), Quaternion.Euler(0f,  24f, 0f), haloQuad, matBollardHalo);

            // 5. Real 3D Outward-Facing Sagging Catenary Hemp Mooring Ropes
            Mesh ropeMesh = SaveOrUpdateMesh("Mesh_Pier_CatenaryRopes.asset", BuildPierRopesMesh());
            CreateMeshChild("PierMooringRopes", root.transform, Vector3.zero, Quaternion.identity, ropeMesh, matRope);

            // 6. Grounded Mid-Distance Weathered Wooden Mooring Pilings sunk deep into outer lake flanks (clean bollard silhouettes & stereo parallax!)
            Mesh shoreMesh = SaveOrUpdateMesh("Mesh_Pier_ShoreOutcrops.asset", BuildPierShoreOutcropsMesh());
            CreateMeshChild("PierDistantMooringPilings", root.transform, Vector3.zero, Quaternion.identity, shoreMesh, matWood);

            root.SetActive(false);
            return root;
        }

        private static readonly Vector3[] PierBollardPositions =
        {
            new Vector3(-2.42f, 0f, 3.25f),
            new Vector3( 2.42f, 0f, 3.25f),
            new Vector3(-2.54f, 0f, 1.35f),
            new Vector3( 2.54f, 0f, 1.35f),
            new Vector3(-2.54f, 0f, -0.95f),
            new Vector3( 2.54f, 0f, -0.95f)
        };

        private static Mesh BuildPierTimberMesh()
        {
            var mb = new MeshBuilder();
            const float pierW = 5.44f;
            const float zStart = -3.15f;
            const float zEnd = 3.55f;

            // 26 Individual 3D chamfered/beveled timber deck planks with real 2.2cm air gaps & subtle plank variation
            int plankCount = 26;
            float pitch = (zEnd - zStart) / plankCount;
            float plankDepth = pitch - 0.022f;
            for (int i = 0; i < plankCount; i++)
            {
                float z = zStart + (i + 0.5f) * pitch;
                float edgeAo = (i == 0 || i == plankCount - 1) ? 0.86f : 0.96f;
                Vector2 uvo = new Vector2((i * 0.23f) % 1f, (i * 0.17f) % 1f);
                AddBeveledPlank(mb, new Vector3(0f, -0.032f, z), pierW, 0.064f, plankDepth, chamfer: 0.010f, edgeAo, uvo);
            }

            // Dark longitudinal sub-joists visible through plank gaps
            for (int j = -2; j <= 2; j++)
            {
                mb.AddBox(new Vector3(j * 1.24f, -0.15f, (zStart + zEnd) * 0.5f),
                    new Vector3(0.14f, 0.18f, zEnd - zStart - 0.10f), Quaternion.identity, 0.4f, 0.45f, 0.28f, 0.40f, 0.34f);
            }

            // Heavy perimeter fascia edge beams (left, right, front edge)
            mb.AddBox(new Vector3(-pierW * 0.5f - 0.06f, -0.10f, (zStart + zEnd) * 0.5f),
                new Vector3(0.12f, 0.24f, zEnd - zStart + 0.14f), Quaternion.identity, 0.45f, 0.92f, 0.44f, 0.82f, 0.50f);
            mb.AddBox(new Vector3( pierW * 0.5f + 0.06f, -0.10f, (zStart + zEnd) * 0.5f),
                new Vector3(0.12f, 0.24f, zEnd - zStart + 0.14f), Quaternion.identity, 0.45f, 0.92f, 0.44f, 0.82f, 0.50f);
            mb.AddBox(new Vector3(0f, -0.10f, zEnd + 0.06f),
                new Vector3(pierW + 0.24f, 0.24f, 0.12f), Quaternion.identity, 0.45f, 0.94f, 0.44f, 0.84f, 0.50f);

            // 8 Heavy weathered timber pilings descending below the lake surface (wet darkened bottom AO)
            float[] pilingZs = { -2.6f, -0.6f, 1.4f, 3.35f };
            for (int p = 0; p < pilingZs.Length; p++)
            {
                mb.AddCylinder(new Vector3(-2.62f, -1.25f, pilingZs[p]), 0.15f, 0.14f, 1.26f, 14, aoBot: 0.26f, aoTop: 0.78f, capTop: false);
                mb.AddCylinder(new Vector3( 2.62f, -1.25f, pilingZs[p]), 0.15f, 0.14f, 1.26f, 14, aoBot: 0.26f, aoTop: 0.78f, capTop: false);
            }

            return mb.Build("PierTimberStructure");
        }

        private static void AddBeveledPlank(MeshBuilder mb, Vector3 center, float width, float height, float depth, float chamfer, float aoTop, Vector2 uvOffset)
        {
            // Real 45-deg chamfered top-front & top-back plank edges catch crisp twilight specular seams!
            float hw = width * 0.5f;
            float hh = height * 0.5f;
            float hd = depth * 0.5f;
            float c = Mathf.Min(chamfer, Mathf.Min(hh * 0.5f, hd * 0.25f));
            float uvS = 0.42f;
            float ux = width * uvS;

            // Main flat top face (slightly narrower by 2*c)
            mb.AddQuad(
                center + new Vector3(-hw, hh, -hd + c),
                center + new Vector3(-hw, hh,  hd - c),
                center + new Vector3( hw, hh,  hd - c),
                center + new Vector3( hw, hh, -hd + c),
                Vector3.up,
                uvOffset + new Vector2(0, 0), uvOffset + new Vector2(0, depth * uvS),
                uvOffset + new Vector2(ux, depth * uvS), uvOffset + new Vector2(ux, 0),
                aoTop, aoTop, aoTop, aoTop);

            // Front-top 45° chamfer (-Z facing viewer -> catches bright horizon reflection along every plank edge!)
            Vector3 nFrontChamfer = new Vector3(0f, 0.7071f, -0.7071f);
            mb.AddQuad(
                center + new Vector3(-hw, hh - c, -hd),
                center + new Vector3(-hw, hh,     -hd + c),
                center + new Vector3( hw, hh,     -hd + c),
                center + new Vector3( hw, hh - c, -hd),
                nFrontChamfer,
                uvOffset + new Vector2(0, 0), uvOffset + new Vector2(0, 0.05f),
                uvOffset + new Vector2(ux, 0.05f), uvOffset + new Vector2(ux, 0),
                aoTop * 0.88f, aoTop, aoTop, aoTop * 0.88f);

            // Back-top 45° chamfer (+Z)
            Vector3 nBackChamfer = new Vector3(0f, 0.7071f, 0.7071f);
            mb.AddQuad(
                center + new Vector3( hw, hh - c, hd),
                center + new Vector3( hw, hh,     hd - c),
                center + new Vector3(-hw, hh,     hd - c),
                center + new Vector3(-hw, hh - c, hd),
                nBackChamfer,
                uvOffset + new Vector2(0, 0), uvOffset + new Vector2(0, 0.05f),
                uvOffset + new Vector2(ux, 0.05f), uvOffset + new Vector2(ux, 0),
                aoTop * 0.86f, aoTop, aoTop, aoTop * 0.86f);

            // Lower solid plank core (front/back/left/right sides below chamfer)
            mb.AddBox(center + new Vector3(0f, -c * 0.5f, 0f), new Vector3(width, height - c, depth),
                Quaternion.identity, uvS, aoTop: aoTop * 0.8f, aoBot: 0.35f, aoSide: 0.70f, contactBot: 0.45f, uvOffset: uvOffset);
        }

        private static Mesh BuildPierBollardsMesh()
        {
            var mb = new MeshBuilder();
            // 6 Staggered beveled timber mooring bollards (dedicated material with subtle warm/cool dark-tone fill!)
            for (int b = 0; b < PierBollardPositions.Length; b++)
            {
                Vector3 pos = PierBollardPositions[b];
                float h = (b < 2) ? 0.90f : 0.82f;
                mb.AddBox(new Vector3(pos.x, (h - 0.14f) * 0.5f, pos.z),
                    new Vector3(0.18f, h - 0.14f, 0.18f), Quaternion.identity, 0.65f, 0.95f, 0.56f, 0.92f, 0.52f,
                    uvOffset: new Vector2(0.17f * b, 0.11f * b));
                mb.AddBox(new Vector3(pos.x, 0.035f, pos.z),
                    new Vector3(0.24f, 0.07f, 0.24f), Quaternion.identity, 0.65f, 0.86f, 0.44f, 0.80f, 0.45f);
            }
            return mb.Build("PierBollards");
        }

        private static Mesh BuildPierShoreOutcropsMesh()
        {
            var mb = new MeshBuilder();
            // Grounded weathered wooden mooring piling clusters placed far out on the left/right lake flanks (x/z angle ~55°-65°)
            // Completely clear of the twin front bollard lanterns & center water reflection!
            float[,] pilings =
            {
                // Left outer flank cluster (clearly left of front-left bollard!)
                { -10.8f,  6.2f, 0.13f, 2.08f },
                { -11.5f,  6.9f, 0.12f, 1.92f },
                { -11.1f,  7.6f, 0.12f, 2.18f },
                { -14.8f, 10.4f, 0.14f, 2.12f },
                { -15.5f, 11.1f, 0.13f, 1.96f },
                // Right outer flank cluster (clearly right of front-right bollard!)
                {  11.0f,  6.4f, 0.13f, 2.10f },
                {  11.7f,  7.1f, 0.12f, 1.94f },
                {  11.3f,  7.8f, 0.12f, 2.20f },
                {  15.0f, 10.6f, 0.14f, 2.10f },
                {  15.7f, 11.3f, 0.13f, 1.95f }
            };
            for (int i = 0; i < pilings.GetLength(0); i++)
            {
                Vector3 basePos = new Vector3(pilings[i, 0], -1.80f, pilings[i, 1]);
                float rad = pilings[i, 2];
                float h = pilings[i, 3];
                mb.AddCylinder(basePos, rad, rad * 0.90f, h, 10, aoBot: 0.42f, aoTop: 0.95f, capTop: true);
            }
            return mb.Build("PierDistantMooringPilings");
        }

        private static Mesh BuildPierIronCapsMesh()
        {
            var mb = new MeshBuilder();
            for (int b = 0; b < PierBollardPositions.Length; b++)
            {
                Vector3 pos = PierBollardPositions[b];
                float h = (b < 2) ? 0.90f : 0.82f;
                // Forged dark-iron pyramid hood cap above the warm collar lantern
                mb.AddBox(new Vector3(pos.x, h - 0.025f, pos.z), new Vector3(0.22f, 0.055f, 0.22f), Quaternion.identity, 1f, 0.95f, 0.65f, 0.88f, 0.75f);
                mb.AddBox(new Vector3(pos.x, h + 0.015f, pos.z), new Vector3(0.14f, 0.030f, 0.14f), Quaternion.identity, 1f, 1.0f, 0.80f, 0.92f, 0.85f);
                // Iron rope cleat ring on inner face
                float innerSign = pos.x < 0f ? 1f : -1f;
                mb.AddBox(new Vector3(pos.x + innerSign * 0.105f, 0.62f, pos.z), new Vector3(0.04f, 0.06f, 0.06f), Quaternion.identity, 1f, 0.9f, 0.7f, 0.85f, 0.8f);
            }
            return mb.Build("PierIronCaps");
        }

        private static Mesh BuildPierLanternCollarsMesh()
        {
            var mb = new MeshBuilder();
            for (int b = 0; b < PierBollardPositions.Length; b++)
            {
                Vector3 pos = PierBollardPositions[b];
                float h = (b < 2) ? 0.90f : 0.82f;
                // Recessed warm amber lantern band right under the iron cap
                mb.AddBox(new Vector3(pos.x, h - 0.095f, pos.z), new Vector3(0.155f, 0.082f, 0.155f), Quaternion.identity, 1f, 1f, 1f, 1f, 1f);
            }
            return mb.Build("PierLanternCollars");
        }

        private static Mesh BuildPierRopesMesh()
        {
            var mb = new MeshBuilder();
            // Left chain: rear -> mid -> front; Right chain: rear -> mid -> front
            AddCatenaryRope(mb, new Vector3(-2.46f, 0.62f, -0.95f), new Vector3(-2.46f, 0.62f, 1.35f), sag: 0.22f);
            AddCatenaryRope(mb, new Vector3(-2.46f, 0.62f,  1.35f), new Vector3(-2.36f, 0.64f, 3.25f), sag: 0.19f);
            AddCatenaryRope(mb, new Vector3( 2.46f, 0.62f, -0.95f), new Vector3( 2.46f, 0.62f, 1.35f), sag: 0.22f);
            AddCatenaryRope(mb, new Vector3( 2.46f, 0.62f,  1.35f), new Vector3( 2.36f, 0.64f, 3.25f), sag: 0.19f);
            return mb.Build("PierMooringRopes");
        }

        private static void AddCatenaryRope(MeshBuilder mb, Vector3 a, Vector3 b, float sag)
        {
            const int segs = 14;
            var pts = new Vector3[segs + 1];
            for (int i = 0; i <= segs; i++)
            {
                float t = (float)i / segs;
                Vector3 p = Vector3.Lerp(a, b, t);
                p.y -= 4f * sag * t * (1f - t);
                pts[i] = p;
            }
            mb.AddTubeAlongCurve(pts, 0.028f, 8, ao: 0.90f);
        }

        // =====================================================================
        // SCENE 03: 月照雪岭 (MoonlitClouds — V3 Refined to Cabin V2 Art Bar)
        // =====================================================================

        private static GameObject BuildMoonlitRidge(PbrTexSet tex)
        {
            var root = new GameObject("Env_MoonlitClouds");

            Shader skySh = Shader.Find("PhotonVR/EnvSkyboxPanorama");
            Shader pbrSh = Shader.Find("PhotonVR/EnvPbrSurface");

            // Calm independent nocturnal moonlight (zero pure-black shadows, zero blinding glare, readable with Ambilight OFF!)
            Color ambSky = new Color(0.125f, 0.172f, 0.275f, 1f);
            Color ambGnd = new Color(0.052f, 0.074f, 0.122f, 1f);
            Vector4 keyDir = new Vector4(-0.42f, 0.52f, 0.74f, 0.78f);
            Color keyCol = new Color(0.68f, 0.78f, 0.96f, 1f);
            Vector4 noPt = new Vector4(0f, -10f, 0f, 1f);
            Color noCol = new Color(0f, 0f, 0f, 0f);

            // 1. 4K Graded Nocturnal Moonlit Alpine Panorama (calmed exposure, crisp mountain ridge, zero cheap star noise!)
            Material matSky = CreateEnvMat("Mat_Snow_Sky4K.mat", skySh, 2010);
            matSky.SetTexture("_MainTex", tex.SkySnow);
            matSky.SetFloat("_Exposure", 0.96f);
            matSky.SetColor("_HorizonTint", new Color(0.048f, 0.074f, 0.132f, 0.22f));
            matSky.SetFloat("_HorizonHeight", 0.09f);
            matSky.SetFloat("_YawOffset", 2.35f);
            matSky.SetColor("_SunsetGlow", Color.clear);
            matSky.SetFloat("_EnvAlpha", 1f);

            Mesh skyMesh = SaveOrUpdateMesh("Mesh_Snow_SkyDome.asset", CreateSkySphereMesh(56f, 48, 26));
            CreateMeshChild("MoonlitAlpineSky4K", root.transform, new Vector3(0f, 1.35f, 0f), Quaternion.identity, skyMesh, matSky);

            // 2. Real Dedicated SnowDrift & AlpineRock PBR Materials (zero wood textures on snow/rocks!)
            Material matSnow = ConfigurePbrMat("Mat_Snow_Terrain.mat", pbrSh, tex.SnowBase, tex.SnowNormal, tex.WhiteTex,
                new Color(0.48f, 0.56f, 0.70f, 1f), 0.75f, 0.76f, 0.01f, new Vector2(10f, 10f),
                ambSky, ambGnd, keyDir, keyCol, noPt, noCol, noPt, noCol, videoBounce: 0.045f);

            Material matBoulder = ConfigurePbrMat("Mat_Snow_GraniteBoulder.mat", pbrSh, tex.RockBase, tex.RockNormal, tex.WhiteTex,
                new Color(0.62f, 0.68f, 0.78f, 1f), 0.58f, 0.84f, 0.03f, new Vector2(1.4f, 1.4f),
                ambSky * 2.15f, ambGnd * 2.95f, keyDir, keyCol, noPt, noCol, noPt, noCol, videoBounce: 0.01f, snowCap: 0.84f);

            Material matPine = ConfigurePbrMat("Mat_Snow_AlpinePine.mat", pbrSh, tex.FabricBase, tex.RockNormal, tex.WhiteTex,
                new Color(0.24f, 0.36f, 0.34f, 1f), 0.42f, 0.90f, 0.0f, new Vector2(2.6f, 2.6f),
                ambSky * 1.45f, ambGnd * 1.95f, keyDir, keyCol, noPt, noCol, noPt, noCol, videoBounce: 0.0f, snowCap: 0.58f);

            // 3. 3D Sculpted Undulating Snowfield & Alpine Ridge Berms (zero flat disc!)
            Mesh terrainMesh = SaveOrUpdateMesh("Mesh_Snow_Terrain.asset", BuildSnowTerrainMesh(34f, 52));
            CreateMeshChild("MoonlitSnowTerrain", root.transform, Vector3.zero, Quaternion.identity, terrainMesh, matSnow);

            // 4. Faceted 3D Snow-Dusted Alpine Boulders on Flanks & Foreground Ridge
            Mesh boulderMesh = SaveOrUpdateMesh("Mesh_Snow_Boulders.asset", BuildAlpineBouldersMesh());
            CreateMeshChild("AlpineGraniteBoulders", root.transform, Vector3.zero, Quaternion.identity, boulderMesh, matBoulder);

            // 5. 3D Layered Silhouetted Alpine Pine Forest Flanks (framing sides without blocking central valley/video)
            Mesh pineMesh = SaveOrUpdateMesh("Mesh_Snow_PineForest.asset", BuildAlpinePineForestMesh());
            CreateMeshChild("AlpinePineForestFlanks", root.transform, Vector3.zero, Quaternion.identity, pineMesh, matPine);

            root.SetActive(false);
            return root;
        }

        private static float EvaluateSnowHeight(float x, float z)
        {
            float r = Mathf.Sqrt(x * x + z * z);
            if (r < 2.2f) return 0f; // Level comfortable viewing stance underfoot

            float blend = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((r - 2.2f) / 3.2f));
            // Gentle wind-carved snowdrifts + elevated flank ridges + open front alpine valley dropoff
            float sideBerm = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((Mathf.Abs(x) - 2.8f) / 6.5f)) * 1.15f;
            float backSlope = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((-z - 2.5f) / 8.0f)) * 1.35f;
            float frontDrop = -Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((z - 6.5f) / 14.0f)) * 1.65f * (1f - Mathf.Clamp01(Mathf.Abs(x) / 12f));
            float drift = 0.24f * Mathf.Sin(x * 0.34f + z * 0.22f)
                        + 0.14f * Mathf.Cos(x * 0.58f - z * 0.41f)
                        + 0.08f * Mathf.Sin(x * 0.95f + z * 0.85f);
            float outerTaper = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((r - 22f) / 12f));
            return (sideBerm + backSlope + frontDrop + drift) * blend * outerTaper - (1f - outerTaper) * 2.2f;
        }

        private static Mesh BuildSnowTerrainMesh(float radius, int gridN)
        {
            var mb = new MeshBuilder();
            int cols = gridN + 1;
            Vector3[] boulderSites =
            {
                new Vector3(-3.65f, 0f, 4.45f), new Vector3(3.85f, 0f, 4.95f),
                new Vector3(-5.15f, 0f, 2.25f), new Vector3(4.95f, 0f, 1.95f),
                new Vector3(-2.65f, 0f, 6.25f), new Vector3(2.85f, 0f, 6.45f)
            };

            for (int r = 0; r <= gridN; r++)
            {
                float vz = (float)r / gridN;
                float z = Mathf.Lerp(-radius, radius, vz);
                for (int c = 0; c <= gridN; c++)
                {
                    float ux = (float)c / gridN;
                    float x = Mathf.Lerp(-radius, radius, ux);
                    float y = EvaluateSnowHeight(x, z);

                    // Analytic central-difference surface normal for smooth wind-sculpted shading
                    const float eps = 0.25f;
                    float hx = EvaluateSnowHeight(x + eps, z) - EvaluateSnowHeight(x - eps, z);
                    float hz = EvaluateSnowHeight(x, z + eps) - EvaluateSnowHeight(x, z - eps);
                    Vector3 n = new Vector3(-hx, 2f * eps, -hz).normalized;

                    // Subtle hollow AO + grounded contact shadow around each alpine boulder
                    float ao = Mathf.Clamp(0.84f + y * 0.08f, 0.62f, 1.0f);
                    float contact = 1.0f;
                    for (int b = 0; b < boulderSites.Length; b++)
                    {
                        float d = Vector2.Distance(new Vector2(x, z), new Vector2(boulderSites[b].x, boulderSites[b].z));
                        contact *= Mathf.SmoothStep(0.32f, 1.0f, Mathf.Clamp01(d / 1.45f));
                    }
                    // Fade extreme terrain rim slightly into night mist
                    float rimDist = Mathf.Sqrt(x * x + z * z);
                    ao *= Mathf.Lerp(1.0f, 0.35f, Mathf.Clamp01((rimDist - 22f) / 12f));

                    mb.AddVertex(new Vector3(x, y, z), n, new Vector2(ux, vz), ao, contact);
                }
            }

            for (int r = 0; r < gridN; r++)
            {
                for (int c = 0; c < gridN; c++)
                {
                    int i0 = r * cols + c;
                    mb.AddTri(i0, i0 + cols, i0 + 1);
                    mb.AddTri(i0 + 1, i0 + cols, i0 + cols + 1);
                }
            }
            return mb.Build("MoonlitSnowTerrain");
        }

        private static Mesh BuildAlpineBouldersMesh()
        {
            var mb = new MeshBuilder();
            // (x, z, radiusX, radiusY, radiusZ, seed)
            float[,] specs =
            {
                { -3.65f, 4.45f, 0.92f, 0.68f, 0.78f, 1.3f },
                { -2.95f, 4.82f, 0.52f, 0.38f, 0.48f, 2.7f },
                {  3.85f, 4.95f, 1.05f, 0.76f, 0.86f, 4.1f },
                {  3.10f, 5.25f, 0.56f, 0.42f, 0.52f, 5.5f },
                { -5.15f, 2.25f, 1.18f, 0.88f, 0.96f, 7.2f },
                {  4.95f, 1.95f, 1.12f, 0.82f, 0.92f, 8.9f },
                { -2.65f, 6.25f, 0.72f, 0.48f, 0.66f, 10.4f },
                {  2.85f, 6.45f, 0.78f, 0.52f, 0.70f, 12.1f }
            };

            for (int i = 0; i < specs.GetLength(0); i++)
            {
                float x = specs[i, 0];
                float z = specs[i, 1];
                float groundY = EvaluateSnowHeight(x, z);
                Vector3 center = new Vector3(x, groundY + specs[i, 3] * 0.32f, z);
                AddFacetedBoulder(mb, center, new Vector3(specs[i, 2], specs[i, 3], specs[i, 4]), specs[i, 5]);
            }
            return mb.Build("AlpineGraniteBoulders");
        }

        private static void AddFacetedBoulder(MeshBuilder mb, Vector3 center, Vector3 scale, float seed)
        {
            // High-resolution smooth-sculpted alpine granite rock with natural layered strata & soft snow-dusted ledges
            const int segLon = 22;
            const int segLat = 14;
            int cols = segLon + 1;
            var gridPos = new Vector3[(segLat + 1) * cols];

            for (int y = 0; y <= segLat; y++)
            {
                float v = (float)y / segLat;
                float phi = (v - 0.5f) * Mathf.PI;
                for (int x = 0; x <= segLon; x++)
                {
                    float u = (float)x / segLon;
                    float theta = u * Mathf.PI * 2f;
                    Vector3 d = new Vector3(Mathf.Cos(phi) * Mathf.Cos(theta), Mathf.Sin(phi), Mathf.Cos(phi) * Mathf.Sin(theta));
                    float poleFade = Mathf.Cos(phi);
                    poleFade *= poleFade;
                    float rawDisp = 0.18f * Mathf.Sin(d.x * 3.1f + seed) * Mathf.Cos(d.z * 2.7f - seed * 0.6f)
                                  + 0.11f * Mathf.Cos(d.y * 5.2f + d.x * 2.4f + seed * 1.4f)
                                  + 0.05f * Mathf.Sin(d.z * 7.8f - d.y * 4.6f + seed * 2.1f);
                    float disp = 1.0f + rawDisp * poleFade;
                    // Broaden base smoothly into snowdrifts so boulders feel naturally buried
                    if (d.y < 0f) disp *= Mathf.Lerp(1.0f, 1.18f, -d.y);
                    Vector3 p = Vector3.Scale(d * disp, scale);
                    if (p.y < -scale.y * 0.35f)
                    {
                        p.y = -scale.y * 0.35f + (p.y + scale.y * 0.35f) * 0.30f;
                    }
                    gridPos[y * cols + x] = center + p;
                }
            }

            // Compute smooth weighted vertex normals for organic high-res stone shading (zero low-poly faceted triangles!)
            var accNorm = new Vector3[gridPos.Length];
            for (int y = 0; y < segLat; y++)
            {
                for (int x = 0; x < segLon; x++)
                {
                    int i00 = y * cols + x;
                    int i10 = i00 + 1;
                    int i01 = i00 + cols;
                    int i11 = i01 + 1;
                    Vector3 n1 = Vector3.Cross(gridPos[i01] - gridPos[i00], gridPos[i10] - gridPos[i00]);
                    Vector3 n2 = Vector3.Cross(gridPos[i01] - gridPos[i10], gridPos[i11] - gridPos[i10]);
                    accNorm[i00] += n1; accNorm[i01] += n1 + n2; accNorm[i10] += n1 + n2; accNorm[i11] += n2;
                }
            }
            for (int y = 0; y <= segLat; y++)
            {
                int first = y * cols;
                int last = first + segLon;
                Vector3 seam = accNorm[first] + accNorm[last];
                accNorm[first] = seam;
                accNorm[last] = seam;
            }

            int baseIdx = -1;
            for (int y = 0; y <= segLat; y++)
            {
                float v = (float)y / segLat;
                for (int x = 0; x <= segLon; x++)
                {
                    int k = y * cols + x;
                    Vector3 p = gridPos[k];
                    Vector3 poleFallback = y == 0 ? Vector3.down : Vector3.up;
                    Vector3 n = accNorm[k].sqrMagnitude > 1e-8f ? accNorm[k].normalized : poleFallback;
                    float ao = Mathf.Clamp(0.55f + (p.y - (center.y - scale.y * 0.5f)) / (scale.y * 1.3f) * 0.45f, 0.48f, 1.0f);
                    int idx = mb.AddVertex(p, n, new Vector2((float)x / segLon * 2f, v * 2f), ao, Mathf.Clamp01(ao + 0.12f));
                    if (baseIdx < 0) baseIdx = idx;
                }
            }

            for (int y = 0; y < segLat; y++)
            {
                for (int x = 0; x < segLon; x++)
                {
                    int i00 = baseIdx + y * cols + x;
                    int i10 = i00 + 1;
                    int i01 = i00 + cols;
                    int i11 = i01 + 1;
                    mb.AddTri(i00, i01, i10);
                    mb.AddTri(i10, i01, i11);
                }
            }
        }

        private static Mesh BuildAlpinePineForestMesh()
        {
            var mb = new MeshBuilder();
            // 22 Multi-depth 3D alpine spruces across 3 spatial depth bands (near/mid/far flanks, center valley wide open!)
            float[,] trees =
            {
                // Left flank (near -> mid -> far depth layers)
                { -7.8f,  10.2f, 6.8f, 1.70f, 1.1f },
                { -9.8f,   8.0f, 8.2f, 2.00f, 2.3f },
                { -8.2f,  14.8f, 8.0f, 1.92f, 3.7f },
                { -12.6f, 12.0f, 9.4f, 2.25f, 4.9f },
                { -9.6f,   3.4f, 7.1f, 1.72f, 6.2f },
                { -12.8f,  0.2f, 8.4f, 2.02f, 7.5f },
                { -9.4f,  -4.2f, 7.4f, 1.82f, 8.8f },
                { -15.4f, 16.2f, 10.6f, 2.50f, 9.4f },
                { -11.2f, 18.8f, 9.2f, 2.15f, 21.1f },
                { -18.2f, 14.0f, 11.2f, 2.65f, 22.3f },
                { -14.2f,  6.2f, 9.0f, 2.10f, 23.7f },
                // Right flank (near -> mid -> far depth layers)
                {  8.0f,  10.6f, 7.0f, 1.75f, 10.6f },
                { 10.2f,   8.3f, 8.5f, 2.05f, 11.8f },
                {  8.6f,  15.2f, 7.9f, 1.90f, 13.1f },
                { 13.0f,  12.4f, 9.6f, 2.30f, 14.3f },
                {  9.8f,   3.0f, 7.2f, 1.76f, 15.5f },
                { 13.0f,  -0.4f, 8.6f, 2.08f, 16.7f },
                {  9.6f,  -4.6f, 7.5f, 1.85f, 17.9f },
                { 15.8f,  15.8f, 10.4f, 2.45f, 19.2f },
                { 11.6f,  19.2f, 9.0f, 2.12f, 24.5f },
                { 18.6f,  13.6f, 11.0f, 2.60f, 25.8f },
                { 14.6f,   6.0f, 9.2f, 2.15f, 26.9f }
            };

            for (int i = 0; i < trees.GetLength(0); i++)
            {
                float x = trees[i, 0];
                float z = trees[i, 1];
                float h = trees[i, 2];
                float r = trees[i, 3];
                float seed = trees[i, 4];
                float baseY = EvaluateSnowHeight(x, z) - 0.25f;
                AddOrganicAlpineSpruce(mb, new Vector3(x, baseY, z), h, r, seed);
            }
            return mb.Build("AlpinePineForestFlanks");
        }

        private static void AddOrganicAlpineSpruce(MeshBuilder mb, Vector3 basePos, float height, float baseRadius, float seed)
        {
            // Grounded weathered trunk nestled inside full lower bough skirt (no bare black stick legs!)
            mb.AddCylinder(basePos, baseRadius * 0.10f, baseRadius * 0.03f, height * 0.45f, 8, aoBot: 0.68f, aoTop: 0.85f, capTop: false);

            // 10 2-ring snow-laden alpine spruce bough whorls (14 radial segs: smooth organic silhouette at ~37% vertex/tri cost)
            const int whorls = 10;
            const int segs = 14;
            for (int w = 0; w < whorls; w++)
            {
                float f = (float)w / (whorls - 1);
                float apexY = height * (0.18f + f * 0.82f);
                float boughH = height * Mathf.Lerp(0.18f, 0.09f, f);
                float maxR = baseRadius * Mathf.Pow(1.0f - f * 0.86f, 0.90f) * (0.90f + 0.16f * Mathf.Sin(w * 2.7f + seed));
                float aoBot = Mathf.Lerp(0.46f, 0.78f, f);
                float aoMid = Mathf.Lerp(0.76f, 0.96f, f);
                float aoTop = Mathf.Lerp(0.86f, 1.00f, f);

                Vector3 apex = basePos + new Vector3(
                    Mathf.Sin(seed + w * 1.9f) * 0.04f,
                    apexY,
                    Mathf.Cos(seed + w * 1.4f) * 0.04f);
                int apexIdx = mb.AddVertex(apex, Vector3.up, new Vector2(0.5f, 1f), aoTop, 1f);

                int midStart = -1;
                int rimStart = -1;
                float twist = w * 0.4014f + seed; // Golden-angle tier twist
                for (int s = 0; s <= segs; s++)
                {
                    float u = (float)s / segs;
                    float ang = u * Mathf.PI * 2f + twist;
                    // Smooth 6-bough natural snow-weighted canopy silhouette (4 segs per bough, zero low-poly zig-zags!)
                    float lobe = 0.82f + 0.18f * Mathf.Sin(u * Mathf.PI * 12f + seed + w * 1.7f)
                                       + 0.08f * Mathf.Cos(u * Mathf.PI * 6f - w * 1.1f);
                    float droop = boughH * (0.88f + 0.16f * Mathf.Sin(u * Mathf.PI * 12f + w * 2.3f));

                    // Mid-bough shoulder (upward-tilted normal -> catches moonlit _SnowCap frosting!)
                    float rMid = maxR * lobe * 0.56f;
                    float yMid = apexY - droop * 0.36f;
                    Vector3 ptMid = basePos + new Vector3(Mathf.Cos(ang) * rMid, yMid, Mathf.Sin(ang) * rMid);
                    Vector3 nMid = new Vector3(Mathf.Cos(ang) * 0.36f, 0.93f, Mathf.Sin(ang) * 0.36f).normalized;
                    int idxMid = mb.AddVertex(ptMid, nMid, new Vector2(u * 2.5f, 0.5f), aoMid, 0.95f);
                    if (midStart < 0) midStart = idxMid;

                    // Outer drooping evergreen bough tip (angled side normal -> shows deep dark evergreen needles!)
                    float rRim = maxR * lobe;
                    float yRim = apexY - droop;
                    Vector3 ptRim = basePos + new Vector3(Mathf.Cos(ang) * rRim, yRim, Mathf.Sin(ang) * rRim);
                    Vector3 nRim = new Vector3(Mathf.Cos(ang) * 0.86f, 0.51f, Mathf.Sin(ang) * 0.86f).normalized;
                    int idxRim = mb.AddVertex(ptRim, nRim, new Vector2(u * 2.5f, 0.0f), aoBot, 0.72f);
                    if (rimStart < 0) rimStart = idxRim;
                }
                for (int s = 0; s < segs; s++)
                {
                    int m0 = midStart + s * 2;
                    int r0 = m0 + 1;
                    int m1 = midStart + (s + 1) * 2;
                    int r1 = m1 + 1;
                    // Outward-facing upper cap (apex -> m1 -> m0) and outer drooping skirt (m0 -> m1 -> r1, m0 -> r1 -> r0)
                    mb.AddTri(apexIdx, m1, m0);
                    mb.AddTri(m0, m1, r1);
                    mb.AddTri(m0, r1, r0);
                }
            }
        }

        // =====================================================================
        // Shared Sky Dome & Lake Water Geometry Helpers
        // =====================================================================

        private static Mesh CreateSkySphereMesh(float radius, int segLon, int segLat)
        {
            // Outward-wound sphere rendered with Cull Front in SpatialEnvSkyboxPanorama.shader
            var mesh = new Mesh { name = "EnvSkyDome4K" };
            int cols = segLon + 1;
            int rows = segLat + 1;
            var verts = new Vector3[cols * rows];
            var norms = new Vector3[cols * rows];
            var uvs = new Vector2[cols * rows];
            var tris = new List<int>(segLon * segLat * 6);

            for (int y = 0; y < rows; y++)
            {
                float v = (float)y / segLat;
                float phi = (v - 0.5f) * Mathf.PI;
                float cosP = Mathf.Cos(phi);
                float sinP = Mathf.Sin(phi);
                for (int x = 0; x < cols; x++)
                {
                    float u = (float)x / segLon;
                    float theta = u * Mathf.PI * 2f;
                    Vector3 dir = new Vector3(Mathf.Sin(theta) * cosP, sinP, Mathf.Cos(theta) * cosP);
                    int idx = y * cols + x;
                    verts[idx] = dir * radius;
                    norms[idx] = -dir;
                    uvs[idx] = new Vector2(u, v);
                    if (x < segLon && y < segLat)
                    {
                        tris.Add(idx);
                        tris.Add(idx + 1);
                        tris.Add(idx + cols);
                        tris.Add(idx + 1);
                        tris.Add(idx + cols + 1);
                        tris.Add(idx + cols);
                    }
                }
            }
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.uv = uvs;
            mesh.triangles = tris.ToArray();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateWaterDiscMesh(float radius, int segs)
        {
            var mesh = new Mesh { name = "CalmLakeWaterDisc" };
            var verts = new Vector3[segs + 1];
            var norms = new Vector3[segs + 1];
            var uvs = new Vector2[segs + 1];
            var tris = new int[segs * 3];

            verts[0] = Vector3.zero;
            norms[0] = Vector3.up;
            uvs[0] = new Vector2(0.5f, 0.5f);

            for (int i = 0; i < segs; i++)
            {
                float a = (float)i / segs * Mathf.PI * 2f;
                float cx = Mathf.Cos(a);
                float sz = Mathf.Sin(a);
                verts[i + 1] = new Vector3(cx * radius, 0f, sz * radius);
                norms[i + 1] = Vector3.up;
                uvs[i + 1] = new Vector2(0.5f + cx * 0.5f, 0.5f + sz * 0.5f);

                int next = (i + 1) % segs + 1;
                tris[i * 3 + 0] = 0;
                tris[i * 3 + 1] = next;
                tris[i * 3 + 2] = i + 1;
            }
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            return mesh;
        }

        // =====================================================================
        // Render the virtual environment at its picker card aspect ratio.
        // =====================================================================

        private static Texture2D RenderEnvironmentThumbnail(GameObject envRoot, SpatialSceneId id, Vector3 camPos, Vector3 lookTarget, float fov)
        {
            const int w = 512;
            // R17: compact picker cards are 0.239 x 0.208 m, so thumbnails are 512 x 446.
            int h = SpatialEnvironmentCatalog.ShowLegacyScenes ? (id == SpatialSceneId.Mars || id == SpatialSceneId.MoonlitClouds ? 201 : 320) : 446;
            string pngPath = Path.Combine(EnvAssetDir, "Thumb_Scene_" + id + ".png").Replace("\\", "/");

            bool prevActive = envRoot.activeSelf;
            var savedLayers = new List<(GameObject go, int layer)>();
            CollectAndSetLayer(envRoot.transform, ThumbCaptureLayer, savedLayers);
            envRoot.SetActive(true);

            var camGo = new GameObject("TempEnvThumbCamera");
            camGo.hideFlags = HideFlags.HideAndDontSave;
            camGo.transform.position = camPos;
            camGo.transform.LookAt(lookTarget, Vector3.up);

            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.cullingMask = 1 << ThumbCaptureLayer;
            cam.fieldOfView = fov;
            cam.aspect = (float)w / h;
            cam.nearClipPlane = 0.08f;
            cam.farClipPlane = 120f;
            cam.allowHDR = false;
            var urp = camGo.AddComponent<UniversalAdditionalCameraData>();
            urp.renderPostProcessing = false;

            var desc = new RenderTextureDescriptor(w, h, RenderTextureFormat.ARGB32, 24)
            {
                sRGB = true,
                msaaSamples = 4
            };
            var rt = RenderTexture.GetTemporary(desc);
            RenderTexture prevRt = RenderTexture.active;
            cam.targetTexture = rt;
            // Thumbnail capture runs outside the player lifecycle, before global exposure is initialized.
            float previousExposure = Shader.GetGlobalFloat("_PhotonEnvExposure");
            try
            {
                Shader.SetGlobalFloat("_PhotonEnvExposure", 1f);
                cam.Render();
            }
            finally
            {
                Shader.SetGlobalFloat("_PhotonEnvExposure", previousExposure);
            }

            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();

            RenderTexture.active = prevRt;
            cam.targetTexture = null;
            RenderTexture.ReleaseTemporary(rt);
            Object.DestroyImmediate(camGo);

            for (int i = 0; i < savedLayers.Count; i++)
            {
                savedLayers[i].go.layer = savedLayers[i].layer;
            }
            envRoot.SetActive(prevActive);

            File.WriteAllBytes(Path.GetFullPath(pngPath), tex.EncodeToPNG());
            Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(pngPath, ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(pngPath) as TextureImporter;
            if (importer != null)
            {
                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = true;
                importer.mipmapEnabled = true;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.maxTextureSize = 512;
                importer.textureCompression = TextureImporterCompression.CompressedHQ;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(pngPath);
        }

        private static Texture2D GeneratePassthroughIconThumbnail()
        {
            const int w = 512;
            const int h = 320;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var px = new Color[w * h];

            for (int y = 0; y < h; y++)
            {
                float ny = (float)y / (h - 1);
                float cy = ny - 0.5f;
                for (int x = 0; x < w; x++)
                {
                    float nx = (float)x / (w - 1);
                    float cx = nx - 0.5f;

                    // Minimalist smoked architectural glass card + crisp VR headset wireframe icon (NEVER room camera capture!)
                    Color bg = Color.Lerp(new Color(0.085f, 0.110f, 0.148f, 1f), new Color(0.145f, 0.188f, 0.242f, 1f), ny * 0.82f + (1f - Mathf.Abs(cx)) * 0.18f);
                    float gx = Mathf.Abs(Mathf.Sin(nx * Mathf.PI * 10f));
                    float gy = Mathf.Abs(Mathf.Sin(ny * Mathf.PI * 6f));
                    float grid = (gx < 0.025f || gy < 0.032f) ? 0.045f : 0f;
                    bg += new Color(grid, grid * 1.12f, grid * 1.28f, 0f);

                    // Soft radial center glow behind visor glyph
                    float radGlow = Mathf.Exp(-(cx * cx * 14f + cy * cy * 22f)) * 0.14f;
                    bg += new Color(radGlow * 0.72f, radGlow * 0.88f, radGlow * 1.05f, 0f);

                    // Rounded visor outline SDF (aspect-corrected, proper GLSL-style SmoothStep01!)
                    float ax = Mathf.Abs(cx) * 1.6f;
                    float ay = Mathf.Abs(cy);
                    Vector2 q = new Vector2(Mathf.Max(ax - 0.20f, 0f), Mathf.Max(ay - 0.075f, 0f));
                    float dVisor = q.magnitude - 0.056f;
                    float ring = 1f - SmoothStep01(0.008f, 0.015f, Mathf.Abs(dVisor));
                    // Nose bridge cutout at bottom center
                    if (cy < -0.055f && Mathf.Abs(cx) < 0.042f) ring *= 0.0f;
                    // Subtle inner lens rings
                    float lensL = Mathf.Abs(Vector2.Distance(new Vector2(cx * 1.6f, cy), new Vector2(-0.105f, 0.006f)) - 0.048f);
                    float lensR = Mathf.Abs(Vector2.Distance(new Vector2(cx * 1.6f, cy), new Vector2( 0.105f, 0.006f)) - 0.048f);
                    float lenses = (1f - SmoothStep01(0.006f, 0.012f, Mathf.Min(lensL, lensR))) * 0.72f;

                    float icon = Mathf.Clamp01(ring + lenses);
                    px[y * w + x] = Color.Lerp(bg, new Color(0.92f, 0.96f, 1.0f, 1f), icon);
                }
            }

            tex.SetPixels(px);
            tex.Apply();

            string pngPath = Path.Combine(EnvAssetDir, "Thumb_Scene_PassthroughMR.png").Replace("\\", "/");
            File.WriteAllBytes(Path.GetFullPath(pngPath), tex.EncodeToPNG());
            Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(pngPath, ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(pngPath) as TextureImporter;
            if (importer != null)
            {
                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = true;
                importer.mipmapEnabled = true;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.maxTextureSize = 512;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(pngPath);
        }

        private static float SmoothStep01(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / Mathf.Max(edge1 - edge0, 1e-5f));
            return t * t * (3f - 2f * t);
        }

        private static void CollectAndSetLayer(Transform t, int targetLayer, List<(GameObject go, int layer)> saved)
        {
            saved.Add((t.gameObject, t.gameObject.layer));
            t.gameObject.layer = targetLayer;
            for (int i = 0; i < t.childCount; i++)
            {
                CollectAndSetLayer(t.GetChild(i), targetLayer, saved);
            }
        }

        // =====================================================================
        // Material & Mesh Persistence Helpers
        // =====================================================================

        private static Material ConfigurePbrMat(
            string fileName, Shader shader,
            Texture2D baseMap, Texture2D bumpMap, Texture2D roughMap,
            Color baseColor, float bumpScale, float roughness, float metallic, Vector2 uvScale,
            Color ambSky, Color ambGnd, Vector4 keyDir, Color keyCol,
            Vector4 ptA, Color ptColA, Vector4 ptB, Color ptColB,
            float videoBounce, float snowCap = 0f)
        {
            Material m = CreateEnvMat(fileName, shader, 2000);
            m.SetTexture("_BaseMap", baseMap != null ? baseMap : Texture2D.whiteTexture);
            m.SetTexture("_BumpMap", bumpMap != null ? bumpMap : Texture2D.whiteTexture);
            m.SetTexture("_RoughMap", roughMap != null ? roughMap : Texture2D.whiteTexture);
            m.SetColor("_BaseColor", baseColor);
            m.SetFloat("_BumpScale", bumpScale);
            m.SetFloat("_Roughness", roughness);
            m.SetFloat("_Metallic", metallic);
            m.SetVector("_UvScale", new Vector4(uvScale.x, uvScale.y, 0f, 0f));
            m.SetColor("_AmbientSky", ambSky);
            m.SetColor("_AmbientGround", ambGnd);
            m.SetVector("_KeyLightDir", keyDir);
            m.SetColor("_KeyLightColor", keyCol);
            m.SetVector("_PointLightA", ptA);
            m.SetColor("_PointColorA", ptColA);
            m.SetVector("_PointLightB", ptB);
            m.SetColor("_PointColorB", ptColB);
            m.SetVector("_CoveParams", Vector4.zero);
            m.SetColor("_EmissiveColor", Color.black);
            m.SetFloat("_VideoBounce", videoBounce);
            m.SetFloat("_SnowCap", snowCap);
            m.SetFloat("_EnvAlpha", 1f);
            EditorUtility.SetDirty(m);
            return m;
        }

        private static GameObject CreateMeshChild(string name, Transform parent, Vector3 localPos, Quaternion localRot, Mesh mesh, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            return go;
        }

        private static Material CreateEnvMat(string fileName, Shader shader, int renderQueue)
        {
            string path = Path.Combine(EnvAssetDir, fileName).Replace("\\", "/");
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader != null ? shader : Shader.Find("Universal Render Pipeline/Unlit"));
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (shader != null)
            {
                mat.shader = shader;
            }
            mat.renderQueue = renderQueue;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Mesh SaveOrUpdateMesh(string fileName, Mesh generated)
        {
            string path = Path.Combine(EnvAssetDir, fileName).Replace("\\", "/");
            Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing != null)
            {
                existing.Clear();
                existing.indexFormat = generated.indexFormat;
                existing.vertices = generated.vertices;
                existing.normals = generated.normals;
                existing.tangents = generated.tangents;
                existing.uv = generated.uv;
                existing.colors = generated.colors;
                existing.triangles = generated.triangles;
                existing.RecalculateBounds();
                EditorUtility.SetDirty(existing);
                Object.DestroyImmediate(generated);
                return existing;
            }
            AssetDatabase.CreateAsset(generated, path);
            return generated;
        }

        public static void RebuildOptimizedEnvironmentAssets()
        {
            EnsureDir(EnvAssetDir);
            ConfigureAndLoadTextures();
            GameObject marsTemp = BuildMars();
            if (marsTemp != null) Object.DestroyImmediate(marsTemp);
            SaveOrUpdateMesh("Mesh_Snow_PineForest.asset", BuildAlpinePineForestMesh());
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        private static void EnsureDir(string assetDir)
        {
            if (!AssetDatabase.IsValidFolder(assetDir))
            {
                string parent = Path.GetDirectoryName(assetDir).Replace("\\", "/");
                string folder = Path.GetFileName(assetDir);
                AssetDatabase.CreateFolder(parent, folder);
            }
        }
    }
}
