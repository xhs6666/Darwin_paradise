using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：生存模式右上角方形「胜利结算」快捷按钮 + 仿《文明6》五路径胜利进度总览与胜利庆典弹窗。
    /// </summary>
    public sealed class SurvivalVictoryUI : MonoBehaviour
    {
        public static SurvivalVictoryUI Instance { get; private set; }
        public bool Visible { get; private set; }

        private const float ButtonSize = 52f;
        private const float TopRightMargin = 14f;

        private bool _blockedInputByUs;
        private bool _pausedClockByUs;
        private Vector2 _scroll;
        private GUIStyle _squareBtnStyle;
        private GUIStyle _percentStyle;

        private void Awake() => Instance = this;
        private void OnDestroy() { if (Instance == this) Instance = null; }
        private void OnDisable() => Close();

        public void Open(bool pauseClock = false)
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
            if (pauseClock && ServiceLocator.TryGet<SimulationClock>(out var clock) && clock.IsRunning)
            {
                clock.Pause();
                _pausedClockByUs = true;
            }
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
            if (_pausedClockByUs && ServiceLocator.TryGet<SimulationClock>(out var clock))
            {
                clock.Play();
                _pausedClockByUs = false;
            }
        }

        private void Update()
        {
            if (!WorldAuthority.IsSurvival || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading)
            {
                if (Visible) Close();
                return;
            }

            var tracker = SurvivalVictoryTracker.Instance;
            if (tracker != null && tracker.PendingCelebrationPopup && !tracker.ContinuePlaying && !Visible)
            {
                tracker.PendingCelebrationPopup = false;
                Open(pauseClock: true);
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

        private void EnsureStyles()
        {
            if (_squareBtnStyle != null) return;
            _squareBtnStyle = new GUIStyle(GUI.skin.button)
            {
                alignment = TextAnchor.UpperCenter,
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                padding = new RectOffset(2, 2, 6, 2)
            };
            _percentStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 10,
                fontStyle = FontStyle.Bold
            };
            _percentStyle.normal.textColor = UIVisualTheme.Accent;
        }

        private void OnGUI()
        {
            if (!WorldAuthority.IsSurvival || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading || WorldRuntimeGate.Recording)
                return;

            var tracker = SurvivalVictoryTracker.Instance;
            if (tracker == null) return;

            RuntimeMenuTheme.Apply();
            EnsureStyles();

            // 1) 屏幕右上角方形「胜利结算」快捷按钮
            if (!GameInputGate.Blocked || Visible)
            {
                GUI.depth = -220;
                var btnRect = new Rect(Screen.width - TopRightMargin - ButtonSize, TopRightMargin, ButtonSize, ButtonSize);
                bool achieved = tracker.AchievedKind != SurvivalVictoryKind.None;
                if (GUI.Button(btnRect, achieved ? "🏆\n已胜利" : "🏆\n胜利", _squareBtnStyle))
                {
                    if (Visible) Close();
                    else Open(pauseClock: false);
                }

                // 方形按钮底部迷你进度条
                var barBg = new Rect(btnRect.x + 5f, btnRect.yMax - 11f, btnRect.width - 10f, 5f);
                GUI.color = new Color(0.12f, 0.18f, 0.22f, 0.92f);
                GUI.DrawTexture(barBg, Texture2D.whiteTexture);
                GUI.color = achieved ? new Color(1f, 0.82f, 0.24f, 1f) : UIVisualTheme.Accent;
                GUI.DrawTexture(new Rect(barBg.x, barBg.y, barBg.width * Mathf.Clamp01(tracker.BestProgress01), barBg.height), Texture2D.whiteTexture);
                GUI.color = Color.white;
            }

            if (!Visible) return;

            // 2) 仿《文明6》五路径胜利进度总览 / 胜利庆典弹窗
            GUI.depth = -275;
            GUI.color = new Color(0.03f, 0.06f, 0.09f, 0.62f);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = Color.white;

            float w = Mathf.Clamp(Screen.width * 0.64f, 620f, 840f);
            float h = Mathf.Clamp(Screen.height * 0.72f, 440f, 620f);
            var panel = new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h);
            GUI.Box(panel, GUIContent.none);

            GUILayout.BeginArea(new Rect(panel.x + 18f, panel.y + 14f, panel.width - 36f, panel.height - 28f));

            bool won = tracker.AchievedKind != SurvivalVictoryKind.None;
            GUILayout.BeginHorizontal();
            GUILayout.Label(won ? "🏆 演化胜利结算 · 生存模式" : "🏆 生存模式 · 胜利进度总览（仿文明6多路径）", RuntimeMenuTheme.Title);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("关闭", RuntimeMenuTheme.Primary, GUILayout.Width(68f), GUILayout.Height(26f))) Close();
            GUILayout.EndHorizontal();

            if (won)
            {
                GUILayout.Space(6f);
                string winTitle = tracker.AchievedKind switch
                {
                    SurvivalVictoryKind.BugForever => "「虫子永远存在」— 数量胜利！",
                    SurvivalVictoryKind.Invincible => "「我无敌了」— 武力征服胜利！",
                    SurvivalVictoryKind.EvolutionApex => "「演化巅峰」— 基因科技胜利！",
                    SurvivalVictoryKind.EcoOverlord => "「生态霸主」— 统治胜利！",
                    SurvivalVictoryKind.EternalBloodline => "「永恒血脉」— 纪元胜利！",
                    _ => "生存模式胜利！"
                };
                GUILayout.Label($"★ 恭喜达成 {winTitle}", RuntimeMenuTheme.Selected);
            }

            GUILayout.Space(8f);
            _scroll = GUILayout.BeginScrollView(_scroll);

            var items = tracker.Items;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.BeginHorizontal();
                string statusBadge = item.Achieved ? "★ 已达成" : $"全星球第 {item.PlayerRank} 名";
                GUILayout.Label($"{item.Title}  [{item.Category}]", RuntimeMenuTheme.Title);
                GUILayout.FlexibleSpace();
                GUILayout.Label($"{statusBadge}  ({item.Progress01 * 100f:F0}%)", item.Achieved ? RuntimeMenuTheme.Selected : RuntimeMenuTheme.Muted);
                GUILayout.EndHorizontal();

                // 进度条
                var progRect = GUILayoutUtility.GetRect(panel.width - 68f, 10f);
                GUI.color = new Color(0.12f, 0.18f, 0.23f, 0.92f);
                GUI.DrawTexture(progRect, Texture2D.whiteTexture);
                GUI.color = item.Achieved ? new Color(1f, 0.82f, 0.24f, 1f) : UIVisualTheme.Accent;
                GUI.DrawTexture(new Rect(progRect.x, progRect.y, progRect.width * Mathf.Clamp01(item.Progress01), progRect.height), Texture2D.whiteTexture);
                GUI.color = Color.white;

                GUILayout.Space(4f);
                GUILayout.Label($"达成条件：{item.RequirementSummary}", RuntimeMenuTheme.Muted);
                GUILayout.Label($"当前进度：{item.CurrentStatus}");
                GUILayout.EndVertical();
                GUILayout.Space(4f);
            }

            GUILayout.EndScrollView();

            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("任意一条路径率先达成即可获胜；获胜后可自由选择继续演化。", RuntimeMenuTheme.Muted);
            GUILayout.FlexibleSpace();
            if (won)
            {
                if (GUILayout.Button("再来一回合（继续演化）", RuntimeMenuTheme.Primary, GUILayout.Width(175f), GUILayout.Height(30f)))
                {
                    tracker.ContinuePlaying = true;
                    Close();
                }
            }
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }
    }
}
