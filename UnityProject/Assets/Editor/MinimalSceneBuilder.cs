using System.IO;
using PhotonVR.Core;
using PhotonVR.Playback;
using PhotonVR.Rendering;
using PhotonVR.UI;
using PhotonVR.XR;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;

namespace PhotonVR.Editor
{
    public static partial class MinimalSceneBuilder
    {
        public const string MinimalScenePath = "Assets/Scenes/MinimalPlayer.unity";
        private const string MaterialsDir = "Assets/Materials";

        private static readonly Color SmokedGlassBase = new Color(0.141f, 0.169f, 0.204f, 0.80f); // #242B34
        private static readonly Color TextPrimary = new Color(0.953f, 0.965f, 0.980f, 1.0f);      // #F3F6FA
        private static readonly Color TextMuted = new Color(0.80f, 0.85f, 0.91f, 0.90f);
        private static readonly Color CoralAccent = new Color(1.0f, 0.506f, 0.439f, 1.0f);        // #FF8170

        [MenuItem("Tools/PhotonVR/1. Create or Update Minimal Player Scene")]
        public static void BuildMinimalSceneMenu()
        {
            BuildMinimalScene();
            Debug.Log("[MinimalSceneBuilder] Scene generated at " + MinimalScenePath);
        }

        public static void BuildMinimalSceneCLI()
        {
            BuildMinimalScene();
            AssetDatabase.SaveAssets();
        }

        public static Scene BuildMinimalScene()
        {
            XRProjectConfigurator.EnsureUrpPipelineConfigured();
            EnsureFolder("Assets/Scenes");
            EnsureFolder(MaterialsDir);

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // 1. World-locked 6DoF XROrigin + XRHeadPoseTracker + AR Foundation Passthrough
            var rigObj = new GameObject("XROrigin");
            var xrOrigin = rigObj.AddComponent<XROrigin>();
            rigObj.AddComponent<ARSession>();

            var camOffset = new GameObject("Camera Offset");
            camOffset.transform.SetParent(rigObj.transform, false);
            camOffset.transform.localPosition = Vector3.zero;

            var camObj = new GameObject("Main Camera");
            camObj.tag = "MainCamera";
            camObj.transform.SetParent(camOffset.transform, false);
            camObj.transform.localPosition = Vector3.zero;

            var cam = camObj.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            cam.nearClipPlane = 0.08f;
            cam.farClipPlane = 120f;
            cam.allowHDR = false;

            var urpData = camObj.AddComponent<UniversalAdditionalCameraData>();
            urpData.renderPostProcessing = false;
            camObj.AddComponent<AudioListener>();
            camObj.AddComponent<ARCameraManager>();
            var arBg = camObj.AddComponent<ARCameraBackground>();
            arBg.useCustomMaterial = false;

            camObj.AddComponent<XRHeadPoseTracker>();

            var poseDriver = camObj.AddComponent<TrackedPoseDriver>();
            poseDriver.trackingType = TrackedPoseDriver.TrackingType.RotationAndPosition;
            poseDriver.updateType = TrackedPoseDriver.UpdateType.UpdateAndBeforeRender;
            var posAction = new InputAction("HMDPosition", InputActionType.Value, "<XRHMD>/centerEyePosition", expectedControlType: "Vector3");
            var rotAction = new InputAction("HMDRotation", InputActionType.Value, "<XRHMD>/centerEyeRotation", expectedControlType: "Quaternion");
            poseDriver.positionInput = new InputActionProperty(posAction);
            poseDriver.rotationInput = new InputActionProperty(rotAction);

            xrOrigin.CameraFloorOffsetObject = camOffset;
            xrOrigin.Camera = cam;
            xrOrigin.RequestedTrackingOriginMode = XROrigin.TrackingOriginMode.Floor;

            // 2. Round 5 V1 True Local Frosted Glass + SDF Vector Icons (Layer 5 UI, exact _AspectRatio, zero GrabPass)
            Material screenMat = CreateOrLoadMaterial("Mat_SpatialVideoScreen.mat", "PhotonVR/SpatialVideoScreen");
            screenMat.SetFloat("_CornerRadius", 0.042f);
            screenMat.SetFloat("_EdgeSoftness", 0.0018f);
            screenMat.SetFloat("_FeatherWidth", 0.042f); // R16 Photon feather (picture-height units)
            EditorUtility.SetDirty(screenMat);

            Material glowMat = CreateOrLoadMaterial("Mat_AmbientEdgeGlow.mat", "PhotonVR/AmbientEdgeGlow");
            glowMat.SetFloat("_CornerRadius", 0.042f);
            glowMat.SetFloat("_FeatherWidth", 0.016f);
            glowMat.SetFloat("_MarginNorm", 0.24f);
            glowMat.SetFloat("_TransitionVisibility", 1f);
            EditorUtility.SetDirty(glowMat);

            Material glassHighlightMat = CreateGlassPanelMaterial("Mat_SpatialGlass.mat", 2.4f, 0.46f, new Color(1f, 1f, 1f, 0.14f), 0.006f, useBackdrop: false, renderQueue: 3105);

            Material vectorIconMat = CreateOrLoadMaterial("Mat_SpatialVectorIcon.mat", "PhotonVR/SpatialVectorIcon");
            vectorIconMat.renderQueue = 3130;
            EditorUtility.SetDirty(vectorIconMat);

            // Exact panel aspect ratios matching actual quad sizes (fixes old corner deformation!)
            Material topBarGlassMat = CreateGlassPanelMaterial("Mat_TopPillPlate.mat", 1.14f / 0.104f, 0.48f, new Color(0.042f, 0.052f, 0.068f, 0.62f), 0.009f, useBackdrop: true, renderQueue: 3100);
            Material dockGlassMat = CreateGlassPanelMaterial("Mat_DockGlassPlate.mat", 1.22f / .15f, .235f, new Color(.052f, .054f, .061f, .71f), .003f, useBackdrop: true, renderQueue: 3100);
            dockGlassMat.SetFloat("_TopDarken", 0.16f);
            var rim = new Color(0.84f, 0.93f, 1f, 0.29f);
            foreach (var plate in new[] { topBarGlassMat, dockGlassMat }) plate.SetColor("_RimColor", rim);
            EditorUtility.SetDirty(dockGlassMat);

            Material moreGlassMat = CreateGlassPanelMaterial("Mat_MorePopoverGlass.mat", 0.92f / 0.214f, 0.18f, new Color(0.082f, 0.108f, 0.145f, 0.48f), 0.010f, useBackdrop: true, renderQueue: 3112);
            moreGlassMat.SetFloat("_UseModalBlur", 1.0f);
            EditorUtility.SetDirty(moreGlassMat);
            Material moreBtnMat = CreateGlassPanelMaterial("Mat_MorePopoverBtn.mat", 0.24f / 0.076f, 0.44f, new Color(1f, 1f, 1f, 0.08f), 0.0f, useBackdrop: false, renderQueue: 3116);

            Material moreTextMat = CreateOrLoadUiTextMaterial("Mat_MorePopoverText.mat", 3135);
            Material modalTextMat = CreateOrLoadUiTextMaterial("Mat_ModalText.mat", 3162);

            Material sideDrawerGlassMat = CreateGlassPanelMaterial("Mat_SideDrawerGlass.mat", 0.78f / 1.12f, 0.14f, new Color(0.09f, 0.12f, 0.16f, 0.56f), 0.010f, useBackdrop: true, renderQueue: 3145);
            Material tooltipGlassMat = CreateGlassPanelMaterial("Mat_TooltipGlass.mat", 0.14f / 0.056f, 0.46f, new Color(0.08f, 0.10f, 0.14f, 0.52f), 0.008f, useBackdrop: true, renderQueue: 3114);
            Material errorBannerMat = CreateGlassPanelMaterial("Mat_ErrorBannerGlass.mat", 0.96f / 0.068f, 0.44f, new Color(0.32f, 0.14f, 0.14f, 0.62f), 0.009f, useBackdrop: true, renderQueue: 3114);
            Material toastBannerMat = CreateGlassPanelMaterial("Mat_ToastBannerGlass.mat", 0.62f / 0.064f, 0.46f, new Color(0.09f, 0.12f, 0.16f, 0.56f), 0.009f, useBackdrop: true, renderQueue: 3114);
            Material seekTrackMat = CreateGlassPanelMaterial("Mat_SeekTrack.mat", 1.34f / .005f, .48f, new Color(.566f, .566f, .566f, 0f), 0.0f, useBackdrop: false, renderQueue: 3120);
            Material seekFillMat = CreateGlassPanelMaterial("Mat_SeekFill.mat", 1.34f / .005f, .48f, new Color(1,1,1,.149f), 0.0f, useBackdrop: false, renderQueue: 3122);
            Material seekThumbMat = CreateGlassPanelMaterial("Mat_SeekThumb.mat", 1.0f, 0.49f, new Color(1,1,1,.2f), 0.0f, useBackdrop: false, renderQueue: 3124);
            Material grabPillMat = PlayerArt("Grab",13f/255,3122);
            Material dividerMat = CreateOrLoadMaterial("Mat_HairlineDivider.mat", "Universal Render Pipeline/Unlit");
            dividerMat.color = new Color(1f, 1f, 1f, 0.22f);
            dividerMat.renderQueue = 3128;
            EditorUtility.SetDirty(dividerMat);
            Material floorMat = CreateOrLoadMaterial("Mat_TheaterFloor.mat", "PhotonVR/TheaterFloorReflection");
            Shader blurShader = Shader.Find("PhotonVR/AmbientKawaseBlur");

            // 3. World-Locked Borderless Spatial Cinema Screen + Transition Snapshot Layer + Hollow Matched-Curvature Ambilight Ring
            var screenRoot = new GameObject("SpatialScreenRoot");
            screenRoot.transform.position = new Vector3(0f, 1.35f, SpatialWindowLayoutMemory.DefaultDistanceMeters);

            screenMat.renderQueue = 3005;
            var videoQuad = new GameObject("VideoScreenQuad");
            videoQuad.transform.SetParent(screenRoot.transform, false);
            videoQuad.AddComponent<MeshFilter>();
            videoQuad.AddComponent<MeshRenderer>().sharedMaterial = screenMat;
            var screenCollider = videoQuad.AddComponent<BoxCollider>();
            screenCollider.size = new Vector3(1f, 1f, 0.03f);
            var screenCurve = videoQuad.AddComponent<SpatialCurvedMeshGenerator>();
            screenCurve.EnsureMesh();

            // Stage D: Outgoing GPU snapshot layer rendered cleanly behind incoming video (zero stretch, zero flash)
            Material snapshotMat = CreateOrLoadMaterial("Mat_VideoTransitionSnapshot.mat", "PhotonVR/SpatialVideoScreen");
            snapshotMat.renderQueue = 3004;
            var snapshotQuad = new GameObject("TransitionSnapshotQuad");
            snapshotQuad.transform.SetParent(screenRoot.transform, false);
            snapshotQuad.transform.localPosition = new Vector3(0f, 0f, 0.002f);
            snapshotQuad.AddComponent<MeshFilter>();
            snapshotQuad.AddComponent<MeshRenderer>().sharedMaterial = snapshotMat;
            var snapshotCurve = snapshotQuad.AddComponent<SpatialCurvedMeshGenerator>();
            snapshotCurve.EnsureMesh();
            snapshotQuad.SetActive(false);

            // Stage D + Douyin Immediate Card Swipe: Dark rounded glass placeholder card matching live video geometry/curvature
            // R17: soft feathered placeholder with an inline spinner (no glass slab, no text pill).
            Material loadingCardMat = CreateOrLoadMaterial("Mat_VideoLoadingPlaceholder.mat", "PhotonVR/SpatialLoadingCard");
            loadingCardMat.renderQueue = 3003;
            loadingCardMat.SetColor("_TintColor", new Color(0.060f, 0.066f, 0.078f, 0.92f));
            loadingCardMat.SetFloat("_AspectRatio", 9f / 16f);
            loadingCardMat.SetFloat("_CornerRadius", 0.042f);
            loadingCardMat.SetFloat("_FeatherWidth", 0.042f);
            EditorUtility.SetDirty(loadingCardMat);
            var loadingCardQuad = new GameObject("LoadingPlaceholderCard");
            loadingCardQuad.transform.SetParent(screenRoot.transform, false);
            loadingCardQuad.transform.localPosition = new Vector3(0f, 0f, 0.0015f);
            loadingCardQuad.AddComponent<MeshFilter>();
            loadingCardQuad.AddComponent<MeshRenderer>().sharedMaterial = loadingCardMat;
            var loadingCardCurve = loadingCardQuad.AddComponent<SpatialCurvedMeshGenerator>();
            loadingCardCurve.EnsureMesh();
            loadingCardQuad.SetActive(false);

            // Stage D: Low-interference subtle loading indicator gliding cleanly on the incoming card
            var subtleLoadingRoot = new GameObject("SubtleLoadingPill");
            subtleLoadingRoot.transform.SetParent(screenRoot.transform, false);
            subtleLoadingRoot.transform.localPosition = new Vector3(0f, 0f, -0.022f);
            Material loaderPillMat = CreateGlassPanelMaterial("Mat_SubtleLoaderPill.mat", 0.28f / 0.064f, 0.48f, new Color(0.08f, 0.10f, 0.13f, 0.78f), 0.008f, useBackdrop: false);
            loaderPillMat.SetFloat("_FollowHud", 0f);
            loaderPillMat.renderQueue = 3035;
            var loaderBg = CreateCleanQuad("LoaderPillBg", subtleLoadingRoot.transform, Vector3.zero, new Vector3(0.28f, 0.064f, 1f), loaderPillMat);
            Object.DestroyImmediate(loaderBg.GetComponent<Collider>());
            CreateWorldUiText(
                subtleLoadingRoot.transform, "LoaderTextCanvas", new Vector3(0f, 0f, -0.006f),
                new Vector2(260f, 52f), "加载中…", 28, TextAnchor.MiddleCenter, FontStyle.Normal, TextPrimary);
            subtleLoadingRoot.SetActive(false);

            var glowQuad = new GameObject("AmbientEdgeGlowQuad");
            glowQuad.transform.SetParent(screenRoot.transform, false);
            glowQuad.transform.localPosition = Vector3.zero;
            glowQuad.AddComponent<MeshFilter>();
            var glowRenderer = glowQuad.AddComponent<MeshRenderer>();
            glowRenderer.sharedMaterial = glowMat;
            var glowCurve = glowQuad.AddComponent<SpatialCurvedMeshGenerator>();
            glowCurve.SetHollowGlowRingMode(true);

            // 4. P2 + Round 4 Q3/Q4 Top Group: ONE Rounded Smoked-Glass Capsule with Sliding Indicator Pill & Crisp 2x Oversampled CJK
            var topBar = new GameObject("TopGlassChannelBar");

            var topPlate = CreateCleanQuad("TopGlassPlate", topBar.transform, new Vector3(0f, 0f, 0.008f), new Vector3(1.14f, 0.104f, 1f), topBarGlassMat);
            Object.DestroyImmediate(topPlate.GetComponent<Collider>());
            var topPlateCol = topPlate.AddComponent<BoxCollider>();
            topPlateCol.size = new Vector3(1f, 1f, 0.025f);
            topPlate.AddComponent<SpatialHudPlate>();

            Color tabNormal = new Color(1f, 1f, 1f, 0f);
            Color tabHover = new Color(.76f, .92f, 1f, .16f);
            Color tabActive = new Color(1f, 1f, 1f, 0.20f);

            // Q3: Single collisionless sliding selection capsule behind stationary Recommend / Following / Live / Local text
            const float topTabW = 0.172f;
            var tabIndicatorQuad = CreateCleanQuad("TabSelectionPill", topBar.transform, new Vector3(-0.465f, 0f, 0.003f), new Vector3(topTabW, 0.078f, 1f), glassHighlightMat);
            Object.DestroyImmediate(tabIndicatorQuad.GetComponent<Collider>());
            var tabIndicator = topBar.AddComponent<SpatialTabIndicator>();

            var btnRecommend = CreateGroupedTabButton(topBar.transform, "Btn_Recommend", "推荐", new Vector3(-0.465f, 0f, 0f), new Vector2(topTabW, 0.078f), new Vector2(0.178f, 0.098f), glassHighlightMat, tabNormal, tabHover, tabActive, fontSize: 32, fontStyle: FontStyle.Bold);
            var btnFollowing = CreateGroupedTabButton(topBar.transform, "Btn_Following", "关注", new Vector3(-0.283f, 0f, 0f), new Vector2(topTabW, 0.078f), new Vector2(0.178f, 0.098f), glassHighlightMat, tabNormal, tabHover, tabActive, fontSize: 32, fontStyle: FontStyle.Bold);
            var btnLive = CreateGroupedTabButton(topBar.transform, "Btn_Live", "直播", new Vector3(-0.101f, 0f, 0f), new Vector2(topTabW, 0.078f), new Vector2(0.178f, 0.098f), glassHighlightMat, tabNormal, tabHover, tabActive, fontSize: 32, fontStyle: FontStyle.Bold);
            var btnLocal = CreateGroupedTabButton(topBar.transform, "Btn_Local", "本地", new Vector3(0.081f, 0f, 0f), new Vector2(topTabW, 0.078f), new Vector2(0.178f, 0.098f), glassHighlightMat, tabNormal, tabHover, tabActive, fontSize: 32, fontStyle: FontStyle.Bold);
            tabIndicator.Configure(
                tabIndicatorQuad.transform,
                tabIndicatorQuad.GetComponent<MeshRenderer>(),
                new[] { btnRecommend, btnFollowing, btnLive, btnLocal },
                new[] { topTabW, topTabW, topTabW, topTabW },
                0.078f);

            var topDivider = CreateCleanQuad("TopDivider", topBar.transform, new Vector3(0.192f, 0f, -0.002f), new Vector3(0.0025f, 0.048f, 1f), dividerMat);
            Object.DestroyImmediate(topDivider.GetComponent<Collider>());

            var btnLogin = CreateGroupedTabButton(topBar.transform, "Btn_Login", "登录", new Vector3(0.315f, 0f, 0f), new Vector2(topTabW, 0.078f), new Vector2(0.178f, 0.098f), glassHighlightMat, tabNormal, tabHover, new Color(0.115f, 0.138f, 0.172f, 0.84f), fontSize: 32, fontStyle: FontStyle.Bold);

            var dismiss = CreateGroupedTabButton(topBar.transform, "Btn_Dismiss", "×", new Vector3(0.478f, 0f, 0f),
                new Vector2(0.078f, 0.078f), new Vector2(0.096f, 0.098f), glassHighlightMat,
                new Color(1f, 1f, 1f, 0.08f), new Color(1f, 1f, 1f, 0.24f), new Color(1f, 1f, 1f, 0.28f),
                fontSize: 34, fontStyle: FontStyle.Bold);
            dismiss.ConfigureTabBehavior(stationaryText: true, useExternalActivePill: false);

            var chrome = BuildPlayerBars(screenRoot.transform, glassHighlightMat, tooltipGlassMat);
            var liveHud = BuildLiveHudControls(chrome.Header.transform);
            var bottomDock = Child("PositionControllerBar", screenRoot.transform);
            var bottomDockChrome = Child("PlayerOverlays", screenRoot.transform, 0f, 0f, -.085f);
            var dockPlaybackContent = Child("Channels", bottomDockChrome.transform);
            topBar.transform.SetParent(dockPlaybackContent.transform, false);
            topBar.transform.localPosition = new Vector3(0f, .062f, -.025f);
            Text statusText = chrome.Title;

            // Separate error banner pill above unified dock (hidden unless an error occurs)
            var errorBannerRoot = new GameObject("ErrorBannerRoot");
            errorBannerRoot.transform.SetParent(bottomDockChrome.transform, false);
            errorBannerRoot.transform.localPosition = new Vector3(0f, 0.244f, -0.012f);
            var errBg = CreateCleanQuad("ErrorBannerBg", errorBannerRoot.transform, Vector3.zero, new Vector3(0.96f, 0.068f, 1f), errorBannerMat);
            Object.DestroyImmediate(errBg.GetComponent<Collider>());
            Text errorLabel = CreateWorldUiText(
                errorBannerRoot.transform, "ErrorTextCanvas", new Vector3(0f, 0f, -0.008f),
                new Vector2(920f, 54f), "", 23, TextAnchor.MiddleCenter, FontStyle.Bold, TextPrimary);
            errorBannerRoot.SetActive(false);

            // R2 Light 2-second non-stacking Toast Pill
            var toastBannerRoot = new GameObject("ToastBannerRoot");
            toastBannerRoot.transform.SetParent(bottomDockChrome.transform, false);
            toastBannerRoot.transform.localPosition = new Vector3(0f, 0.248f, -0.018f);
            var toastBg = CreateCleanQuad("ToastBannerBg", toastBannerRoot.transform, Vector3.zero, new Vector3(0.62f, 0.064f, 1f), toastBannerMat);
            Object.DestroyImmediate(toastBg.GetComponent<Collider>());
            Text toastLabel = CreateWorldUiText(
                toastBannerRoot.transform, "ToastTextCanvas", new Vector3(0f, 0f, -0.008f),
                new Vector2(580f, 52f), "", 24, TextAnchor.MiddleCenter, FontStyle.Normal, TextPrimary);
            toastBannerRoot.SetActive(false);

            // Additional media controls appear only when Home is open.
            var dockBg = CreateCleanQuad("ChannelPlate", dockPlaybackContent.transform, new Vector3(0f, 0f, .008f), new Vector3(1.002f, .29f, 1f), dockGlassMat);
            Object.DestroyImmediate(dockBg.GetComponent<Collider>());
            var dockCol = dockBg.AddComponent<BoxCollider>();
            dockCol.size = new Vector3(1f, 1f, 0.03f);
            dockBg.AddComponent<SpatialHudPlate>();

            var curTimeText = CreateWorldUiText(chrome.Header.transform, "PlaybackTime", new Vector3(0f, -.118f, -.018f),
                new Vector2(400f, 48f), "00:00 / 00:00", 26, TextAnchor.MiddleCenter);
            var seekObj = CreateCleanQuad("SpatialSeekBar", chrome.Header.transform, new Vector3(0f, -.0519f, -.008f), new Vector3(1.34f, .005f, 1f), seekTrackMat);
            Object.DestroyImmediate(seekObj.GetComponent<Collider>());
            var seekBox = seekObj.AddComponent<BoxCollider>();
            seekBox.size = new Vector3(1f, 5.6f, .016f);

            var seekFill = CreateCleanQuad("SeekFill", seekObj.transform, new Vector3(-0.49f, 0f, -0.004f), new Vector3(0.02f, 1.0f, 1f), seekFillMat);
            Object.DestroyImmediate(seekFill.GetComponent<Collider>());

            var seekThumb = CreateCleanQuad("SeekThumb", seekObj.transform, new Vector3(-0.5f, 0f, -0.008f), new Vector3(.014f / 1.34f, .014f / .005f, 1f), seekThumbMat);
            Object.DestroyImmediate(seekThumb.GetComponent<Collider>());

            var seekBar = seekObj.AddComponent<SpatialSeekBar>();
            seekBar.Configure(seekFill.transform, curTimeText, null, seekThumb.transform);
            curTimeText.transform.parent.gameObject.SetActive(false);

            float rowY = -.064f;
            float rowZ = -0.008f;
            var transportPlate = new Color(.78f, .79f, .82f, .135f);
            var transportHover = new Color(1,1,1,.32f);
            var transportSize = new Vector2(.094f, .094f);
            var transportHit = new Vector2(.132f, .108f);

            var btnMute = CreateGroupedIconButton(
                dockPlaybackContent.transform, "Btn_Mute", 3, "声音", new Vector3(-0.395f, rowY, rowZ),
                transportSize, transportHit, .048f,
                glassHighlightMat, vectorIconMat, null, Vector3.zero,
                transportPlate, transportHover, new Color(1f, 0.506f, 0.439f, 0.14f), TextPrimary, CoralAccent, fillOnActive: true);

            var btnPrev = CreateGroupedIconButton(
                dockPlaybackContent.transform, "Btn_Prev", 4, "上一条", new Vector3(-.161f, rowY, rowZ),
                transportSize, transportHit, .049f,
                glassHighlightMat, vectorIconMat, null, Vector3.zero,
                transportPlate, transportHover, tabActive, TextPrimary, TextPrimary, fillOnActive: false);

            var btnNext = CreateGroupedIconButton(
                dockPlaybackContent.transform, "Btn_Next", 7, "下一条", new Vector3(.161f, rowY, rowZ),
                transportSize, transportHit, .049f,
                glassHighlightMat, vectorIconMat, null, Vector3.zero,
                transportPlate, transportHover, tabActive, TextPrimary, TextPrimary, fillOnActive: false);

            var channelPosition = CreateWorldUiText(dockPlaybackContent.transform, "ChannelPosition",
                new Vector3(0, rowY, -.017f), new Vector2(192,58), "", 28, TextAnchor.MiddleCenter, FontStyle.Normal, TextPrimary);
            tabIndicator.ConfigurePosition(channelPosition);
            dockPlaybackContent.SetActive(false);
            // Keep channel tabs + explicit close (×) button on TopGlassChannelBar; swipe replaces prev/next.
            btnMute.gameObject.SetActive(false);
            btnPrev.gameObject.SetActive(false);
            btnNext.gameObject.SetActive(false);
            channelPosition.transform.parent.gameObject.SetActive(false);
            dockBg.transform.localScale = new Vector3(1.22f, .15f, 1f);
            topBar.transform.localPosition = new Vector3(0f, 0f, -.025f);
            // Settings share the overlay plane with channels.
            var moreMenuRoot = new GameObject("MoreMenuGlassPanel");
            moreMenuRoot.transform.SetParent(bottomDockChrome.transform, false);
            moreMenuRoot.transform.localPosition = new Vector3(0f, 0f, -.004f);
            var settingsPlate = CreateCleanQuad("SettingsPlate", moreMenuRoot.transform, new Vector3(0,0,.008f), new Vector3(.36f,.34f,1),
                CreateGlassPanelMaterial("Mat_SettingsPlate.mat",.36f/.34f,.1f,new Color(.048f,.054f,.068f,.78f),0,true,3100));
            Object.DestroyImmediate(settingsPlate.GetComponent<Collider>());

            // Invisible dock-footprint collider guard so clicks between More buttons stay open while clicks outside Dock close cleanly!
            var moreGuard = new GameObject("MoreDockGuardCollider");
            moreGuard.transform.SetParent(moreMenuRoot.transform, false);
            moreGuard.transform.localPosition = new Vector3(0f, 0f, 0.004f);
            var moreGuardCol = moreGuard.AddComponent<BoxCollider>();
            moreGuardCol.size = new Vector3(.36f, .34f, .025f);
            var moreHudPlate = moreGuard.AddComponent<SpatialHudPlate>();
            moreHudPlate.IsMorePopover = true;

            // R15: Clean daily More menu (Immersive moved from TopBar; developer VisualDiag tucked into Advanced sub-panel).
            SpatialGlassButton Setting(string key, string text, int row)
            {
                return CreateGroupedTabButton(moreMenuRoot.transform, "Btn_" + key, text,
                    new Vector3(0,.12f-row*.08f,-.006f), new Vector2(.315f,.06f), new Vector2(.32f,.075f), moreBtnMat,
                    new Color(.62f,.62f,.62f,.102f), new Color(1,1,1,.28f), new Color(.62f,.89f,.94f,.30f), 28, FontStyle.Normal);
            }
            // R16: Photon-aligned daily More menu (场景 / 边缘 / 回正位置); low-frequency items live under 高级.
            var btnEnv = Setting("Scene", "场景", 0);
            var btnAmbilight = Setting("Ambilight", "流光:标准", 1);
            var btnRecenter = Setting("Recenter", "回正位置", 2);
            var btnAdvanced = CreateGroupedTabButton(moreMenuRoot.transform, "Btn_Advanced", "高级",
                new Vector3(-.081f, -.12f, -.006f), new Vector2(.152f, .06f), new Vector2(.156f, .075f), moreBtnMat,
                new Color(.62f,.62f,.62f,.102f), new Color(1,1,1,.28f), new Color(1,1,1,.22f), 26, FontStyle.Normal);
            var btnMoreBack = CreateGroupedTabButton(moreMenuRoot.transform, "Btn_MoreBack", "取消",
                new Vector3(.081f, -.12f, -.006f), new Vector2(.152f, .06f), new Vector2(.156f, .075f), moreBtnMat,
                new Color(.62f,.62f,.62f,.28f), new Color(1,1,1,.34f), new Color(1,1,1,.22f), 26, FontStyle.Normal);

            // R16+: Advanced popover holds display settings, immersive, curvature, danmaku, reset and (dev builds only) the diagnostic lab.
            var advancedMenuRoot = new GameObject("AdvancedMenuGlassPanel");
            advancedMenuRoot.transform.SetParent(bottomDockChrome.transform, false);
            advancedMenuRoot.transform.localPosition = new Vector3(0f, 0f, -.004f);
            var advPlate = CreateCleanQuad("AdvancedPlate", advancedMenuRoot.transform, new Vector3(0, 0, .008f), new Vector3(.36f, .64f, 1),
                CreateGlassPanelMaterial("Mat_AdvancedPlate.mat", .36f / .64f, .1f, new Color(.048f, .054f, .068f, .84f), 0, true, 3100));
            Object.DestroyImmediate(advPlate.GetComponent<Collider>());
            var advGuard = new GameObject("AdvancedGuardCollider");
            advGuard.transform.SetParent(advancedMenuRoot.transform, false);
            advGuard.transform.localPosition = new Vector3(0f, 0f, 0.004f);
            advGuard.AddComponent<BoxCollider>().size = new Vector3(.36f, .64f, .025f);
            advGuard.AddComponent<SpatialHudPlate>().IsMorePopover = true;
            SpatialGlassButton Advanced(string key, string text, float y)
            {
                return CreateGroupedTabButton(advancedMenuRoot.transform, "Btn_" + key, text,
                    new Vector3(0f, y, -.006f), new Vector2(.315f, .06f), new Vector2(.32f, .075f), moreBtnMat,
                    new Color(.62f,.62f,.62f,.102f), new Color(1,1,1,.28f), new Color(.62f,.89f,.94f,.30f), 28, FontStyle.Normal);
            }
            var btnDisplaySettings = Advanced("DisplaySettings", "显示", .26f);
            var btnImmersive = Advanced("Immersive", "沉浸观看", .18f);
            var btnCurved = Advanced("Curved", "曲面屏", .10f);
            var btnDanmakuSettings = Advanced("DanmakuSettings", "弹幕设置", .02f);
            var btnResetLayout = Advanced("ResetLayout", "恢复默认", -.06f);
            var btnVisualDiag = Advanced("VisualDiag", "清晰度诊断", -.14f);
            var btnAdvancedBack = CreateGroupedTabButton(advancedMenuRoot.transform, "Btn_AdvancedBack", "返回更多",
                new Vector3(0f, -.24f, -.006f), new Vector2(.315f, .062f), new Vector2(.32f, .075f), moreBtnMat,
                new Color(.62f, .62f, .62f, .28f), new Color(1, 1, 1, .34f), new Color(1, 1, 1, .22f), 26, FontStyle.Normal);
            advancedMenuRoot.SetActive(false);

            SpatialGlassButton btnScaleDown = null;
            SpatialGlassButton btnScaleUp = null;
            SpatialGlassButton btnReturnPanel = null;
            moreMenuRoot.SetActive(false);

            Material cornerBracketMat = PlayerArt("Corner",0,3126);
            var cornerHandles = new SpatialCornerHandle[4];
            var cornerTransforms = new Transform[4];
            WindowCornerKind[] cornerKinds =
            {
                WindowCornerKind.TopLeft,
                WindowCornerKind.TopRight,
                WindowCornerKind.BottomLeft,
                WindowCornerKind.BottomRight
            };
            for (int ci = 0; ci < 4; ci++)
            {
                WindowCornerKind kind = cornerKinds[ci];
                SpatialManipulationMath.GetCornerSigns(kind, out float sx, out float sy);
                var cObj = new GameObject("CornerHandle_" + kind);
                cObj.transform.SetParent(screenRoot.transform, false);
                var cCol = cObj.AddComponent<BoxCollider>();
                cCol.size = new Vector3(0.115f, 0.115f, 0.045f); // ~3.0 deg comfortable hit zone

                var arc = CreateCleanQuad("CornerArc", cObj.transform, new Vector3(-sx*.043f,-sy*.043f,0),
                    new Vector3(.095f,.095f,1), cornerBracketMat);
                arc.transform.localRotation = Quaternion.Euler(0,0,sy>0 ? (sx>0 ? 90 : 180) : (sx>0 ? 0 : -90));
                Object.DestroyImmediate(arc.GetComponent<Collider>());
                var handle = cObj.AddComponent<SpatialCornerHandle>();
                handle.Configure(kind, new[] { arc.GetComponent<MeshRenderer>() });
                cornerHandles[ci] = handle;
                cornerTransforms[ci] = cObj.transform;
            }

            // Bottom short visionOS grab/wake pill (EXPLICIT single BoxCollider, ZERO MeshCollider!)
            var grabObj = CreateCleanQuad("WindowGrabHandle", bottomDock.transform, new Vector3(0f, 0f, -.008f), new Vector3(.2176f, .016f, 1f), grabPillMat);
            Object.DestroyImmediate(grabObj.GetComponent<Collider>());
            var grabBox = grabObj.AddComponent<BoxCollider>();
            grabBox.size = new Vector3(1.25f, 5.6f, 0.06f); // ~350mm x 84mm easy grab target!
            var grabBar = grabObj.AddComponent<SpatialWindowGrabBar>();
            grabBar.Configure(screenRoot.transform, grabObj.GetComponent<MeshRenderer>());

            // 7. R3 + Round 5 True Frosted Modal Comment Drawer (Layer 5 UI, queue 3145+!)
            var commentModalRoot = new GameObject("CommentModalRoot");
            commentModalRoot.transform.position = new Vector3(0.32f, 1.35f, 1.50f);

            Material commentCardMat = CreateModalGlassMaterial(
                "Mat_CommentModalCard.mat", 0.52f / 0.74f, 0.075f, new Color(0.212f, 0.208f, 0.208f, 0.90f), 0f, 3145, useBackdrop: true);
            // R20: Photon's comment panel is a plain dark-grey rounded plate (quad_panel #363535) with no rim.
            commentCardMat.SetColor("_RimColor", new Color(0f, 0f, 0f, 0f));
            EditorUtility.SetDirty(commentCardMat);
            Material commentBtnMat = CreateModalGlassMaterial(
                "Mat_CommentCloseBtn.mat", 1.0f, 0.49f, new Color(0.62f, 0.62f, 0.62f, 0.10f), 0.006f, 3152, useBackdrop: false);

            var commentBg = CreateCleanQuad("CommentModalBackdrop", commentModalRoot.transform, Vector3.zero, new Vector3(0.52f, 0.74f, 1f), commentCardMat);
            Object.DestroyImmediate(commentBg.GetComponent<Collider>());
            var commentCol = commentBg.AddComponent<BoxCollider>();
            commentCol.size = new Vector3(1f, 1f, 0.04f);

            Text cHead = CreateWorldUiText(
                commentModalRoot.transform, "CommentHeaderCanvas", new Vector3(0f, 0.312f, -0.012f),
                new Vector2(320f, 56f), "评论", 30, TextAnchor.MiddleCenter, FontStyle.Bold, TextPrimary);

            var btnCommentClose = CreateModalGlassButton(
                commentModalRoot.transform, "Btn_CommentClose", "×", new Vector3(0.205f, 0.312f, -0.010f), new Vector2(0.064f, 0.064f),
                commentBtnMat, new Color(0.62f, 0.62f, 0.62f, 0.10f), new Color(0.59f, 0.59f, 0.59f, 0.36f), 3152, 32);

            Text cBody = CreateWorldUiText(
                commentModalRoot.transform, "CommentBodyCanvas", new Vector3(0f, 0.008f, -0.012f),
                new Vector2(460f, 520f), "暂无评论", 23, TextAnchor.UpperLeft, FontStyle.Normal, TextPrimary);
            cBody.supportRichText = false;
            cBody.transform.parent.gameObject.AddComponent<RectMask2D>().softness = new Vector2Int(0, 6);

            var btnCommentAction = CreateModalGlassButton(
                commentModalRoot.transform, "Btn_CommentAction", "加载更多评论", new Vector3(0f, -0.284f, -0.010f), new Vector2(0.240f, 0.048f),
                commentBtnMat, new Color(0.62f, 0.62f, 0.62f, 0.12f), new Color(0.59f, 0.59f, 0.59f, 0.36f), 3152, 22, cornerRadius: 0.44f);
            btnCommentAction.gameObject.SetActive(false);

            Text cFooter = CreateWorldUiText(
                commentModalRoot.transform, "CommentFooterCanvas", new Vector3(0f, -0.334f, -0.012f),
                new Vector2(460f, 40f), "摇杆滚动  ·  拖底部横条移动", 19, TextAnchor.MiddleCenter, FontStyle.Normal, TextMuted);

            // R19: grab pill under the card, same as the video's, so the user can park comments anywhere.
            var commentGrab = CreateCleanQuad("CommentGrabHandle", commentModalRoot.transform, new Vector3(0f, -0.398f, -0.010f), new Vector3(0.12f, 0.012f, 1f), grabPillMat);
            Object.DestroyImmediate(commentGrab.GetComponent<Collider>());
            commentGrab.AddComponent<BoxCollider>().size = new Vector3(1.5f, 5.0f, 0.06f);
            commentGrab.AddComponent<SpatialWindowGrabBar>().Configure(commentModalRoot.transform, commentGrab.GetComponent<MeshRenderer>());

            commentModalRoot.SetActive(false);

            // 8. Round 3 Stage B + Round 5 True Frosted Login Modal (Layer 5 UI, queue 3145+!)
            var loginModalRoot = new GameObject("LoginModalRoot");
            loginModalRoot.transform.position = new Vector3(0f, 1.35f, 1.30f);

            Material modalCardMat = CreateModalGlassMaterial(
                "Mat_LoginModalCard.mat", 0.68f / 0.78f, 0.11f, new Color(0.072f, 0.095f, 0.128f, 0.60f), 0.010f, 3145, useBackdrop: true);
            Material modalAddrMat = CreateModalGlassMaterial(
                "Mat_LoginModalAddrBox.mat", 0.58f / 0.082f, 0.34f, new Color(0.048f, 0.068f, 0.098f, 0.76f), 0.008f, 3150, useBackdrop: false);
            Material modalBtnBaseMat = CreateModalGlassMaterial(
                "Mat_LoginModalButtonBase.mat", 2.6f, 0.42f, new Color(0.20f, 0.24f, 0.30f, 0.46f), 0.010f, 3152, useBackdrop: false);

            var modalCardBg = CreateCleanQuad("LoginModalBackdrop", loginModalRoot.transform, Vector3.zero, new Vector3(0.68f, 0.78f, 1f), modalCardMat);
            Object.DestroyImmediate(modalCardBg.GetComponent<Collider>());
            var modalCardCol = modalCardBg.AddComponent<BoxCollider>();
            modalCardCol.size = new Vector3(1f, 1f, 0.04f);

            Text loginTitle = CreateWorldUiText(
                loginModalRoot.transform, "LoginTitleCanvas", new Vector3(-0.110f, 0.330f, -0.012f),
                new Vector2(360f, 62f), "手机号登录", 34, TextAnchor.MiddleLeft, FontStyle.Bold, TextPrimary);

            var btnLoginPeek = CreateModalGlassButton(
                loginModalRoot.transform, "Btn_LoginPeekMr", "透视看手机", new Vector3(0.148f, 0.330f, -0.010f), new Vector2(0.148f, 0.058f),
                modalBtnBaseMat, new Color(0.22f, 0.27f, 0.34f, 0.46f), new Color(0.32f, 0.40f, 0.52f, 0.74f), 3152, 21);

            var btnLoginClose = CreateModalGlassButton(
                loginModalRoot.transform, "Btn_LoginClose", "×", new Vector3(0.276f, 0.330f, -0.010f), new Vector2(0.062f, 0.062f),
                modalBtnBaseMat, new Color(0.24f, 0.28f, 0.34f, 0.44f), new Color(0.36f, 0.42f, 0.50f, 0.72f), 3152, 32);

            Text loginSub = CreateWorldUiText(
                loginModalRoot.transform, "LoginSubtitleCanvas", new Vector3(0f, 0.270f, -0.012f),
                new Vector2(580f, 44f), "一步一步输入，无需摘头显", 22, TextAnchor.MiddleLeft, FontStyle.Normal, TextMuted);

            var addrBox = CreateCleanQuad("LoginDisplayBox", loginModalRoot.transform, new Vector3(0f, 0.200f, -0.006f), new Vector3(0.58f, 0.082f, 1f), modalAddrMat);
            Object.DestroyImmediate(addrBox.GetComponent<Collider>());

            Text loginInputDisplay = CreateWorldUiText(
                loginModalRoot.transform, "LoginDisplayCanvas", new Vector3(0f, 0.200f, -0.014f),
                new Vector2(540f, 66f), "+86  请输入手机号", 30, TextAnchor.MiddleCenter, FontStyle.Bold, TextPrimary);

            Text loginDot = CreateWorldUiText(
                loginModalRoot.transform, "LoginStatusDotCanvas", new Vector3(-0.274f, 0.132f, -0.012f),
                new Vector2(32f, 40f), "●", 18, TextAnchor.MiddleCenter, FontStyle.Normal, TextPrimary);

            Text loginStatus = CreateWorldUiText(
                loginModalRoot.transform, "LoginStatusCanvas", new Vector3(0.022f, 0.132f, -0.012f),
                new Vector2(530f, 44f), "请输入 11 位大陆手机号", 22, TextAnchor.MiddleLeft, FontStyle.Normal, TextPrimary);

            Text loginCompanionInfo = CreateWorldUiText(
                loginModalRoot.transform, "LoginCompanionInfoCanvas", new Vector3(0f, -0.045f, -0.012f),
                new Vector2(560f, 220f), "", 22, TextAnchor.MiddleCenter, FontStyle.Normal, TextMuted);
            loginCompanionInfo.gameObject.SetActive(false);

            // Shared 3-column big numeric keypad (1..9, 清空 / 0 / 退格), neutral GameObject names KeySlot_00..11
            var keypadRoot = new GameObject("LoginKeypadRoot");
            keypadRoot.transform.SetParent(loginModalRoot.transform, false);
            string[] keyLabels = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "清空", "0", "退格" };
            var keyButtons = new SpatialGlassButton[12];
            Color keyNormal = new Color(0.205f, 0.245f, 0.302f, 0.92f);
            Color keyHover = new Color(0.30f, 0.36f, 0.44f, 0.98f);
            Color fnNormal = new Color(0.165f, 0.198f, 0.248f, 0.90f);
            for (int r = 0; r < 4; r++)
            {
                float ky = 0.066f - r * 0.078f;
                for (int c = 0; c < 3; c++)
                {
                    int idx = r * 3 + c;
                    float kx = (c - 1) * 0.192f;
                    bool isFunc = idx == 9 || idx == 11;
                    keyButtons[idx] = CreateModalGlassButton(
                        keypadRoot.transform,
                        string.Format("KeySlot_{0:00}", idx),
                        keyLabels[idx],
                        new Vector3(kx, ky, -0.010f),
                        new Vector2(0.174f, 0.066f),
                        modalBtnBaseMat,
                        isFunc ? fnNormal : keyNormal,
                        keyHover,
                        3152,
                        isFunc ? 24 : 32);
                }
            }

            // Single Primary CTA ("获取验证码" / "确认登录" / "退出登录" / "刷新连接")
            var btnLoginPrimary = CreateModalGlassButton(
                loginModalRoot.transform, "Btn_LoginPrimary", "获取验证码", new Vector3(0f, -0.256f, -0.010f), new Vector2(0.56f, 0.074f),
                modalBtnBaseMat, new Color(0.953f, 0.965f, 0.980f, 0.92f), new Color(1.0f, 1.0f, 1.0f, 1.0f), 3152, 28);

            // Secondary Row: Left ("其他方式" / "更换手机号" / "手机号登录") | Right ("取消" / "重新发送 (60s)")
            var btnLoginSecLeft = CreateModalGlassButton(
                loginModalRoot.transform, "Btn_LoginSecondaryLeft", "其他方式", new Vector3(-0.148f, -0.338f, -0.010f), new Vector2(0.264f, 0.058f),
                modalBtnBaseMat, new Color(0.18f, 0.22f, 0.28f, 0.48f), new Color(0.28f, 0.34f, 0.42f, 0.74f), 3152, 23);

            var btnLoginSecRight = CreateModalGlassButton(
                loginModalRoot.transform, "Btn_LoginSecondaryRight", "取消", new Vector3(0.148f, -0.338f, -0.010f), new Vector2(0.264f, 0.058f),
                modalBtnBaseMat, new Color(0.18f, 0.22f, 0.28f, 0.48f), new Color(0.28f, 0.34f, 0.42f, 0.74f), 3152, 23);

            Text loginFooter = CreateWorldUiText(
                loginModalRoot.transform, "LoginFooterCanvas", new Vector3(0f, -0.430f, -0.012f),
                new Vector2(620f, 42f), "按 X 关闭  ·  背景播放与操作已暂停", 20, TextAnchor.MiddleCenter, FontStyle.Normal, TextMuted);

            loginModalRoot.SetActive(false);

            // 9. 3D Floating Danmaku Overlay
            var danmakuObj = new GameObject("SpatialDanmakuLayer");
            danmakuObj.transform.SetParent(screenRoot.transform, false);
            var danmakuLayer = danmakuObj.AddComponent<SpatialDanmakuLayer>();

            // 10. Bespoke Quest 3 Spatial Viewing Environments (WarmLounge Default, DuskLake, MoonlitClouds) + Scene Picker Modal
            SpatialEnvironmentBuilder.BuiltEnvironments builtEnvs = SpatialEnvironmentBuilder.BuildAllEnvironments();

            var scenePickerRoot = new GameObject("ScenePickerModalRoot");
            scenePickerRoot.transform.position = new Vector3(0f, 1.35f, 1.45f);

            Material pickerCardMat = CreateModalGlassMaterial(
                "Mat_ScenePickerCard.mat", SpatialScenePickerModal.PickerWidthMeters / SpatialScenePickerModal.PickerHeightMeters, 0.082f, new Color(0.052f, 0.068f, 0.094f, 0.68f), 0.010f, 3145, useBackdrop: true);
            Material pickerTileMat = CreateModalGlassMaterial(
                "Mat_ScenePickerTile.mat", 0.364f / 0.316f, 0.10f, new Color(0.058f, 0.078f, 0.108f, 0.54f), 0.008f, 3152, useBackdrop: false);
            // Round 5: Pure thin luminous glass active rim (zero solid interior slab!)
            Material pickerRingMat = CreateModalGlassMaterial(
                "Mat_ScenePickerActiveRing.mat", 0.376f / 0.328f, 0.105f, new Color(0.96f, 0.98f, 1.0f, 0.0f), 0.009f, 3154, useBackdrop: false);
            pickerRingMat.SetColor("_RimColor", new Color(0.98f, 0.99f, 1.0f, 0.94f));
            EditorUtility.SetDirty(pickerRingMat);

            Material wideRingMat = CreateModalGlassMaterial("Mat_ScenePickerWideRing.mat", .573f/.328f, .105f, Color.clear, .009f, 3154, useBackdrop:false);
            wideRingMat.SetColor("_RimColor",new Color(.89f,.98f,1f,.93f));
            EditorUtility.SetDirty(wideRingMat);
            Material compactRingMat = CreateModalGlassMaterial("Mat_ScenePickerCompactRing.mat", .282f/.328f, .105f, Color.clear, .009f, 3154, useBackdrop:false);
            compactRingMat.SetColor("_RimColor", new Color(.96f, .98f, 1f, .94f));
            EditorUtility.SetDirty(compactRingMat);
            Material compactTileMat = CreateModalGlassMaterial(
                "Mat_ScenePickerTileCompact.mat", 0.27f / 0.316f, 0.10f, new Color(0.058f, 0.078f, 0.108f, 0.54f), 0.008f, 3152, useBackdrop: false);

            // Foreground-pass circular badge material (UniversalForward queue 3161 -> draws STRICTLY AFTER Thumb 3158 and BEFORE ✓ text 3162!)
            Texture2D checkBadgeTex = GetOrCreateCheckBadgeTexture();
            Material pickerBadgeMat = CreateOrLoadMaterial("Mat_ScenePickerCheckBadge.mat", "PhotonVR/SpatialVideoScreen");
            pickerBadgeMat.SetTexture("_MainTex", checkBadgeTex);
            pickerBadgeMat.SetFloat("_AspectRatio", 1.0f);
            pickerBadgeMat.SetFloat("_CornerRadius", 0.49f);
            pickerBadgeMat.SetFloat("_FeatherWidth", 0.0f);
            pickerBadgeMat.SetFloat("_FadeAlpha", 1.0f);
            pickerBadgeMat.renderQueue = 3161;
            EditorUtility.SetDirty(pickerBadgeMat);

            var pickerBg = CreateCleanQuad("ScenePickerBackdrop", scenePickerRoot.transform, Vector3.zero, new Vector3(SpatialScenePickerModal.PickerWidthMeters, SpatialScenePickerModal.PickerHeightMeters, 1f), pickerCardMat);
            Object.DestroyImmediate(pickerBg.GetComponent<Collider>());
            var pickerCol = pickerBg.AddComponent<BoxCollider>();
            pickerCol.size = new Vector3(1f, 1f, 0.04f);

            // R16: only 真实透视 + 火星 are listed by default; the picker shrinks to one row.
            bool legacyScenes = SpatialEnvironmentCatalog.ShowLegacyScenes;
            const float CompactCardW = .27f; // R17: four cards in one row
            float pickerTitleY = legacyScenes ? .348f : .21f;
            CreateWorldUiText(
                scenePickerRoot.transform, "ScenePickerTitleCanvas", new Vector3(-0.337f, pickerTitleY, -0.012f),
                new Vector2(460f, 52f), "观影环境", 32, TextAnchor.MiddleLeft, FontStyle.Bold, TextPrimary);
            CreateWorldUiText(
                scenePickerRoot.transform, "ScenePickerSubCanvas", new Vector3(0.215f, pickerTitleY, -0.012f),
                new Vector2(480f, 44f), "切换场景时继续播放", 20, TextAnchor.MiddleRight, FontStyle.Normal, TextMuted);

            var btnPickerClose = CreateModalGlassButton(
                scenePickerRoot.transform, "Btn_ScenePickerClose", "×", new Vector3(0.55f, pickerTitleY, -0.010f), new Vector2(0.060f, 0.060f),
                modalBtnBaseMat, new Color(0.24f, 0.28f, 0.34f, 0.42f), new Color(0.36f, 0.42f, 0.50f, 0.68f), 3152, 30);

            int sceneCount = SpatialEnvironmentCatalog.Count;
            var sceneCardButtons = new SpatialGlassButton[sceneCount];
            var sceneRings = new MeshRenderer[sceneCount];
            var sceneBadges = new GameObject[sceneCount];
            Shader thumbShader = Shader.Find("PhotonVR/SpatialVideoScreen");
            float visibleRowWidth = 0f;
            int visibleCards = 0;
            for (int vk = 0; vk < sceneCount; vk++)
            {
                if (!legacyScenes && SpatialEnvironmentCatalog.IsLegacyHidden(SpatialEnvironmentCatalog.GetSpecByIndex(vk).Id)) continue;
                visibleRowWidth += legacyScenes ? (vk >= 3 ? .561f : .364f) : CompactCardW;
                visibleCards++;
            }
            visibleRowWidth += Mathf.Max(0, visibleCards - 1) * .03f;
            float cardCursor = -visibleRowWidth * .5f;

            for (int si = 0; si < sceneCount; si++)
            {
                SpatialSceneSpec spec = SpatialEnvironmentCatalog.GetSpecByIndex(si);
                bool large = si >= 3;
                bool hiddenScene = !legacyScenes && SpatialEnvironmentCatalog.IsLegacyHidden(spec.Id);
                float cardWidth = legacyScenes ? (large ? .561f : .364f) : CompactCardW;
                float cx, cy;
                if (legacyScenes) { cx = large ? (si-3.5f)*.588f : (si-1)*.391f; cy = large ? -.22f : .122f; }
                else if (hiddenScene) { cx = 0f; cy = 0f; }
                else { cx = cardCursor + cardWidth * .5f; cardCursor += cardWidth + .03f; cy = -.03f; }

                var cardBtn = CreateModalGlassButton(
                    scenePickerRoot.transform, "Btn_Scene_" + spec.Id, "", new Vector3(cx, cy, -0.008f), new Vector2(cardWidth, .316f),
                    legacyScenes ? pickerTileMat : compactTileMat, new Color(0.058f, 0.078f, 0.108f, 0.54f), new Color(0.105f, 0.135f, 0.180f, 0.68f), 3152, 20, cornerRadius: 0.10f);
                sceneCardButtons[si] = cardBtn;

                // Thin luminous selection rim (no thick solid white box!)
                var ringObj = CreateCleanQuad("SceneRing_" + spec.Id, scenePickerRoot.transform, new Vector3(cx, cy, -0.010f), new Vector3(cardWidth+.012f, .328f, 1f), legacyScenes ? (large ? wideRingMat : pickerRingMat) : compactRingMat);
                Object.DestroyImmediate(ringObj.GetComponent<Collider>());
                sceneRings[si] = ringObj.GetComponent<MeshRenderer>();
                sceneRings[si].enabled = (si == 0);

                // Crisp top-right circular checkmark badge (✓) on active scene card
                var badgeRoot = new GameObject("SceneCheckBadge_" + spec.Id);
                badgeRoot.transform.SetParent(scenePickerRoot.transform, false);
                badgeRoot.transform.localPosition = new Vector3(cx + cardWidth*.5f-.046f, cy + .109f, -0.015f);
                var badgeDisc = CreateCleanQuad("CheckDisc", badgeRoot.transform, Vector3.zero, new Vector3(0.034f, 0.034f, 1f), pickerBadgeMat);
                Object.DestroyImmediate(badgeDisc.GetComponent<Collider>());
                CreateWorldUiText(
                    badgeRoot.transform, "CheckMark", new Vector3(0f, -0.001f, -0.004f),
                    new Vector2(44f, 44f), "✓", 22, TextAnchor.MiddleCenter, FontStyle.Bold, TextPrimary);
                badgeRoot.SetActive(si == 0);
                sceneBadges[si] = badgeRoot;

                // The two lower cards use wider camera crops.
                Material thumbMat = CreateOrLoadMaterial("Mat_SceneThumb_" + spec.Id + ".mat", "PhotonVR/SpatialVideoScreen");
                if (thumbShader != null) thumbMat.shader = thumbShader;
                thumbMat.SetTexture("_MainTex", builtEnvs.SceneThumbnails[si]);
                float thumbWidth = cardWidth - .0312f;
                thumbMat.SetFloat("_AspectRatio", thumbWidth / .208f);
                thumbMat.SetFloat("_CornerRadius", 0.10f);
                thumbMat.SetFloat("_FeatherWidth", 0.0f);
                thumbMat.SetFloat("_FadeAlpha", 1.0f);
                thumbMat.renderQueue = 3158;
                EditorUtility.SetDirty(thumbMat);

                var thumbQuad = CreateCleanQuad("Thumb_" + spec.Id, cardBtn.transform, new Vector3(0f, .04f, -0.006f), new Vector3(thumbWidth, .208f, 1f), thumbMat);
                Object.DestroyImmediate(thumbQuad.GetComponent<Collider>());

                CreateWorldUiText(
                    cardBtn.transform, "Label_" + spec.Id, new Vector3(0f, -.088f, -0.008f),
                    new Vector2(204f, 40f), spec.DisplayName, 24, TextAnchor.MiddleCenter, FontStyle.Bold, TextPrimary);
                CreateWorldUiText(
                    cardBtn.transform, "Sub_" + spec.Id, new Vector3(0f, -.125f, -0.008f),
                    new Vector2(204f, 34f), spec.Subtitle, 17, TextAnchor.MiddleCenter, FontStyle.Normal, TextMuted);
                if (hiddenScene)
                {
                    cardBtn.gameObject.SetActive(false);
                    ringObj.SetActive(false);
                    badgeRoot.SetActive(false);
                }
            }

            // Assign Modal text queue (3162) so all modal labels render cleanly AFTER Modal Frosted Glass (3145-3156)!
            ApplyModalTextMaterial(chrome.Header, moreTextMat);
            ApplyModalTextMaterial(chrome.Rail, moreTextMat);
            ApplyModalTextMaterial(commentModalRoot, modalTextMat);
            ApplyModalTextMaterial(loginModalRoot, modalTextMat);
            ApplyModalTextMaterial(scenePickerRoot, modalTextMat);

            // Round 5 V1: Move ALL HUD & Modal roots to Layer 5 ("UI") so PhotonFrostedGlassFeature captures Layer 0 cleanly!
            int hudLayer = PhotonFrostedGlassFeature.HudLayerIndex;
            // Both use the custom PhotonFrostedGlass pass, even while the HUD is asleep.
            // R17: the loading card renders with the video (default layer), not the glass HUD pass.
            SetLayerRecursive(subtleLoadingRoot, hudLayer);
            SetLayerRecursive(chrome.Header, hudLayer);
            SetLayerRecursive(chrome.Rail, hudLayer);
            var browser = BuildQueuePanel(bottomDockChrome.transform, moreBtnMat);
            var danmakuPanel = BuildDanmakuPanel(bottomDockChrome.transform, moreBtnMat);
            var displaySettingsPanel = BuildDisplaySettingsPanel(bottomDockChrome.transform, moreBtnMat);
            var visualDiagPanel = BuildVisualDiagnosticPanel(bottomDockChrome.transform);
            ApplyModalTextMaterial(bottomDockChrome, moreTextMat);
            ApplyModalTextMaterial(browser.gameObject, modalTextMat);
            ApplyModalTextMaterial(visualDiagPanel.gameObject, modalTextMat);
            SetLayerRecursive(bottomDockChrome, hudLayer);
            SetLayerRecursive(bottomDock, hudLayer);
            for (int ci = 0; ci < cornerHandles.Length; ci++)
            {
                if (cornerHandles[ci] != null) SetLayerRecursive(cornerHandles[ci].gameObject, hudLayer);
            }
            SetLayerRecursive(commentModalRoot, hudLayer);
            SetLayerRecursive(loginModalRoot, hudLayer);
            SetLayerRecursive(scenePickerRoot, hudLayer);

            scenePickerRoot.SetActive(false);

            // 11. Player Systems + Persistent Modal Controller + Dual-Hand XR Laser Interactor
            var sysObj = new GameObject("PlayerSystems");
            var backend = sysObj.AddComponent<UnityVideoPlayerBackend>();
            var ambient = sysObj.AddComponent<AmbientLightSampler>();
            ambient.Configure(blurShader, glowMat, glowRenderer);

            var qrCtrl = sysObj.AddComponent<QrLoginGlassController>();
            qrCtrl.ConfigureStageB(
                loginModalRoot, loginTitle, loginSub, loginInputDisplay,
                loginDot, loginStatus, loginCompanionInfo, loginFooter,
                keypadRoot, keyButtons,
                btnLoginClose, btnLoginPeek, btnLoginPrimary, btnLoginSecLeft, btnLoginSecRight);

            // R3: SpatialCommentDrawer lives on persistent PlayerSystems, controlling standalone CommentModalRoot
            var commentDrawer = sysObj.AddComponent<SpatialCommentDrawer>();
            commentDrawer.Configure(commentModalRoot, cHead, cBody, cFooter, btnCommentClose, btnCommentAction);

            var scenePickerModal = sysObj.AddComponent<SpatialScenePickerModal>();
            scenePickerModal.Configure(scenePickerRoot, btnPickerClose, sceneCardButtons, sceneRings, sceneBadges);

            var rayInteractor = sysObj.AddComponent<SpatialRayInteractor>();
            var hudVisibility = sysObj.AddComponent<SpatialHudVisibilityController>();
            hudVisibility.Configure(new[] { chrome.Header, chrome.Rail, bottomDockChrome, grabObj }, rayInteractor);

            var screenCtrl = screenRoot.AddComponent<SpatialScreenController>();
            var dome = new GameObject("MrPassthroughDimmerDome");
            dome.layer = 0;
            dome.AddComponent<MeshFilter>();
            var wash = dome.AddComponent<MeshRenderer>();
            wash.allowOcclusionWhenDynamic = false;
            wash.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            wash.receiveShadows = false;
            wash.sharedMaterial = CreateOrLoadMaterial("Mat_MrAmbientWash.mat", "PhotonVR/MrAmbientWashDome");
            wash.enabled = false;
            ambient.ConfigureWash(wash, screenCtrl, cam);

            var badge = CreateCleanQuad("CenterPlaybackToast", screenRoot.transform, new Vector3(0, 0, -.024f),
                Vector3.one * .16f, CreateOrLoadMaterial("Mat_CenterPlaybackToast.mat", "PhotonVR/CenterPlaybackToast"));
            Object.DestroyImmediate(badge.GetComponent<Collider>());
            badge.layer = hudLayer;
            var playbackToast = badge.AddComponent<SpatialCenterPlaybackToast>();
            badge.SetActive(false);
            screenCtrl.Configure(videoQuad.transform, glowQuad.transform, screenMat, glowMat, screenCurve, glowCurve);
            screenCtrl.ConfigureTransitionLayer(
                snapshotQuad.transform, snapshotMat, snapshotCurve, subtleLoadingRoot,
                loadingCardQuad.transform, loadingCardMat, loadingCardCurve);
            screenCtrl.ConfigureHudAnchors(
                chrome.Header.transform,
                chrome.Rail.transform,
                bottomDock.transform,
                cornerTransforms,
                danmakuLayer);

            Shader compBlitShader = Shader.Find("PhotonVR/SpatialVideoCompositionBlit");
            Shader punchThroughShader = Shader.Find("PhotonVR/SpatialVideoPunchThrough");
            var videoCompCtrl = screenRoot.AddComponent<VideoCompositionLayerController>();
            videoCompCtrl.Configure(screenCtrl, compBlitShader, punchThroughShader);

            var envCtrl = sysObj.AddComponent<EnvironmentModeController>();
            var playerCtrl = sysObj.AddComponent<MinimalPlayerController>();
            var panorama = new GameObject("SpatialPanoramaDome").AddComponent<SpatialPanoramaDomeController>();
            panorama.Configure(cam, screenRoot.transform, chrome.Header.transform, chrome.Rail.transform,
                bottomDockChrome.transform, bottomDock.transform, badge.transform, cornerTransforms,
                CreateOrLoadMaterial("Mat_SpatialVideoPanorama.mat", "PhotonVR/SpatialVideoPanorama"));
            playerCtrl.WirePanorama(panorama);
            playerCtrl.WirePlaybackToast(playbackToast);
            playerCtrl.WireReferences(cam, backend, screenCtrl, ambient, envCtrl, statusText, qrCtrl, danmakuLayer, commentDrawer, seekBar, rayInteractor, grabBar);
            playerCtrl.WireGlassButtons(
                btnRecommend, btnFollowing, btnLocal, btnLogin,
                chrome.Like, chrome.Comments, chrome.Danmaku, btnEnv, btnAmbilight, btnCurved,
                btnPrev, chrome.Play, btnNext, btnMute, btnScaleDown, btnScaleUp, btnRecenter);
            playerCtrl.WireDanmaku(danmakuPanel, btnDanmakuSettings);
            playerCtrl.WireDisplaySettings(displaySettingsPanel, btnDisplaySettings, videoCompCtrl);
            playerCtrl.WireVisualDiagnostic(visualDiagPanel, btnVisualDiag, advancedMenuRoot, btnAdvanced, btnAdvancedBack);
            playerCtrl.WirePlayerBars(chrome.Home, chrome.Search, chrome.Profile, chrome.Brightness, chrome.Creator,
                chrome.Author, chrome.Likes, chrome.Replies, dismiss, browser, chrome.LightSlider,
                chrome.Header.GetComponentInChildren<PlayerAvatar>(), chrome.BrightnessLabel, chrome.BrightnessReset);
            playerCtrl.WireAmbientSliders(chrome.AmbientSlider, chrome.AmbientLabel, chrome.DimmingSlider, chrome.DimmingLabel);
            playerCtrl.WireP2Controls(
                chrome.More, btnImmersive, moreMenuRoot, errorBannerRoot, errorLabel, dockGlassMat, hudVisibility, toastBannerRoot, toastLabel, btnReturnPanel, btnResetLayout, cornerHandles);
            playerCtrl.WireRound4Controls(tabIndicator);
            playerCtrl.WireRound5LayoutControls(dockPlaybackContent, btnMoreBack, topPlate.transform, topPlate.GetComponent<MeshRenderer>());
            playerCtrl.WireLiveControls(btnLive, liveHud.Root, liveHud.StatusLabel, liveHud.QualityButton);
            playerCtrl.WireEnvironmentSystem(
                scenePickerModal, builtEnvs.WarmLoungeRoot, builtEnvs.DuskLakeRoot, builtEnvs.MoonlitCloudsRoot, builtEnvs.MarsRoot, builtEnvs.HomeTheaterRoot);

            EditorSceneManager.SaveScene(scene, MinimalScenePath);
            EditorBuildSettings.scenes = new[]
            {
                new EditorBuildSettingsScene(MinimalScenePath, true)
            };
            return scene;
        }

        private static DisplaySettingsPanel BuildDisplaySettingsPanel(Transform parent, Material buttonMat)
        {
            var root = Child("DisplaySettingsPanel", parent);
            var panel = root.AddComponent<DisplaySettingsPanel>();
            const float w = 1.08f;
            const float h = 0.96f;
            var bg = CreateCleanQuad("DisplaySettingsPlate", root.transform, new Vector3(0f, 0f, .008f), new Vector3(w, h, 1f),
                CreateGlassPanelMaterial("Mat_DisplaySettingsPlate.mat", w / h, .095f, new Color(.042f, .048f, .06f, .84f), .002f, true));
            Object.DestroyImmediate(bg.GetComponent<Collider>());
            bg.AddComponent<BoxCollider>().size = new Vector3(1f, 1f, .01f);
            bg.AddComponent<SpatialHudPlate>();

            Text Label(string name, string text, float x, float y, float width, int size, Color tint, FontStyle style = FontStyle.Normal)
            {
                var t = CreateWorldUiText(root.transform, name, new Vector3(x, y, -.014f), new Vector2(width * 1000f, 58f), text, size, TextAnchor.MiddleLeft, style, tint);
                t.supportRichText = false;
                t.raycastTarget = false;
                return t;
            }

            SpatialGlassButton Button(string key, string label, float x, float y, float width, float height = .076f, int size = 26)
            {
                var b = CreateGroupedTabButton(root.transform, "Btn_" + key, label, new Vector3(x, y, -.008f),
                    new Vector2(width, height), new Vector2(width + .006f, height + .012f), buttonMat,
                    new Color(1f, 1f, 1f, .085f), new Color(1f, 1f, 1f, .29f), new Color(.62f, .89f, .87f, .36f), size, FontStyle.Normal);
                b.ConfigureTabBehavior(true, false);
                return b;
            }

            Label("DisplayHeading", "显示", -.34f, .414f, .30f, 34, TextPrimary, FontStyle.Bold);
            var btnClose = Button("DisplayClose", "×", .452f, .414f, .076f, .076f, 36);
            var quality = Button("OnlineQuality", "画质：自动", -.251f, .314f, .478f);
            var eye = Button("EyeResolution", "清晰度：标准 1.0×", .251f, .314f, .478f);
            var refreshSummary = Label("RefreshSummary", "刷新率  自动 · 当前 未知", 0f, .226f, .98f, 27, TextPrimary);
            var btnRateAuto = Button("DisplayRateAuto", "自动", -.40f, .145f, .183f, .076f, 24);
            var btnRate72 = Button("DisplayRate72", "72 Hz", -.20f, .145f, .183f, .076f, 24);
            var btnRate80 = Button("DisplayRate80", "80 Hz", 0f, .145f, .183f, .076f, 24);
            var btnRate90 = Button("DisplayRate90", "90 Hz", .20f, .145f, .183f, .076f, 22);
            var btnRate120 = Button("DisplayRate120", "120 Hz", .40f, .145f, .183f, .076f, 22);

            var videoSummary = Label("VideoSummary", "视频显示  兼容", 0f, .045f, .98f, 27, TextPrimary);
            var btnVideoCompat = Button("DisplayVideoCompatible", "兼容", -.251f, -.040f, .478f, .076f, 27);
            var btnVideoComp = Button("DisplayVideoComposition", "合成层（实验）", .251f, -.040f, .478f, .076f, 27);

            // Phase C independent experimental toggles (default OFF; evaluated strictly at runtime)
            var btnCylinderExp = Button("DisplayCylinderExperimental", "曲面合成层：关", -.251f, -.140f, .478f, .070f, 24);
            var btnLiveDirect = Button("DisplayLiveDirectSurface", "直播直出：关", .251f, -.140f, .478f, .070f, 24);

            var statusNotice = Label("DisplayStatusNotice", "实验功能默认关闭 · 冲突或异常时自动回退兼容渲染", 0f, -.228f, .98f, 22, new Color(.75f, .83f, .89f, .96f));
            Label("DisplayHint", "画质对新加载的列表生效 · 120 Hz 下每眼倍率上限为 1.10×", 0f, -.294f, .98f, 21, TextPrimary);
            var btnReset = Button("DisplayReset", "恢复默认", -.17f, -.394f, .30f, .068f, 26);
            var btnBack = Button("DisplayBack", "返回高级", .17f, -.394f, .30f, .068f, 26);
            panel.ConfigureQuality(quality, eye, btnRate80);
            var formatEntry = Button("ProjectionSettings", "投影与立体", .126f, .414f, .44f, .070f, 24);
            var formatStatus = Label("ProjectionStatus", "当前格式", 0, .304f, .98f, 25, TextPrimary);
            var projection = Button("ProjectionMode", "投影模式", 0, .188f, .98f, .092f);
            var stereo = Button("StereoLayout", "立体格式", 0, .064f, .98f, .092f);
            var swap = Button("SwapEyes", "交换左右眼", -.251f, -.06f, .478f);
            var center = Button("PanoramaRecenter", "视角回正", .251f, -.06f, .478f);
            var rear = Button("PanoramaRearMR", "后方透视", 0, -.164f, .98f);
            var hint = Label("PanoramaHint", "点按切换格式 · 拖动画面或使用右摇杆调整全景视角", 0, -.271f, .98f, 22, TextPrimary);
            var autoFormat = Button("ProjectionAuto", "恢复自动识别", -.251f, -.39f, .478f);
            var returnDisplay = Button("ProjectionBack", "返回显示", .251f, -.39f, .478f);
            panel.ConfigureProjection(formatEntry, formatStatus, projection, stereo, swap, center, rear, hint, autoFormat, returnDisplay, bg.transform, btnClose);

            panel.Configure(
                refreshSummary, videoSummary, statusNotice,
                btnRateAuto, btnRate72, btnRate90, btnRate120,
                btnVideoCompat, btnVideoComp,
                btnReset, btnBack, btnClose,
                btnCylinderExp, btnLiveDirect);
            root.SetActive(false);
            return panel;
        }

        private static GameObject CreateCleanQuad(string name, Transform parent, Vector3 localPos, Vector3 localScale, Material mat)
        {
            var obj = GameObject.CreatePrimitive(PrimitiveType.Quad);
            obj.name = name;
            obj.transform.SetParent(parent, false);
            obj.transform.localPosition = localPos;
            obj.transform.localScale = localScale;
            obj.GetComponent<MeshRenderer>().sharedMaterial = mat;
            return obj;
        }

        private static SpatialGlassButton CreateGroupedTabButton(
            Transform parent, string name, string label, Vector3 localPos, Vector2 visualSize, Vector2 hitSize,
            Material highlightMat, Color normalTint, Color hoverTint, Color activeTint,
            int fontSize = 28, FontStyle fontStyle = FontStyle.Bold)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            root.transform.localPosition = localPos;
            root.transform.localScale = Vector3.one;

            var bc = root.AddComponent<BoxCollider>();
            bc.size = new Vector3(hitSize.x, hitSize.y, 0.04f);

            var visual = new GameObject("VisualRoot");
            visual.transform.SetParent(root.transform, false);

            var bg = CreateCleanQuad("HighlightQuad", visual.transform, Vector3.zero, new Vector3(visualSize.x, visualSize.y, 1f), highlightMat);
            Object.DestroyImmediate(bg.GetComponent<Collider>());
            var mr = bg.GetComponent<MeshRenderer>();

            Text txt = CreateWorldUiText(
                visual.transform, "LabelCanvas", new Vector3(0f, 0f, -0.010f),
                new Vector2(visualSize.x * 1000f, visualSize.y * 1000f), label, fontSize, TextAnchor.MiddleCenter, fontStyle, TextPrimary);

            var btn = root.AddComponent<SpatialGlassButton>();
            btn.Configure(
                mr, txt, label,
                accentActiveColor: activeTint,
                aspectRatio: visualSize.x / Mathf.Max(visualSize.y, 0.01f),
                cornerRadius: 0.46f,
                customNormalTint: normalTint,
                customHoverTint: hoverTint,
                renderQueue: -1,
                borderWidth: 0.0f,
                visualChild: visual.transform);
            return btn;
        }

        private static SpatialGlassButton CreateGroupedIconButton(
            Transform parent, string name, int iconId, string tooltipText, Vector3 localPos,
            Vector2 visualSize, Vector2 hitSize, float iconSizeMeters,
            Material highlightMat, Material iconBaseMat, Material tooltipMat, Vector3 tooltipOffset,
            Color normalBg, Color hoverBg, Color activeBg,
            Color normalIconColor, Color activeIconColor, bool fillOnActive, float cornerRadius = 0.48f, float borderWidth = 0.0f)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            root.transform.localPosition = localPos;
            root.transform.localScale = Vector3.one;

            var bc = root.AddComponent<BoxCollider>();
            bc.size = new Vector3(hitSize.x, hitSize.y, 0.04f);

            var visual = new GameObject("VisualRoot");
            visual.transform.SetParent(root.transform, false);

            var bg = CreateCleanQuad("IconHighlightQuad", visual.transform, Vector3.zero, new Vector3(visualSize.x, visualSize.y, 1f), highlightMat);
            Object.DestroyImmediate(bg.GetComponent<Collider>());
            var bgMr = bg.GetComponent<MeshRenderer>();

            if (iconBaseMat.shader.name == "PhotonVR/SpatialVectorIcon") iconSizeMeters *= 1.22f;
            // R14: Reduce icon Z lift from 8mm to 1.5mm to eliminate oblique & binocular parallax inside circular discs.
            var iconObj = CreateCleanQuad("VectorIconQuad", visual.transform, new Vector3(0f, 0f, -0.0015f), new Vector3(iconSizeMeters, iconSizeMeters, 1f), iconBaseMat);
            Object.DestroyImmediate(iconObj.GetComponent<Collider>());
            var iconMr = iconObj.GetComponent<MeshRenderer>();

            GameObject tooltipObj = null;
            if (tooltipMat != null && !string.IsNullOrEmpty(tooltipText))
            {
                tooltipObj = new GameObject("HoverTooltip");
                tooltipObj.transform.SetParent(root.transform, false);
                tooltipObj.transform.localPosition = tooltipOffset;
                var ttBg = CreateCleanQuad("TooltipBg", tooltipObj.transform, Vector3.zero, new Vector3(0.145f, 0.058f, 1f), tooltipMat);
                Object.DestroyImmediate(ttBg.GetComponent<Collider>());
                CreateWorldUiText(tooltipObj.transform, "TooltipLabel", new Vector3(0f, 0f, -0.006f), new Vector2(140f, 52f), tooltipText, 26, TextAnchor.MiddleCenter, FontStyle.Normal, TextPrimary);
                tooltipObj.SetActive(false);
            }

            var btn = root.AddComponent<SpatialGlassButton>();
            btn.Configure(
                bgMr, null, tooltipText,
                accentActiveColor: activeBg,
                aspectRatio: visualSize.x / Mathf.Max(visualSize.y, 0.01f),
                cornerRadius: cornerRadius,
                customNormalTint: normalBg,
                customHoverTint: hoverBg,
                renderQueue: -1,
                borderWidth: borderWidth,
                visualChild: visual.transform);
            btn.ConfigureIcon(iconMr, iconId, normalIconColor, activeIconColor, fillOnActive, tooltipObj);
            return btn;
        }

        private static SpatialGlassButton CreateModalGlassButton(
            Transform parent, string name, string label, Vector3 localPos, Vector2 size, Material modalBtnMat,
            Color normalTint, Color hoverTint, int renderQueue, int fontSize, float cornerRadius = 0.46f)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            root.transform.localPosition = localPos;
            root.transform.localScale = Vector3.one;

            var bc = root.AddComponent<BoxCollider>();
            bc.size = new Vector3(Mathf.Max(size.x, 0.084f), Mathf.Max(size.y, 0.076f), 0.04f);

            var visual = new GameObject("VisualRoot");
            visual.transform.SetParent(root.transform, false);

            var bg = CreateCleanQuad("ModalGlassQuad", visual.transform, Vector3.zero, new Vector3(size.x, size.y, 1f), modalBtnMat);
            Object.DestroyImmediate(bg.GetComponent<Collider>());
            var mr = bg.GetComponent<MeshRenderer>();

            Text txt = CreateWorldUiText(
                visual.transform, "LabelCanvas", new Vector3(0f, 0f, -0.010f),
                new Vector2(size.x * 1000f, size.y * 1000f), label, fontSize, TextAnchor.MiddleCenter, FontStyle.Bold, TextPrimary);

            var btn = root.AddComponent<SpatialGlassButton>();
            btn.Configure(
                mr, txt, label,
                accentActiveColor: hoverTint,
                aspectRatio: size.x / Mathf.Max(size.y, 0.01f),
                cornerRadius: cornerRadius,
                customNormalTint: normalTint,
                customHoverTint: hoverTint,
                renderQueue: renderQueue,
                borderWidth: 0.012f,
                visualChild: visual.transform);
            return btn;
        }

        private static Text CreateWorldUiText(
            Transform parent, string name, Vector3 localPos, Vector2 pixelSize, string content, int fontSize,
            TextAnchor alignment, FontStyle style = FontStyle.Normal, Color? color = null)
        {
            // Round 4 Q4: 2x crisp oversampled World-Space Canvas (0.0005m/px, 2x sizeDelta & fontSize)
            // -> 4x glyph texel density at IDENTICAL physical size & collider positions!
            const float Oversample = 2.0f;
            var canvasObj = new GameObject(name);
            canvasObj.transform.SetParent(parent, false);
            canvasObj.transform.localPosition = localPos;
            canvasObj.transform.localScale = Vector3.one * (0.001f / Oversample);

            var canvas = canvasObj.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            var crt = canvasObj.GetComponent<RectTransform>();
            crt.sizeDelta = pixelSize * Oversample;

            var txtObj = new GameObject("Text");
            txtObj.transform.SetParent(canvasObj.transform, false);
            var trt = txtObj.AddComponent<RectTransform>();
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(8f * Oversample, 2f * Oversample);
            trt.offsetMax = new Vector2(-8f * Oversample, -2f * Oversample);

            var uiText = txtObj.AddComponent<Text>();
            uiText.text = content;
            uiText.fontSize = Mathf.RoundToInt(fontSize * Oversample);
            uiText.fontStyle = style;
            uiText.alignment = alignment;
            uiText.horizontalOverflow = HorizontalWrapMode.Wrap;
            uiText.verticalOverflow = VerticalWrapMode.Overflow;
            uiText.color = color ?? TextPrimary;
            uiText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            txtObj.AddComponent<SpatialCrispText>();
            return uiText;
        }

        private static Material CreateModalGlassMaterial(string fileName, float aspectRatio, float cornerRadius, Color tint, float borderWidth, int renderQueue, bool useBackdrop = true)
        {
            Material mat = CreateOrLoadMaterial(fileName, "PhotonVR/SpatialModalGlass");
            mat.SetFloat("_AspectRatio", aspectRatio);
            mat.SetFloat("_CornerRadius", cornerRadius);
            mat.SetColor("_TintColor", tint);
            mat.SetFloat("_BorderWidth", borderWidth);
            mat.SetFloat("_UseBackdrop", useBackdrop ? 1.0f : 0.0f);
            mat.renderQueue = renderQueue;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateGlassPanelMaterial(string fileName, float aspectRatio, float cornerRadius, Color tint, float borderWidth, bool useBackdrop = true, int renderQueue = 3100)
        {
            Material mat = CreateOrLoadMaterial(fileName, "PhotonVR/SpatialGlass");
            mat.SetFloat("_AspectRatio", aspectRatio);
            mat.SetFloat("_CornerRadius", cornerRadius);
            mat.SetColor("_TintColor", tint);
            mat.SetFloat("_BorderWidth", borderWidth);
            mat.SetFloat("_UseBackdrop", useBackdrop ? 1.0f : 0.0f);
            mat.SetFloat("_TopDarken", 0.0f);
            mat.SetFloat("_PlayDome", 0.0f);
            mat.SetFloat("_UseModalBlur", 0.0f);
            mat.renderQueue = renderQueue;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrLoadUiTextMaterial(string fileName, int renderQueue)
        {
            string fullPath = Path.Combine(MaterialsDir, fileName).Replace("\\", "/");
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(fullPath);
            if (mat == null)
            {
                mat = new Material(Canvas.GetDefaultCanvasMaterial());
                mat.name = Path.GetFileNameWithoutExtension(fileName);
                mat.renderQueue = renderQueue;
                AssetDatabase.CreateAsset(mat, fullPath);
            }
            else
            {
                mat.renderQueue = renderQueue;
                EditorUtility.SetDirty(mat);
            }
            return mat;
        }

        private static void ApplyModalTextMaterial(GameObject root, Material textMat)
        {
            if (root == null || textMat == null) return;
            foreach (Text t in root.GetComponentsInChildren<Text>(true))
            {
                t.material = textMat;
            }
        }

        private static void SetLayerRecursive(GameObject root, int layer)
        {
            if (root == null) return;
            root.layer = layer;
            Transform tr = root.transform;
            for (int i = 0; i < tr.childCount; i++)
            {
                SetLayerRecursive(tr.GetChild(i).gameObject, layer);
            }
        }

        private static Material CreateOrLoadMaterial(string fileName, string shaderName)
        {
            string fullPath = Path.Combine(MaterialsDir, fileName).Replace("\\", "/");
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(fullPath);
            Shader shader = Shader.Find(shaderName);
            if (mat == null)
            {
                mat = new Material(shader != null ? shader : Shader.Find("Universal Render Pipeline/Unlit"));
                AssetDatabase.CreateAsset(mat, fullPath);
            }
            else if (shader != null)
            {
                mat.shader = shader;
                EditorUtility.SetDirty(mat);
            }
            return mat;
        }

        private static Texture2D GetOrCreateCheckBadgeTexture()
        {
            string path = "Assets/Materials/Environments/Tex_SceneCheckBadge.png";
            EnsureFolder("Assets/Materials/Environments");
            const int sz = 64;
            var tex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
            var px = new Color[sz * sz];
            for (int y = 0; y < sz; y++)
            {
                float ny = ((y + 0.5f) / sz - 0.5f) * 2f;
                for (int x = 0; x < sz; x++)
                {
                    float nx = ((x + 0.5f) / sz - 0.5f) * 2f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    Color core = new Color(0.085f, 0.115f, 0.165f, 1.0f);
                    Color rim = new Color(0.95f, 0.98f, 1.0f, 1.0f);
                    float rimT = Mathf.Clamp01((r - 0.80f) / 0.14f);
                    px[y * sz + x] = Color.Lerp(core, rim, rimT);
                }
            }
            tex.SetPixels(px);
            tex.Apply();
            File.WriteAllBytes(Path.GetFullPath(path), tex.EncodeToPNG());
            Object.DestroyImmediate(tex);

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var imp = AssetImporter.GetAtPath(path) as TextureImporter;
            if (imp != null)
            {
                imp.textureType = TextureImporterType.Default;
                imp.sRGBTexture = true;
                imp.mipmapEnabled = false;
                imp.wrapMode = TextureWrapMode.Clamp;
                imp.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        private static void EnsureFolder(string assetPath)
        {
            if (!AssetDatabase.IsValidFolder(assetPath))
            {
                string parent = Path.GetDirectoryName(assetPath).Replace("\\", "/");
                string folder = Path.GetFileName(assetPath);
                AssetDatabase.CreateFolder(parent, folder);
            }
        }
    }
}
