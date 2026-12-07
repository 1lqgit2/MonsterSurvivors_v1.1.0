using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using TTSDK;
#endif

// 广告平台枚举
public enum AdPlatformType
{
    [InspectorName("抖音小游戏")]
    TickTok,
    [InspectorName("TopOn聚合")]
    TopOn,
    [InspectorName("微信小游戏")]
    WebChat,
}


/// <summary>
/// 广告管理
/// </summary>
public class AdManager : MonoBehaviour
{
   // public GameObject aaa;

    private static AdManager instance;

    /// <summary>
    /// 全局唯一实例。
    /// 这里用属性而不是裸静态字段：初始场景 Loadscreen 是「additive 加载 Master → 再卸载自己」的流程，
    /// 一旦静态字段指向的物体被场景卸载销毁，属性会自动重新找一个，避免 Instance 悄悄变成 null。
    /// </summary>
    public static AdManager Instance
    {
        get
        {
            if (instance == null)
            {
                instance = FindObjectOfType<AdManager>();
            }

            return instance;
        }
    }

    [Header("平台")]
    public AdPlatformType adPlatformType = AdPlatformType.TickTok;
    [Header("小游戏ID")]
    public string AppId;
    [Header("激励视频广告位")]
    public List<string> videoAdIdList = new();
    [Header("插屏广告位")]

    public List<string> interAdIdList = new();
    private IAdPlatform platFormIns = null;
    private float lastAdClickTime;

    // 本次运行固定的广告位 ID。
    // TTSDK 的激励视频「只支持一个实例，申请多个广告位无效」，而原来每次点广告都随机取一个 ID，
    // 导致 Show 里判定「广告位变了」→ 销毁重建 → 立刻 Show 一个还没加载完的实例 → NRE。
    // 插屏那边更明显：每次 Show 都重建，于是永远停在「开始加载，本次不展示」。
    private string currentVideoAdId;
    private string currentScreenAdId;

    // 防止 InitSDK 回调和兜底超时同时触发创建
    private bool creating;

     void Awake()
    {
        if (instance != null && instance != this)
        {
            // 已经有一个实例了（通常是初始场景里的那个），本场景内的重复实例直接销毁，
            // 避免广告平台被初始化两次。
            // 先 enabled=false：Destroy 是延迟到帧末执行的，不禁用的话本帧 Start() 仍会跑，
            // 会把 TT.InitSDK 和广告平台再初始化一遍。
            enabled = false;
            Destroy(gameObject);
            return;
        }

        instance = this;

        // 关键：LoadscreenScene 用 LoadSceneAsync(1, Additive) 加载 Master，随后 UnloadSceneAsync(0)
        // 卸载初始场景。AdManager 如果留在初始场景里，会跟着一起被销毁，静态 Instance 变成
        // 「已销毁对象」（Unity 里 == null 为 true），点广告时就报「场景里没有 AdManager」。
        // 所以这里把它移到根节点并设为跨场景常驻。
        if (transform.parent != null)
        {
            transform.SetParent(null, true);
        }

        if (transform.root == transform)
        {
            DontDestroyOnLoad(gameObject);
            Debug.Log("[广告] AdManager 已设为跨场景常驻");
        }
        else
        {
            Debug.LogWarning("[广告] AdManager 不在根节点，无法跨场景常驻，切换场景后广告可能失效");
        }
    }

    private void Start()
    {
        // 广告位在启动时定一次，之后所有请求复用同一个 ID
        this.currentVideoAdId = this.GetRandVideoAdId();
        this.currentScreenAdId = this.GetRandScreenAdId();

        if (this.AppId == "")
        {
            Debug.LogWarning("请填写APPID");
        }
        
        if (this.videoAdIdList == null || this.videoAdIdList.Count == 0)
        {
            Debug.LogWarning("视频广告位ID列表为空, 将使用默认广告位");
        }

        if (this.interAdIdList == null || this.interAdIdList.Count == 0)
        {
            Debug.LogWarning("插屏广告位ID列表为空, 将使用默认广告位");
        }

        // TT.InitSDK 是异步的：必须等它回调回来再创建广告实例，
        // 否则 CreateRewardedVideoAd 的 bridge 回调里访问到未初始化的广告模块会抛 NullReferenceException。
        this.InitTTSdk(this.CreateAdPlatform);

        // 兜底：个别环境 InitSDK 回调没有回来，3 秒后还没创建就强行创建（否则广告永远不可用）
        Invoke(nameof(ForceCreateAdPlatform), 3f);

        this.lastAdClickTime = Time.time;
    }

    /// <summary>
    /// 创建广告平台实例（SDK 初始化完成之后，或兜底超时后调用一次）
    /// </summary>
    private void CreateAdPlatform()
    {
        if (this.platFormIns != null || this.creating) return;

        this.creating = true;
        this.StartCoroutine(this.CreateAdPlatformNextFrame());
    }

    /// <summary>
    /// 等一帧再创建。
    /// 抖音的 bridge 回调是「JS → wasm」同步调用，在 InitSDK 的回调栈里立刻 CreateRewardedVideoAd，
    /// 会在 JS 侧 createExcitingVideoAd 回调成功之后抛 NullReferenceException（广告实例状态还没就绪）。
    /// 让回调栈先退出，下一帧再建就正常了。
    /// </summary>
    private IEnumerator CreateAdPlatformNextFrame()
    {
        yield return null;

        try
        {
            switch (adPlatformType)
            {
                case AdPlatformType.TickTok:
                    platFormIns = new TikTokPlatform(this.AppId, this.currentVideoAdId, this.currentScreenAdId);
                    break;
                case AdPlatformType.TopOn:
                    Debug.LogWarning("TopOn广告平台尚未实现");
                    break;
            }
        }
        catch (Exception e)
        {
            Debug.LogError($"[广告] 创建广告平台异常：{e.Message}");
        }

        this.creating = false;

        if (this.platFormIns == null)
        {
            Debug.LogError($"未初始化广告平台：{this.adPlatformType}");
        }
        else
        {
            Debug.Log($"[广告] 平台已就绪：抖音小游戏，激励视频={this.currentVideoAdId}，插屏={this.currentScreenAdId}");
        }
    }

    private void ForceCreateAdPlatform()
    {
        if (this.platFormIns != null) return;

        Debug.LogWarning("[广告] 等待抖音 SDK 初始化回调超时，先创建广告平台（广告可能在首次加载时失败）");
        this.CreateAdPlatform();
    }

    private void InitTTSdk(Action onReady)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try
        {
            // OnTTContainerInitCallback 的签名是 void Invoke(int code, ContainerEnv env)
            TT.InitSDK((code, env) =>
            {
                if (code == 0)
                {
                    Debug.Log("[抖音SDK] 初始化完成");
                }
                else
                {
                    // 1 = SDK 版本不支持，2 = 引擎版本不支持
                    Debug.LogWarning($"[抖音SDK] 初始化失败，错误码 {code}");
                }

                // 无论成功与否都继续创建，让广告接口自己去报错，避免整体不可用
                onReady?.Invoke();
            });
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[抖音SDK] 初始化异常（不影响广告接口调用）：{e.Message}");
            onReady?.Invoke();
        }
#else
        onReady?.Invoke();
#endif
    }


    /// <summary>
    /// 播放插屏广告
    /// </summary>
    public void ShowInterstitialAd()
    {
        this.platFormIns?.ShowInterstitialAd(this.currentScreenAdId);
    }

    /// <summary>
    /// 播放插屏广告，并回调结果。
    /// onClose：广告被关闭（插屏没有"看完"概念，关闭即视为完成）。
    /// onFail：这次没能展示出来（未加载完成 / 冷却中 / 平台异常），调用方自行决定降级。
    /// </summary>
    public void ShowInterstitialAd(Action onClose, Action<string> onFail)
    {
        if (!this.CheckTimeLimit())
        {
            onFail?.Invoke("广告点击过于频繁，请稍后再试");
            return;
        }

        if (this.platFormIns == null)
        {
            Debug.LogError("[广告] 广告平台实例未初始化，无法显示插屏广告");
            onFail?.Invoke("广告平台实例未初始化");
            return;
        }

        try
        {
            this.platFormIns.ShowInterstitialAd(this.currentScreenAdId, onClose, onFail);
        }
        catch (Exception e)
        {
            Debug.LogError($"[广告] 显示插屏广告异常：{e.Message}");
            onFail?.Invoke($"显示插屏广告异常：{e.Message}");
        }
    }

    /// <summary>
    /// 跳转场景
    /// </summary>
    /// <param name="onSuccess">成功回调</param>
    /// <param name="onFail">失败回调</param>
    public void NavigateToScene(Action onSuccess = null, Action<string> onFail = null)
    {
        if (this.platFormIns == null)
        {
            Debug.LogError("广告平台实例未初始化，无法跳转场景");
            onFail?.Invoke("广告平台实例未初始化");
            return;
        }
        
        try
        {
            this.platFormIns.NavigateToScene(onSuccess, onFail);
        }
        catch (Exception e)
        {
            Debug.LogError($"跳转场景时发生异常：{e.Message}");
            onFail?.Invoke($"跳转场景时发生异常：{e.Message}");
        }
    }
    public void ShareGame(Action<bool> callBack = null)
    {
        this.platFormIns?.ShareGame(callBack);
    }

    /// <summary>
    /// 播放激励视频广告
    /// </summary>
    /// <param name="onSuccess">成功回调</param>
    /// <param name="onFail">失败回调</param>
    public void ShowRewardedVideoAd(Action onSuccess, Action<string> onFail)
    {
        if (!this.CheckTimeLimit())
            return;
        
        if (this.platFormIns == null)
        {
            Debug.LogError("广告平台实例未初始化，无法显示广告");
            onFail?.Invoke("广告平台实例未初始化");
            return;
        }
        
        try
        {
            this.platFormIns.ShowRewardedVideoAd(this.currentVideoAdId, onSuccess, onFail);
        }
        catch (Exception e)
        {
            Debug.LogError($"显示广告时发生异常：{e.Message}");
            onFail?.Invoke($"显示广告时发生异常：{e.Message}");
        }
    }


    // 随机取一个激励视频广告位ID
    private string GetRandVideoAdId()
    {
        if (this.videoAdIdList.Count == 0)
        {
            Debug.LogWarning("videoAdIdList is empty, using default ad id");
            return "f32bf9970ah83mq1kg"; // 默认广告ID，防止空字符串
        }
        int index = UnityEngine.Random.Range(0, this.videoAdIdList.Count);
        return this.videoAdIdList[index];
    }

    // 随机取一个插屏广告位ID
    private string GetRandScreenAdId()
    {
        if (this.interAdIdList.Count == 0)
        {
            Debug.LogWarning("interAdIdList is empty, using default ad id");
            return "dk217ga5e5b48uo4gh"; // 默认广告ID，防止空字符串
        }
        int index = UnityEngine.Random.Range(0, this.interAdIdList.Count);
        return this.interAdIdList[index];
    }

    // 限制 0.5 秒内广告只能触发一次
    private bool CheckTimeLimit()
    {
        if (Time.time - lastAdClickTime < 0.5f)
        {
            Debug.LogWarning("广告点击过于频繁，请稍后再试。");
            return false;
        }
        lastAdClickTime = Time.time;
        return true;
    }
}
