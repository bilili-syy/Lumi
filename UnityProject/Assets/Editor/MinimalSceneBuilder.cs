using Ui = PhotonVR.Editor.SpatialUiFactory;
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
            cam.backgroundColor = Color.clear;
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
            screenMat.SetFloat("_DepthConvergence", Depth3DSettingsStore.DefaultConvergence);
            EditorUtility.SetDirty(screenMat);

            Material glowMat = CreateOrLoadMaterial("Mat_AmbientEdgeGlow.mat", "PhotonVR/AmbientEdgeGlow");
            glowMat.SetFloat("_CornerRadius", 0.042f);
            glowMat.SetFloat("_FeatherWidth", 0.016f);
            glowMat.SetFloat("_MarginNorm", 0.24f);
            glowMat.SetFloat("_TransitionVisibility", 1f);
            EditorUtility.SetDirty(glowMat);

            Material glassHighlightMat = Ui.Panel("Mat_SpatialGlass.mat", 2.4f, UiPanelStyle.Control, UiRadius.Pill, 0.006f, false, UiLayer.Hud + 5);

            Material vectorIconMat = CreateOrLoadMaterial("Mat_SpatialVectorIcon.mat", "PhotonVR/SpatialVectorIcon");
            vectorIconMat.renderQueue = UiLayer.HudControl + 10;
            EditorUtility.SetDirty(vectorIconMat);

            // Exact panel aspect ratios matching actual quad sizes (fixes old corner deformation!)
            Material topBarGlassMat = Ui.Panel("Mat_TopPillPlate.mat", 1.14f / 0.104f, UiPanelStyle.Panel, UiRadius.Pill, 0.009f, true, UiLayer.Hud);
            Material dockGlassMat = Ui.Panel("Mat_DockGlassPlate.mat", 1.22f / .15f, UiPanelStyle.Panel, UiRadius.Card, .003f, true, UiLayer.Hud);
            dockGlassMat.SetFloat("_TopDarken", 0.16f);
            EditorUtility.SetDirty(dockGlassMat);

            Material moreGlassMat = Ui.Panel("Mat_MorePopoverGlass.mat", 0.92f / 0.214f, UiPanelStyle.Panel, UiRadius.Panel, 0.010f, true, UiLayer.Popover + 2);
            moreGlassMat.SetFloat("_UseModalBlur", 1.0f);
            EditorUtility.SetDirty(moreGlassMat);
            Material moreBtnMat = Ui.Panel("Mat_MorePopoverBtn.mat", 0.24f / 0.076f, UiPanelStyle.Control, UiRadius.Pill, 0.0f, false, UiLayer.Popover + 6);

            Material moreTextMat = CreateOrLoadUiTextMaterial("Mat_MorePopoverText.mat", UiLayer.HudText);
            Material modalTextMat = CreateOrLoadUiTextMaterial("Mat_ModalText.mat", UiLayer.ModalText);

            Material sideDrawerGlassMat = Ui.Panel("Mat_SideDrawerGlass.mat", 0.78f / 1.12f, UiPanelStyle.Panel, UiRadius.Panel, 0.010f, true, UiLayer.Modal);
            Material tooltipGlassMat = Ui.Panel("Mat_TooltipGlass.mat", 0.14f / 0.056f, UiPanelStyle.Banner, UiRadius.Pill, 0.008f, true, UiLayer.Popover + 4);
            const float errorWidth = 1.12f, errorHeight = .116f;
            Material errorBannerMat = Ui.Panel("Mat_ErrorBannerGlass.mat", errorWidth / errorHeight, UiPanelStyle.Banner, UiRadius.Control, .009f, true, UiLayer.Popover);
            Material toastBannerMat = Ui.Panel("Mat_ToastBannerGlass.mat", .76f / .080f, UiPanelStyle.Banner, UiRadius.Pill, .009f, true, UiLayer.Popover);
            Material seekTrackMat = Ui.Panel("Mat_SeekTrack.mat", 1.34f / .005f, UiPanelStyle.Track, UiRadius.Pill, 0.0f, false, UiLayer.HudControl, Color.clear);
            Material seekFillMat = Ui.Panel("Mat_SeekFill.mat", 1.34f / .005f, UiPanelStyle.Track, UiRadius.Pill, 0.0f, false, UiLayer.HudControl + 2, UiColor.Rim);
            Material seekThumbMat = Ui.Panel("Mat_SeekThumb.mat", 1.0f, UiPanelStyle.Track, UiRadius.Pill, 0.0f, false, UiLayer.HudControl + 4, UiColor.ButtonHover);
            Material grabPillMat = PlayerArt("Grab",13f/255,UiLayer.HudControl + 2);
            Material dividerMat = CreateOrLoadMaterial("Mat_HairlineDivider.mat", "Universal Render Pipeline/Unlit");
            dividerMat.color = UiColor.Divider;
            dividerMat.renderQueue = UiLayer.HudControl + 8;
            EditorUtility.SetDirty(dividerMat);
            Material floorMat = CreateOrLoadMaterial("Mat_TheaterFloor.mat", "PhotonVR/TheaterFloorReflection");
            Shader blurShader = Shader.Find("PhotonVR/AmbientKawaseBlur");

            // 3. World-Locked Borderless Spatial Cinema Screen + Transition Snapshot Layer + Hollow Matched-Curvature Ambilight Ring
            var screenRoot = new GameObject("SpatialScreenRoot");
            screenRoot.transform.position = new Vector3(0f, 1.35f, SpatialWindowLayoutMemory.DefaultDistanceMeters);

            screenMat.renderQueue = UiLayer.Screen + 5;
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
            snapshotMat.renderQueue = UiLayer.Screen + 4;
            snapshotMat.SetFloat("_DepthConvergence", Depth3DSettingsStore.DefaultConvergence);
            EditorUtility.SetDirty(snapshotMat);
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
            loadingCardMat.renderQueue = UiLayer.Screen + 3;
            loadingCardMat.SetColor("_TintColor", UiColor.SurfaceBanner);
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
            Material loaderPillMat = Ui.Panel("Mat_SubtleLoaderPill.mat", 0.28f / 0.064f, UiPanelStyle.Banner, UiRadius.Pill, 0.008f, false, UiLayer.Hud);
            loaderPillMat.SetFloat("_FollowHud", 0f);
            loaderPillMat.renderQueue = UiLayer.Screen + 35;
            var loaderBg = CreateCleanQuad("LoaderPillBg", subtleLoadingRoot.transform, Vector3.zero, new Vector3(0.28f, 0.064f, 1f), loaderPillMat);
            Object.DestroyImmediate(loaderBg.GetComponent<Collider>());
            Ui.Text(
                subtleLoadingRoot.transform, "LoaderTextCanvas", new Vector3(0f, 0f, -0.006f),
                new Vector2(260f, 52f), UiStrings.Loading, UiType.Body, TextAnchor.MiddleCenter, FontStyle.Normal, UiColor.TextPrimary);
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

            // Q3: Single collisionless sliding selection capsule behind stationary Recommend / Following / Live / Local text
            const float topTabW = 0.172f;
            var tabIndicatorQuad = CreateCleanQuad("TabSelectionPill", topBar.transform, new Vector3(-0.465f, 0f, 0.003f), new Vector3(topTabW, 0.078f, 1f), glassHighlightMat);
            Object.DestroyImmediate(tabIndicatorQuad.GetComponent<Collider>());
            var tabIndicator = topBar.AddComponent<SpatialTabIndicator>();

            var btnRecommend = Ui.Button(topBar.transform, "Btn_Recommend", "推荐", new Vector3(-0.465f, 0f, 0f),
                new Vector2(topTabW, 0.078f), glassHighlightMat, UiButtonStyle.Tab, UiType.Subtitle, new Vector2(0.178f, 0.098f));
            var btnFollowing = Ui.Button(topBar.transform, "Btn_Following", "关注", new Vector3(-0.283f, 0f, 0f),
                new Vector2(topTabW, 0.078f), glassHighlightMat, UiButtonStyle.Tab, UiType.Subtitle, new Vector2(0.178f, 0.098f));
            var btnLive = Ui.Button(topBar.transform, "Btn_Live", "直播", new Vector3(-0.101f, 0f, 0f),
                new Vector2(topTabW, 0.078f), glassHighlightMat, UiButtonStyle.Tab, UiType.Subtitle, new Vector2(0.178f, 0.098f));
            var btnLocal = Ui.Button(topBar.transform, "Btn_Local", "本地", new Vector3(0.081f, 0f, 0f),
                new Vector2(topTabW, 0.078f), glassHighlightMat, UiButtonStyle.Tab, UiType.Subtitle, new Vector2(0.178f, 0.098f));
            tabIndicator.Configure(
                tabIndicatorQuad.transform,
                tabIndicatorQuad.GetComponent<MeshRenderer>(),
                new[] { btnRecommend, btnFollowing, btnLive, btnLocal },
                new[] { topTabW, topTabW, topTabW, topTabW },
                0.078f);

            var topDivider = CreateCleanQuad("TopDivider", topBar.transform, new Vector3(0.192f, 0f, -0.002f), new Vector3(0.0025f, 0.048f, 1f), dividerMat);
            Object.DestroyImmediate(topDivider.GetComponent<Collider>());

            var btnLogin = Ui.Button(topBar.transform, "Btn_Login", "登录", new Vector3(0.315f, 0f, 0f),
                new Vector2(topTabW, 0.078f), glassHighlightMat, UiButtonStyle.Tab, UiType.Subtitle, new Vector2(0.178f, 0.098f));

            var dismiss = Ui.CloseButton(topBar.transform, "Btn_Dismiss", new Vector3(0.478f, 0f, 0f), glassHighlightMat, hit: new Vector2(0.096f, 0.098f));

            var chrome = BuildPlayerBars(screenRoot.transform, glassHighlightMat, tooltipGlassMat);
            var liveHud = BuildLiveHudControls(chrome.Header.transform);
            var bottomDock = Child("PositionControllerBar", screenRoot.transform);
            var bottomDockChrome = Child("PlayerOverlays", screenRoot.transform, 0f, 0f, -.085f);
            var dockPlaybackContent = Child("Channels", bottomDockChrome.transform);
            topBar.transform.SetParent(dockPlaybackContent.transform, false);
            topBar.transform.localPosition = new Vector3(0f, 0f, -.025f);
            Text statusText = chrome.Title;

            // Separate error banner pill above unified dock (hidden unless an error occurs)
            var errorBannerRoot = new GameObject("ErrorBannerRoot");
            errorBannerRoot.transform.SetParent(bottomDockChrome.transform, false);
            errorBannerRoot.transform.localPosition = new Vector3(0f, 0.244f, -0.012f);
            var errBg = CreateCleanQuad("ErrorBannerBg", errorBannerRoot.transform, Vector3.zero, new Vector3(errorWidth, errorHeight, 1f), errorBannerMat);
            Object.DestroyImmediate(errBg.GetComponent<Collider>());
            Text errorLabel = Ui.Text(
                errorBannerRoot.transform, "ErrorTextCanvas", new Vector3(-.16f, 0f, -UiSpace.XS),
                new Vector2(760f, 92f), "", UiType.Caption, TextAnchor.MiddleLeft, FontStyle.Bold, UiColor.TextPrimary);
            errorLabel.verticalOverflow = VerticalWrapMode.Truncate;
            var actionSize = new Vector2(.144f, UiHit.MinH);
            var actionHit = new Vector2(.148f, .088f);
            var errorPrimary = Ui.Button(errorBannerRoot.transform, "Btn_ErrorActionPrimary", UiStrings.Retry, new Vector3(.308f, 0f, -UiSpace.XS),
                actionSize, moreBtnMat, UiButtonStyle.Primary, UiType.Caption, actionHit);
            var errorSecondary = Ui.Button(errorBannerRoot.transform, "Btn_ErrorActionSecondary", UiStrings.FallbackLocal, new Vector3(.470f, 0f, -UiSpace.XS),
                actionSize, moreBtnMat, UiButtonStyle.Secondary, UiType.Caption, actionHit);
            errorBannerRoot.SetActive(false);

            // Leave space for a persistent error and its actions below the transient toast.
            var toastBannerRoot = new GameObject("ToastBannerRoot");
            toastBannerRoot.transform.SetParent(bottomDockChrome.transform, false);
            toastBannerRoot.transform.localPosition = new Vector3(0f, .366f, -.018f);
            var toastBg = CreateCleanQuad("ToastBannerBg", toastBannerRoot.transform, Vector3.zero, new Vector3(.76f, .080f, 1f), toastBannerMat);
            Object.DestroyImmediate(toastBg.GetComponent<Collider>());
            Text toastLabel = Ui.Text(
                toastBannerRoot.transform, "ToastTextCanvas", new Vector3(0f, 0f, -0.008f),
                new Vector2(720f, 76f), "", UiType.Body, TextAnchor.MiddleCenter, FontStyle.Normal, UiColor.TextPrimary);
            toastBannerRoot.SetActive(false);

            // Additional media controls appear only when Home is open.
            var dockBg = CreateCleanQuad("ChannelPlate", dockPlaybackContent.transform, new Vector3(0f, 0f, .008f), new Vector3(1.22f, .15f, 1f), dockGlassMat);
            Object.DestroyImmediate(dockBg.GetComponent<Collider>());
            var dockCol = dockBg.AddComponent<BoxCollider>();
            dockCol.size = new Vector3(1f, 1f, 0.03f);
            dockBg.AddComponent<SpatialHudPlate>();

            var curTimeText = Ui.Text(chrome.Header.transform, "PlaybackTime", new Vector3(0f, -.118f, -.018f),
                new Vector2(400f, 48f), "00:00 / 00:00", UiType.Body, TextAnchor.MiddleCenter);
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
            var transportSize = new Vector2(.094f, .094f);
            var transportHit = new Vector2(.132f, .108f);

            var btnMute = Ui.Icon(dockPlaybackContent.transform, "Btn_Mute", 3, "声音", new Vector3(-0.395f, rowY, rowZ),
                transportSize, transportHit, .048f, glassHighlightMat, vectorIconMat, null,
                Vector3.zero, fillOnActive: true, activeColor: UiColor.Danger);

            var btnPrev = Ui.Icon(dockPlaybackContent.transform, "Btn_Prev", 4, "上一条", new Vector3(-.161f, rowY, rowZ),
                transportSize, transportHit, .049f, glassHighlightMat, vectorIconMat, null,
                Vector3.zero, fillOnActive: false);

            var btnNext = Ui.Icon(dockPlaybackContent.transform, "Btn_Next", 7, "下一条", new Vector3(.161f, rowY, rowZ),
                transportSize, transportHit, .049f, glassHighlightMat, vectorIconMat, null,
                Vector3.zero, fillOnActive: false);

            var channelPosition = Ui.Text(dockPlaybackContent.transform, "ChannelPosition",
                new Vector3(0, rowY, -.017f), new Vector2(192,58), "", UiType.Body, TextAnchor.MiddleCenter, FontStyle.Normal, UiColor.TextPrimary);
            tabIndicator.ConfigurePosition(channelPosition);
            dockPlaybackContent.SetActive(false);
            // Retain serialized transport bindings and PlayMode lookup paths. Swipes replace this row.
            btnMute.gameObject.SetActive(false);
            btnPrev.gameObject.SetActive(false);
            btnNext.gameObject.SetActive(false);
            channelPosition.transform.parent.gameObject.SetActive(false);

            // Settings share the overlay plane with channels.
            var moreMenuRoot = new GameObject("MoreMenuGlassPanel");
            moreMenuRoot.transform.SetParent(bottomDockChrome.transform, false);
            moreMenuRoot.transform.localPosition = new Vector3(0f, 0f, -.004f);
            var settingsPlate = CreateCleanQuad("SettingsPlate", moreMenuRoot.transform, new Vector3(0,0,.008f), new Vector3(.36f,.34f,1),
                Ui.Panel("Mat_SettingsPlate.mat", .36f/.34f, UiPanelStyle.Panel, UiRadius.Card, 0, true, UiLayer.Hud));
            Object.DestroyImmediate(settingsPlate.GetComponent<Collider>());

            // Invisible dock-footprint collider guard so clicks between More buttons stay open while clicks outside Dock close cleanly!
            var moreGuard = new GameObject("MoreDockGuardCollider");
            moreGuard.transform.SetParent(moreMenuRoot.transform, false);
            moreGuard.transform.localPosition = new Vector3(0f, 0f, 0.004f);
            var moreGuardCol = moreGuard.AddComponent<BoxCollider>();
            moreGuardCol.size = new Vector3(.36f, .34f, .025f);
            var moreHudPlate = moreGuard.AddComponent<SpatialHudPlate>();
            moreHudPlate.IsMorePopover = true;

            var settings = new Ui.Form(moreMenuRoot.transform, moreBtnMat, -.006f, new Vector2(.005f, .016f), stationary: false);
            var btnEnv = settings.Button("Scene", "场景", 0, .12f, .315f, .06f);
            var btnAmbilight = settings.Button("Ambilight", UiStrings.GlowStandard, 0, .04f, .315f, .06f);
            var btnRecenter = settings.Button("Recenter", "回正位置", 0, -.04f, .315f, .06f);
            var btnAdvanced = settings.Button("Advanced", "高级", -.081f, -.12f, .152f, .06f);
            var btnMoreBack = settings.Button("MoreBack", UiStrings.Back, .081f, -.12f, .152f, .06f);

            // R16+: Advanced popover holds display settings, immersive, curvature, danmaku, hand gesture, reset and (dev builds only) the diagnostic lab.
            var advancedMenuRoot = new GameObject("AdvancedMenuGlassPanel");
            advancedMenuRoot.transform.SetParent(bottomDockChrome.transform, false);
            advancedMenuRoot.transform.localPosition = new Vector3(0f, 0f, -.004f);
            var advPlate = CreateCleanQuad("AdvancedPlate", advancedMenuRoot.transform, new Vector3(0, 0, .008f), new Vector3(.36f, .80f, 1),
                Ui.Panel("Mat_AdvancedPlate.mat", .36f / .80f, UiPanelStyle.Panel, UiRadius.Card, 0, true, UiLayer.Hud));
            Object.DestroyImmediate(advPlate.GetComponent<Collider>());
            var advGuard = new GameObject("AdvancedGuardCollider");
            advGuard.transform.SetParent(advancedMenuRoot.transform, false);
            advGuard.transform.localPosition = new Vector3(0f, 0f, 0.004f);
            advGuard.AddComponent<BoxCollider>().size = new Vector3(.36f, .80f, .025f);
            advGuard.AddComponent<SpatialHudPlate>().IsMorePopover = true;
            var advanced = new Ui.Form(advancedMenuRoot.transform, moreBtnMat, -.006f, new Vector2(.005f, .016f), stationary: false);
            // Runtime packs active children in this order before showing the popover.
            var btnDisplaySettings = advanced.Button("DisplaySettings", "显示", 0, .32f, .315f, .06f);
            var btnImmersive = advanced.Button("Immersive", "沉浸观看", 0, .24f, .315f, .06f);
            var btnCurved = advanced.Button("Curved", "曲面屏", 0, .16f, .315f, .06f);
            var btnDanmakuSettings = advanced.Button("DanmakuSettings", "弹幕设置", 0, .08f, .315f, .06f);
            var btnPlaybackSpeed = advanced.Button("PlaybackSpeed", "倍速：1.0×", 0, .04f, .315f, .06f);
            var btnHandGesture = advanced.Button("HandGesture", "手势控制：开", 0, 0f, .315f, .06f);
            var btnDepth2D3D = advanced.Button("Depth2D3D", "2D转3D：关", 0, -.04f, .315f, .06f);
            var btnDepth3DStrength = advanced.Button("Depth3DStrength", "3D强度：适中", 0, 0, .315f, .06f);
            btnDepth3DStrength.gameObject.SetActive(false);
            var btnDepth3DConvergence = advanced.Button("Depth3DPosition", "3D位置：均衡", 0, 0, .315f, .06f);
            btnDepth3DConvergence.gameObject.SetActive(false);
            var btnMatting = advanced.Button("Matting", "AI人物透视：关（实验）", 0, 0, .315f, .06f);
            btnMatting.gameObject.SetActive(MinimalPlayerController.PortraitMattingFeatureEnabled);
            var btnResetLayout = advanced.Button("ResetLayout", "恢复默认", 0, -.08f, .315f, .06f);
            var btnVisualDiag = advanced.Button("VisualDiag", "清晰度诊断", 0, -.16f, .315f, .06f);
            var btnCheckUpdate = advanced.Button("CheckUpdate", "检查更新", 0, -.24f, .315f, .062f);
            var btnAdvancedBack = advanced.Button("AdvancedBack", "返回更多", 0, -.32f, .315f, .062f);
            advancedMenuRoot.SetActive(false);

            SpatialGlassButton btnScaleDown = null;
            SpatialGlassButton btnScaleUp = null;
            SpatialGlassButton btnReturnPanel = null;
            moreMenuRoot.SetActive(false);

            Material cornerBracketMat = PlayerArt("Corner",0,UiLayer.HudControl + 6);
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
                cCol.size = new Vector3(0.074f, 0.074f, 0.024f);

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

            Material commentCardMat = Ui.Panel("Mat_CommentModalCard.mat", 0.52f / 0.74f, UiPanelStyle.Modal, UiRadius.Panel, 0f, true, UiLayer.Modal);
            Material commentBtnMat = Ui.Panel("Mat_CommentCloseBtn.mat", 1.0f, UiPanelStyle.ModalControl, UiRadius.Control, 0.006f, false, UiLayer.ModalControl);

            var commentBg = CreateCleanQuad("CommentModalBackdrop", commentModalRoot.transform, Vector3.zero, new Vector3(0.52f, 0.74f, 1f), commentCardMat);
            Object.DestroyImmediate(commentBg.GetComponent<Collider>());
            var commentCol = commentBg.AddComponent<BoxCollider>();
            commentCol.size = new Vector3(1f, 1f, 0.04f);

            Text cHead = Ui.Text(
                commentModalRoot.transform, "CommentHeaderCanvas", new Vector3(0f, 0.312f, -0.012f),
                new Vector2(320f, 56f), "评论", UiType.Subtitle, TextAnchor.MiddleCenter, FontStyle.Bold, UiColor.TextPrimary);

            var btnCommentClose = Ui.CloseButton(commentModalRoot.transform, "Btn_CommentClose", new Vector3(0.205f, 0.312f, -0.010f), commentBtnMat, modal: true);

            Text cBody = Ui.Text(
                commentModalRoot.transform, "CommentBodyCanvas", new Vector3(0f, 0.008f, -0.012f),
                new Vector2(460f, 520f), "暂无评论", UiType.Caption, TextAnchor.UpperLeft, FontStyle.Normal, UiColor.TextPrimary);
            cBody.transform.parent.gameObject.AddComponent<RectMask2D>().softness = new Vector2Int(0, 6);

            var btnCommentAction = Ui.Button(commentModalRoot.transform, "Btn_CommentAction", "加载更多评论", new Vector3(0f, -0.284f, -0.010f),
                new Vector2(0.240f, 0.048f), commentBtnMat, UiButtonStyle.Secondary, UiType.Caption, modal: true);
            btnCommentAction.gameObject.SetActive(false);

            Text cFooter = Ui.Text(
                commentModalRoot.transform, "CommentFooterCanvas", new Vector3(0f, -0.334f, -0.012f),
                new Vector2(506f, 40f), UiStrings.ScrollHint + UiStrings.Sep + "拖底部横条移动", UiType.Caption, TextAnchor.MiddleCenter, FontStyle.Normal, UiColor.TextSecondary);

            // R19: grab pill under the card, same as the video's, so the user can park comments anywhere.
            var commentGrab = CreateCleanQuad("CommentGrabHandle", commentModalRoot.transform, new Vector3(0f, -0.398f, -0.010f), new Vector3(0.12f, 0.012f, 1f), grabPillMat);
            Object.DestroyImmediate(commentGrab.GetComponent<Collider>());
            commentGrab.AddComponent<BoxCollider>().size = new Vector3(1.5f, 5.0f, 0.06f);
            commentGrab.AddComponent<SpatialWindowGrabBar>().Configure(commentModalRoot.transform, commentGrab.GetComponent<MeshRenderer>());

            commentModalRoot.SetActive(false);

            // 8. Round 3 Stage B + Round 5 True Frosted Login Modal (Layer 5 UI, queue 3145+!)
            var loginModalRoot = new GameObject("LoginModalRoot");
            loginModalRoot.transform.position = new Vector3(0f, 1.35f, 1.30f);

            Material modalCardMat = Ui.Panel("Mat_LoginModalCard.mat", 0.68f / 0.86f, UiPanelStyle.Modal, UiRadius.Panel, 0.010f, true, UiLayer.Modal);
            Material modalAddrMat = Ui.Panel("Mat_LoginModalAddrBox.mat", 0.58f / 0.082f, UiPanelStyle.Inset, UiRadius.Control, 0.008f, false, UiLayer.Modal + 5);
            Material modalBtnBaseMat = Ui.Panel("Mat_LoginModalButtonBase.mat", 2.6f, UiPanelStyle.ModalControl, UiRadius.Control, 0.010f, false, UiLayer.ModalControl);

            var modalCardBg = CreateCleanQuad("LoginModalBackdrop", loginModalRoot.transform, Vector3.zero, new Vector3(0.68f, 0.86f, 1f), modalCardMat);
            Object.DestroyImmediate(modalCardBg.GetComponent<Collider>());
            var modalCardCol = modalCardBg.AddComponent<BoxCollider>();
            modalCardCol.size = new Vector3(1f, 1f, 0.04f);

            Text loginTitle = Ui.Text(
                loginModalRoot.transform, "LoginTitleCanvas", new Vector3(-0.110f, 0.330f, -0.012f),
                new Vector2(360f, 62f), "手机号登录", UiType.Title, TextAnchor.MiddleLeft, FontStyle.Bold, UiColor.TextPrimary);

            var btnLoginPeek = Ui.Button(loginModalRoot.transform, "Btn_LoginPeekMr", "透视看手机", new Vector3(0.148f, 0.330f, -0.010f),
                new Vector2(0.148f, 0.058f), modalBtnBaseMat, UiButtonStyle.Secondary, UiType.Caption, modal: true);

            var btnLoginClose = Ui.CloseButton(loginModalRoot.transform, "Btn_LoginClose", new Vector3(0.276f, 0.330f, -0.010f), modalBtnBaseMat, modal: true);

            Text loginSub = Ui.Text(
                loginModalRoot.transform, "LoginSubtitleCanvas", new Vector3(0f, 0.270f, -0.012f),
                new Vector2(580f, 44f), "一步一步输入，无需摘头显", UiType.Caption, TextAnchor.MiddleLeft, FontStyle.Normal, UiColor.TextSecondary);

            var addrBox = CreateCleanQuad("LoginDisplayBox", loginModalRoot.transform, new Vector3(0f, 0.200f, -0.006f), new Vector3(0.58f, 0.082f, 1f), modalAddrMat);
            Object.DestroyImmediate(addrBox.GetComponent<Collider>());

            Text loginInputDisplay = Ui.Text(
                loginModalRoot.transform, "LoginDisplayCanvas", new Vector3(0f, 0.200f, -0.014f),
                new Vector2(572f, 74f), "+86  请输入手机号", UiType.Subtitle, TextAnchor.MiddleCenter, FontStyle.Bold, UiColor.TextPrimary);

            Text loginDot = Ui.Text(
                loginModalRoot.transform, "LoginStatusDotCanvas", new Vector3(-0.274f, 0.132f, -0.012f),
                new Vector2(48f, 40f), "●", UiType.Caption, TextAnchor.MiddleCenter, FontStyle.Normal, UiColor.TextPrimary);

            Text loginStatus = Ui.Text(
                loginModalRoot.transform, "LoginStatusCanvas", new Vector3(0.022f, 0.132f, -0.012f),
                new Vector2(530f, 44f), "请输入 11 位大陆手机号", UiType.Caption, TextAnchor.MiddleLeft, FontStyle.Normal, UiColor.TextPrimary);

            Text loginCompanionInfo = Ui.Text(
                loginModalRoot.transform, "LoginCompanionInfoCanvas", new Vector3(0f, -0.045f, -0.012f),
                new Vector2(560f, 220f), "", UiType.Caption, TextAnchor.MiddleCenter, FontStyle.Normal, UiColor.TextSecondary);
            loginCompanionInfo.gameObject.SetActive(false);

            // Shared 3-column big numeric keypad (1..9, 清空 / 0 / 退格), neutral GameObject names KeySlot_00..11
            var keypadRoot = new GameObject("LoginKeypadRoot");
            keypadRoot.transform.SetParent(loginModalRoot.transform, false);
            string[] keyLabels = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "清空", "0", "退格" };
            var keyButtons = new SpatialGlassButton[12];
            for (int r = 0; r < 4; r++)
            {
                float ky = 0.066f - r * 0.078f;
                for (int c = 0; c < 3; c++)
                {
                    int idx = r * 3 + c;
                    float kx = (c - 1) * 0.192f;
                    bool isFunc = idx == 9 || idx == 11;
                    keyButtons[idx] = Ui.Button(keypadRoot.transform, string.Format("KeySlot_{0:00}", idx), keyLabels[idx], new Vector3(kx, ky, -0.010f),
                        new Vector2(0.174f, 0.066f), modalBtnBaseMat, UiButtonStyle.Secondary, isFunc ? UiType.Caption : UiType.Subtitle, modal: true);
                }
            }

            // Single Primary CTA ("获取验证码" / "确认登录" / "退出登录" / "刷新连接")
            var btnLoginPrimary = Ui.Button(loginModalRoot.transform, "Btn_LoginPrimary", "获取验证码", new Vector3(0f, -0.256f, -0.010f),
                new Vector2(0.56f, 0.074f), modalBtnBaseMat, UiButtonStyle.Primary, UiType.Body, modal: true);

            // Secondary Row: Left ("其他方式" / "更换手机号" / "手机号登录") | Right ("取消" / "重新发送（60 秒）")
            var btnLoginSecLeft = Ui.Button(loginModalRoot.transform, "Btn_LoginSecondaryLeft", "其他方式", new Vector3(-0.148f, -0.338f, -0.010f),
                new Vector2(0.264f, 0.058f), modalBtnBaseMat, UiButtonStyle.Secondary, UiType.Caption, modal: true);

            var btnLoginSecRight = Ui.Button(loginModalRoot.transform, "Btn_LoginSecondaryRight", "取消", new Vector3(0.148f, -0.338f, -0.010f),
                new Vector2(0.264f, 0.058f), modalBtnBaseMat, UiButtonStyle.Secondary, UiType.Caption, modal: true);

            Text loginFooter = Ui.Text(
                loginModalRoot.transform, "LoginFooterCanvas", new Vector3(0f, -0.398f, -0.012f),
                new Vector2(656f, 42f), UiStrings.CloseHint + UiStrings.Sep + "背景播放与操作已暂停", UiType.Caption, TextAnchor.MiddleCenter, FontStyle.Normal, UiColor.TextSecondary);

            loginModalRoot.SetActive(false);

            // 9. 3D Floating Danmaku Overlay
            var danmakuObj = new GameObject("SpatialDanmakuLayer");
            danmakuObj.transform.SetParent(screenRoot.transform, false);
            var danmakuLayer = danmakuObj.AddComponent<SpatialDanmakuLayer>();

            // 10. Bespoke Quest 3 Spatial Viewing Environments (WarmLounge Default, DuskLake, MoonlitClouds) + Scene Picker Modal
            SpatialEnvironmentBuilder.BuiltEnvironments builtEnvs = SpatialEnvironmentBuilder.BuildAllEnvironments();

            var scenePickerRoot = new GameObject("ScenePickerModalRoot");
            scenePickerRoot.transform.position = new Vector3(0f, 1.35f, 1.45f);

            Material pickerCardMat = Ui.Panel("Mat_ScenePickerCard.mat", SpatialScenePickerModal.PickerWidthMeters / SpatialScenePickerModal.PickerHeightMeters, UiPanelStyle.Modal, UiRadius.Panel, 0.010f, true, UiLayer.Modal);
            Material pickerTileMat = Ui.Panel("Mat_ScenePickerTile.mat", 0.364f / 0.316f, UiPanelStyle.Tile, UiRadius.Card, 0.008f, false, UiLayer.ModalControl);
            // Round 5: Pure thin luminous glass active rim (zero solid interior slab!)
            Material pickerRingMat = Ui.Panel("Mat_ScenePickerActiveRing.mat", 0.376f / 0.328f, UiPanelStyle.Ring, UiRadius.Card, 0.009f, false, UiLayer.SelectionRim);

            Material wideRingMat = Ui.Panel("Mat_ScenePickerWideRing.mat", .573f/.328f, UiPanelStyle.Ring, UiRadius.Card, .009f, false, UiLayer.SelectionRim);
            Material compactRingMat = Ui.Panel("Mat_ScenePickerCompactRing.mat", .282f/.328f, UiPanelStyle.Ring, UiRadius.Card, .009f, false, UiLayer.SelectionRim);
            Material compactTileMat = Ui.Panel("Mat_ScenePickerTileCompact.mat", 0.27f / 0.316f, UiPanelStyle.Tile, UiRadius.Card, 0.008f, false, UiLayer.ModalControl);

            // Draw the check disc after the thumbnail and selection rim, before the check glyph.
            Texture2D checkBadgeTex = GetOrCreateCheckBadgeTexture();
            Material pickerBadgeMat = CreateOrLoadMaterial("Mat_ScenePickerCheckBadge.mat", "PhotonVR/SpatialVideoScreen");
            pickerBadgeMat.SetTexture("_MainTex", checkBadgeTex);
            pickerBadgeMat.SetFloat("_AspectRatio", 1.0f);
            pickerBadgeMat.SetFloat("_CornerRadius", UiRadius.Pill);
            pickerBadgeMat.SetFloat("_FeatherWidth", 0.0f);
            pickerBadgeMat.SetFloat("_FadeAlpha", 1.0f);
            pickerBadgeMat.renderQueue = UiLayer.CheckBadge;
            EditorUtility.SetDirty(pickerBadgeMat);

            var pickerBg = CreateCleanQuad("ScenePickerBackdrop", scenePickerRoot.transform, Vector3.zero, new Vector3(SpatialScenePickerModal.PickerWidthMeters, SpatialScenePickerModal.PickerHeightMeters, 1f), pickerCardMat);
            Object.DestroyImmediate(pickerBg.GetComponent<Collider>());
            var pickerCol = pickerBg.AddComponent<BoxCollider>();
            pickerCol.size = new Vector3(1f, 1f, 0.04f);

            // R16: only 真实透视 + 火星 are listed by default; the picker shrinks to one row.
            bool legacyScenes = SpatialEnvironmentCatalog.ShowLegacyScenes;
            const float CompactCardW = .27f; // R17: four cards in one row
            float pickerTitleY = legacyScenes ? .348f : .21f;
            Ui.Text(
                scenePickerRoot.transform, "ScenePickerTitleCanvas", new Vector3(-0.337f, pickerTitleY, -0.012f),
                new Vector2(460f, 52f), "观影环境", UiType.Subtitle, TextAnchor.MiddleLeft, FontStyle.Bold, UiColor.TextPrimary);
            Ui.Text(
                scenePickerRoot.transform, "ScenePickerSubCanvas", new Vector3(0.215f, pickerTitleY, -0.012f),
                new Vector2(480f, 44f), "切换场景时继续播放", UiType.Caption, TextAnchor.MiddleRight, FontStyle.Normal, UiColor.TextSecondary);

            var btnPickerClose = Ui.CloseButton(scenePickerRoot.transform, "Btn_ScenePickerClose", new Vector3(0.55f, pickerTitleY, -0.010f), modalBtnBaseMat, modal: true);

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

                var cardBtn = Ui.Button(scenePickerRoot.transform, "Btn_Scene_" + spec.Id, "", new Vector3(cx, cy, -0.008f),
                    new Vector2(cardWidth, .316f), legacyScenes ? pickerTileMat : compactTileMat, UiButtonStyle.Tile, UiType.Caption, modal: true);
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
                Ui.Text(
                    badgeRoot.transform, "CheckMark", new Vector3(0f, -0.001f, -0.004f),
                    new Vector2(44f, 44f), "✓", UiType.Caption, TextAnchor.MiddleCenter, FontStyle.Bold, UiColor.TextPrimary);
                badgeRoot.SetActive(si == 0);
                sceneBadges[si] = badgeRoot;

                // The two lower cards use wider camera crops.
                Material thumbMat = CreateOrLoadMaterial("Mat_SceneThumb_" + spec.Id + ".mat", "PhotonVR/SpatialVideoScreen");
                if (thumbShader != null) thumbMat.shader = thumbShader;
                thumbMat.SetTexture("_MainTex", builtEnvs.SceneThumbnails[si]);
                float thumbWidth = cardWidth - .0312f;
                thumbMat.SetFloat("_AspectRatio", thumbWidth / .208f);
                thumbMat.SetFloat("_CornerRadius", UiRadius.Card);
                thumbMat.SetFloat("_FeatherWidth", 0.0f);
                thumbMat.SetFloat("_FadeAlpha", 1.0f);
                thumbMat.renderQueue = UiLayer.Thumbnail;
                EditorUtility.SetDirty(thumbMat);

                var thumbQuad = CreateCleanQuad("Thumb_" + spec.Id, cardBtn.transform, new Vector3(0f, .04f, -0.006f), new Vector3(thumbWidth, .208f, 1f), thumbMat);
                Object.DestroyImmediate(thumbQuad.GetComponent<Collider>());

                Ui.Text(
                    cardBtn.transform, "Label_" + spec.Id, new Vector3(0f, -.088f, -0.008f),
                    new Vector2(204f, 40f), spec.DisplayName, UiType.Caption, TextAnchor.MiddleCenter, FontStyle.Bold, UiColor.TextPrimary);
                Ui.Text(
                    cardBtn.transform, "Sub_" + spec.Id, new Vector3(0f, -.125f, -0.008f),
                    new Vector2(248f, 36f), spec.Subtitle, UiType.Caption, TextAnchor.MiddleCenter, FontStyle.Normal, UiColor.TextSecondary);
                if (hiddenScene)
                {
                    cardBtn.gameObject.SetActive(false);
                    ringObj.SetActive(false);
                    badgeRoot.SetActive(false);
                }
            }

            // Each text layer follows its own glass and foreground controls.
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
            var browser = BuildQueuePanel(bottomDockChrome.transform);
            var danmakuPanel = BuildDanmakuPanel(bottomDockChrome.transform, moreBtnMat);
            var displaySettingsPanel = BuildDisplaySettingsPanel(bottomDockChrome.transform, moreBtnMat);
            var visualDiagPanel = BuildVisualDiagnosticPanel(bottomDockChrome.transform);
            ApplyModalTextMaterial(bottomDockChrome, moreTextMat);
            ApplyModalTextMaterial(browser.gameObject, modalTextMat);
            var fullTitleTip = browser.transform.Find("FullTitleTooltip");
            if (fullTitleTip != null)
            {
                ApplyModalTextMaterial(fullTitleTip.gameObject, CreateOrLoadUiTextMaterial("Mat_DiscoveryTooltipText.mat", UiLayer.ModalText + 4));
            }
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
            var handGestureInput = sysObj.AddComponent<XRHandGestureInputSource>();
            var handShader = Shader.Find("PhotonVR/SpatialHandVisual");
            if (handShader == null) throw new System.InvalidOperationException("Missing SpatialHandVisual shader");
            var handVisuals = camOffset.AddComponent<SpatialHandVisualController>();
            handVisuals.Configure(cam, rayInteractor, handShader);
            const string handDir = "Assets/Models/XR/Hands/";
            var leftHand = AssetDatabase.LoadAssetAtPath<GameObject>(handDir + "LeftHand.fbx");
            var rightHand = AssetDatabase.LoadAssetAtPath<GameObject>(handDir + "RightHand.fbx");
            if (leftHand == null || rightHand == null) throw new System.InvalidOperationException("Missing XR Hands FBX");
            handVisuals.SetHandModels(leftHand, rightHand);
            var hudVisibility = sysObj.AddComponent<SpatialHudVisibilityController>();
            hudVisibility.Configure(new[]
            {
                chrome.Header, chrome.Rail, bottomDockChrome, grabObj,
                cornerHandles[0].gameObject, cornerHandles[1].gameObject,
                cornerHandles[2].gameObject, cornerHandles[3].gameObject
            }, rayInteractor);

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

            Shader depthPreprocessShader = Shader.Find("PhotonVR/SpatialDepthPreprocess");
            var depth3DCtrl = screenRoot.AddComponent<PhotonVR.Rendering.Depth3D.VideoDepth3DController>();
            depth3DCtrl.Configure(screenCtrl, backend, depthPreprocessShader);
            var mattingCtrl = screenRoot.AddComponent<PhotonVR.Rendering.Depth3D.VideoMattingController>();
            mattingCtrl.Configure(screenCtrl, backend, depthPreprocessShader);
            mattingCtrl.BindDepthController(depth3DCtrl);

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
            playerCtrl.WireHandGesture(handGestureInput, btnHandGesture);
            playerCtrl.WirePlaybackSpeed(btnPlaybackSpeed);
            playerCtrl.WireMatting(mattingCtrl, btnMatting);
            playerCtrl.WireDepth3D(depth3DCtrl, btnDepth2D3D, btnDepth3DStrength, btnDepth3DConvergence);
            playerCtrl.WireVisualDiagnostic(visualDiagPanel, btnVisualDiag, advancedMenuRoot, btnAdvanced, btnAdvancedBack);
            playerCtrl.WireUpdate(btnCheckUpdate, BuildUpdateModal(sysObj, hudLayer, modalTextMat, modalBtnBaseMat));
            playerCtrl.WirePlayerBars(chrome.Home, chrome.Search, chrome.Profile, chrome.Brightness, chrome.Creator,
                chrome.Author, chrome.Likes, chrome.Replies, dismiss, browser, chrome.LightSlider,
                chrome.Header.GetComponentInChildren<PlayerAvatar>(), chrome.BrightnessLabel, chrome.BrightnessReset);
            playerCtrl.WireAmbientSliders(chrome.AmbientSlider, chrome.AmbientLabel, chrome.DimmingSlider, chrome.DimmingLabel);
            playerCtrl.WireErrorBannerActions(errorPrimary, errorSecondary);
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
                Ui.Panel("Mat_DisplaySettingsPlate.mat", w / h, UiPanelStyle.Panel, UiRadius.Panel, .002f, true, UiLayer.Hud));
            Object.DestroyImmediate(bg.GetComponent<Collider>());
            bg.AddComponent<BoxCollider>().size = new Vector3(1f, 1f, .01f);
            bg.AddComponent<SpatialHudPlate>();

            var form = new Ui.Form(root.transform, buttonMat, hitPadding: new Vector2(.006f, .012f));
            form.Label("DisplayHeading", "显示", -.34f, .414f, .30f, UiType.Title, UiColor.TextPrimary, FontStyle.Bold);
            var btnClose = form.CloseButton("DisplayClose", .452f, .414f);
            var quality = form.Button("OnlineQuality", "画质：自动", -.251f, .314f, .478f);
            var eye = form.Button("EyeResolution", "清晰度：标准 1.0×", .251f, .314f, .478f);
            var refreshSummary = form.Label("RefreshSummary", UiStrings.RefreshDetecting, 0f, .226f, .98f, UiType.Body, UiColor.TextPrimary);
            var btnRateAuto = form.Button("DisplayRateAuto", "自动", -.40f, .145f, .183f, .076f, UiType.Caption);
            var btnRate72 = form.Button("DisplayRate72", "72 Hz", -.20f, .145f, .183f, .076f, UiType.Caption);
            var btnRate80 = form.Button("DisplayRate80", "80 Hz", 0f, .145f, .183f, .076f, UiType.Caption);
            var btnRate90 = form.Button("DisplayRate90", "90 Hz", .20f, .145f, .183f, .076f, UiType.Caption);
            var btnRate120 = form.Button("DisplayRate120", "120 Hz", .40f, .145f, .183f, .076f, UiType.Caption);

            var videoSummary = form.Label("VideoSummary", "视频显示  兼容", 0f, .045f, .98f, UiType.Body, UiColor.TextPrimary);
            var btnVideoCompat = form.Button("DisplayVideoCompatible", "兼容", -.251f, -.040f, .478f, .076f, UiType.Body);
            var btnVideoComp = form.Button("DisplayVideoComposition", "合成层（实验）", .251f, -.040f, .478f, .076f, UiType.Body);

            // Phase C independent experimental toggles (default OFF; evaluated strictly at runtime)
            var btnCylinderExp = form.Button("DisplayCylinderExperimental", "曲面合成层：关", -.251f, -.140f, .478f, .070f, UiType.Caption);
            var btnLiveDirect = form.Button("DisplayLiveDirectSurface", "直播直出：关", .251f, -.140f, .478f, .070f, UiType.Caption);

            var statusNotice = form.Label("DisplayStatusNotice", "实验功能默认关闭 · 冲突或异常时自动回退兼容渲染", 0f, -.228f, .98f, UiType.Caption, UiColor.TextSecondary);
            form.Label("DisplayHint", "画质对新加载的列表生效 · 120 Hz 下每眼倍率上限为 1.10×", 0f, -.294f, .98f, UiType.Caption, UiColor.TextPrimary);
            var btnReset = form.Button("DisplayReset", "恢复默认", -.17f, -.394f, .30f, .068f, UiType.Body);
            var btnBack = form.Button("DisplayBack", "返回高级", .17f, -.394f, .30f, .068f, UiType.Body);
            panel.ConfigureQuality(quality, eye, btnRate80);
            var formatEntry = form.Button("ProjectionSettings", "投影与立体", .126f, .414f, .44f, .070f, UiType.Caption);
            var formatStatus = form.Label("ProjectionStatus", "当前格式", 0, .304f, .98f, UiType.Caption, UiColor.TextPrimary);
            var projection = form.Button("ProjectionMode", "投影模式", 0, .188f, .98f, .092f);
            var stereo = form.Button("StereoLayout", "立体格式", 0, .064f, .98f, .092f);
            var swap = form.Button("SwapEyes", "交换左右眼", -.251f, -.06f, .478f);
            var center = form.Button("PanoramaRecenter", "视角回正", .251f, -.06f, .478f);
            var rear = form.Button("PanoramaRearMR", "后方透视", 0, -.164f, .98f);
            var hint = form.Label("PanoramaHint", "点按切换格式 · 拖动画面或使用右摇杆调整全景视角", 0, -.271f, .98f, UiType.Caption, UiColor.TextPrimary);
            var notThisFormat = form.Button("NotThisFormat", "不是此格式", -.334f, -.39f, .312f);
            var autoFormat = form.Button("ProjectionAuto", "恢复自动识别", 0f, -.39f, .312f);
            var returnDisplay = form.Button("ProjectionBack", "返回显示", .334f, -.39f, .312f);
            panel.ConfigureProjection(formatEntry, formatStatus, projection, stereo, swap, center, rear, hint, autoFormat, returnDisplay, bg.transform, btnClose, notThisFormat);

            panel.Configure(
                refreshSummary, videoSummary, statusNotice,
                btnRateAuto, btnRate72, btnRate90, btnRate120,
                btnVideoCompat, btnVideoComp,
                btnReset, btnBack, btnClose,
                btnCylinderExp, btnLiveDirect);
            root.SetActive(false);
            return panel;
        }

        internal static GameObject CreateCleanQuad(string name, Transform parent, Vector3 localPos, Vector3 localScale, Material mat)
        {
            var obj = GameObject.CreatePrimitive(PrimitiveType.Quad);
            obj.name = name;
            obj.transform.SetParent(parent, false);
            obj.transform.localPosition = localPos;
            obj.transform.localScale = localScale;
            obj.GetComponent<MeshRenderer>().sharedMaterial = mat;
            return obj;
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

        internal static Material CreateOrLoadMaterial(string fileName, string shaderName)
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
                    Color core = UiColor.TextOnPrimary;
                    Color rim = UiColor.Accent;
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
