using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace OctoberStudio
{
    /// <summary>
    /// 常驻巡检：界面是运行时拼出来的，字体替换要在界面出现之后再跑一遍。
    /// 只在文本对象第一次出现时做工作，稳定后开销可以忽略。
    /// </summary>
    internal sealed class TypographyGuard : MonoBehaviour
    {
        private static TypographyGuard instance;
        private static readonly HashSet<int> done = new HashSet<int>();

        private void Awake()
        {
            if (instance != null && instance != this) { Destroy(gameObject); return; }
            instance = this;
        }

        private void OnEnable()
        {
            done.Clear();
            StartCoroutine(Scan());
        }

        /// <summary>场景切换时提前踢一次，不用等下一轮定时。</summary>
        public static void ForcePass()
        {
            if (instance != null) instance.RunPass();
        }

        private IEnumerator Scan()
        {
            float end = Time.unscaledTime + 8f;
            while (Time.unscaledTime < end)
            {
                RunPass();
                yield return new WaitForSecondsRealtime(0.2f);
            }

            // 之后低频兜着，覆盖战斗中才出现的提示文字
            while (true)
            {
                yield return new WaitForSecondsRealtime(1.5f);
                RunPass();
            }
        }

        private void RunPass()
        {
            if (CjkFontFallback.ChineseFont == null) return;

            if (done.Count > 4000) done.Clear();   // 伤害数字会不断新建，别让集合无限长

            var texts = FindObjectsOfType<TMP_Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                var t = texts[i];
                if (t == null) continue;

                int id = t.GetInstanceID();
                if (done.Contains(id)) continue;

                string beforeName = t.font != null ? t.font.name : "null";
                bool changed = CjkFontFallback.Apply(t) > 0;
                if (changed || t.font == CjkFontFallback.ChineseFont)
                {
                    done.Add(id);
                    Log(t, changed, beforeName);
                }
            }
        }

        private static int logged;

        /// <summary>第一次修到某条文本时打一行诊断，方便对照控制台定位异常。</summary>
        private static void Log(TMP_Text t, bool changed, string beforeName)
        {
            if (logged >= 40) return;
            logged++;

            var rect = t.rectTransform;
            Debug.Log(string.Format(
                "[CJK] {0} | \"{1}\" | 原字体={2} | {3} | rect={4}x{5} | align={6}/{7} | size={8}",
                t.name,
                t.text.Replace("\n", "\\n"),
                beforeName,
                changed ? "已替换" : "未变",
                rect.rect.width.ToString("0"),
                rect.rect.height.ToString("0"),
                t.horizontalAlignment,
                t.verticalAlignment,
                t.fontSize.ToString("0.#")));
        }
    }
}
