using System;
using PhotonVR.Core;
using PhotonVR.Rendering;
using UnityEngine;

namespace PhotonVR.Editor
{
    /// <summary>
    /// R17 家庭影院: a dim living room with a walnut slat feature wall and a wall-mounted TV.
    /// While the scene is active the video screen docks into the TV (SpatialScreenDockAnchor).
    /// Viewer head sits at (0, 1.35, 0); +Z faces the TV wall. Room: x ±3.2 m, z -2.6..3.7 m, 2.85 m ceiling.
    /// </summary>
    public static partial class SpatialEnvironmentBuilder
    {
        private const float HtHalfW = 3.2f;
        private const float HtFront = 3.7f;
        private const float HtBack = -2.6f;
        private const float HtCeil = 2.85f;
        private static readonly Vector3 HtScreenCenter = new Vector3(0f, 1.45f, 3.585f);

        private static GameObject BuildHomeTheater(PbrTexSet tex)
        {
            var root = new GameObject("Env_HomeTheater");

            Shader pbrSh = Shader.Find("PhotonVR/EnvPbrSurface");
            Shader lanternSh = Shader.Find("PhotonVR/EnvPaperLantern");
            Shader haloSh = Shader.Find("PhotonVR/EnvLanternHalo");

            Color ambSky = new Color(0.120f, 0.124f, 0.140f, 1f);
            Color ambGnd = new Color(0.068f, 0.058f, 0.050f, 1f);
            Vector4 keyDir = new Vector4(0.20f, 0.55f, -0.60f, 0.16f);
            Color keyCol = new Color(0.80f, 0.85f, 1.00f, 1f);
            Vector4 lampA = new Vector4(-2.55f, 0.70f, 3.00f, 6.0f);
            Color lampColA = new Color(1.00f, 0.74f, 0.44f, 2.60f);
            Vector4 tvLight = new Vector4(0f, 1.45f, 3.30f, 5.2f);
            Color tvColor = new Color(0.62f, 0.68f, 0.86f, 0.85f);

            Material matFloor = ConfigurePbrMat("Mat_Home_FloorOak.mat", pbrSh, tex.WoodBase, tex.WoodNormal, tex.WoodRough,
                new Color(0.70f, 0.66f, 0.62f, 1f), 1.0f, 0.58f, 0.03f, new Vector2(1.6f, 1.6f),
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, tvLight, tvColor, videoBounce: 0.06f);
            Material matPlaster = ConfigurePbrMat("Mat_Home_Plaster.mat", pbrSh, tex.WhiteTex, tex.FlatNormalTex, tex.WhiteTex,
                new Color(0.56f, 0.53f, 0.49f, 1f), 0f, 0.94f, 0f, Vector2.one,
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, tvLight, tvColor, videoBounce: 0.05f);
            Material matCeil = ConfigurePbrMat("Mat_Home_Ceiling.mat", pbrSh, tex.WhiteTex, tex.FlatNormalTex, tex.WhiteTex,
                new Color(0.46f, 0.44f, 0.42f, 1f), 0f, 0.96f, 0f, Vector2.one,
                ambSky, ambGnd * 1.3f, keyDir, keyCol, lampA, lampColA * 0.6f, tvLight, tvColor * 0.6f, videoBounce: 0.02f);
            Material matSlat = ConfigurePbrMat("Mat_Home_WalnutSlat.mat", pbrSh, tex.WoodBase, tex.WoodNormal, tex.WoodRough,
                new Color(0.62f, 0.56f, 0.52f, 1f), 1.0f, 0.66f, 0.02f, new Vector2(0.6f, 2.2f),
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, tvLight, tvColor, videoBounce: 0.05f);
            Material matWalnut = ConfigurePbrMat("Mat_Home_Walnut.mat", pbrSh, tex.WoodBase, tex.WoodNormal, tex.WoodRough,
                new Color(0.58f, 0.52f, 0.48f, 1f), 1.0f, 0.52f, 0.04f, new Vector2(1.2f, 1.2f),
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, tvLight, tvColor, videoBounce: 0.04f);
            Material matTv = ConfigurePbrMat("Mat_Home_TvGlass.mat", pbrSh, tex.WhiteTex, tex.FlatNormalTex, tex.WhiteTex,
                new Color(0.010f, 0.011f, 0.013f, 1f), 0f, 0.22f, 0.35f, Vector2.one,
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, tvLight, tvColor * 0.2f, videoBounce: 0.0f);
            Material matSpeaker = ConfigurePbrMat("Mat_Home_SpeakerCloth.mat", pbrSh, tex.FabricBase, tex.FabricNormal, tex.WhiteTex,
                new Color(0.07f, 0.07f, 0.075f, 1f), 0.8f, 0.95f, 0f, new Vector2(3f, 3f),
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, tvLight, tvColor, videoBounce: 0.02f);
            Material matRug = ConfigurePbrMat("Mat_Home_Rug.mat", pbrSh, tex.FabricBase, tex.FabricNormal, tex.WhiteTex,
                new Color(0.64f, 0.58f, 0.52f, 1f), 1.0f, 0.97f, 0f, new Vector2(5f, 5f),
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, tvLight, tvColor, videoBounce: 0.04f);
            Material matBookA = ConfigurePbrMat("Mat_Home_BookA.mat", pbrSh, tex.FabricBase, tex.FabricNormal, tex.WhiteTex,
                new Color(0.36f, 0.14f, 0.10f, 1f), 0.5f, 0.80f, 0f, new Vector2(2f, 2f),
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, tvLight, tvColor, videoBounce: 0.02f);
            Material matBookB = ConfigurePbrMat("Mat_Home_BookB.mat", pbrSh, tex.FabricBase, tex.FabricNormal, tex.WhiteTex,
                new Color(0.10f, 0.15f, 0.26f, 1f), 0.5f, 0.80f, 0f, new Vector2(2f, 2f),
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, tvLight, tvColor, videoBounce: 0.02f);
            Material matBookC = ConfigurePbrMat("Mat_Home_BookC.mat", pbrSh, tex.FabricBase, tex.FabricNormal, tex.WhiteTex,
                new Color(0.52f, 0.40f, 0.20f, 1f), 0.5f, 0.80f, 0f, new Vector2(2f, 2f),
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, tvLight, tvColor, videoBounce: 0.02f);
            Material matCove = ConfigurePbrMat("Mat_Home_Cove.mat", pbrSh, tex.WhiteTex, tex.FlatNormalTex, tex.WhiteTex,
                new Color(0.16f, 0.12f, 0.08f, 1f), 0f, 0.9f, 0f, Vector2.one,
                ambSky, ambGnd, keyDir, keyCol, lampA, lampColA, tvLight, tvColor, videoBounce: 0f);
            matCove.SetColor("_EmissiveColor", new Color(0.95f, 0.62f, 0.30f, 1f));

            Material matLantern = CreateEnvMat("Mat_Home_WashiLantern.mat", lanternSh, 2000);
            matLantern.SetColor("_CoreColor", new Color(1.00f, 0.82f, 0.54f, 1f));
            matLantern.SetColor("_EdgeColor", new Color(0.68f, 0.40f, 0.18f, 1f));
            matLantern.SetFloat("_RibCount", 24f);
            matLantern.SetFloat("_EnvAlpha", 1f);
            Material matLampHalo = CreateEnvMat("Mat_Home_LampHalo.mat", haloSh, 2900);
            matLampHalo.SetColor("_GlowColor", new Color(1.00f, 0.68f, 0.34f, 0.26f));
            matLampHalo.SetFloat("_EnvAlpha", 1f);
            Material matTvHalo = CreateEnvMat("Mat_Home_TvBiasGlow.mat", haloSh, 2900);
            matTvHalo.SetColor("_GlowColor", new Color(0.62f, 0.68f, 0.86f, 0.16f));
            matTvHalo.SetFloat("_EnvAlpha", 1f);

            CreateMeshChild("HomeFloor", root.transform, Vector3.zero, Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_Floor.asset", BuildHomeFloorMesh()), matFloor);
            CreateMeshChild("HomeWalls", root.transform, Vector3.zero, Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_Walls.asset", BuildHomeWallsMesh()), matPlaster);
            CreateMeshChild("HomeCeiling", root.transform, Vector3.zero, Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_Ceiling.asset", BuildHomeCeilingMesh()), matCeil);
            CreateMeshChild("HomeSlatWall", root.transform, Vector3.zero, Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_SlatWall.asset", BuildHomeSlatWallMesh()), matSlat);
            CreateMeshChild("HomeFurniture", root.transform, Vector3.zero, Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_Furniture.asset", BuildHomeFurnitureMesh()), matWalnut);
            CreateMeshChild("HomeTvPanel", root.transform, Vector3.zero, Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_TvPanel.asset", BuildHomeTvMesh()), matTv);
            CreateMeshChild("HomeSpeakers", root.transform, Vector3.zero, Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_Speakers.asset", BuildHomeSpeakersMesh()), matSpeaker);
            CreateMeshChild("HomeRug", root.transform, Vector3.zero, Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_Rug.asset", BuildHomeRugMesh()), matRug);
            CreateMeshChild("HomeBooksA", root.transform, Vector3.zero, Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_BooksA.asset", BuildHomeBooksMesh(0)), matBookA);
            CreateMeshChild("HomeBooksB", root.transform, Vector3.zero, Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_BooksB.asset", BuildHomeBooksMesh(1)), matBookB);
            CreateMeshChild("HomeBooksC", root.transform, Vector3.zero, Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_BooksC.asset", BuildHomeBooksMesh(2)), matBookC);
            CreateMeshChild("HomeCoveStrips", root.transform, Vector3.zero, Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_Cove.asset", BuildHomeCoveMesh()), matCove);

            var lampMb = new MeshBuilder();
            AddLanternStand(lampMb, new Vector3(lampA.x, 0f, lampA.z), 0.30f, 0.29f, 0.38f);
            CreateMeshChild("HomeLampStand", root.transform, Vector3.zero, Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_LampStand.asset", lampMb.Build("HomeLampStand")), matWalnut);
            CreateMeshChild("HomeLantern", root.transform, new Vector3(lampA.x, 0.67f, lampA.z), Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_Lantern.asset", CreateRibbedLanternMesh(0.30f, 0.29f, 30, 18)), matLantern);
            CreateMeshChild("HomeLampHalo", root.transform, new Vector3(lampA.x, 0.67f, lampA.z + 0.14f), Quaternion.Euler(0f, -20f, 0f),
                SaveOrUpdateMesh("Mesh_Home_LampHalo.asset", CreateFacingHaloQuad(1.30f)), matLampHalo);

            var tvGlow = CreateMeshChild("HomeTvBiasGlow", root.transform, new Vector3(0f, HtScreenCenter.y, 3.648f), Quaternion.identity,
                SaveOrUpdateMesh("Mesh_Home_TvGlow.asset", CreateFacingHaloQuad(1f)), matTvHalo);
            tvGlow.transform.localScale = new Vector3(4.4f, 2.7f, 1f);

            var anchorGo = new GameObject("ScreenDockAnchor");
            anchorGo.transform.SetParent(root.transform, false);
            anchorGo.transform.localPosition = HtScreenCenter;
            anchorGo.transform.localRotation = Quaternion.identity;
            var anchor = anchorGo.AddComponent<SpatialScreenDockAnchor>();
            anchor.MaxWidth = 2.70f;
            anchor.MaxHeight = 1.52f;

            root.SetActive(false);
            return root;
        }

        // Subdivided flat surface. right/up are as seen by someone standing on the lit side, which
        // gives clockwise (front-facing) winding; normal = up x right.
        private static void AddHomeSurface(MeshBuilder mb, Vector3 center, Vector3 right, Vector3 up, float w, float h,
            int sx, int sy, float uvScale, Func<Vector3, float> ao)
        {
            Vector3 n = Vector3.Cross(up, right).normalized;
            for (int i = 0; i < sx; i++)
            {
                float x0 = -w * 0.5f + w * i / sx, x1 = -w * 0.5f + w * (i + 1) / sx;
                for (int j = 0; j < sy; j++)
                {
                    float y0 = -h * 0.5f + h * j / sy, y1 = -h * 0.5f + h * (j + 1) / sy;
                    Vector3 p00 = center + right * x0 + up * y0, p01 = center + right * x0 + up * y1;
                    Vector3 p11 = center + right * x1 + up * y1, p10 = center + right * x1 + up * y0;
                    mb.AddQuad(p00, p01, p11, p10, n,
                        new Vector2(x0, y0) * uvScale, new Vector2(x0, y1) * uvScale, new Vector2(x1, y1) * uvScale, new Vector2(x1, y0) * uvScale,
                        ao(p00), ao(p01), ao(p11), ao(p10));
                }
            }
        }

        private static float HtWallAo(Vector3 p)
        {
            float dFloor = p.y, dCeil = HtCeil - p.y;
            float dSide = Mathf.Min(HtHalfW - Mathf.Abs(p.x), Mathf.Min(HtFront - p.z, p.z - HtBack));
            return Mathf.Clamp01(1f - 0.34f * Mathf.Exp(-dFloor / 0.22f) - 0.22f * Mathf.Exp(-dCeil / 0.30f) - 0.18f * Mathf.Exp(-Mathf.Max(dSide, 0f) / 0.35f));
        }

        private static Mesh BuildHomeFloorMesh()
        {
            var mb = new MeshBuilder();
            AddHomeSurface(mb, new Vector3(0f, 0f, (HtFront + HtBack) * 0.5f), Vector3.right, Vector3.forward,
                HtHalfW * 2f, HtFront - HtBack, 24, 24, 0.5f, p =>
                {
                    float dWall = Mathf.Min(HtHalfW - Mathf.Abs(p.x), Mathf.Min(HtFront - p.z, p.z - HtBack));
                    float ao = 1f - 0.38f * Mathf.Exp(-Mathf.Max(dWall, 0f) / 0.28f);
                    // Contact shade under the media console and speakers.
                    if (p.z > 3.05f && Mathf.Abs(p.x) < 2.05f) ao -= 0.22f * Mathf.Clamp01((p.z - 3.05f) / 0.25f);
                    return Mathf.Clamp01(ao);
                });
            return mb.Build("HomeFloor");
        }

        private static Mesh BuildHomeWallsMesh()
        {
            var mb = new MeshBuilder();
            float depth = HtFront - HtBack, midZ = (HtFront + HtBack) * 0.5f, midY = HtCeil * 0.5f;
            AddHomeSurface(mb, new Vector3(0f, midY, HtFront), Vector3.right, Vector3.up, HtHalfW * 2f, HtCeil, 16, 10, 0.5f, HtWallAo);
            AddHomeSurface(mb, new Vector3(0f, midY, HtBack), Vector3.left, Vector3.up, HtHalfW * 2f, HtCeil, 16, 10, 0.5f, HtWallAo);
            AddHomeSurface(mb, new Vector3(-HtHalfW, midY, midZ), Vector3.forward, Vector3.up, depth, HtCeil, 18, 10, 0.5f, HtWallAo);
            AddHomeSurface(mb, new Vector3(HtHalfW, midY, midZ), Vector3.back, Vector3.up, depth, HtCeil, 18, 10, 0.5f, HtWallAo);
            // Baseboards
            mb.AddBox(new Vector3(-HtHalfW + 0.01f, 0.05f, midZ), new Vector3(0.02f, 0.10f, depth), Quaternion.identity, 0.5f, 0.95f, 0.6f, 0.85f, 0.6f);
            mb.AddBox(new Vector3(HtHalfW - 0.01f, 0.05f, midZ), new Vector3(0.02f, 0.10f, depth), Quaternion.identity, 0.5f, 0.95f, 0.6f, 0.85f, 0.6f);
            mb.AddBox(new Vector3(0f, 0.05f, HtBack + 0.01f), new Vector3(HtHalfW * 2f, 0.10f, 0.02f), Quaternion.identity, 0.5f, 0.95f, 0.6f, 0.85f, 0.6f);
            return mb.Build("HomeWalls");
        }

        private static Mesh BuildHomeCeilingMesh()
        {
            var mb = new MeshBuilder();
            AddHomeSurface(mb, new Vector3(0f, HtCeil, (HtFront + HtBack) * 0.5f), Vector3.right, Vector3.back,
                HtHalfW * 2f, HtFront - HtBack, 12, 12, 0.5f, p =>
                {
                    float dWall = Mathf.Min(HtHalfW - Mathf.Abs(p.x), Mathf.Min(HtFront - p.z, p.z - HtBack));
                    return Mathf.Clamp01(0.78f + 0.22f * (1f - Mathf.Exp(-Mathf.Max(dWall, 0f) / 0.6f)));
                });
            // Drop soffit that hides the cove strips along the side walls.
            mb.AddBox(new Vector3(-HtHalfW + 0.22f, HtCeil - 0.10f, 0.55f), new Vector3(0.10f, 0.20f, HtFront - HtBack - 0.1f), Quaternion.identity, 0.5f, 0.9f, 0.7f, 0.85f, 0.8f);
            mb.AddBox(new Vector3(HtHalfW - 0.22f, HtCeil - 0.10f, 0.55f), new Vector3(0.10f, 0.20f, HtFront - HtBack - 0.1f), Quaternion.identity, 0.5f, 0.9f, 0.7f, 0.85f, 0.8f);
            return mb.Build("HomeCeiling");
        }

        private static Mesh BuildHomeCoveMesh()
        {
            var mb = new MeshBuilder();
            float len = HtFront - HtBack - 0.2f;
            mb.AddBox(new Vector3(-HtHalfW + 0.10f, HtCeil - 0.17f, 0.55f), new Vector3(0.05f, 0.025f, len), Quaternion.identity, 0.5f, 1f, 1f, 1f, 1f);
            mb.AddBox(new Vector3(HtHalfW - 0.10f, HtCeil - 0.17f, 0.55f), new Vector3(0.05f, 0.025f, len), Quaternion.identity, 0.5f, 1f, 1f, 1f, 1f);
            return mb.Build("HomeCove");
        }

        private static Mesh BuildHomeSlatWallMesh()
        {
            var mb = new MeshBuilder();
            const float panelHalf = 2.10f, slatW = 0.046f, gap = 0.020f, slatD = 0.035f;
            int count = Mathf.FloorToInt((panelHalf * 2f + gap) / (slatW + gap));
            float total = count * slatW + (count - 1) * gap;
            for (int i = 0; i < count; i++)
            {
                float x = -total * 0.5f + slatW * 0.5f + i * (slatW + gap);
                mb.AddBox(new Vector3(x, HtCeil * 0.5f, HtFront - 0.002f - slatD * 0.5f), new Vector3(slatW, HtCeil - 0.004f, slatD),
                    Quaternion.identity, 0.5f, 0.80f, 0.60f, 0.78f, 0.62f, new Vector2(i * 0.137f, 0f));
            }
            // Dark backing felt between slats
            mb.AddBox(new Vector3(0f, HtCeil * 0.5f, HtFront - 0.001f), new Vector3(total, HtCeil - 0.004f, 0.002f), Quaternion.identity, 0.5f, 0.35f, 0.35f, 0.35f, 0.35f);
            return mb.Build("HomeSlatWall");
        }

        private static Mesh BuildHomeTvMesh()
        {
            var mb = new MeshBuilder();
            // Thin TV slab hung slightly proud of the slats; the docked video sits just in front.
            mb.AddBox(new Vector3(0f, HtScreenCenter.y, 3.615f), new Vector3(2.84f, 1.64f, 0.030f), Quaternion.identity, 0.5f, 1f, 0.9f, 0.95f, 1f);
            // Media console legs (black steel)
            for (int s = -1; s <= 1; s += 2)
            {
                mb.AddBox(new Vector3(s * 1.05f, 0.04f, 3.30f), new Vector3(0.025f, 0.08f, 0.025f), Quaternion.identity, 0.5f, 1f, 0.6f, 0.9f, 0.5f);
                mb.AddBox(new Vector3(s * 1.05f, 0.04f, 3.54f), new Vector3(0.025f, 0.08f, 0.025f), Quaternion.identity, 0.5f, 1f, 0.6f, 0.9f, 0.5f);
            }
            return mb.Build("HomeTvPanel");
        }

        private static Mesh BuildHomeFurnitureMesh()
        {
            var mb = new MeshBuilder();
            // Floating media console
            mb.AddBox(new Vector3(0f, 0.27f, 3.42f), new Vector3(2.30f, 0.38f, 0.42f), Quaternion.identity, 0.6f, 1f, 0.55f, 0.86f, 0.6f);
            // Coffee table
            mb.AddBox(new Vector3(0f, 0.37f, 1.45f), new Vector3(1.10f, 0.05f, 0.56f), Quaternion.identity, 0.7f, 1f, 0.6f, 0.9f, 0.7f);
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                    mb.AddBox(new Vector3(sx * 0.48f, 0.175f, 1.45f + sz * 0.22f), new Vector3(0.04f, 0.35f, 0.04f), Quaternion.identity, 0.5f, 0.9f, 0.55f, 0.85f, 0.5f);
            // Bookshelf on the right wall
            const float shX = HtHalfW - 0.16f, shZ0 = 0.70f, shZ1 = 2.70f, shH = 2.10f;
            mb.AddBox(new Vector3(shX, shH * 0.5f, shZ0), new Vector3(0.30f, shH, 0.03f), Quaternion.identity, 0.6f, 1f, 0.55f, 0.85f, 0.6f);
            mb.AddBox(new Vector3(shX, shH * 0.5f, shZ1), new Vector3(0.30f, shH, 0.03f), Quaternion.identity, 0.6f, 1f, 0.55f, 0.85f, 0.6f);
            mb.AddBox(new Vector3(shX, shH, (shZ0 + shZ1) * 0.5f), new Vector3(0.30f, 0.03f, shZ1 - shZ0), Quaternion.identity, 0.6f, 1f, 0.6f, 0.85f, 0.6f);
            for (int k = 0; k < 5; k++)
            {
                float y = 0.06f + k * 0.48f;
                mb.AddBox(new Vector3(shX, y, (shZ0 + shZ1) * 0.5f), new Vector3(0.30f, 0.025f, shZ1 - shZ0), Quaternion.identity, 0.6f, 1f, 0.6f, 0.85f, 0.6f);
            }
            return mb.Build("HomeFurniture");
        }

        private static Mesh BuildHomeSpeakersMesh()
        {
            var mb = new MeshBuilder();
            for (int s = -1; s <= 1; s += 2)
                mb.AddBox(new Vector3(s * 1.80f, 0.50f, 3.40f), new Vector3(0.24f, 1.00f, 0.28f), Quaternion.identity, 0.6f, 1f, 0.5f, 0.85f, 0.5f);
            return mb.Build("HomeSpeakers");
        }

        private static Mesh BuildHomeRugMesh()
        {
            var mb = new MeshBuilder();
            mb.AddBox(new Vector3(0f, 0.006f, 1.40f), new Vector3(3.0f, 0.012f, 2.1f), Quaternion.identity, 0.4f, 1f, 0.9f, 0.9f, 1f);
            return mb.Build("HomeRug");
        }

        // Books on shelves 1-3, split across three cover colours by a deterministic hash.
        private static Mesh BuildHomeBooksMesh(int colourSet)
        {
            var mb = new MeshBuilder();
            const float shX = HtHalfW - 0.16f, shZ0 = 0.74f, shZ1 = 2.66f;
            for (int k = 1; k <= 3; k++)
            {
                float baseY = 0.06f + k * 0.48f + 0.0125f;
                float z = shZ0 + 0.02f;
                int b = 0;
                while (z < shZ1 - 0.06f)
                {
                    float h01 = Mathf.Abs(Mathf.Sin((k * 37 + b * 13) * 12.9898f) * 43758.5453f) % 1f;
                    float t = 0.025f + 0.030f * h01;
                    float hgt = 0.22f + 0.14f * ((h01 * 7.31f) % 1f);
                    bool gapHere = ((k + b) % 11) == 6;
                    if (!gapHere && (k * 7 + b) % 3 == colourSet)
                        mb.AddBox(new Vector3(shX + 0.02f, baseY + hgt * 0.5f, z + t * 0.5f), new Vector3(0.20f, hgt, t), Quaternion.identity, 0.5f, 1f, 0.6f, 0.85f, 0.7f);
                    z += t + (gapHere ? 0.22f : 0.003f);
                    b++;
                }
            }
            return mb.Build("HomeBooks" + colourSet);
        }
    }
}
