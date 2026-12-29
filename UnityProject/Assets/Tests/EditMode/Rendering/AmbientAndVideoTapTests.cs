using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using PhotonVR.Core;
using PhotonVR.Rendering;
using PhotonVR.UI;
using UnityEngine;
using UnityEngine.XR;

namespace PhotonVR.Tests.Rendering
{
    public sealed class AmbientAndVideoTapTests
    {
        [Test]
        public void MinimalPlayer_HiddenHudOrModal_DeactivatesAllCornerColliders()
        {
            var scene = EditorSceneManager.OpenPreviewScene("Assets/Scenes/MinimalPlayer.unity");
            try
            {
                var roots = scene.GetRootGameObjects();
                var hud = roots.SelectMany(r => r.GetComponentsInChildren<SpatialHudVisibilityController>(true)).Single();
                var corners = roots.SelectMany(r => r.GetComponentsInChildren<SpatialCornerHandle>(true)).ToArray();
                Assert.AreEqual(4, corners.Length);
                void AssertCorners(bool active)
                {
                    foreach (var corner in corners)
                    {
                        var box = corner.GetComponent<BoxCollider>();
                        Assert.AreEqual(active, box.gameObject.activeInHierarchy, corner.name);
                        if (active) Assert.IsTrue(box.enabled, corner.name);
                    }
                }

                AssertCorners(true);
                hud.SetModalOverlayActive(true);
                AssertCorners(false);
                hud.SetModalOverlayActive(false);
                AssertCorners(true);
                hud.RequestManualHide("test", false);
                hud.TickVisibility(false, 0.2f);
                Assert.IsTrue(hud.IsHidden);
                AssertCorners(false);
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [Test]
        public void Tap_IncludesRadiusAndTimeLimits_WithoutPreview()
        {
            var gesture = new VideoSwipeGesture();
            gesture.Begin(1);
            Assert.Zero(gesture.Sample(0, .030f, 1.38));
            Assert.IsTrue(gesture.IsTap);
            Assert.IsFalse(gesture.HasEnteredDragPreview);
            Assert.Zero(gesture.Offset);
            Assert.Zero(gesture.Velocity);
            gesture.Sample(0, 0, 1.381);
            Assert.IsFalse(gesture.IsTap);
            Assert.IsFalse(gesture.HasEnteredDragPreview);
        }

        [TestCase(.031f, 0f)]
        [TestCase(0f, -.031f)]
        [TestCase(.022f, .022f)]
        [TestCase(.20f, .10f)]
        public void DriftOutsideTap_IsStickyWithoutVerticalPreview(float x, float y)
        {
            var gesture = new VideoSwipeGesture();
            gesture.Begin(0);
            Assert.Zero(gesture.Sample(x, y, .07));
            Assert.Zero(gesture.Sample(0, 0, .11));
            Assert.IsFalse(gesture.IsTap);
            Assert.IsFalse(gesture.HasEnteredDragPreview);
        }

        [Test]
        public void Drag_CannotBecomeTapAfterReturningToOrigin_ResetsOnNextPress()
        {
            var gesture = new VideoSwipeGesture();
            gesture.Begin(0);
            Assert.Zero(gesture.Sample(0, -.032f, .05));
            Assert.IsTrue(gesture.HasEnteredDragPreview);
            Assert.AreEqual(-1, gesture.Sample(0, -.22f, .1));
            gesture.Sample(0, 0, .16);
            Assert.IsFalse(gesture.IsTap);
            Assert.IsTrue(gesture.HasEnteredDragPreview);
            gesture.Begin(.2);
            Assert.IsTrue(gesture.IsTap);
            Assert.IsFalse(gesture.HasEnteredDragPreview);
        }

        [Test]
        public void Ray_TapAndCancelNeverNotifyComposition_DragNotifiesOnceEachWay()
        {
            var root = new GameObject("tap-test");
            root.SetActive(false);
            try
            {
                var screen = root.AddComponent<SpatialScreenController>();
                var pointer = root.AddComponent<SpatialRayInteractor>();
                pointer.Configure(null, screen, null);
                int changes = 0, taps = 0, swipes = 0;
                screen.SwipePreviewChanged += _ => changes++;
                pointer.VideoTapRequested += () => taps++;
                pointer.VideoSwipeRequested += direction => swipes += direction;
                var ray = new Ray(Vector3.back, Vector3.forward);
                pointer.BeginVideoSwipe(Vector3.zero, XRNode.RightHand);
                pointer.TrackVideoSwipe(ray, false);
                Assert.IsTrue(pointer.IsVideoPressPending);
                pointer.TrackVideoSwipe(ray, true);
                pointer.TrackVideoSwipe(ray, true);
                pointer.BeginVideoSwipe(Vector3.zero, XRNode.RightHand);
                pointer.ForceCancelActiveInteraction();
                Assert.AreEqual(1, taps);
                Assert.Zero(changes);
                Assert.Zero(swipes);
                screen.GetCurrentSizeMeters(out _, out float height);
                pointer.BeginVideoSwipe(Vector3.zero, XRNode.LeftHand);
                var drag = new Ray(Vector3.back + Vector3.up * (.25f * height), Vector3.forward);
                pointer.TrackVideoSwipe(drag, false);
                Assert.IsTrue(screen.IsSwipePreviewActive);
                pointer.TrackVideoSwipe(drag, true);
                Assert.IsFalse(screen.IsSwipePreviewActive);
                Assert.AreEqual(2, changes);
                Assert.AreEqual(1, swipes);
                Assert.AreEqual(1, taps);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase(30)]
        [TestCase(60)]
        [TestCase(90)]
        [TestCase(120)]
        public void Sampling_SkipsPreserveTimeAndRealDelta(int videoFps)
        {
            double last = -1;
            int count = 0;
            for (int i = 0; i < videoFps; i++)
            {
                double previous = last, now = (double)i / videoFps;
                if (!AmbientLightSampler.TryGetSampleDelta(now, ref last, false, out float dt))
                {
                    Assert.AreEqual(previous, last);
                    continue;
                }
                if (previous >= 0) Assert.AreEqual(now - previous, dt, 1e-6);
                Assert.AreEqual(now, last);
                count++;
            }
            Assert.That(count, Is.InRange(15, 20));
        }

        [Test]
        public void Sampling_ForcedRefreshBypassesInterval_LongStallClamps()
        {
            double last = 1;
            Assert.IsTrue(AmbientLightSampler.TryGetSampleDelta(1.001, ref last, true, out _));
            Assert.AreEqual(1.001, last);
            Assert.IsTrue(AmbientLightSampler.TryGetSampleDelta(2, ref last, false, out float dt));
            Assert.AreEqual(.25f, dt);
        }

        [TestCase(AmbientGlowMode.Off, 1.5f, 0f)]
        [TestCase(AmbientGlowMode.Soft, .75f, .3f)]
        [TestCase(AmbientGlowMode.Standard, 1.25f, 1.25f)]
        [TestCase(AmbientGlowMode.Standard, 2f, 1.5f)]
        [TestCase(AmbientGlowMode.Soft, -1f, 0f)]
        public void Light_ProfileModeAndClampedIntensityScaleTogether(AmbientGlowMode mode, float intensity, float expected)
        {
            var profile = new SpatialEdgeProfile { NearIntensity = .85f, FarIntensity = .38f, SoftModeScale = .4f };
            Vector3 light = AmbientLightSampler.ResolveIntensities(profile, mode, intensity);
            Assert.AreEqual(.85f * expected, light.x, 1e-6f);
            Assert.AreEqual(.38f * expected, light.y, 1e-6f);
            Assert.AreEqual(expected, light.z, 1e-6f);
        }
    }
}
