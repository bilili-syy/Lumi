using System;
using System.Collections.Generic;
using NUnit.Framework;
using PhotonVR.XR;
using PhotonVR.UI;
using PhotonVR.Rendering;

namespace PhotonVR.Tests.XR
{
    [TestFixture]
    public sealed class DisplayRefreshRateControllerTests
    {
        private sealed class FakeRefreshRateDriver : IDisplayRefreshRateDriver
        {
            public string DriverName { get { return "FakeQuestRefreshDriver"; } }
            public bool IsControlSupported { get; set; } = true;
            public string UnsupportedReason { get; set; } = "fake_unsupported";

            public bool SessionReady { get; set; } = true;
            public int SessionToken { get; set; } = 1;

            public bool EnumerateSucceeds { get; set; } = true;
            public string EnumerateReason { get; set; } = "ok";
            public float[] SupportedRates { get; set; } = { 72f, 80f, 90f, 120f };

            public bool ActualReadable { get; set; } = true;
            public float ActualHz { get; set; } = 72f;

            public Func<float, bool> RequestHandler { get; set; }
            public bool AcceptRequestsByDefault { get; set; } = true;
            public string RejectReason { get; set; } = "runtime_rejected";

            public int EnumerateCallCount { get; private set; }
            public int RequestCallCount { get; private set; }
            public int ReadActualCallCount { get; private set; }
            public readonly List<float> RequestedRates = new List<float>();

            public bool TryGetSessionState(out bool isSessionReady, out int sessionToken)
            {
                isSessionReady = SessionReady;
                sessionToken = SessionToken;
                return true;
            }

            public bool TryGetSupportedRefreshRates(out float[] supportedRatesHz, out string reason)
            {
                EnumerateCallCount++;
                if (!EnumerateSucceeds)
                {
                    supportedRatesHz = Array.Empty<float>();
                    reason = EnumerateReason;
                    return false;
                }

                supportedRatesHz = SupportedRates != null ? (float[])SupportedRates.Clone() : Array.Empty<float>();
                reason = EnumerateReason;
                return true;
            }

            public bool TryRequestRefreshRate(float exactEnumeratedHz, out string reason)
            {
                RequestCallCount++;
                RequestedRates.Add(exactEnumeratedHz);
                bool accepted = RequestHandler != null
                    ? RequestHandler(exactEnumeratedHz)
                    : AcceptRequestsByDefault;
                reason = accepted ? "ok" : RejectReason;
                return accepted;
            }

            public bool TryGetActualRefreshRate(out float actualHz, out string reason)
            {
                ReadActualCallCount++;
                if (!ActualReadable)
                {
                    actualHz = 0f;
                    reason = "readback_unavailable";
                    return false;
                }

                actualHz = ActualHz;
                reason = "ok";
                return true;
            }
        }

        private static DisplayRefreshRateController AutoController(FakeRefreshRateDriver driver)
        {
            var controller = new DisplayRefreshRateController(driver, new DisplayRefreshRateOptions
            {
                DeviceProfileName = "Quest 3", VerifiedAuto90DeviceProfiles = new[] { "Quest 3" }
            });
            controller.Initialize(RefreshRatePreference.Auto);
            return controller;
        }

        [TestCase(23.976f, true, 72)]
        [TestCase(24f, true, 72)]
        [TestCase(25f, true, 100)]
        [TestCase(29.97f, true, 90)]
        [TestCase(30f, false, 90)]
        [TestCase(50f, false, 100)]
        [TestCase(59.94f, true, 120)]
        [TestCase(60f, false, 90)]
        [TestCase(60f, true, 120)]
        public void VideoCadence_UsesSupportedMultiples(float fps, bool healthy, int expected)
        {
            var driver = new FakeRefreshRateDriver { ActualHz = 90f, SupportedRates = new[] { 72f, 89.94f, 100f, 119.88f } };
            var c = AutoController(driver);
            Assert.AreEqual(expected, c.MatchVideoRate(fps, healthy));
            for (int i = 0; i < 21; i++) c.ObserveVideo(1, fps, healthy, 0.1f);
            Assert.AreEqual(expected == 120 ? 119.88f : expected == 90 ? 89.94f : expected, c.RequestedHz.Value, 0.001f);
        }

        [Test]
        public void VideoCadence_FallbackAndStableWindow_ResetOnSwitch_ManualWins()
        {
            var driver = new FakeRefreshRateDriver { ActualHz = 90f };
            var c = AutoController(driver);
            Assert.AreEqual(90, c.MatchVideoRate(50, true));
            for (int i = 0; i < 36; i++) c.ObserveVideo(i / 12, 24, true, 0.1f);
            Assert.AreEqual(0, driver.RequestCallCount);
            for (int i = 0; i < 10; i++) c.ObserveVideo(2, 23.976f, true, 0.1f);
            Assert.AreEqual(72f, driver.RequestedRates[0]);
            driver.ActualHz = 72f;
            c.Tick(0.1f);
            for (int i = 0; i < 25; i++) c.ObserveVideo(3, 30, false, 0.1f);
            Assert.AreEqual(1, driver.RequestCallCount);
            c.SetPreference(RefreshRatePreference.Hz80);
            for (int i = 0; i < 150; i++) c.ObserveVideo(4, 60, true, 0.1f);
            CollectionAssert.AreEqual(new[] { 72f, 80f }, driver.RequestedRates);
            driver.SupportedRates = new[] { 72f };
            c = AutoController(driver);
            Assert.AreEqual(72, c.MatchVideoRate(25, true));
            Assert.AreEqual(72, c.MatchVideoRate(60, true));
        }

        [Test]
        public void VideoCadence_OverBudgetLeaves120AndPreventsImmediateRetry()
        {
            var driver = new FakeRefreshRateDriver { ActualHz = 90f };
            var c = AutoController(driver);
            for (int i = 0; i < 21; ++i) c.ObserveVideo(1, 60, true, 0.1f);
            driver.ActualHz = 120f;
            c.Tick(0.1f);
            for (int i = 0; i < 12; ++i) c.ObserveVideo(1, 60, false, 0.1f);
            driver.ActualHz = 90f;
            c.Tick(0.1f);
            for (int i = 0; i < 100; ++i) c.ObserveVideo(1, 60, true, 0.1f);
            CollectionAssert.AreEqual(new[] { 120f, 90f }, driver.RequestedRates);
        }

        [Test]
        public void VideoCadence_DirectSurfaceWithoutCounters_DoesNotKeepOld120()
        {
            var driver = new FakeRefreshRateDriver { ActualHz = 90f };
            var c = AutoController(driver);
            for (int i = 0; i < 21; ++i) c.ObserveVideo(1, 60, true, 0.1f);
            driver.ActualHz = 120f;
            c.Tick(0.1f);
            for (int i = 0; i < 15; ++i) c.ObserveVideo(2, 0, false, 0.1f);
            Assert.AreEqual(1, driver.RequestCallCount);
            for (int i = 0; i < 17; ++i) c.ObserveVideo(2, 0, false, 0.1f);
            CollectionAssert.AreEqual(new[] { 120f, 90f }, driver.RequestedRates);
        }

        private sealed class MemoryStorage : Dictionary<string, int>, IDisplaySettingsStorage
        {
            public bool HasKey(string key) => ContainsKey(key);
            public int GetInt(string key, int fallback) => TryGetValue(key, out int value) ? value : fallback;
            public void SetInt(string key, int value) => this[key] = value;
            public void DeleteKey(string key) => Remove(key);
            public void Save() { }
        }

        [Test]
        public void QualityAnd80Hz_RoundTrip_120CapNeverOverwritesPreference()
        {
            var storage = new MemoryStorage();
            var store = new DisplaySettingsStore(storage);
            Assert.AreEqual(EyeResolution.High, store.LoadEyeResolution(true));
            Assert.AreEqual(EyeResolution.Standard, store.LoadEyeResolution(false));
            Assert.AreEqual(VideoDisplayMode.Compatible, store.LoadVideoDisplayMode());
            store.SaveQuality(OnlineVideoQuality.Prefer4K);
            store.SaveEyeResolution(EyeResolution.Ultra);
            store.SaveRefreshRatePreference(RefreshRatePreference.Hz80);
            store = new DisplaySettingsStore(storage);
            Assert.AreEqual(RefreshRatePreference.Hz80, store.LoadRefreshRatePreference());
            Assert.AreEqual(OnlineVideoQuality.Prefer4K, store.LoadQuality());
            Assert.AreEqual(1.10f, DisplaySettingsStore.EyeScale(store.LoadEyeResolution(true), true));
            Assert.AreEqual(1.25f, DisplaySettingsStore.EyeScale(store.LoadEyeResolution(true), false));
            store.ResetToDefaults();
            Assert.AreEqual(OnlineVideoQuality.Auto, store.LoadQuality());
            Assert.AreEqual(EyeResolution.High, store.LoadEyeResolution(true));
        }

        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(false, false)]
        public void LayerSharpness_NoDoubleFiltering(bool sharpening, bool supersampling)
        {
            var mesh = VideoVisualParams.CreateDefault();
            mesh.Sharpness = 0.7f;
            var baked = mesh;
            baked.ApplyLayerFilters(sharpening, supersampling);
            Assert.AreEqual(sharpening ? 0f : 0.7f, baked.Sharpness);
            Assert.AreEqual(!supersampling, baked.UseMipChain);
            Assert.AreEqual(0.7f, mesh.Sharpness);
        }

        [Test]
        public void InitialCapabilities_NeverTreat72HzAsMeasuredActualRate()
        {
            var caps = new XRPlatformCapabilities();
            Assert.AreEqual(0f, caps.RefreshRateHz, 0.001f);
            Assert.IsFalse(caps.HasMeasuredRefreshRate);
            Assert.IsFalse(caps.RefreshRateControlSupported);

            var editorAdapter = new EditorXRPlatformAdapter();
            Assert.AreEqual(0f, editorAdapter.Capabilities.RefreshRateHz, 0.001f);
            Assert.IsFalse(editorAdapter.Capabilities.HasMeasuredRefreshRate);
            Assert.IsNotNull(editorAdapter.RefreshRateController);
            Assert.IsNull(editorAdapter.RefreshRateController.ActualHz);
            Assert.AreEqual("刷新率  自动 · 当前 未知", editorAdapter.RefreshRateController.FormatDisplaySummary());

            var questAdapter = new MetaQuestPlatformAdapter();
            Assert.AreEqual(0f, questAdapter.Capabilities.RefreshRateHz, 0.001f);
            Assert.IsFalse(questAdapter.Capabilities.HasMeasuredRefreshRate);
            Assert.IsNotNull(questAdapter.RefreshRateController);
            Assert.IsNull(questAdapter.RefreshRateController.ActualHz);

            var picoAdapter = new PicoXRPlatformAdapter();
            Assert.AreEqual(0f, picoAdapter.Capabilities.RefreshRateHz, 0.001f);
            Assert.IsFalse(picoAdapter.Capabilities.HasMeasuredRefreshRate);
            Assert.IsNotNull(picoAdapter.RefreshRateController);
            Assert.IsNull(picoAdapter.RefreshRateController.ActualHz);
        }

        [Test]
        public void WaitForSessionReady_DefersEnumerationAndRequestsUntilRunning()
        {
            var driver = new FakeRefreshRateDriver
            {
                SessionReady = false,
                SessionToken = 0,
                ActualHz = 72f
            };
            var controller = new DisplayRefreshRateController(driver);

            controller.Initialize(RefreshRatePreference.Hz90);

            Assert.AreEqual(RefreshRateRequestState.WaitingForSession, controller.State);
            Assert.AreEqual(0, driver.EnumerateCallCount);
            Assert.AreEqual(0, driver.RequestCallCount);
            Assert.IsNull(controller.ActualHz);
            Assert.IsNull(controller.RequestedHz);
            Assert.IsFalse(controller.IsAvailableOnPlatform);

            for (int i = 0; i < 10; i++)
            {
                controller.Tick(0.05f);
            }
            Assert.AreEqual(0, driver.EnumerateCallCount);
            Assert.AreEqual(0, driver.RequestCallCount);

            driver.SessionReady = true;
            driver.SessionToken = 1;
            controller.Tick(0.016f);

            Assert.AreEqual(1, driver.EnumerateCallCount);
            Assert.AreEqual(1, driver.RequestCallCount);
            Assert.AreEqual(90f, driver.RequestedRates[0], 0.0001f);
            Assert.AreEqual(RefreshRateRequestState.Requesting, controller.State);
            Assert.IsTrue(controller.IsAvailableOnPlatform);

            // Also verify case where feature is configured pre-session (WaitingForSession),
            // then runtime starts WITHOUT XR_FB_display_refresh_rate enabled -> exits WaitingForSession cleanly.
            var extDisabledDriver = new FakeRefreshRateDriver
            {
                SessionReady = false,
                SessionToken = 0,
                IsControlSupported = true,
                UnsupportedReason = "xr_fb_display_refresh_rate_disabled",
                ActualReadable = true,
                ActualHz = 72f
            };
            var extDisabledController = new DisplayRefreshRateController(extDisabledDriver);
            extDisabledController.Initialize(RefreshRatePreference.Hz90);
            Assert.AreEqual(RefreshRateRequestState.WaitingForSession, extDisabledController.State);

            extDisabledDriver.SessionReady = true;
            extDisabledDriver.SessionToken = 1;
            extDisabledDriver.IsControlSupported = false;
            extDisabledController.Tick(0.016f);

            Assert.AreEqual(0, extDisabledDriver.EnumerateCallCount);
            Assert.AreEqual(0, extDisabledDriver.RequestCallCount);
            Assert.AreEqual(RefreshRateRequestState.PreferenceUnsupported, extDisabledController.State);
            Assert.AreEqual("xr_fb_display_refresh_rate_disabled", extDisabledController.FallbackReason);
            Assert.AreEqual(RefreshRatePreference.Hz90, extDisabledController.Preference);
            Assert.AreEqual(72f, extDisabledController.ActualHz.Value, 0.001f);
        }

        [Test]
        public void FloatMatchingTolerance_PassesExactEnumeratedFloat_AndDisablesUnlistedRates()
        {
            var driver = new FakeRefreshRateDriver
            {
                SupportedRates = new[] { 71.999f, 80.0f, 89.94f, 119.88f },
                ActualHz = 71.999f
            };
            var controller = new DisplayRefreshRateController(driver);
            controller.Initialize(RefreshRatePreference.Auto);

            Assert.IsTrue(controller.IsRateSupported(RefreshRatePreference.Auto));
            Assert.IsTrue(controller.IsRateSupported(RefreshRatePreference.Hz72));
            Assert.IsTrue(controller.IsRateSupported(RefreshRatePreference.Hz90));
            Assert.IsTrue(controller.IsRateSupported(RefreshRatePreference.Hz120));

            RefreshRateOptionState opt72 = controller.GetOptionState(RefreshRatePreference.Hz72);
            RefreshRateOptionState opt90 = controller.GetOptionState(RefreshRatePreference.Hz90);
            RefreshRateOptionState opt120 = controller.GetOptionState(RefreshRatePreference.Hz120);
            Assert.AreEqual(71.999f, opt72.MatchedHardwareHz.Value, 0.0001f);
            Assert.IsFalse(opt72.IsExperimental);
            Assert.AreEqual(89.94f, opt90.MatchedHardwareHz.Value, 0.0001f);
            Assert.IsTrue(opt90.IsExperimental);
            Assert.AreEqual(119.88f, opt120.MatchedHardwareHz.Value, 0.0001f);
            Assert.IsTrue(opt120.IsExperimental);

            controller.SetPreference(RefreshRatePreference.Hz90);
            Assert.AreEqual(1, driver.RequestCallCount);
            Assert.AreEqual(89.94f, driver.RequestedRates[0], 0.00001f, "Must pass exact enumerated float value");

            controller.SetPreference(RefreshRatePreference.Hz120);
            Assert.AreEqual(2, driver.RequestCallCount);
            Assert.AreEqual(119.88f, driver.RequestedRates[1], 0.00001f, "Must pass exact enumerated float value");

            // Out-of-tolerance rate (89.2f is 0.8 Hz away from 90 Hz > 0.5 Hz tolerance) must be disabled
            var narrowDriver = new FakeRefreshRateDriver
            {
                SupportedRates = new[] { 72.0f, 89.2f },
                ActualHz = 72.0f
            };
            var narrowController = new DisplayRefreshRateController(narrowDriver);
            narrowController.Initialize(RefreshRatePreference.Hz90);

            Assert.IsTrue(narrowController.IsRateSupported(RefreshRatePreference.Hz72));
            Assert.IsFalse(narrowController.IsRateSupported(RefreshRatePreference.Hz90));
            Assert.IsFalse(narrowController.IsRateSupported(RefreshRatePreference.Hz120));
            Assert.AreEqual(0, narrowDriver.RequestCallCount);
            Assert.AreEqual(RefreshRatePreference.Hz90, narrowController.Preference, "Preference must be preserved");
            Assert.AreEqual(RefreshRateRequestState.PreferenceUnsupported, narrowController.State);
            Assert.AreEqual("刷新率  90 Hz · 当前 72 Hz", narrowController.FormatDisplaySummary());
        }

        [Test]
        public void EmptyListAndEnumerationFailure_KeepSystemSettingAndDisableManualOptions()
        {
            // Empty list
            var emptyDriver = new FakeRefreshRateDriver
            {
                EnumerateSucceeds = true,
                SupportedRates = Array.Empty<float>(),
                ActualReadable = true,
                ActualHz = 72f
            };
            var emptyController = new DisplayRefreshRateController(emptyDriver);
            emptyController.Initialize(RefreshRatePreference.Hz90);

            Assert.AreEqual(0, emptyDriver.RequestCallCount);
            Assert.IsFalse(emptyController.IsAvailableOnPlatform);
            Assert.IsTrue(emptyController.IsRateSupported(RefreshRatePreference.Auto));
            Assert.IsFalse(emptyController.IsRateSupported(RefreshRatePreference.Hz72));
            Assert.IsFalse(emptyController.IsRateSupported(RefreshRatePreference.Hz90));
            Assert.IsFalse(emptyController.IsRateSupported(RefreshRatePreference.Hz120));
            Assert.AreEqual(RefreshRatePreference.Hz90, emptyController.Preference);
            Assert.AreEqual(RefreshRateRequestState.PreferenceUnsupported, emptyController.State);
            Assert.AreEqual(72f, emptyController.ActualHz.Value, 0.001f);

            // Enumeration failure + unreadable actual rate
            var failDriver = new FakeRefreshRateDriver
            {
                EnumerateSucceeds = false,
                EnumerateReason = "enumerate_failed",
                ActualReadable = false
            };
            var failController = new DisplayRefreshRateController(failDriver);
            failController.Initialize(RefreshRatePreference.Auto);

            Assert.AreEqual(0, failDriver.RequestCallCount);
            Assert.IsFalse(failController.IsAvailableOnPlatform);
            Assert.AreEqual(RefreshRateRequestState.Unsupported, failController.State);
            Assert.IsNull(failController.ActualHz);
            Assert.AreEqual("刷新率  自动 · 当前 未知", failController.FormatDisplaySummary());
        }

        [Test]
        public void ReadbackConfirmationWithinTolerance_NeverReRequestsEveryFrame()
        {
            var driver = new FakeRefreshRateDriver { ActualHz = 72f };
            var controller = new DisplayRefreshRateController(driver);
            controller.Initialize(RefreshRatePreference.Auto);

            controller.SetPreference(RefreshRatePreference.Hz90);
            Assert.AreEqual(1, driver.RequestCallCount);
            Assert.AreEqual(RefreshRateRequestState.Requesting, controller.State);
            Assert.IsTrue(controller.IsRequestInFlight);

            // Subsequent frames still at 72 Hz
            for (int i = 0; i < 10; i++)
            {
                controller.Tick(0.05f);
            }
            Assert.AreEqual(1, driver.RequestCallCount);
            Assert.AreEqual(RefreshRateRequestState.Requesting, controller.State);

            // Runtime settles within 0.5 Hz tolerance (89.6 Hz vs 90.0 Hz)
            driver.ActualHz = 89.6f;
            controller.Tick(0.016f);

            Assert.AreEqual(RefreshRateRequestState.Confirmed, controller.State);
            Assert.IsFalse(controller.IsRequestInFlight);
            Assert.AreEqual(90f, controller.LastConfirmedHz.Value, 0.001f);
            Assert.AreEqual(89.6f, controller.ActualHz.Value, 0.001f);

            // 120 more frames must NEVER re-issue TryRequestRefreshRate
            for (int i = 0; i < 120; i++)
            {
                controller.Tick(0.016f);
            }
            Assert.AreEqual(1, driver.RequestCallCount, "Must never re-request refresh rate every frame");
        }

        [Test]
        public void RequestRejected_RestoresPreviousConfirmedRate_AndFallsBackToSystemIfRestoreFails()
        {
            var driver = new FakeRefreshRateDriver { ActualHz = 72f };
            var controller = new DisplayRefreshRateController(driver);
            controller.Initialize(RefreshRatePreference.Auto);

            // Confirm 90 Hz first
            controller.SetPreference(RefreshRatePreference.Hz90);
            driver.ActualHz = 90f;
            controller.Tick(0.05f);
            Assert.AreEqual(RefreshRateRequestState.Confirmed, controller.State);
            Assert.AreEqual(90f, controller.LastConfirmedHz.Value, 0.001f);

            // Request 120 Hz -> rejected AND actual rate drifted to 60 Hz -> must restore 90 Hz
            driver.ActualHz = 60f;
            driver.RequestHandler = hz => Math.Abs(hz - 120f) > 0.1f; // reject 120, accept 90 restore
            controller.SetPreference(RefreshRatePreference.Hz120);

            Assert.AreEqual(3, driver.RequestCallCount); // 90 initial + 120 rejected + 90 restore
            Assert.AreEqual(120f, driver.RequestedRates[1], 0.001f);
            Assert.AreEqual(90f, driver.RequestedRates[2], 0.001f);
            Assert.AreEqual(RefreshRateRequestState.Requesting, controller.State);

            // Restore readback confirms 90 Hz
            driver.ActualHz = 90f;
            controller.Tick(0.05f);
            Assert.AreEqual(RefreshRateRequestState.Rejected, controller.State);
            Assert.AreEqual("rejected_restored_previous", controller.FallbackReason);
            Assert.IsFalse(string.IsNullOrEmpty(controller.StatusMessage));

            // Now reject BOTH 120 and restore 90 -> must hand back to system with status message
            driver.ActualReadable = false;
            driver.RequestHandler = _ => false;
            controller.SetPreference(RefreshRatePreference.Hz120);

            Assert.AreEqual(RefreshRateRequestState.FallbackToSystem, controller.State);
            Assert.IsNull(controller.RequestedHz);
            Assert.AreEqual("recovery_rejected_fallback_system", controller.FallbackReason);
            Assert.IsFalse(string.IsNullOrEmpty(controller.StatusMessage));

            int requestsAfterFallback = driver.RequestCallCount;
            for (int i = 0; i < 30; i++)
            {
                controller.Tick(0.1f);
            }
            Assert.AreEqual(requestsAfterFallback, driver.RequestCallCount, "No retry loop after fallback to system");
        }

        [Test]
        public void ReadbackTimeout_RestoresPreviousOrFallsBackToSystemWithoutLooping()
        {
            var driver = new FakeRefreshRateDriver { ActualHz = 72f };
            var controller = new DisplayRefreshRateController(driver);
            controller.Initialize(RefreshRatePreference.Auto);
            // Baseline 72f was observed and recorded as LastConfirmedHz
            Assert.AreEqual(72f, controller.LastConfirmedHz.Value, 0.001f);

            // Request 90 Hz; accepted, but readback becomes unreadable
            driver.ActualReadable = false;
            controller.SetPreference(RefreshRatePreference.Hz90);
            Assert.AreEqual(RefreshRateRequestState.Requesting, controller.State);

            // Just before 2.0s timeout -> still requesting
            controller.Tick(1.9f);
            Assert.AreEqual(RefreshRateRequestState.Requesting, controller.State);
            Assert.AreEqual(1, driver.RequestCallCount);

            // Cross 2.0s timeout -> re-queries and issues ONE restore request for 72 Hz
            controller.Tick(0.2f);
            Assert.AreEqual(2, driver.RequestCallCount);
            Assert.AreEqual(72f, driver.RequestedRates[1], 0.001f);
            Assert.AreEqual(RefreshRateRequestState.Requesting, controller.State);

            // Restore also times out after 2.0s -> FallbackToSystem, never retries again
            controller.Tick(2.1f);
            Assert.AreEqual(RefreshRateRequestState.FallbackToSystem, controller.State);
            Assert.IsNull(controller.RequestedHz);
            Assert.AreEqual("recovery_timeout_fallback_system", controller.FallbackReason);
            Assert.IsFalse(string.IsNullOrEmpty(controller.StatusMessage));

            for (int i = 0; i < 50; i++)
            {
                controller.Tick(0.1f);
            }
            Assert.AreEqual(2, driver.RequestCallCount, "Must not loop recovery after recovery timeout");
        }

        [Test]
        public void StaleAndSupersededResponses_FastClicksNeverOverwriteNewerPreference()
        {
            var driver = new FakeRefreshRateDriver { ActualHz = 72f };
            var controller = new DisplayRefreshRateController(driver);
            controller.Initialize(RefreshRatePreference.Auto);

            controller.SetPreference(RefreshRatePreference.Hz90);
            int gen90 = controller.ActiveGeneration;

            controller.SetPreference(RefreshRatePreference.Hz120);
            int gen120 = controller.ActiveGeneration;

            controller.SetPreference(RefreshRatePreference.Hz72);
            int gen72 = controller.ActiveGeneration;

            // Note: ActualHz is already 72f, so let's test when ActualHz is 80f (in-flight for 72)
            driver.ActualHz = 80f;
            controller.SetPreference(RefreshRatePreference.Hz90);
            gen90 = controller.ActiveGeneration;
            controller.Tick(0.4f);

            controller.SetPreference(RefreshRatePreference.Hz120);
            gen120 = controller.ActiveGeneration;
            controller.Tick(0.2f);

            controller.SetPreference(RefreshRatePreference.Hz72);
            gen72 = controller.ActiveGeneration;

            Assert.Greater(gen120, gen90);
            Assert.Greater(gen72, gen120);
            Assert.AreEqual(RefreshRatePreference.Hz72, controller.Preference);
            Assert.AreEqual(RefreshRateRequestState.Requesting, controller.State);

            // Late responses from superseded generations MUST be ignored
            Assert.IsFalse(controller.TryApplyReadbackForGeneration(gen90, 90f));
            Assert.IsFalse(controller.TryApplyReadbackForGeneration(gen120, 120f));
            Assert.AreEqual(RefreshRatePreference.Hz72, controller.Preference);
            Assert.AreEqual(RefreshRateRequestState.Requesting, controller.State);

            // Even if runtime transiently reports 90 Hz from older transition, gen72 must NOT confirm
            driver.ActualHz = 90f;
            controller.Tick(0.1f);
            Assert.AreEqual(RefreshRateRequestState.Requesting, controller.State);

            // Once 72.1 Hz arrives for current generation -> confirms cleanly
            Assert.IsTrue(controller.TryApplyReadbackForGeneration(gen72, 72.1f));
            Assert.AreEqual(RefreshRateRequestState.Confirmed, controller.State);
            Assert.AreEqual(RefreshRatePreference.Hz72, controller.Preference);

            // Fast click to Auto cancels in-flight manual request so old timeout never fires
            driver.ActualHz = 72f;
            controller.SetPreference(RefreshRatePreference.Hz120);
            Assert.IsTrue(controller.IsRequestInFlight);
            controller.SetPreference(RefreshRatePreference.Auto);
            Assert.IsFalse(controller.IsRequestInFlight);
            Assert.AreEqual(RefreshRateRequestState.Idle, controller.State);
            Assert.IsNull(controller.RequestedHz);

            controller.Tick(5.0f);
            Assert.AreEqual(RefreshRateRequestState.Idle, controller.State);
            Assert.AreEqual(RefreshRatePreference.Auto, controller.Preference);
        }

        [Test]
        public void AutoPolicy_KeepsSystemByDefault_Prefers90OnlyOnVerifiedProfile_NeverAuto120()
        {
            // Default unverified device profile -> Auto keeps system rate (0 requests)
            var driver = new FakeRefreshRateDriver
            {
                SupportedRates = new[] { 72f, 80f, 90f, 120f },
                ActualHz = 72f
            };
            var defaultController = new DisplayRefreshRateController(
                driver,
                new DisplayRefreshRateOptions { DeviceProfileName = "Oculus Quest 3" });
            defaultController.Initialize(RefreshRatePreference.Auto);

            Assert.IsFalse(defaultController.IsAutoPrefer90Verified);
            Assert.AreEqual(0, driver.RequestCallCount);
            Assert.IsNull(defaultController.RequestedHz);
            Assert.AreEqual(RefreshRateRequestState.Idle, defaultController.State);
            Assert.AreEqual("auto_keep_system", defaultController.FallbackReason);

            // Explicitly verified device profile -> Auto prefers 90 Hz (never 120 Hz)
            var verifiedDriver = new FakeRefreshRateDriver
            {
                SupportedRates = new[] { 72f, 80f, 90f, 120f },
                ActualHz = 72f
            };
            var verifiedController = new DisplayRefreshRateController(
                verifiedDriver,
                new DisplayRefreshRateOptions
                {
                    DeviceProfileName = "Oculus Quest 3",
                    VerifiedAuto90DeviceProfiles = new[] { "Oculus Quest 3" }
                });
            verifiedController.Initialize(RefreshRatePreference.Auto);

            Assert.IsTrue(verifiedController.IsAutoPrefer90Verified);
            Assert.AreEqual(1, verifiedDriver.RequestCallCount);
            Assert.AreEqual(90f, verifiedDriver.RequestedRates[0], 0.001f);
            Assert.IsFalse(verifiedController.GetOptionState(RefreshRatePreference.Hz90).IsExperimental);
            Assert.IsTrue(verifiedController.GetOptionState(RefreshRatePreference.Hz120).IsExperimental);

            // Verified device when 90 Hz absent (only 72 & 120) -> keeps system, NEVER auto-selects 120 Hz
            var no90Driver = new FakeRefreshRateDriver
            {
                SupportedRates = new[] { 72f, 120f },
                ActualHz = 72f
            };
            var no90Controller = new DisplayRefreshRateController(
                no90Driver,
                new DisplayRefreshRateOptions
                {
                    DeviceProfileName = "Oculus Quest 3",
                    VerifiedAuto90DeviceProfiles = new[] { "Oculus Quest 3" }
                });
            no90Controller.Initialize(RefreshRatePreference.Auto);

            Assert.AreEqual(0, no90Driver.RequestCallCount, "Auto must never auto-select 120 Hz");
            Assert.AreEqual(RefreshRateRequestState.Idle, no90Controller.State);
        }

        [Test]
        public void LifecycleRecovery_CoalescesDuplicates_MaxOneRetryPerEpisode_AndPreservesUnsupportedPreference()
        {
            var driver = new FakeRefreshRateDriver { ActualHz = 72f };
            var controller = new DisplayRefreshRateController(
                driver,
                new DisplayRefreshRateOptions { RecoveryCoalesceWindowSeconds = 0.35f });

            controller.Initialize(RefreshRatePreference.Hz90);
            driver.ActualHz = 90f;
            controller.Tick(0.05f);
            Assert.AreEqual(RefreshRateRequestState.Confirmed, controller.State);
            Assert.AreEqual(1, driver.RequestCallCount);

            // User takes off headset / backgrounds app; OS resets display back to 72 Hz
            controller.NotifyAppFocusChanged(false);
            controller.NotifyAppPauseChanged(true);
            controller.NotifyHeadsetMountedChanged(false);
            driver.ActualHz = 72f;
            driver.SessionToken = 2;

            // Duplicate resume burst fires all events before next Tick
            controller.NotifyAppPauseChanged(false);
            controller.NotifyAppFocusChanged(true);
            controller.NotifyHeadsetMountedChanged(true);
            controller.NotifySessionRecreated();

            controller.Tick(0.016f);
            Assert.AreEqual(1, controller.RecoveryExecutionsCount, "Duplicate burst must coalesce into 1 recovery");
            Assert.GreaterOrEqual(controller.CoalescedRecoveryEventsCount, 2);
            Assert.AreEqual(2, driver.RequestCallCount, "At most 1 preferred-rate retry per recovery episode");
            Assert.AreEqual(90f, driver.RequestedRates[1], 0.001f);
            Assert.AreEqual(RefreshRateRequestState.Requesting, controller.State);

            // Another duplicate focus/session event within coalesce window must NOT cancel in-flight retry or issue another retry
            int coalescedBefore = controller.CoalescedRecoveryEventsCount;
            controller.NotifyAppFocusChanged(true);
            controller.NotifySessionRecreated();
            controller.Tick(0.10f);
            Assert.Greater(controller.CoalescedRecoveryEventsCount, coalescedBefore);
            Assert.AreEqual(2, driver.RequestCallCount, "Coalesced duplicate must not trigger a second retry");
            Assert.AreEqual(RefreshRateRequestState.Requesting, controller.State, "Coalesced duplicate must not cancel active retry");

            // Confirm retry
            driver.ActualHz = 90f;
            controller.Tick(0.05f);
            Assert.AreEqual(RefreshRateRequestState.Confirmed, controller.State);

            // Standalone XR session recreate well after coalesce window starts a fresh recovery episode
            controller.Tick(2.0f);
            driver.ActualHz = 72f;
            driver.SessionToken = 3;
            controller.Tick(0.016f);
            Assert.AreEqual(2, controller.RecoveryExecutionsCount);
            Assert.AreEqual(3, driver.RequestCallCount);
            driver.ActualHz = 90f;
            controller.Tick(0.05f);
            Assert.AreEqual(RefreshRateRequestState.Confirmed, controller.State);

            // Second background/resume where device no longer lists 90 Hz -> preserve preference & display actual
            controller.NotifyAppPauseChanged(true);
            driver.SupportedRates = new[] { 72f };
            driver.ActualHz = 72f;
            controller.NotifyAppPauseChanged(false);
            controller.Tick(0.016f);

            Assert.AreEqual(3, driver.RequestCallCount, "Must not request unsupported rate on recovery");
            Assert.AreEqual(RefreshRatePreference.Hz90, controller.Preference, "Must preserve user preference");
            Assert.AreEqual(RefreshRateRequestState.PreferenceUnsupported, controller.State);
            Assert.AreEqual("刷新率  90 Hz · 当前 72 Hz", controller.FormatDisplaySummary());
        }

        [Test]
        public void BackgroundPause_CancelsPendingTimeout_AndResetToDefaultRestoresAuto()
        {
            var driver = new FakeRefreshRateDriver { ActualHz = 72f };
            var controller = new DisplayRefreshRateController(driver);
            controller.Initialize(RefreshRatePreference.Auto);

            controller.SetPreference(RefreshRatePreference.Hz90);
            controller.Tick(1.0f);
            Assert.AreEqual(RefreshRateRequestState.Requesting, controller.State);

            // App paused for 5 seconds -> must NOT falsely time out while paused
            controller.NotifyAppPauseChanged(true);
            controller.Tick(5.0f);
            Assert.AreNotEqual(RefreshRateRequestState.TimedOut, controller.State);
            Assert.AreNotEqual(RefreshRateRequestState.FallbackToSystem, controller.State);

            // Resume while actual already matches 90 -> 0 extra retries needed
            driver.ActualHz = 90f;
            controller.NotifyAppPauseChanged(false);
            controller.Tick(0.05f);
            Assert.AreEqual(RefreshRateRequestState.Confirmed, controller.State);
            Assert.AreEqual(1, driver.RequestCallCount);

            // Reset to default -> Auto, clears RequestedHz & StatusMessage
            controller.ResetToDefault();
            Assert.AreEqual(RefreshRatePreference.Auto, controller.Preference);
            Assert.IsNull(controller.RequestedHz);
            Assert.AreEqual(RefreshRateRequestState.Idle, controller.State);
            Assert.AreEqual(string.Empty, controller.StatusMessage);

            // Formatter & sanitizer checks
            Assert.AreEqual(RefreshRatePreference.Auto, DisplayRefreshRateStatusFormatter.SanitizePreference(999));
            Assert.AreEqual(RefreshRatePreference.Hz90, DisplayRefreshRateStatusFormatter.SanitizePreference(90));
            Assert.AreEqual("刷新率  自动 · 当前 90 Hz", controller.FormatDisplaySummary());
            Assert.IsTrue(controller.FormatDiagnosticLine().Contains("pref=Auto"));
            Assert.IsTrue(controller.FormatDiagnosticLine().Contains("actual=90.0"));
        }
    }
}
