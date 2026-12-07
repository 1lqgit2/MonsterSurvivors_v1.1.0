using UnityEngine;

namespace OctoberStudio
{
    /// <summary>
    /// 主角动作表现增强：
    /// 落地阴影、跑动起伏、前倾、压扁拉伸、待机呼吸、脚下尘土。
    /// 只做视觉偏移，不改动 PlayerBehavior 的位移与 CharacterBehavior 的翻转逻辑。
    /// </summary>
    [DisallowMultipleComponent]
    public class HeroMotionFX : MonoBehaviour
    {
        private const int DUST_POOL_SIZE = 10;

        private static readonly int RUN_STATE = Animator.StringToHash("Wizard Run");
        private static readonly int CRIMSON_RUN_STATE = Animator.StringToHash("Wizard Crimson Run");
        private static readonly int IDLE_STATE = Animator.StringToHash("Wizard Idle");
        private static readonly int CRIMSON_IDLE_STATE = Animator.StringToHash("Wizard Crimson Idle");

        private static readonly Vector3 ShadowBaseScale = new Vector3(3f, 2.2f, 1f);
        private const float DustStartScale = 1.25f;

        private SpriteRenderer body;
        private Animator animator;
        private SpriteRenderer shadow;

        private Transform dustRoot;
        private SpriteRenderer[] dust;
        private float[] dustLife;
        private Vector3[] dustVelocity;
        private int dustCursor;
        private float dustTimer;

        private float speed;
        private float smoothSpeed;
        private float phase;
        private float breathPhase;
        private float flipSign = 1f;

        private Vector3 baseLocalPosition;   // 角色相对父节点的原始位置，起伏在此基础上叠加
        private float baseHeight;            // 角色自身高度（世界单位），用来把幅度换成比例
        private float footY = -0.4f;         // 脚底相对轴心的 y，影子与尘土都贴在这里
        private float lastFlipSign = 1f;
        private float turnSquash;            // 转身瞬间的横向挤压，1 → 0 衰减
        private Vector3 lastRootPos;         // 上一帧角色根位置，用来实测移动速度
        private bool hasLastRootPos;
        private float lastMeasured;
        private float logTimer = 1.5f;

        private static Sprite shadowSprite;
        private static Sprite dustSprite;

        public static void Attach(GameObject character)
        {
            if (character == null) return;
            if (character.GetComponent<HeroMotionFX>() != null) return;
            character.AddComponent<HeroMotionFX>();
        }

        private void Awake()
        {
            body = GetComponent<SpriteRenderer>();
            animator = GetComponent<Animator>();

            if (body == null)
            {
                enabled = false;
                return;
            }

            CreateShadow();
            CreateDust();

            baseLocalPosition = transform.localPosition;
            lastFlipSign = transform.localScale.x < 0f ? -1f : 1f;
        }

        private void CreateShadow()
        {
            shadow = new GameObject("Hero Shadow").AddComponent<SpriteRenderer>();
            shadow.transform.SetParent(transform, false);
            shadow.sprite = GetShadowSprite();
            shadow.color = new Color(0.03f, 0.07f, 0.06f, 0.22f);
            shadow.sortingOrder = body.sortingOrder - 1;
            shadow.transform.localPosition = new Vector3(0f, 0.02f, 0f);
            shadow.transform.localScale = ShadowBaseScale;
        }

        private void CreateDust()
        {
            dustRoot = new GameObject("Hero Dust").transform;
            dustRoot.SetParent(transform, false);
            dustRoot.localPosition = Vector3.zero;

            dust = new SpriteRenderer[DUST_POOL_SIZE];
            dustLife = new float[DUST_POOL_SIZE];
            dustVelocity = new Vector3[DUST_POOL_SIZE];

            var sprite = GetDustSprite();

            for (int i = 0; i < DUST_POOL_SIZE; i++)
            {
                var sr = new GameObject("Dust " + i).AddComponent<SpriteRenderer>();
                sr.transform.SetParent(dustRoot, false);
                sr.sprite = sprite;
                sr.color = new Color(0.72f, 0.82f, 0.74f, 0f);
                sr.sortingOrder = body.sortingOrder - 2;
                dust[i] = sr;
            }
        }

        private void LateUpdate()
        {
            if (body == null) return;

            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            ReadSpeed(dt);

            // 兜底：角色确实在位移、状态机却还停在 Idle，就直接切跑步。
            // 之前腿"只抖不迈"的一个可能原因就是状态机没进 Run。
            if (animator != null && lastMeasured > 0.12f && !animator.IsInTransition(0))
            {
                var cur = animator.GetCurrentAnimatorStateInfo(0);
                if (cur.shortNameHash == IDLE_STATE)
                    animator.CrossFadeInFixedTime(RUN_STATE, 0.08f);
                else if (cur.shortNameHash == CRIMSON_IDLE_STATE)
                    animator.CrossFadeInFixedTime(CRIMSON_RUN_STATE, 0.08f);
            }

            smoothSpeed = Mathf.Lerp(smoothSpeed, speed, dt * 12f);

            // 精灵翻转用的是根节点的 localScale.x 符号，这里沿用，避免打乱朝向
            flipSign = transform.localScale.x < 0f ? -1f : 1f;

            // 转身瞬间横向收一下，让转向有重量感
            if (flipSign != lastFlipSign)
            {
                lastFlipSign = flipSign;
                turnSquash = 1f;
            }
            turnSquash = Mathf.MoveTowards(turnSquash, 0f, dt * 6f);

            // 角色高度在首次拿到精灵后测量一次，之后用比例算幅度
            if (baseHeight <= 0f && body.sprite != null)
            {
                var b = body.bounds;
                baseHeight = b.size.y;
                // 可见像素包围盒的底边才是脚底；换算回局部坐标
                float ls = Mathf.Max(0.0001f, transform.lossyScale.y);
                footY = (b.min.y - transform.position.y) / ls;
            }
            float h = baseHeight > 0.01f ? baseHeight : 1f;

            float moving = Mathf.Clamp01(smoothSpeed);

            // 步态相位：优先读 Animator 的播放进度，身体起伏与腿部换帧才会严丝合缝。
            // 5 帧一循环 = 完整两步，|sin| 恰好两个波峰，与左右脚各触地一次对应。
            phase += dt * Mathf.Lerp(0f, 7.5f, moving);
            breathPhase += dt * 2.1f;

            float gait = phase;
            bool playingRun = false;
            if (animator != null && animator.runtimeAnimatorController != null)
            {
                var st = animator.GetCurrentAnimatorStateInfo(0);
                playingRun = (st.shortNameHash == RUN_STATE || st.shortNameHash == CRIMSON_RUN_STATE)
                    && !animator.IsInTransition(0);
                if (playingRun) gait = Mathf.Repeat(st.normalizedTime, 1f) * Mathf.PI * 2f;
            }

            float stride = Mathf.Abs(Mathf.Sin(gait));   // 0 = 触地，1 = 腾空
            float bob = 0f;
            float lean = 0f;
            float squash = 0f;

            if (moving > 0.02f)
            {
                // 跑动：幅度按角色高度取比例，与像素尺度无关
                bob = stride * h * 0.030f * moving;
                lean = 2.6f * moving;                       // 只留常驻前倾，左右摆会让人像在抖
                squash = (1f - stride) * 0.016f * moving;    // 触地轻微压扁
                squash -= stride * 0.006f * moving;          // 腾空轻微拉长
            }
            else
            {
                // 待机呼吸
                float breath = Mathf.Sin(breathPhase);
                bob = h * (0.004f + breath * 0.006f);
                lean = Mathf.Sin(breathPhase * 0.5f) * 0.5f;
                squash = breath * 0.016f;
            }

            // 关键修正：起伏必须落到角色本身。之前 bob 只喂给了影子，
            // 角色位置纹丝不动，所以跑起来像"站着平移"。
            transform.localPosition = baseLocalPosition + Vector3.up * bob;

            var scale = transform.localScale;
            scale.x = flipSign * (1f + squash) * (1f - turnSquash * 0.06f);
            scale.y = 1f - squash;
            transform.localScale = scale;

            // 前倾方向要跟着朝向走：朝右是顺时针(-z)，朝左是逆时针(+z)。
            // 写反会让角色一直后仰，看起来像在往后退。
            transform.localRotation = Quaternion.Euler(0f, 0f, -lean * flipSign);

            if (shadow != null)
            {
                shadow.sortingOrder = body.sortingOrder - 1;

                // 离地越高影子越小越淡；位置要减掉 bob，影子才留在地面上
                float lift = Mathf.Clamp01(bob / (h * 0.05f));
                float s = Mathf.Lerp(1f, 0.72f, lift);
                shadow.transform.localScale = ShadowBaseScale * s;
                var c = shadow.color;
                c.a = Mathf.Lerp(0.34f, 0.15f, lift);
                shadow.color = c;
                shadow.transform.localPosition = new Vector3(0f, footY - bob, 0f);
            }

            UpdateDust(dt);
            LogWalkState(dt);
        }

        /// <summary>
        /// 每 2 秒留一行诊断：确认走路时状态机停在哪个 clip、精灵有没有真的换帧。
        /// 如果 clip 一直显示 Idle 而 mov 有值，就是状态机没切过去；
        /// 如果 clip 是 Wizard Run 但 sprite 名字不变，就是贴图没重新导入或帧引用失效。
        /// </summary>
        private void LogWalkState(float dt)
        {
            logTimer -= dt;
            if (logTimer > 0f) return;
            logTimer = 2f;
            if (animator == null || body.sprite == null) return;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            string clip = "none";
            var info = animator.GetCurrentAnimatorClipInfo(0);
            if (info.Length > 0 && info[0].clip != null) clip = info[0].clip.name;

            var st = animator.GetCurrentAnimatorStateInfo(0);
            Debug.Log("[WALK] clip=" + clip
                + " nt=" + Mathf.Repeat(st.normalizedTime, 1f).ToString("F2")
                + " sprite=" + body.sprite.name
                + " spd=" + speed.ToString("F2")
                + " mov=" + lastMeasured.ToString("F2"));
#endif
        }

        private void ReadSpeed(float dt)
        {
            // 实测位移速度：不管外部系统有没有写 Animator 的 Speed，动作都能起来。
            // 用父节点（PlayerBehavior）的位置，避免把自己算出来的起伏叠进去。
            var root = transform.parent != null ? transform.parent : transform;
            Vector3 now = root.position;
            float measured = 0f;
            if (hasLastRootPos && dt > 0f)
            {
                float dist = (now - lastRootPos).magnitude;
                measured = Mathf.Clamp01(dist / (dt * 3f));   // 3 单位/秒视为全速
            }
            lastRootPos = now;
            hasLastRootPos = true;
            lastMeasured = measured;

            float param = animator != null ? Mathf.Clamp01(animator.GetFloat("Speed")) : 0f;

            // 角色确实在走、动画状态机却还停在 Idle：补写参数，让跑步帧真的播起来
            if (animator != null && measured > 0.08f && param < 0.05f)
            {
                animator.SetFloat("Speed", measured);
                param = measured;
            }

            speed = Mathf.Max(param, measured);
        }

        private void UpdateDust(float dt)
        {
            if (dust == null) return;

            // 触发新尘土
            dustTimer -= dt;
            if (smoothSpeed > 0.25f && dustTimer <= 0f)
            {
                dustTimer = Mathf.Lerp(0.22f, 0.1f, smoothSpeed);
                SpawnDust();
            }

            for (int i = 0; i < dust.Length; i++)
            {
                if (dustLife[i] <= 0f) continue;

                dustLife[i] -= dt;

                var sr = dust[i];
                var p = sr.transform.localPosition + dustVelocity[i] * dt;
                dustVelocity[i] += new Vector3(0f, 0.35f, 0f) * dt;
                sr.transform.localPosition = p;

                float t = Mathf.Clamp01(dustLife[i] / 0.45f);
                var c = sr.color;
                c.a = t * t * 0.42f;
                sr.color = c;

                float s = Mathf.Lerp(DustStartScale * 0.8f, DustStartScale * 1.5f, 1f - t);
                sr.transform.localScale = new Vector3(s, s * 0.8f, 1f);

                if (dustLife[i] <= 0f)
                {
                    sr.enabled = false;
                }
            }
        }

        private void SpawnDust()
        {
            int index = dustCursor;
            dustCursor = (dustCursor + 1) % dust.Length;

            var sr = dust[index];
            sr.enabled = true;
            sr.sortingOrder = body.sortingOrder - 2;

            float dir = -flipSign;
            sr.transform.localPosition = new Vector3(dir * 0.08f + Random.Range(-0.05f, 0.05f), footY + 0.03f, 0f);
            sr.transform.localScale = new Vector3(DustStartScale, DustStartScale * 0.78f, 1f);

            dustVelocity[index] = new Vector3(dir * Random.Range(0.18f, 0.45f), Random.Range(0.06f, 0.22f), 0f);
            dustLife[index] = 0.45f;

            var c = sr.color;
            c.a = 0.4f;
            sr.color = c;
        }

        private static Sprite GetShadowSprite()
        {
            if (shadowSprite != null) return shadowSprite;

            const int size = 96;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Hero Shadow",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half;
                    float dy = (y - half) / half;
                    float d = Mathf.Sqrt(dx * dx * 1.05f + dy * dy * 2.6f);
                    float a = Mathf.Clamp01(1f - d);
                    a = a * a;
                    byte alpha = (byte)(a * 255f);
                    pixels[y * size + x] = new Color32(255, 255, 255, alpha);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);

            shadowSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 500f, 0, SpriteMeshType.FullRect);
            shadowSprite.name = "Hero Shadow";
            return shadowSprite;
        }

        private static Sprite GetDustSprite()
        {
            if (dustSprite != null) return dustSprite;

            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Hero Dust",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half;
                    float dy = (y - half) / half;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(1f - d);
                    a = a * a * a;
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);

            dustSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 500f, 0, SpriteMeshType.FullRect);
            dustSprite.name = "Hero Dust";
            return dustSprite;
        }
    }
}
