using System;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;

namespace PhotonVR.Editor
{
    /// <summary>
    /// Isolated Meta Quest & PICO build tool (Section 3 & T7).
    /// Validates settings before build, switches platform App ID / defines / AndroidManifest cleanly,
    /// writes SHA-256 build metadata, and ALWAYS restores previous project settings in finally.
    /// </summary>
    public static class XRBuildTool
    {
        public enum XRTargetPlatform
        {
            MetaQuest,
            Pico
        }

        private const string QuestPackageId = "com.photonvr.player.quest";
        private const string PicoPackageId = "com.photonvr.player.pico";
        private const string QuestDefine = "TARGET_META_QUEST";
        private const string PicoDefine = "TARGET_PICO";
        private const string PersonalDouyinDefine = "ENABLE_PERSONAL_DOUYIN";

        [MenuItem("Tools/PhotonVR/2. Validate XR Settings")]
        public static void ValidateSettingsMenu()
        {
            ValidateSettings(XRTargetPlatform.MetaQuest);
            ValidateSettings(XRTargetPlatform.Pico);
            Debug.Log("[XRBuildTool] Validation completed.");
        }

        [MenuItem("Tools/PhotonVR/3. Build Meta Quest APK (Offline Clean)")]
        public static void BuildQuestMenu()
        {
            BuildForPlatform(XRTargetPlatform.MetaQuest, enablePersonalDouyin: false);
        }

        [MenuItem("Tools/PhotonVR/4. Build PICO APK (Offline Clean)")]
        public static void BuildPicoMenu()
        {
            BuildForPlatform(XRTargetPlatform.Pico, enablePersonalDouyin: false);
        }

        [MenuItem("Tools/PhotonVR/5. Build Quest 3 Personal Douyin APK")]
        public static void BuildQuestPersonalDouyinMenu()
        {
            BuildForPlatform(XRTargetPlatform.MetaQuest, enablePersonalDouyin: true);
        }

        [MenuItem("Tools/PhotonVR/Development/Build Meta Quest APK (Offline Clean)")]
        public static void BuildQuestDevelopmentMenu()
        {
            BuildForPlatform(XRTargetPlatform.MetaQuest, development: true);
        }

        [MenuItem("Tools/PhotonVR/Development/Build PICO APK (Offline Clean)")]
        public static void BuildPicoDevelopmentMenu()
        {
            BuildForPlatform(XRTargetPlatform.Pico, development: true);
        }

        [MenuItem("Tools/PhotonVR/Development/Build Quest 3 Personal Douyin APK")]
        public static void BuildQuestPersonalDouyinDevelopmentMenu()
        {
            BuildForPlatform(XRTargetPlatform.MetaQuest, enablePersonalDouyin: true, development: true);
        }

        public static void BuildQuestCLI()
        {
            BuildForPlatform(XRTargetPlatform.MetaQuest, enablePersonalDouyin: false);
        }

        public static void BuildQuestPersonalDouyinCLI()
        {
            BuildForPlatform(XRTargetPlatform.MetaQuest, enablePersonalDouyin: true, useHybridPanelEntry: false);
        }

        public static void BuildQuestPersonalDouyinPureXrCLI()
        {
            BuildForPlatform(XRTargetPlatform.MetaQuest, enablePersonalDouyin: true, useHybridPanelEntry: false);
        }

        public static void BuildPicoCLI()
        {
            BuildForPlatform(XRTargetPlatform.Pico, enablePersonalDouyin: false);
        }

        public static void ValidateSettings(XRTargetPlatform platform)
        {
            string pkgManifest = Path.GetFullPath("Packages/manifest.json");
            string content = File.Exists(pkgManifest) ? File.ReadAllText(pkgManifest) : "";

            if (platform == XRTargetPlatform.MetaQuest && !content.Contains("com.unity.xr.meta-openxr"))
            {
                Debug.LogWarning("[XRBuildTool] Packages/manifest.json does not contain com.unity.xr.meta-openxr. Run: python tools/switch_xr_profile.py quest");
            }
            if (platform == XRTargetPlatform.Pico && !content.Contains("com.unity.xr.openxr.picoxr"))
            {
                Debug.LogWarning("[XRBuildTool] Packages/manifest.json does not contain com.unity.xr.openxr.picoxr. Run: python tools/switch_xr_profile.py pico");
            }
            if (platform == XRTargetPlatform.MetaQuest && content.Contains("com.unity.xr.openxr.picoxr"))
            {
                throw new BuildFailedException("Package isolation violation: PICO OpenXR package present during Quest build!");
            }
            if (platform == XRTargetPlatform.Pico && content.Contains("com.unity.xr.meta-openxr"))
            {
                throw new BuildFailedException("Package isolation violation: Meta OpenXR package present during PICO build!");
            }
        }

        [Serializable]
        private sealed class BuildManifest
        {
            public string platform, packageId, define, graphicsApi, architecture, apk, sha256;
            public string versionName, channel, timestampUtc;
            public int versionCode;
        }

        private sealed class SigningSettings
        {
            public bool custom;
            public string path, password, alias, aliasPassword;

            private static string Required(string name)
            {
                string value = Environment.GetEnvironmentVariable(name);
                if (string.IsNullOrWhiteSpace(value)) throw new BuildFailedException("Missing signing variable " + name);
                return value;
            }

            public static SigningSettings FromEnvironment()
            {
                string path = Environment.GetEnvironmentVariable("PHOTONVR_KEYSTORE_PATH");
                if (!string.IsNullOrEmpty(path))
                {
                    if (!File.Exists(path)) throw new BuildFailedException("PHOTONVR_KEYSTORE_PATH does not identify a file.");
                    return new SigningSettings { custom = true, path = Path.GetFullPath(path),
                        password = Required("PHOTONVR_KEYSTORE_PASS"), alias = Required("PHOTONVR_KEYALIAS_NAME"),
                        aliasPassword = Required("PHOTONVR_KEYALIAS_PASS") };
                }

                // GameCI unity-builder@v4 decodes androidKeystoreBase64 into $PROJECT_PATH/$ANDROID_KEYSTORE_NAME
                // and forwards ANDROID_KEYSTORE_NAME / PASS / KEYALIAS_NAME / KEYALIAS_PASS into the container.
                string ciName = Environment.GetEnvironmentVariable("ANDROID_KEYSTORE_NAME");
                if (string.IsNullOrWhiteSpace(ciName)) return null;
                string projectRoot = Path.GetDirectoryName(Application.dataPath);
                string resolved = Path.IsPathRooted(ciName) ? ciName : Path.Combine(projectRoot, ciName);
                if (!File.Exists(resolved) && File.Exists(ciName)) resolved = Path.GetFullPath(ciName);
                if (!File.Exists(resolved)) throw new BuildFailedException("ANDROID_KEYSTORE_NAME does not identify a file: " + resolved);
                return new SigningSettings { custom = true, path = Path.GetFullPath(resolved),
                    password = Required("ANDROID_KEYSTORE_PASS"), alias = Required("ANDROID_KEYALIAS_NAME"),
                    aliasPassword = Required("ANDROID_KEYALIAS_PASS") };
            }

            public static SigningSettings Capture()
            {
                return new SigningSettings { custom = PlayerSettings.Android.useCustomKeystore,
                    path = PlayerSettings.Android.keystoreName, password = PlayerSettings.Android.keystorePass,
                    alias = PlayerSettings.Android.keyaliasName, aliasPassword = PlayerSettings.Android.keyaliasPass };
            }

            public void Apply()
            {
                PlayerSettings.Android.useCustomKeystore = true;
                PlayerSettings.Android.keystoreName = path;
                PlayerSettings.Android.keystorePass = password;
                PlayerSettings.Android.keyaliasName = alias;
                PlayerSettings.Android.keyaliasPass = aliasPassword;
                PlayerSettings.Android.useCustomKeystore = custom;
            }
        }

        private static void CheckVersion(string manifestPath, int code)
        {
            if (!File.Exists(manifestPath)) return;
            try
            {
                var previous = JsonUtility.FromJson<BuildManifest>(File.ReadAllText(manifestPath));
                if (previous != null && previous.versionCode > 0 && code <= previous.versionCode)
                    Debug.LogWarning($"[XRBuildTool] AndroidBundleVersionCode={code} 未高于上次的 {previous.versionCode}，请递增后再发布更新。");
            }
            catch (Exception) { Debug.LogWarning("[XRBuildTool] 无法读取上次 build-manifest.json，请手动核对版本号。"); }
        }

        public static void BuildForPlatform(XRTargetPlatform platform, bool enablePersonalDouyin = false,
            bool useHybridPanelEntry = true, bool development = false)
        {
            var signing = SigningSettings.FromEnvironment();
            ValidateSettings(platform);
            XRProjectConfigurator.ConfigureAndroidOpenXR(platform);

            string personalBridgeDir = Path.GetFullPath("Assets/Plugins/Android/douyin-source-bridge");
            bool hasPersonalBridge = Directory.Exists(personalBridgeDir)
                && Directory.GetFiles(personalBridgeDir, "*.java", SearchOption.AllDirectories).Length > 0;
            if (enablePersonalDouyin && !hasPersonalBridge)
            {
                throw new BuildFailedException(
                    "Personal Douyin bridge not synced. Run: python tools/sync_personal_douyin_plugin.py enable");
            }
            if (!enablePersonalDouyin && hasPersonalBridge)
            {
                throw new BuildFailedException(
                    "Clean offline build refused while douyin-source-bridge exists. Run: python tools/sync_personal_douyin_plugin.py disable");
            }

            MinimalSceneBuilder.BuildMinimalScene();

            NamedBuildTarget androidTarget = NamedBuildTarget.Android;
            string prevAppId = PlayerSettings.GetApplicationIdentifier(androidTarget);
            string prevDefines = PlayerSettings.GetScriptingDefineSymbols(androidTarget);
            ScriptingImplementation prevBackend = PlayerSettings.GetScriptingBackend(androidTarget);
            AndroidArchitecture prevArch = PlayerSettings.Android.targetArchitectures;
            GraphicsDeviceType[] prevApis = PlayerSettings.GetGraphicsAPIs(BuildTarget.Android);
            bool prevAutoApi = PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.Android);
            AndroidSdkVersions prevMinSdk = PlayerSettings.Android.minSdkVersion;
            var prevEntry = PlayerSettings.Android.applicationEntry;

            string manifestDir = Path.GetFullPath("Assets/Plugins/Android");
            string activeManifest = Path.Combine(manifestDir, "AndroidManifest.xml");
            string backupManifest = Path.Combine(Path.GetTempPath(), "photonvr_AndroidManifest.xml.buildbak");
            bool hadExistingManifest = File.Exists(activeManifest);

            try
            {
                if (hadExistingManifest)
                {
                    File.Copy(activeManifest, backupManifest, true);
                }

                string questManifestName = useHybridPanelEntry ? "AndroidManifest.quest.xml" : "AndroidManifest.quest.xr_only.xml";
                string srcManifest = Path.Combine(
                    manifestDir,
                    platform == XRTargetPlatform.MetaQuest ? questManifestName : "AndroidManifest.pico.xml");
                if (!File.Exists(srcManifest))
                {
                    throw new BuildFailedException("Missing platform manifest: " + srcManifest);
                }
                File.Copy(srcManifest, activeManifest, true);
                AssetDatabase.Refresh();

                PlayerSettings.SetApplicationIdentifier(
                    androidTarget,
                    platform == XRTargetPlatform.MetaQuest ? QuestPackageId : PicoPackageId);
                PlayerSettings.SetScriptingBackend(androidTarget, ScriptingImplementation.IL2CPP);
                PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
                PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.Activity;
                // Meta Quest Camera (Passthrough) requires Android 12L (API 32); PICO uses API 29+
                PlayerSettings.Android.minSdkVersion = platform == XRTargetPlatform.MetaQuest
                    ? AndroidSdkVersions.AndroidApiLevel32
                    : AndroidSdkVersions.AndroidApiLevel29;
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
                PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });

                string cleanedDefines = RemoveDefine(
                    RemoveDefine(RemoveDefine(prevDefines, QuestDefine), PicoDefine),
                    PersonalDouyinDefine);
                string targetDefine = platform == XRTargetPlatform.MetaQuest ? QuestDefine : PicoDefine;
                if (enablePersonalDouyin)
                {
                    targetDefine = targetDefine + ";" + PersonalDouyinDefine;
                }
                PlayerSettings.SetScriptingDefineSymbols(
                    androidTarget,
                    string.IsNullOrEmpty(cleanedDefines) ? targetDefine : cleanedDefines + ";" + targetDefine);

                string platformFolder = platform == XRTargetPlatform.MetaQuest
                    ? (enablePersonalDouyin ? "quest-personal" : "quest")
                    : (enablePersonalDouyin ? "pico-personal" : "pico");
                if (development) platformFolder += "-development";
                string outDir = Path.GetFullPath(Path.Combine("..", "artifacts", "builds", platformFolder));
                Directory.CreateDirectory(outDir);

                string apkName = string.Format("PhotonVR-{0}-{1}.apk", platformFolder, PlayerSettings.bundleVersion);
                string apkPath = Path.Combine(outDir, apkName);

                var options = new BuildPlayerOptions
                {
                    scenes = new[] { MinimalSceneBuilder.MinimalScenePath },
                    locationPathName = apkPath,
                    target = BuildTarget.Android,
                    options = development ? BuildOptions.Development : BuildOptions.None
                };

                string auditPath = Path.Combine(outDir, "build-manifest.json");
                int code = PlayerSettings.Android.bundleVersionCode;
                CheckVersion(auditPath, code);
                BuildReport report;
                var original = signing == null ? null : SigningSettings.Capture();
                try
                {
                    signing?.Apply();
                    report = BuildPipeline.BuildPlayer(options);
                }
                finally { original?.Apply(); }
                if (report.summary.result != BuildResult.Succeeded)
                {
                    throw new BuildFailedException("Build failed for " + platform + ": " + report.summary.result);
                }

                string sha256 = ComputeSha256(apkPath);
                var audit = new BuildManifest {
                    platform = platform.ToString(), packageId = PlayerSettings.GetApplicationIdentifier(androidTarget),
                    define = targetDefine, graphicsApi = "Vulkan", architecture = "ARM64", apk = apkName,
                    sha256 = sha256, versionName = PlayerSettings.bundleVersion, versionCode = code,
                    channel = enablePersonalDouyin ? "personal" : "stable", timestampUtc = DateTime.UtcNow.ToString("O")
                };
                File.WriteAllText(auditPath, JsonUtility.ToJson(audit, true) + "\n");
                Debug.Log("[XRBuildTool] Build succeeded: " + apkPath + " SHA256=" + sha256);
            }
            finally
            {
                // Always restore original settings (Section 3 & T7 build isolation)
                PlayerSettings.SetApplicationIdentifier(androidTarget, prevAppId);
                PlayerSettings.SetScriptingDefineSymbols(androidTarget, prevDefines);
                PlayerSettings.SetScriptingBackend(androidTarget, prevBackend);
                PlayerSettings.Android.targetArchitectures = prevArch;
                PlayerSettings.Android.minSdkVersion = prevMinSdk;
                PlayerSettings.Android.applicationEntry = prevEntry;
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, prevAutoApi);
                if (!prevAutoApi)
                {
                    PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, prevApis);
                }

                if (hadExistingManifest && File.Exists(backupManifest))
                {
                    File.Copy(backupManifest, activeManifest, true);
                    File.Delete(backupManifest);
                }
                AssetDatabase.Refresh();
            }
        }

        private static string RemoveDefine(string defines, string symbol)
        {
            if (string.IsNullOrEmpty(defines)) return "";
            var parts = defines.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            var kept = new System.Collections.Generic.List<string>();
            foreach (string p in parts)
            {
                if (!string.Equals(p.Trim(), symbol, StringComparison.Ordinal))
                {
                    kept.Add(p.Trim());
                }
            }
            return string.Join(";", kept.ToArray());
        }

        private static string ComputeSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(stream);
                return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
