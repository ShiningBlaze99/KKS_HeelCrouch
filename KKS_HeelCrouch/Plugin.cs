// KKS_HeelCrouch（0.4.x 以前叫 KKS_StilettoPlus，名字容易和 Stiletto 本體混淆，0.5.0 改名）
// Stiletto 會依鞋跟高度把整個身體（objAnim）往上抬，站姿插入時男女腰高對不上。
// 這個插件掛在 Stiletto.HeelInfoAnimation.Update 之後：
//   - 一律取消抬高（objAnim.y = 0），保留 ksPlug 的水平位移（併入 KKS_StilettoKsPlugFix）。
//   - 腰回原高度後鞋底會陷進地板一個鞋跟高度 → 腳著地時用兩骨 IK（直接轉大腿、膝蓋）把那隻腳往上抬一個鞋跟高度，
//     腰不動 → 膝蓋微彎（看起來是上半身蹲到沒穿高跟的位置）；不著地的腳不動（= 沒開高跟時的位置）。
//   - 不著地的腳也把 Stiletto 的腳踝／腳趾／小腿旋轉退回（遊戲原本的腳型），跪姿等腳平放時才不會腳趾怪彎（可關）。腳踝/腳趾的高跟角度照 Stiletto 保留。
//   - 每隻腳各自判斷、各自平滑；只有一隻腳著地時只抬那隻。
// Stiletto 動畫旗標 CUSTOM_POSE、或 KNEE_BEND 且 FBBIK 可用時，交給 Stiletto 自己處理。
// 0.2.0 用 FBBIK foot effector positionOffset 抬腳，H 場景實測沒有效果 → 0.3.0 改成在 Stiletto 之後直接改骨頭。
// 骨頭每幀會被動畫重寫，所以量腳高時不用扣回自己抬的量。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using RootMotion.FinalIK;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KKS_HeelCrouch
{
    [BepInPlugin(GUID, PluginName, Version)]
    [BepInDependency("com.essu.stiletto", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        public const string GUID = "kks.heelcrouch";
        public const string OldGUID = "kks.stilettoplus";
        public const string PluginName = "KKS_HeelCrouch";
        public const string Version = "0.5.0";

        internal static Plugin Instance;
        internal static ManualLogSource Log;

        // [General]
        internal static ConfigEntry<bool> Enable;
        internal static ConfigEntry<bool> OnlyInH;
        internal static ConfigEntry<bool> ApplyToMales;
        internal static ConfigEntry<float> CrouchStrength;
        internal static ConfigEntry<float> BlendTime;
        internal static ConfigEntry<KeyboardShortcut> ToggleKey;
        // [Ground detection]
        internal static ConfigEntry<float> GroundThreshold;
        internal static ConfigEntry<float> GroundHysteresis;
        internal static ConfigEntry<float> MinKneeHeight;
        internal static ConfigEntry<float> MaxThighAngle;
        internal static ConfigEntry<float> MaxShinAngle;
        internal static ConfigEntry<int> StableFrames;
        // [Compat]
        internal static ConfigEntry<bool> KeepKsPlugOffset;
        internal static ConfigEntry<bool> KeepHeelPoseAirborne;
        // [Debug]
        internal static ConfigEntry<bool> LogStateChanges;

        // Stiletto reflection
        internal static Type HeelAnimType;
        internal static FieldInfo F_body;
        internal static FieldInfo F_leftThigh, F_rightThigh;
        internal static FieldInfo F_leftHighLeg, F_rightHighLeg;
        internal static FieldInfo F_leftFoot, F_rightFoot;
        internal static FieldInfo F_leftToe, F_rightToe;
        internal static FieldInfo F_leftLowLeg, F_rightLowLeg;
        internal static FieldInfo F_fbbik;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            Enable = Config.Bind("General", "Enable", true, "啟用高跟鞋自動蹲低（腰維持原高度，著地時用膝蓋吸收鞋跟高度）。");
            OnlyInH = Config.Bind("General", "Only in H scene", true, "只在 H 場景作用。");
            ApplyToMales = Config.Bind("General", "Apply to males", false, "男角也套用。");
            CrouchStrength = Config.Bind("General", "Crouch strength", 1f,
                new ConfigDescription("著地時把腳往上抬（膝蓋吸收）的比例（1 = 剛好一個鞋跟高度）。", new AcceptableValueRange<float>(0f, 1.5f)));
            BlendTime = Config.Bind("General", "Blend time", 0.2f,
                new ConfigDescription("著地／不著地切換的過渡秒數。", new AcceptableValueRange<float>(0.01f, 2f)));
            ToggleKey = Config.Bind("General", "Toggle key", KeyboardShortcut.Empty, "切換 Enable 的快捷鍵。");

            // 0.1.0 的 "Ground threshold"（0.05）太低：站姿時腳趾骨頭本身就離地約 0.065 m，改用新鍵名
            GroundThreshold = Config.Bind("Ground detection", "Max sole height", 0.12f,
                new ConfigDescription("腳底骨頭（腳踝/腳趾較低者，以沒穿高跟的姿勢算）離角色原點多高以內算著地（m）。站姿約 0.065。", new AcceptableValueRange<float>(0f, 0.5f)));
            GroundHysteresis = Config.Bind("Ground detection", "Release margin", 0.03f,
                new ConfigDescription("已著地的腳要高出 Max sole height 多少才算離地（防止來回切換，m）。", new AcceptableValueRange<float>(0f, 0.2f)));
            MinKneeHeight = Config.Bind("Ground detection", "Min knee height", 0.25f,
                new ConfigDescription("膝蓋要高於原點多少才算站著（排除跪姿，m）。", new AcceptableValueRange<float>(0f, 1f)));
            MaxThighAngle = Config.Bind("Ground detection", "Max thigh angle from down", 180f,
                new ConfigDescription("大腿（髖→膝）與正下方的最大夾角（度）。180 = 不檢查（騎乘位蹲姿大腿約 110～125°）。", new AcceptableValueRange<float>(0f, 180f)));
            MaxShinAngle = Config.Bind("Ground detection", "Max shin angle from down", 75f,
                new ConfigDescription("小腿（膝→腳踝）與正下方的最大夾角（度）。站姿約 15～25、騎乘位蹲姿 38～65；跪姿小腿貼地 66～85 但膝高只有 0.16～0.21，靠 Min knee height 一起排除。", new AcceptableValueRange<float>(0f, 180f)));
            StableFrames = Config.Bind("Ground detection", "Stable frames", 5,
                new ConfigDescription("狀態連續幾幀相同才切換（防抖）。", new AcceptableValueRange<int>(1, 60)));

            KeepHeelPoseAirborne = Config.Bind("Heel pose", "Keep heel pose when not grounded", false,
                "關（預設）：不著地的腳退回遊戲原本的腳型（取消 Stiletto 的腳踝／腳趾／小腿角度）。開：不著地也保留高跟腳型。");

            KeepKsPlugOffset = Config.Bind("Compat", "Keep ksPlug horizontal offset", true,
                "保留 ksPlug 對 objAnim 的水平位移（等同 KKS_StilettoKsPlugFix）。");

            LogStateChanges = Config.Bind("Debug", "Log state changes", true,
                "著地狀態切換時記一行 log（角色、動畫、h、腳底高度、膝高）。");

            if (!InitReflection()) return;

            _harmony = new Harmony(GUID);
            var harmony = _harmony;
            var update = AccessTools.Method(HeelAnimType, "Update");
            if (update == null)
            {
                Log.LogWarning("找不到 Stiletto.HeelInfoAnimation.Update，版本不相容，插件不作用。");
                return;
            }
            harmony.Patch(update,
                prefix: new HarmonyMethod(typeof(Hooks), nameof(Hooks.UpdatePrefix)) { priority = Priority.Last },
                postfix: new HarmonyMethod(typeof(Hooks), nameof(Hooks.UpdatePostfix)) { priority = Priority.Last });
            Log.LogInfo("已掛上 Stiletto.HeelInfoAnimation.Update（參數：" +
                        string.Join(", ", update.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name).ToArray()) + "）");

            SceneManager.sceneLoaded += (s, m) => HScene.Invalidate();
        }

        private Harmony _harmony;

        private void Start()
        {
            // 改名前的舊 DLL 還在的話，兩個會各抬一次腳 → 這個不作用，請使用者刪舊的（Start 時所有插件都已載入）
            if (Chainloader.PluginInfos.ContainsKey(OldGUID))
            {
                _harmony?.UnpatchSelf();
                Log.LogError("偵測到改名前的 KKS_StilettoPlus 還在，兩個同時作用會重複抬腳。這次 KKS_HeelCrouch 不作用；請刪除 BepInEx\\plugins\\KKS_StilettoPlus\\ 後重開遊戲。");
            }

            // 舊插件偵測（掛同一個方法，功能已併入）
            foreach (var kv in Chainloader.PluginInfos)
            {
                var name = kv.Value?.Metadata?.Name ?? "";
                if (kv.Key.IndexOf("stilettoksplugfix", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("StilettoKsPlugFix", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Log.LogWarning("偵測到 KKS_StilettoKsPlugFix。它的功能已併入 HeelCrouch，請移除 BepInEx\\plugins\\KKS_StilettoKsPlugFix\\。");
                }
            }
        }

        private void Update()
        {
            if (ToggleKey.Value.IsDown())
            {
                Enable.Value = !Enable.Value;
                Log.LogMessage("HeelCrouch 自動蹲低：" + (Enable.Value ? "開" : "關"));
            }
        }

        private static bool InitReflection()
        {
            HeelAnimType = AccessTools.TypeByName("Stiletto.HeelInfoAnimation");
            if (HeelAnimType == null)
            {
                Log.LogWarning("找不到 Stiletto（Stiletto.HeelInfoAnimation），插件不作用。");
                return false;
            }
            try
            {
                F_body = Ref("_body");
                F_leftThigh = Ref("_leftThigh"); F_rightThigh = Ref("_rightThigh");
                F_leftHighLeg = Ref("_leftHighLeg"); F_rightHighLeg = Ref("_rightHighLeg");
                F_leftFoot = Ref("_leftFoot"); F_rightFoot = Ref("_rightFoot");
                F_leftToe = Ref("_leftToe"); F_rightToe = Ref("_rightToe");
                F_leftLowLeg = Ref("_leftLowLeg"); F_rightLowLeg = Ref("_rightLowLeg");
                F_fbbik = AccessTools.Field(HeelAnimType, "_fullBodyBiped");
                return true;
            }
            catch (Exception e)
            {
                Log.LogWarning("Stiletto 欄位不相容，插件不作用：" + e.Message);
                return false;
            }
        }

        private static FieldInfo Ref(string name)
        {
            var f = AccessTools.Field(HeelAnimType, name);
            if (f == null || f.FieldType != typeof(Transform))
                throw new MissingFieldException(HeelAnimType.FullName, name);
            return f;
        }

        internal static Transform T(FieldInfo f, object inst) => f.GetValue(inst) as Transform;
    }

    internal static class HScene
    {
        private static bool _known;
        private static bool _inH;
        private static int _checkedFrame = -1000;
        private static readonly Type VrHSceneType = Type.GetType("VRHScene, Assembly-CSharp", false);

        public static void Invalidate() { _known = false; }

        public static bool InH
        {
            get
            {
                // 每 30 幀重新確認一次即可
                if (!_known || Time.frameCount - _checkedFrame > 30)
                {
                    // 一般版（含 KKS_VR mod）是 HSceneProc；官方 VR（KoikatsuSunshine_VR.exe）是 VRHScene，只存在 VR 版 Assembly-CSharp
                    _inH = UnityEngine.Object.FindObjectOfType<HSceneProc>() != null
                           || (VrHSceneType != null && UnityEngine.Object.FindObjectOfType(VrHSceneType) != null);
                    _known = true;
                    _checkedFrame = Time.frameCount;
                }
                return _inH;
            }
        }
    }

    // 單腳狀態：每隻腳各自判斷、各自平滑
    internal class FootState
    {
        public float blend;             // 0 = 不著地，1 = 著地
        public bool grounded;           // 已確認的狀態
        public bool candidate;          // 候選狀態
        public int candidateFrames;
        public float sole, knee, angle, shin; // 最近一次量到的值（log 用）

        public bool Step(bool now)
        {
            if (now == candidate) candidateFrames++;
            else { candidate = now; candidateFrames = 1; }
            if (candidate != grounded && candidateFrames >= Plugin.StableFrames.Value)
            {
                grounded = candidate;
                return true;
            }
            return false;
        }
    }

    internal class CharState
    {
        public ChaControl cha;
        public readonly FootState L = new FootState();
        public readonly FootState R = new FootState();
        public int lastFrame = -1;
        public Vector3 prePos;
        // Stiletto 改之前的 localRotation：左腳踝、左腳趾、左小腿、右腳踝、右腳趾、右小腿
        public readonly Quaternion[] preRot = new Quaternion[6];
        public bool preRotValid;
        public bool customPose;

        public void Reset()
        {
            L.blend = R.blend = 0f;
        }
    }

    internal static class Hooks
    {
        private static readonly Dictionary<object, CharState> States = new Dictionary<object, CharState>();
        private static int _cleanupFrame;

        private static CharState Get(object inst, Transform body)
        {
            if (!States.TryGetValue(inst, out var st))
            {
                st = new CharState { cha = body != null ? body.GetComponentInParent<ChaControl>() : null };
                States[inst] = st;
            }
            if (Time.frameCount - _cleanupFrame > 600)
            {
                _cleanupFrame = Time.frameCount;
                foreach (var k in States.Where(p => p.Value.cha == null).Select(p => p.Key).ToList()) States.Remove(k);
            }
            return st;
        }

        public static void UpdatePrefix(object __instance)
        {
            try
            {
                var body = Plugin.T(Plugin.F_body, __instance);
                if (body == null) return;
                var st = Get(__instance, body);
                st.prePos = body.localPosition;
                st.preRotValid = false;
                if (Plugin.KeepHeelPoseAirborne.Value) return;
                var bones = Hooks.HeelBones(__instance);
                for (int i = 0; i < 6; i++)
                {
                    if (bones[i] == null) return;
                    st.preRot[i] = bones[i].localRotation;
                }
                st.preRotValid = true;
            }
            catch { }
        }

        public static void UpdatePostfix(object __instance, object[] __args)
        {
            try { Run(__instance, __args); }
            catch (Exception e) { Plugin.Log.LogError(e); }
        }

        private static void Run(object inst, object[] args)
        {
            var body = Plugin.T(Plugin.F_body, inst);
            if (body == null) return;
            var st = Get(inst, body);
            var cha = st.cha;
            if (cha == null) return;

            // ---- 1. 先處理 objAnim 位置：不抬高（y=0），保留 ksPlug 水平位移 ----
            var stilettoPos = body.localPosition;
            float x = Plugin.KeepKsPlugOffset.Value ? st.prePos.x : stilettoPos.x;
            float z = Plugin.KeepKsPlugOffset.Value ? st.prePos.z : stilettoPos.z;

            bool active = Plugin.Enable.Value
                          && (!Plugin.OnlyInH.Value || HScene.InH)
                          && (cha.sex == 1 || Plugin.ApplyToMales.Value);

            if (!active)
            {
                // 未啟用：只做 ksPlug 修正（保留 x/z、y 照 Stiletto）
                if (Plugin.KeepKsPlugOffset.Value && (stilettoPos.x != x || stilettoPos.z != z))
                    body.localPosition = new Vector3(x, stilettoPos.y, z);
                st.Reset();
                return;
            }

            // 每次呼叫都要取消抬高（Stiletto 每次都會重設）；著地判斷和 IK 偏移一幀只做一次
            body.localPosition = new Vector3(x, 0f, z);
            if (st.lastFrame == Time.frameCount) { RestoreHeelPose(inst, st); return; }
            st.lastFrame = Time.frameCount;

            float h = GetHeight(args, stilettoPos);
            var ik = Plugin.F_fbbik != null ? Plugin.F_fbbik.GetValue(inst) as FullBodyBipedIK : null;
            bool ikUsable = ik != null && ik.enabled && ik.solver != null;
            // Stiletto 自己處理的情況：CUSTOM_POSE（自己轉腰腿、不抬高），KNEE_BEND 且 FBBIK 可用（自己用 IK 蹲）
            bool customPose = Flag(args, "CUSTOM_POSE");
            st.customPose = customPose;
            bool stilettoKneeBend = customPose || (Flag(args, "KNEE_BEND") && ikUsable);

            // ---- 2. 著地判斷（每隻腳各自判斷；有一隻著地就算著地，只抬著地的那隻） ----
            float rootY = cha.transform.position.y;
            bool hasHeel = h > 0.001f;
            bool lNow = hasHeel && FootGrounded(Plugin.T(Plugin.F_leftThigh, inst), Plugin.T(Plugin.F_leftHighLeg, inst), Plugin.T(Plugin.F_leftFoot, inst), Plugin.T(Plugin.F_leftToe, inst), rootY, st.L);
            bool rNow = hasHeel && FootGrounded(Plugin.T(Plugin.F_rightThigh, inst), Plugin.T(Plugin.F_rightHighLeg, inst), Plugin.T(Plugin.F_rightFoot, inst), Plugin.T(Plugin.F_rightToe, inst), rootY, st.R);

            bool wasAny = st.L.grounded || st.R.grounded;
            bool lChanged = st.L.Step(lNow);
            bool rChanged = st.R.Step(rNow);
            if ((lChanged || rChanged) && Plugin.LogStateChanges.Value)
            {
                bool any = st.L.grounded || st.R.grounded;
                string state = !any ? "不著地→不蹲"
                             : (st.L.grounded && st.R.grounded) ? "雙腳著地→蹲低"
                             : st.L.grounded ? "左腳著地→蹲低（只抬左腳）" : "右腳著地→蹲低（只抬右腳）";
                if (any == wasAny && !(lChanged && rChanged)) state += "（單腳變化）";
                Plugin.Log.LogInfo(string.Format(
                    "{0} [{1}] {2}：h={3:0.000} 腳底 L={4:0.000} R={5:0.000} 膝 L={6:0.00} R={7:0.00} 大腿角 L={8:0} R={9:0} 小腿角 L={11:0} R={12:0}{10}",
                    cha.name, AnimName(cha), state, h,
                    st.L.sole, st.R.sole, st.L.knee, st.R.knee, st.L.angle, st.R.angle,
                    customPose ? "（Stiletto CUSTOM_POSE，跳過）" : stilettoKneeBend ? "（Stiletto KNEE_BEND 已開，跳過）" : "",
                    st.L.shin, st.R.shin));
            }

            // ---- 3. 平滑 ----
            float step = Time.deltaTime / Mathf.Max(0.01f, Plugin.BlendTime.Value);
            st.L.blend = Mathf.MoveTowards(st.L.blend, st.L.grounded && hasHeel ? 1f : 0f, step);
            st.R.blend = Mathf.MoveTowards(st.R.blend, st.R.grounded && hasHeel ? 1f : 0f, step);

            // 不著地的腳退回原本腳型（依 blend 平滑）
            RestoreHeelPose(inst, st);

            // ---- 4. 套用：兩骨 IK 把著地的腳往上抬一個鞋跟高度（鞋底回到地面），腰不動 → 膝蓋彎 ----
            if (stilettoKneeBend) return; // Stiletto 自己在做，避免重複

            float k = h * Plugin.CrouchStrength.Value;
            Vector3 fwd = cha.transform.forward;
            float dl = k * st.L.blend, dr = k * st.R.blend;
            if (dl > 0.0001f) LiftFoot(Plugin.T(Plugin.F_leftThigh, inst), Plugin.T(Plugin.F_leftHighLeg, inst), Plugin.T(Plugin.F_leftFoot, inst), dl, fwd);
            if (dr > 0.0001f) LiftFoot(Plugin.T(Plugin.F_rightThigh, inst), Plugin.T(Plugin.F_rightHighLeg, inst), Plugin.T(Plugin.F_rightFoot, inst), dr, fwd);
        }

        private static readonly Transform[] _bones = new Transform[6];
        internal static Transform[] HeelBones(object inst)
        {
            _bones[0] = Plugin.T(Plugin.F_leftFoot, inst); _bones[1] = Plugin.T(Plugin.F_leftToe, inst); _bones[2] = Plugin.T(Plugin.F_leftLowLeg, inst);
            _bones[3] = Plugin.T(Plugin.F_rightFoot, inst); _bones[4] = Plugin.T(Plugin.F_rightToe, inst); _bones[5] = Plugin.T(Plugin.F_rightLowLeg, inst);
            return _bones;
        }

        // blend=1（著地）保留 Stiletto 的高跟腳型；blend=0（不著地）退回 Stiletto 改之前的旋轉
        private static void RestoreHeelPose(object inst, CharState st)
        {
            if (!st.preRotValid || st.customPose || Plugin.KeepHeelPoseAirborne.Value) return;
            var bones = HeelBones(inst);
            for (int i = 0; i < 6; i++)
            {
                float b = i < 3 ? st.L.blend : st.R.blend;
                if (b >= 0.999f || bones[i] == null) continue;
                bones[i].localRotation = Quaternion.Slerp(st.preRot[i], bones[i].localRotation, b);
            }
        }

        // 兩骨 IK：轉大腿（髖）和膝蓋，讓腳踝往上 lift，腳掌維持原本的世界旋轉（高跟角度不變）。
        // 腳踝原本在 c，目標 t = c + up·lift；先彎膝讓髖到腳踝距離 = |t−a|，再轉大腿對準 t。
        private static void LiftFoot(Transform thigh, Transform knee, Transform foot, float lift, Vector3 fwd)
        {
            if (thigh == null || knee == null || foot == null) return;
            Quaternion footRot = foot.rotation;

            Vector3 a = thigh.position, b = knee.position, c = foot.position;
            Vector3 t = c + Vector3.up * lift;
            float lab = (b - a).magnitude, lbc = (c - b).magnitude;
            if (lab < 1e-4f || lbc < 1e-4f) return;
            float lat = Mathf.Clamp((t - a).magnitude, Mathf.Abs(lab - lbc) + 1e-4f, lab + lbc - 1e-4f);

            // 膝蓋角度：目前 vs 需要
            float cur = Vector3.Angle(a - b, c - b);
            float cosWant = Mathf.Clamp((lab * lab + lbc * lbc - lat * lat) / (2f * lab * lbc), -1f, 1f);
            float want = Mathf.Acos(cosWant) * Mathf.Rad2Deg;
            float delta = want - cur; // <0 = 多彎一點

            Vector3 axis = Vector3.Cross(a - b, c - b);
            if (axis.sqrMagnitude < 1e-10f)
            {
                // 腿完全伸直：用「膝蓋往前彎」決定軸
                axis = Vector3.Cross(c - a, fwd);
                if (axis.sqrMagnitude < 1e-10f) axis = knee.right;
            }
            axis.Normalize();

            // 兩個方向都試，選角度對、且膝蓋往前彎（腳踝相對往後）的那個
            Quaternion r1 = Quaternion.AngleAxis(-delta, axis), r2 = Quaternion.AngleAxis(delta, axis);
            Vector3 c1 = b + r1 * (c - b), c2 = b + r2 * (c - b);
            float e1 = Mathf.Abs(Vector3.Angle(a - b, c1 - b) - want), e2 = Mathf.Abs(Vector3.Angle(a - b, c2 - b) - want);
            Quaternion r = (Mathf.Abs(e1 - e2) > 0.01f) ? (e1 < e2 ? r1 : r2)
                                                        : (Vector3.Dot(c1 - c, fwd) <= Vector3.Dot(c2 - c, fwd) ? r1 : r2);
            knee.rotation = r * knee.rotation;

            // 大腿對準目標
            Vector3 c3 = foot.position;
            thigh.rotation = Quaternion.FromToRotation(c3 - a, t - a) * thigh.rotation;

            foot.rotation = footRot;
        }

        private static bool FootGrounded(Transform thigh, Transform knee, Transform foot, Transform toe,
                                         float rootY, FootState fs)
        {
            fs.sole = 99f; fs.knee = 0f; fs.angle = 180f; fs.shin = 180f;
            if (foot == null || knee == null || thigh == null) return false;
            float fy = foot.position.y;
            float ty = toe != null ? toe.position.y : fy;
            fs.sole = Mathf.Min(fy, ty) - rootY;
            fs.knee = knee.position.y - rootY;
            fs.angle = Vector3.Angle(knee.position - thigh.position, Vector3.down);
            fs.shin = Vector3.Angle(foot.position - knee.position, Vector3.down);
            // 已著地的腳放寬一點才算離地（遲滯），避免數值剛好卡在門檻上時來回切換
            bool g = fs.grounded;
            float maxSole = Plugin.GroundThreshold.Value + (g ? Plugin.GroundHysteresis.Value : 0f);
            float minKnee = Plugin.MinKneeHeight.Value - (g ? 0.05f : 0f);
            float maxShin = Plugin.MaxShinAngle.Value + (g ? 10f : 0f);
            float maxThigh = Plugin.MaxThighAngle.Value + (g ? 10f : 0f);
            return fs.sole < maxSole
                   && fs.knee > minKnee
                   && fs.angle <= maxThigh
                   && fs.shin < maxShin;
        }

        private static float GetHeight(object[] args, Vector3 stilettoPos)
        {
            if (args != null)
                foreach (var a in args)
                    if (a is Vector3 v) return v.y;
            return stilettoPos.y;
        }

        // Stiletto.Models.AnimationFlags 的 bool 屬性（KNEE_BEND、CUSTOM_POSE）
        private static readonly Dictionary<string, PropertyInfo> FlagProps = new Dictionary<string, PropertyInfo>();
        private static bool Flag(object[] args, string name)
        {
            if (args == null || args.Length == 0 || args[0] == null) return false;
            var f = args[0];
            if (!FlagProps.TryGetValue(name, out var p))
            {
                p = AccessTools.Property(f.GetType(), name);
                if (p != null && p.PropertyType != typeof(bool)) p = null;
                FlagProps[name] = p;
                if (p == null) Plugin.Log.LogWarning("AnimationFlags（" + f.GetType().FullName + "）找不到 " + name + "，視為未開。");
            }
            return p != null && (bool)p.GetValue(f, null);
        }

        private static string AnimName(ChaControl cha)
        {
            try
            {
                var anim = cha.animBody;
                if (anim == null) return "?";
                var clips = anim.GetCurrentAnimatorClipInfo(0);
                return clips.Length > 0 ? clips[0].clip.name : "?";
            }
            catch { return "?"; }
        }
    }
}
