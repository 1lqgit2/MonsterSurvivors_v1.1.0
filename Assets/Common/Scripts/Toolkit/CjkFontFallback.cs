using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OctoberStudio
{
    /// <summary>
    /// 《破障穿行幽谷》中文字体修复。
    ///
    /// 项目里那份 DroidSansFallback SDF 资产的 FaceInfo 是坏的（unitsPerEM 写成了 256，
    /// 实际应为 2048；字符表又是空的），运行时按它算出来的基线/缩放全错，
    /// 于是中文又小又挤在控件左上角。
    ///
    /// 这里不再依赖那份资产：直接从 TTF 在运行时生成一份 SDF 字体
    /// （FaceInfo 由字体引擎现算，度量必然自洽），再把含中文的文本换上去。
    /// </summary>
    public static class CjkFontFallback
    {
        private const string FONT_RESOURCE_PATH = "ValleyFonts/DroidSansFallback";

        private static TMP_FontAsset cjkFont;
        private static bool registered;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            EnsureFont();
            RegisterFallback();

            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;

            // UI 大多是运行时实例化的，静态注入不够，再挂一个常驻巡检组件
            var go = new GameObject("[Valley Typography]");
            Object.DontDestroyOnLoad(go);
            go.AddComponent<TypographyGuard>();
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            RegisterFallback();
            TypographyGuard.ForcePass();
        }

        private static void EnsureFont()
        {
            if (cjkFont != null) return;

            var source = Resources.Load<Font>(FONT_RESOURCE_PATH);
            if (source == null)
            {
                Debug.LogWarning("[CJK] 找不到 Resources/" + FONT_RESOURCE_PATH);
                return;
            }

            cjkFont = TMP_FontAsset.CreateFontAsset(
                source,
                72,                                          // 采样字号：覆盖 UI 常用字号
                8,                                           // 描边留白
                UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA,
                1024,
                1024,
                AtlasPopulationMode.Dynamic,
                true);                                       // 允许多图集，字多了自动扩页

            if (cjkFont == null)
            {
                Debug.LogWarning("[CJK] 运行时创建 SDF 字体失败");
                return;
            }

            cjkFont.name = "DroidSansFallback (Runtime CJK)";
            cjkFont.atlasPopulationMode = AtlasPopulationMode.Dynamic;
            cjkFont.isMultiAtlasTexturesEnabled = true;
        }

        private static void RegisterFallback()
        {
            EnsureFont();

            var global = TMP_Settings.fallbackFontAssets;
            if (global != null)
            {
                // 资产层已经写过回退链，这里把运行时字体也挂进去作为最后一道保险
                if (cjkFont != null && !global.Contains(cjkFont)) global.Add(cjkFont);
            }

            var assets = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            for (int i = 0; i < assets.Length; i++)
            {
                var asset = assets[i];
                if (asset == null || asset == cjkFont) continue;

                if (asset.fallbackFontAssetTable == null)
                    asset.fallbackFontAssetTable = new List<TMP_FontAsset>();

                if (!asset.fallbackFontAssetTable.Contains(cjkFont))
                    asset.fallbackFontAssetTable.Add(cjkFont);
            }

            registered = true;
        }

        /// <summary>把一段文本换成运行时生成的字体。返回 1 表示做了改动。</summary>
        internal static int Apply(TMP_Text text)
        {
            if (text == null || cjkFont == null) return 0;

            string value = text.text;
            if (string.IsNullOrEmpty(value)) return 0;

            var current = text.font;
            if (current == cjkFont) return 0;

            bool needCjk = HasCjk(value);
            // 度量坏掉的那份资产，连英文数字也别用
            bool brokenAsset = current == null || current.name.Contains("DroidSansFallback");

            if (!needCjk && !brokenAsset) return 0;

            text.font = cjkFont;
            // 旧字体变体（描边/阴影）的材质里绑的是另一张图集，不换掉会采到错的字形
            text.fontSharedMaterial = cjkFont.material;
            text.havePropertiesChanged = true;
            text.ForceMeshUpdate(true);
            return 1;
        }

        private static bool HasCjk(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= 0x2E80 && c <= 0x9FFF) return true;   // CJK 部首 ~ 汉字
                if (c >= 0xF900 && c <= 0xFAFF) return true;   // 兼容汉字
                if (c >= 0xFF00 && c <= 0xFF60) return true;   // 全角标点
            }
            return false;
        }

        /// <summary>供其它脚本手动取用。</summary>
        public static TMP_FontAsset ChineseFont
        {
            get
            {
                if (!registered) RegisterFallback();
                return cjkFont;
            }
        }
    }
}
