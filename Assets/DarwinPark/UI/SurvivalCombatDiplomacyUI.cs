using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：生存模式战斗与种群外交 UI。
    /// 1) 在屏幕顶部从右往左 3/4 处（左起 25% 位置）绘制圆形「战斗显示」快捷按钮（交战脉冲 + 投降请求角标）；
    /// 2) 点击打开「种群战斗与外交总览」弹窗，支持主动向其他种群发起战斗、请求停止战斗、接受/拒绝敌方投降请求。
    /// </summary>
    public sealed class SurvivalCombatDiplomacyUI : MonoBehaviour
    {
        public static SurvivalCombatDiplomacyUI Instance { get; private set; }
        public bool Visible { get; private set; }

        private const float ButtonDiameter = 48f;
        private const float ButtonTopY = 12f;

        private readonly List<PopulationSummary> _populations = new(24);
        private readonly List<PopulationWarRecord> _activeWars = new(8);

        private Texture2D _circleIdleTex;
        private Texture2D _circleWarTex;
        private Texture2D _circleAlertTex;
        private GUIStyle _iconBtnStyle;
        private GUIStyle _badgeStyle;
        private Vector2 _scroll;
        private bool _blockedInputByUs;
        private string _lastFeedback = "";

        private void Awake() => Instance = this;

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (_circleIdleTex != null) Destroy(_circleIdleTex);
            if (_circleWarTex != null) Destroy(_circleWarTex);
            if (_circleAlertTex != null) Destroy(_circleAlertTex);
        }

        private void OnDisable() => Close();

        public void Open()
        {
            if (Visible) return;
            Visible = true;
            if (!GameInputGate.Blocked)
            {
                GameInputGate.Blocked = true;
                _blockedInputByUs = true;
            }
            EntityPossessionInput.Instance?.Suspend();
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        public void Close()
        {
            if (!Visible) return;
            Visible = false;
            if (_blockedInputByUs)
            {
                GameInputGate.Blocked = false;
                _blockedInputByUs = false;
            }
        }

        private void Update()
        {
            if (!WorldAuthority.IsSurvival || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading)
            {
                if (Visible) Close();
                return;
            }

            if (Visible)
            {
                if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
                if (!Cursor.visible) Cursor.visible = true;
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    GameInputGate.ConsumeEscape();
                    Close();
                }
            }
        }

        private void EnsureTextures()
        {
            if (_circleIdleTex != null) return;
            _circleIdleTex = BuildCircle(new Color(0.05f, 0.14f, 0.19f, 0.90f), new Color(0.26f, 0.72f, 0.76f, 0.95f));
            _circleWarTex = BuildCircle(new Color(0.28f, 0.07f, 0.08f, 0.94f), new Color(0.96f, 0.32f, 0.28f, 1f));
            _circleAlertTex = BuildCircle(new Color(0.28f, 0.20f, 0.05f, 0.95f), new Color(0.98f, 0.76f, 0.20f, 1f));

            _iconBtnStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 11,
                fontStyle = FontStyle.Bold
            };
            _iconBtnStyle.normal.textColor = new Color(0.94f, 0.98f, 1f, 1f);

            _badgeStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 10,
                fontStyle = FontStyle.Bold
            };
            _badgeStyle.normal.textColor = Color.white;
        }

        private static Texture2D BuildCircle(Color fill, Color border)
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            float half = (size - 1) * 0.5f;
            float outerR = half - 1f;
            float innerR = outerR - 3.2f;
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - half;
                    float dy = y - half;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    if (dist > outerR + 1f) pixels[y * size + x] = Color.clear;
                    else if (dist >= innerR)
                    {
                        var c = border;
                        c.a *= 1f - Mathf.Clamp01(dist - outerR);
                        pixels[y * size + x] = c;
                    }
                    else pixels[y * size + x] = fill;
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(false, true);
            return tex;
        }

        private void OnGUI()
        {
            if (!WorldAuthority.IsSurvival || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading || WorldRuntimeGate.Recording)
                return;

            EnsureTextures();
            RuntimeMenuTheme.Apply();

            string playerGroup = PopulationDiplomacyManager.GetPlayerPopulationGroupId();
            int activeWarCount = PopulationDiplomacyManager.CountActiveWarsFor(playerGroup, out int pendingSurrenders);

            // 1) 仅当存在活跃交战、待处理投降请求或弹窗已打开时才显示圆形战斗快捷按钮，平时无战斗时隐藏
            if ((activeWarCount > 0 || pendingSurrenders > 0 || Visible) && (!GameInputGate.Blocked || Visible))
            {
                GUI.depth = -220;
                float cx = Screen.width * 0.65f;
                float dockHeight = Mathf.Clamp(Screen.height * 0.195f, 130f, 220f);
                float btnY = Mathf.Max(ButtonTopY, Screen.height - dockHeight - ButtonDiameter - 12f);
                var btnRect = new Rect(cx - ButtonDiameter * 0.5f, btnY, ButtonDiameter, ButtonDiameter);
                var tex = pendingSurrenders > 0 ? _circleAlertTex : (activeWarCount > 0 ? _circleWarTex : _circleIdleTex);
                GUI.DrawTexture(btnRect, tex);
                if (GUI.Button(btnRect, "⚔\n战斗", _iconBtnStyle))
                {
                    if (Visible) Close();
                    else Open();
                }

                if (pendingSurrenders > 0)
                {
                    var badgeRect = new Rect(btnRect.xMax - 16f, btnRect.y - 2f, 18f, 18f);
                    GUI.DrawTexture(badgeRect, _circleAlertTex);
                    GUI.Label(badgeRect, "🏳", _badgeStyle);
                }
                else if (activeWarCount > 0)
                {
                    var badgeRect = new Rect(btnRect.xMax - 16f, btnRect.y - 2f, 18f, 18f);
                    GUI.DrawTexture(badgeRect, _circleWarTex);
                    GUI.Label(badgeRect, activeWarCount.ToString(), _badgeStyle);
                }

                // 底部轻提示条（外交状态变动）
                if (!Visible && Time.unscaledTime <= PopulationDiplomacyManager.LastDiplomacyToastUntil && !string.IsNullOrEmpty(PopulationDiplomacyManager.LastDiplomacyToast))
                {
                    var toastRect = new Rect(cx - 170f, btnRect.yMax + 6f, 340f, 28f);
                    GUI.Box(toastRect, PopulationDiplomacyManager.LastDiplomacyToast);
                }
            }

            if (!Visible) return;

            // 2) 种群战斗与外交总览弹窗
            GUI.depth = -270;
            GUI.color = new Color(0.03f, 0.06f, 0.09f, 0.56f);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = Color.white;

            float w = Mathf.Clamp(Screen.width * 0.66f, 640f, 880f);
            float h = Mathf.Clamp(Screen.height * 0.72f, 440f, 640f);
            var panel = new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h);
            GUI.Box(panel, GUIContent.none);

            GUILayout.BeginArea(new Rect(panel.x + 16f, panel.y + 12f, panel.width - 32f, panel.height - 24f));
            GUILayout.BeginHorizontal();
            GUILayout.Label("种群战斗与外交总览", RuntimeMenuTheme.Title);
            GUILayout.FlexibleSpace();
            string myStatus = string.IsNullOrEmpty(playerGroup)
                ? "当前未加入种群（独居）"
                : $"我方种群：{PopulationDiplomacyManager.GetGroupName(playerGroup)} · 累计击杀 {PopulationDiplomacyManager.GetGroupKills(playerGroup)}";
            GUILayout.Label(myStatus, RuntimeMenuTheme.Muted);
            GUILayout.Space(10f);
            if (GUILayout.Button("关闭", RuntimeMenuTheme.Primary, GUILayout.Width(68f), GUILayout.Height(26f))) Close();
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(_lastFeedback))
            {
                GUILayout.Space(4f);
                GUILayout.Label("📢 " + _lastFeedback, RuntimeMenuTheme.Selected);
            }

            GUILayout.Space(8f);
            _scroll = GUILayout.BeginScrollView(_scroll);

            // A) 正在进行的种群战斗
            PopulationDiplomacyManager.GetActiveWarsFor(playerGroup, _activeWars);
            GUILayout.Label($"当前交战中的敌对种群（{_activeWars.Count}）", RuntimeMenuTheme.Title);
            if (_activeWars.Count == 0)
            {
                GUILayout.Label("当前我方种群处于和平状态，可在下方主动向其他种群发起战斗。", RuntimeMenuTheme.Muted);
            }
            else
            {
                for (int i = 0; i < _activeWars.Count; i++)
                {
                    var war = _activeWars[i];
                    string enemy = war.OpponentOf(playerGroup);
                    string enemyName = PopulationDiplomacyManager.GetGroupName(enemy);
                    float myLoss = war.LossRatioOf(playerGroup) * 100f;
                    float enemyLoss = war.LossRatioOf(enemy) * 100f;
                    bool enemySurrendering = string.Equals(war.PendingSurrenderFrom, enemy, StringComparison.Ordinal);

                    GUILayout.BeginVertical(GUI.skin.box);
                    GUILayout.BeginHorizontal();
                    GUILayout.Label($"⚔ 与「{enemyName}」交战中", RuntimeMenuTheme.Selected);
                    GUILayout.FlexibleSpace();
                    GUILayout.Label($"我方战损：{war.CasualtiesOf(playerGroup)}/{war.InitialCountOf(playerGroup)} ({myLoss:F0}%)  |  敌方战损：{war.CasualtiesOf(enemy)}/{war.InitialCountOf(enemy)} ({enemyLoss:F0}%)");
                    GUILayout.EndHorizontal();

                    if (!string.IsNullOrEmpty(war.LastEventNote))
                        GUILayout.Label(war.LastEventNote, RuntimeMenuTheme.Muted);

                    GUILayout.BeginHorizontal();
                    if (enemySurrendering)
                    {
                        GUILayout.Label("🏳 对方战损 ≥20%，已请求投降！", RuntimeMenuTheme.Selected);
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button("接受投降（停战）", RuntimeMenuTheme.Primary, GUILayout.Width(130f), GUILayout.Height(26f)))
                        {
                            PopulationDiplomacyManager.RespondToSurrender(playerGroup, enemy, accept: true);
                            _lastFeedback = $"已接受「{enemyName}」的投降请求。";
                        }
                        if (GUILayout.Button("拒绝（继续战斗）", GUILayout.Width(124f), GUILayout.Height(26f)))
                        {
                            PopulationDiplomacyManager.RespondToSurrender(playerGroup, enemy, accept: false);
                            _lastFeedback = $"已拒绝「{enemyName}」的投降，战斗继续。";
                        }
                    }
                    else
                    {
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button("集结全群反击", GUILayout.Width(112f), GUILayout.Height(26f)))
                        {
                            int sent = PopulationDiplomacyManager.RallyPopulationAttack(playerGroup, enemy);
                            _lastFeedback = sent > 0 ? $"已集结 {sent} 名本种群战斗单位向「{enemyName}」发起攻击！" : "当前暂无可用的成年战斗单位。";
                        }
                        if (GUILayout.Button("🏳 请求停止战斗", RuntimeMenuTheme.Primary, GUILayout.Width(124f), GUILayout.Height(26f)))
                        {
                            PopulationDiplomacyManager.RequestPeace(playerGroup, enemy, out _lastFeedback);
                        }
                    }
                    GUILayout.EndHorizontal();
                    GUILayout.EndVertical();
                }
            }

            GUILayout.Space(12f);

            // B) 全星球活跃种群列表（主动宣战入口）
            PopulationDiplomacyManager.CollectPopulationSummaries(_populations);
            GUILayout.Label($"全星球活跃种群（共 {_populations.Count} 支）", RuntimeMenuTheme.Title);
            if (_populations.Count == 0)
            {
                GUILayout.Label("当前星球尚无已成型的活跃种群。", RuntimeMenuTheme.Muted);
            }
            else
            {
                for (int i = 0; i < _populations.Count; i++)
                {
                    var pop = _populations[i];
                    GUILayout.BeginHorizontal(GUI.skin.box);
                    string tag = pop.IsPlayerPopulation ? "【我方】" : "";
                    GUILayout.Label($"{tag}{pop.DisplayName}  |  成员 {pop.MemberCount}（战力单位 {pop.CombatantCount}） |  综合战力 {pop.TotalCombatPower:F0}  |  累计击杀 {pop.CumulativeKills}");
                    GUILayout.FlexibleSpace();

                    if (pop.IsPlayerPopulation)
                    {
                        GUILayout.Label("本方种群", RuntimeMenuTheme.Selected, GUILayout.Width(86f));
                    }
                    else if (string.IsNullOrEmpty(playerGroup))
                    {
                        GUI.enabled = false;
                        GUILayout.Button("需先加入种群", GUILayout.Width(104f), GUILayout.Height(24f));
                        GUI.enabled = true;
                    }
                    else if (PopulationDiplomacyManager.AreAtWar(playerGroup, pop.GroupId))
                    {
                        GUILayout.Label("⚔ 交战中", RuntimeMenuTheme.Selected, GUILayout.Width(86f));
                    }
                    else if (PopulationDiplomacyManager.IsInTruce(playerGroup, pop.GroupId))
                    {
                        GUILayout.Label("🕊 停战期", RuntimeMenuTheme.Muted, GUILayout.Width(86f));
                    }
                    else
                    {
                        if (GUILayout.Button("⚔ 发起战斗", RuntimeMenuTheme.Primary, GUILayout.Width(96f), GUILayout.Height(24f)))
                        {
                            PopulationDiplomacyManager.DeclareWar(playerGroup, pop.GroupId, rallyInitiator: true);
                            _lastFeedback = $"已向「{pop.DisplayName}」宣战，并集结本种群战斗单位！";
                        }
                    }
                    GUILayout.EndHorizontal();
                }
            }

            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }
    }
}
