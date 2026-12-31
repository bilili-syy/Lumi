using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.UI;

namespace PhotonVR.UI
{
    /// <summary>
    /// High-DPI CJK System Font Resolver & Glyph Prewarmer (Legacy Bitmap + R14 TMP SDF DynamicOS).
    /// - Resolves Quest 3 / Android (/system/fonts/NotoSansCJK-Regular.ttc) and Windows (Microsoft YaHei) CJK system fonts
    ///   at runtime with zero third-party font redistribution and zero APK bloat.
    /// - Provides a prewarmed 2048x2048 SDFAA TMP_FontAsset and shared renderQueue-matched TMP_SDF-Mobile materials
    ///   so crisp SDF text integrates seamlessly with PhotonFrostedGlassFeature (Toolbar 3135 / Modal 3162 / Danmaku 3000).
    /// </summary>
    public static class SpatialFontUtility
    {
        private const string PrewarmGlyphs =
            "推荐关注本地登录已登录重新加载沉浸观看退出沉浸场景暖灯静室暮色湖畔月下云海真实透视火星杰泽罗" +
            "边缘清晰柔和自然沉浸观看高级" +
            "溢光标柔关曲面屏恢复默认回正位置点赞评论弹幕声音上一条下一条播放暂停更多加载中正在" +
            "观影环境点选立即平滑切换不中断播放久看护眼远山静水微暮深蓝影院氛围现实空间自由观影" +
            "手机号登录透视看手机关闭空白处点击搜索视频发现继续观看收藏喜欢作品粉丝获赞个人中心作者主页" +
            "播放队列最近看过分类快捷控制清晰度诊断热门历史清空本机返回重试取消确认全站当前亮度设置" +
            "字号速度密度标准稀疏密集小大慢快输入关键词" +
            "的一是不了人我在有他这为之大来以个中上们到说国和地也子时道出而要于就下得可你年生自会那后能对着事其里所去行过家十用发天如然作方成者多日都三小军二无同么经法当起与好看学进种将还分此心前面又定见只主没公从" +
            "赞哇哈太吧啊呢嘛哦牛绝拍画质真棒效果不错超级好看厉害喜欢支持感谢分享哈哈哈哈" +
            "，。！？、；“”‘’—《》【】~@#￥&*_.,?!" +
            "0123456789:：·…×✓›+-/%()（）ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

        private static Font _cachedCjkFont;
        private static bool _prewarmed;
        private static TMP_FontAsset _cachedTmpFont;
        private static bool _tmpAttempted;
        private static Shader _tmpSdfMobileShader;
        private static readonly Dictionary<long, Material> _queuedMaterials = new Dictionary<long, Material>();

        public static string ResolvedFontName { get; private set; } = "unresolved";
        public static string ResolvedTmpFontName { get; private set; } = "unresolved";

        public static Font GetChineseFont()
        {
            if (_cachedCjkFont != null) return _cachedCjkFont;

            var candidates = new List<string>
            {
                "Noto Sans CJK SC Medium",
                "NotoSansCJK-Medium",
                "Source Han Sans SC Medium",
                "Noto Sans CJK SC",
                "Noto Sans CJK",
                "NotoSansCJK-Regular",
                "Source Han Sans SC",
                "Microsoft YaHei UI",
                "Microsoft YaHei",
                "SimHei",
                "PingFang SC",
                "Droid Sans Fallback",
                "Roboto"
            };

            try
            {
                string[] installed = Font.GetOSInstalledFontNames();
                if (installed != null)
                {
                    foreach (string name in installed)
                    {
                        if (string.IsNullOrEmpty(name)) continue;
                        bool isCjk = name.IndexOf("CJK", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     name.IndexOf("Hans", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     name.IndexOf("YaHei", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (isCjk && name.IndexOf("Medium", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (!candidates.Contains(name)) candidates.Insert(0, name);
                        }
                    }
                    foreach (string name in installed)
                    {
                        if (string.IsNullOrEmpty(name)) continue;
                        if (name.IndexOf("CJK", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf("Hans", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf("YaHei", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf("SimHei", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (!candidates.Contains(name)) candidates.Add(name);
                        }
                    }
                }
            }
            catch (Exception)
            {
            }

            try
            {
                _cachedCjkFont = Font.CreateDynamicFontFromOSFont(candidates.ToArray(), 64);
                if (_cachedCjkFont != null)
                {
                    ResolvedFontName = _cachedCjkFont.fontNames != null && _cachedCjkFont.fontNames.Length > 0
                        ? _cachedCjkFont.fontNames[0]
                        : _cachedCjkFont.name;
                }
            }
            catch (Exception)
            {
            }

            if (_cachedCjkFont == null)
            {
                _cachedCjkFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                ResolvedFontName = "LegacyRuntime.ttf";
            }

            PrewarmCommonGlyphs(_cachedCjkFont);
            Debug.Log("[PhotonQ4] ResolvedCJKFont=" + ResolvedFontName);
            return _cachedCjkFont;
        }

        public static TMP_FontAsset GetChineseTmpFont()
        {
            if (_cachedTmpFont != null) return _cachedTmpFont;
            if (_tmpAttempted) return null;
            _tmpAttempted = true;

            _tmpSdfMobileShader = Shader.Find("TextMeshPro/Mobile/Distance Field");
            if (_tmpSdfMobileShader == null)
            {
                _tmpSdfMobileShader = TMP_Settings.defaultFontAsset != null && TMP_Settings.defaultFontAsset.material != null
                    ? TMP_Settings.defaultFontAsset.material.shader
                    : Shader.Find("TextMeshPro/Distance Field");
            }
            if (_tmpSdfMobileShader == null)
            {
                ResolvedTmpFontName = "no_tmp_shader";
                Debug.LogWarning("[PhotonR14] TMP SDF shader not found; falling back to Legacy UI.Text.");
                return null;
            }

            // 1. Direct OS CJK font file paths (2048x2048 SDFAA Dynamic atlas; guarantees Quest 3 NotoSansCJK & Windows YaHei).
            var directPaths = new List<(string path, int face, string label)>
            {
                ("/system/fonts/NotoSansCJK-Regular.ttc", 2, "NotoSansCJK-SC(face2)"),
                ("/system/fonts/NotoSansCJK-Regular.ttc", 0, "NotoSansCJK(face0)"),
                ("/system/fonts/NotoSerifCJK-Regular.ttc", 2, "NotoSerifCJK-SC(face2)"),
                ("/system/fonts/DroidSansFallback.ttf", 0, "DroidSansFallback"),
                (@"C:\Windows\Fonts\msyh.ttc", 0, "msyh.ttc"),
                (@"C:\Windows\Fonts\msyhbd.ttc", 0, "msyhbd.ttc"),
                (@"C:\Windows\Fonts\simhei.ttf", 0, "simhei.ttf"),
            };

            try
            {
                string[] osPaths = Font.GetPathsToOSFonts();
                if (osPaths != null)
                {
                    foreach (string p in osPaths)
                    {
                        if (string.IsNullOrEmpty(p)) continue;
                        string fn = Path.GetFileName(p);
                        if (fn.IndexOf("NotoSansCJK", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            fn.IndexOf("SourceHanSans", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            fn.IndexOf("msyh", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            fn.IndexOf("PingFang", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            directPaths.Add((p, 0, fn));
                        }
                    }
                }
            }
            catch (Exception)
            {
            }

            foreach (var entry in directPaths)
            {
                try
                {
                    if (!File.Exists(entry.path)) continue;
                    TMP_FontAsset candidate = TryBuildDynamicTmp(entry.path, entry.face, entry.label);
                    if (candidate != null)
                    {
                        _cachedTmpFont = candidate;
                        break;
                    }
                }
                catch (Exception)
                {
                }
            }

            // 2. Public family/style DynamicOS lookup fallback.
            if (_cachedTmpFont == null)
            {
                var familyPairs = new (string family, string style)[]
                {
                    ("Noto Sans CJK SC", "Medium"),
                    ("Noto Sans CJK SC", "Regular"),
                    ("Noto Sans CJK", "Regular"),
                    ("Microsoft YaHei UI", "Regular"),
                    ("Microsoft YaHei", "Regular"),
                    ("SimHei", "Regular"),
                };
                foreach (var pair in familyPairs)
                {
                    try
                    {
                        TMP_FontAsset candidate = TMP_FontAsset.CreateFontAsset(pair.family, pair.style, 56);
                        if (VerifyAndFinalizeTmp(candidate, pair.family + ":" + pair.style))
                        {
                            _cachedTmpFont = candidate;
                            break;
                        }
                        if (candidate != null) UnityEngine.Object.Destroy(candidate);
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            // 3. Final fallback: wrap Unity dynamic OS Font if present.
            if (_cachedTmpFont == null)
            {
                try
                {
                    Font osFont = GetChineseFont();
                    if (osFont != null)
                    {
                        TMP_FontAsset candidate = TMP_FontAsset.CreateFontAsset(
                            osFont, 56, 6, GlyphRenderMode.SDFAA, 2048, 2048, AtlasPopulationMode.Dynamic, true);
                        if (VerifyAndFinalizeTmp(candidate, "DynamicFont:" + ResolvedFontName))
                        {
                            _cachedTmpFont = candidate;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[PhotonR14] Dynamic TMP fallback failed: " + ex.Message);
                }
            }

            if (_cachedTmpFont != null)
            {
                Debug.Log("[PhotonR14] ResolvedTMPSdfFont=" + ResolvedTmpFontName);
            }
            else
            {
                ResolvedTmpFontName = "unavailable";
                Debug.LogWarning("[PhotonR14] Could not build TMP SDF CJK font; using Legacy UI.Text.");
            }
            return _cachedTmpFont;
        }

        private static TMP_FontAsset TryBuildDynamicTmp(string filePath, int faceIndex, string label)
        {
            TMP_FontAsset asset = TMP_FontAsset.CreateFontAsset(
                filePath, faceIndex, 56, 6, GlyphRenderMode.SDFAA, 2048, 2048);
            if (VerifyAndFinalizeTmp(asset, label))
            {
                return asset;
            }
            if (asset != null) UnityEngine.Object.Destroy(asset);
            return null;
        }

        private static bool VerifyAndFinalizeTmp(TMP_FontAsset asset, string label)
        {
            if (asset == null) return false;
            asset.name = "PhotonR14_CJK_SDF";
            asset.isMultiAtlasTexturesEnabled = true;
            // CJK ideographs do not rely on OpenType GPOS pair kerning; disabling font feature extraction
            // prevents O(N^2) FontEngine.GetPairAdjustmentRecords stalls when dynamically adding CJK glyphs.
            asset.getFontFeatures = false;

            if (asset.material != null && _tmpSdfMobileShader != null)
            {
                asset.material.shader = _tmpSdfMobileShader;
            }

            // Verify CJK rasterization works before accepting this candidate.
            if (!asset.TryAddCharacters("搜索视频继续观看收藏", out string missing) || !string.IsNullOrEmpty(missing))
            {
                return false;
            }

            asset.TryAddCharacters(PrewarmGlyphs, out _);

            if (asset.atlasTexture != null)
            {
                asset.atlasTexture.filterMode = FilterMode.Bilinear;
                asset.atlasTexture.anisoLevel = 4;
            }

            // Attach default LiberationSans SDF as fallback for any uncommon Latin/symbol glyph.
            TMP_FontAsset defaultFallback = TMP_Settings.defaultFontAsset;
            if (defaultFallback != null && defaultFallback != asset)
            {
                if (asset.fallbackFontAssetTable == null)
                {
                    asset.fallbackFontAssetTable = new List<TMP_FontAsset>();
                }
                if (!asset.fallbackFontAssetTable.Contains(defaultFallback))
                {
                    asset.fallbackFontAssetTable.Add(defaultFallback);
                }
            }

            ResolvedTmpFontName = label;
            return true;
        }

        /// <summary>
        /// Returns a shared TMP_SDF-Mobile material matched to the exact URP renderQueue (e.g. 3135 Toolbar,
        /// 3162 Modal, 3000 Danmaku) and optional bold/outline style so PhotonFrostedGlassFeature draws crisp SDF text
        /// strictly AFTER frosted glass and strictly BEFORE modal overlays.
        /// </summary>
        public static Material GetSharedTmpMaterial(TMP_FontAsset font, int renderQueue, bool bold, bool outline)
        {
            if (font == null || font.material == null) return null;
            long key = ((long)font.GetInstanceID() << 20) | ((long)(renderQueue & 0xFFFF) << 2) | (bold ? 2L : 0L) | (outline ? 1L : 0L);
            if (_queuedMaterials.TryGetValue(key, out Material cached) && cached != null)
            {
                if (font.atlasTexture != null && cached.GetTexture(ShaderUtilities.ID_MainTex) != font.atlasTexture)
                {
                    cached.SetTexture(ShaderUtilities.ID_MainTex, font.atlasTexture);
                }
                return cached;
            }

            Material mat = new Material(font.material)
            {
                name = $"PhotonR14_TMP_{renderQueue}_{(bold ? "B" : "R")}{(outline ? "_O" : "")}"
            };
            if (_tmpSdfMobileShader != null) mat.shader = _tmpSdfMobileShader;
            if (font.atlasTexture != null) mat.SetTexture(ShaderUtilities.ID_MainTex, font.atlasTexture);

            mat.SetFloat(ShaderUtilities.ID_FaceDilate, bold ? 0.045f : 0.0f);
            mat.SetFloat(ShaderUtilities.ID_OutlineSoftness, 0.0f);
            if (outline)
            {
                mat.EnableKeyword("OUTLINE_ON");
                mat.SetColor(ShaderUtilities.ID_OutlineColor, UiColor.Outline);
                mat.SetFloat(ShaderUtilities.ID_OutlineWidth, 0.16f);
            }
            else
            {
                mat.DisableKeyword("OUTLINE_ON");
                mat.SetFloat(ShaderUtilities.ID_OutlineWidth, 0.0f);
            }
            mat.renderQueue = renderQueue;
            _queuedMaterials[key] = mat;
            return mat;
        }

        private static void PrewarmCommonGlyphs(Font font)
        {
            if (font == null || _prewarmed) return;
            _prewarmed = true;
            try
            {
                font.RequestCharactersInTexture(PrewarmGlyphs, UiType.WorldSize(UiType.Subtitle), FontStyle.Bold);
                font.RequestCharactersInTexture(PrewarmGlyphs, UiType.WorldSize(UiType.Body), FontStyle.Normal);
                font.RequestCharactersInTexture(PrewarmGlyphs, UiType.WorldSize(UiType.Caption), FontStyle.Bold);
            }
            catch (Exception)
            {
            }
        }

        public static void ApplyChineseFont(Text uiText)
        {
            if (uiText == null) return;
            Font f = GetChineseFont();
            if (f != null)
            {
                uiText.font = f;
            }
        }
    }
}
