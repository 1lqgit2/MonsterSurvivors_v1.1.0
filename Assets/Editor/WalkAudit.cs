using UnityEditor;
using UnityEngine;

/// <summary>
/// 一次性修复引导：脚本编译完成后强制重导入走路贴图、跑步动画和主菜单预制体，
/// 避免编辑器里残留旧的纹理/动画缓存导致"腿只抖不迈"。
/// 执行过一次后自动跳过；确认修复后可直接删除本文件。
/// </summary>
[InitializeOnLoad]
public static class WalkFixBootstrap
{
    private const string DONE_KEY = "Valley.WalkFix.Done";

    private static readonly string[] Targets =
    {
        "Assets/Common/Sprites/Characters/Wizard/wizard_walk_new.png",
        "Assets/Common/Sprites/Characters/Wizard/wizard_idle.png",
        "Assets/Common/Sprites/Characters/Wizard Crimson/wizard_walk_new.png",
        "Assets/Common/Animations/Characters/Wizard/Wizard Run.anim",
        "Assets/Common/Animations/Characters/Wizard Crimson/Wizard Crimson Run.anim",
        "Assets/Common/Prefabs/UI/Upgrades/Lobby Window.prefab",
        "Assets/Common/Prefabs/UI/Screens/Stage Complete Screen.prefab",
        "Assets/Common/Prefabs/UI/Upgrades/Settings Window.prefab",
    };

    static WalkFixBootstrap()
    {
        if (EditorPrefs.GetBool(DONE_KEY, false)) return;
        EditorApplication.delayCall += RunOnce;
    }

    private static void RunOnce()
    {
        if (EditorPrefs.GetBool(DONE_KEY, false)) return;

        int n = 0;
        foreach (var p in Targets)
        {
            if (AssetDatabase.LoadMainAssetAtPath(p) == null)
            {
                Debug.LogWarning("[WALK] 找不到资源: " + p);
                continue;
            }
            AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate);
            n++;
        }
        AssetDatabase.Refresh();
        EditorPrefs.SetBool(DONE_KEY, true);
        Debug.Log("[WALK] 已强制重新导入 " + n + " 个资源（走路贴图 / 跑步动画 / 主菜单）");
    }
}
