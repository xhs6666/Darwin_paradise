using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Planet;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：生存模式灾害预警横幅与世界规则实时状态胶囊（顶部居中，完全非阻塞，不影响点击与操作）。
    /// - 灾害触发时弹出 8 秒醒目预警横幅，给出灾害名称、规则与生存应对建议；
    /// - 存在活跃气象/灾变事件时显示实时倒计时胶囊；
    /// - 开局 180 游戏天生态保护期开启期间显示轻量保护期倒计时提示。
    /// </summary>
    public sealed class SurvivalDisasterBannerUI : MonoBehaviour
    {
        public static SurvivalDisasterBannerUI Instance { get; private set; }

        private string _alertTitle = "";
        private string _alertHint = "";
        private Color _alertAccent = new(0.95f, 0.56f, 0.24f);
        private float _alertUntilUnscaled;

        private static GUIStyle _titleStyle, _hintStyle, _pillStyle;
        private static Texture2D _solidTex;

        private void Awake() => Instance = this;

        private void OnEnable() => DisasterEventSystem.DisasterTriggered += OnDisasterTriggered;

        private void OnDisable() => DisasterEventSystem.DisasterTriggered -= OnDisasterTriggered;

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void OnDisasterTriggered(DisasterEventLogEntry entry, DisasterEventKind kind)
        {
            if (entry == null) return;
            _alertTitle = $"⚠ 灾害预警：{entry.disasterLabel}（{entry.ruleSummary}）";
            (_alertHint, _alertAccent) = kind switch
            {
                DisasterEventKind.Meteor => ("陨石撞击区域内圈致命，随后进入扬尘降温，请立即指挥种群撤离落点", new Color(0.92f, 0.30f, 0.26f)),
                DisasterEventKind.Volcano => ("火山区域持续高温灼烧，请远离喷发带并防范气候升温", new Color(0.95f, 0.44f, 0.18f)),
                DisasterEventKind.Heatwave => ("全球/局部酷热来袭，小体型与耐热基因更具优势，建议向高纬或水域迁徙", new Color(0.96f, 0.58f, 0.20f)),
                DisasterEventKind.ColdSnap => ("极寒大冰期降临，大体型与耐寒基因更具优势，浅海结冰可跨海迁徙", new Color(0.32f, 0.78f, 0.98f)),
                DisasterEventKind.Rain => ("强降雨区域湿度激增，注意防范低洼积水与水中体力消耗", new Color(0.28f, 0.70f, 0.96f)),
                DisasterEventKind.Snow => ("降雪寒流来袭，温度下降，请确保幼体与老年个体饱食度充足", new Color(0.66f, 0.86f, 0.98f)),
                _ => ("自然环境发生剧烈变化，请注意观察族群生存状态", new Color(0.90f, 0.72f, 0.30f))
            };
            _alertUntilUnscaled = Time.unscaledTime + 8.5f;
        }

        private void OnGUI()
        {
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) return;
            EnsureStyles();

            float y = 12f;
            float cx = Screen.width * 0.5f;

            // 1. 新触发灾害 8.5 秒顶部预警横幅（生存与自由模式均友好提示）
            if (Time.unscaledTime < _alertUntilUnscaled && !string.IsNullOrEmpty(_alertTitle))
            {
                float w = Mathf.Min(560f, Screen.width - 180f);
                float h = 54f;
                var rect = new Rect(cx - w * 0.5f, y, w, h);
                DrawBox(rect, new Color(0.06f, 0.11f, 0.15f, 0.92f), _alertAccent);
                DrawSolid(new Rect(rect.x, rect.y, 4f, rect.height), _alertAccent);
                GUI.Label(new Rect(rect.x + 14f, rect.y + 6f, rect.width - 24f, 22f), _alertTitle, _titleStyle);
                GUI.Label(new Rect(rect.x + 14f, rect.y + 28f, rect.width - 24f, 20f), _alertHint, _hintStyle);
                y += h + 6f;
            }

            // 2. 活跃灾害实时胶囊 或 开局生态保护期倒计时胶囊
            if (!ServiceLocator.TryGet<SimulationClock>(out var clock)) return;
            float gameTime = clock.GameTime;
            float secPerDay = Mathf.Max(1f, WeatherDisasters.GameSecondsPerDay);

            string pillText = null;
            Color pillColor = new Color(0.30f, 0.82f, 0.68f);

            var activeCat = CatastrophicDisasters.Current;
            for (int i = 0; i < activeCat.Count; i++)
            {
                var d = activeCat[i];
                if (d.endsAt <= gameTime) continue;
                float remDays = Mathf.Max(0.1f, (d.endsAt - gameTime) / secPerDay);
                string label = CatastrophicDisasters.KindLabel(d.kind);
                pillText = $"⚡ 活跃灾变：{label}（剩余 {remDays:F0} 天）";
                pillColor = d.kind == CatastrophicDisasterKind.ColdSnap
                    ? new Color(0.32f, 0.78f, 0.98f)
                    : new Color(0.95f, 0.46f, 0.24f);
                break;
            }

            if (pillText == null)
            {
                var activeWeather = WeatherDisasters.Current;
                for (int i = 0; i < activeWeather.Count; i++)
                {
                    var w = activeWeather[i];
                    if (w.endsAt <= gameTime) continue;
                    float remDays = Mathf.Max(0.1f, (w.endsAt - gameTime) / secPerDay);
                    string wLabel = w.weather == DisasterWeather.Snow ? "降雪寒潮" : "强降雨";
                    pillText = $"☁ 活跃气象：{wLabel}（剩余 {remDays:F0} 天）";
                    pillColor = new Color(0.35f, 0.74f, 0.96f);
                    break;
                }
            }

            if (pillText == null && WorldAuthority.IsSurvival && DisasterEventSystem.Enabled && DisasterEventSystem.InitialGracePeriodEnabled)
            {
                float graceSec = Mathf.Max(1f, DisasterEventSystem.InitialGracePeriodDays) * LifeCycleSettings.Load().secondsPerDay;
                if (gameTime < graceSec)
                {
                    float remDays = Mathf.Ceil((graceSec - gameTime) / Mathf.Max(1f, LifeCycleSettings.Load().secondsPerDay));
                    pillText = $"🛡 生存生态保护期 · 剩余 {remDays:F0} 游戏天";
                    pillColor = new Color(0.31f, 0.88f, 0.68f);
                }
            }

            if (pillText != null)
            {
                float pw = 290f;
                float ph = 26f;
                var pr = new Rect(cx - pw * 0.5f, y, pw, ph);
                DrawBox(pr, new Color(0.06f, 0.12f, 0.16f, 0.84f), pillColor);
                _pillStyle.normal.textColor = pillColor;
                GUI.Label(pr, pillText, _pillStyle);
            }
        }

        private static void EnsureStyles()
        {
            if (_solidTex == null)
            {
                _solidTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _solidTex.SetPixel(0, 0, Color.white);
                _solidTex.Apply();
            }
            if (_titleStyle != null) return;
            _titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft, wordWrap = false };
            _titleStyle.normal.textColor = new Color(0.98f, 0.95f, 0.90f);
            _hintStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, alignment = TextAnchor.MiddleLeft, wordWrap = false };
            _hintStyle.normal.textColor = new Color(0.78f, 0.88f, 0.92f);
            _pillStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = false };
        }

        private static void DrawSolid(Rect r, Color c)
        {
            Color prev = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, _solidTex);
            GUI.color = prev;
        }

        private static void DrawBox(Rect r, Color bg, Color border)
        {
            DrawSolid(r, bg);
            DrawSolid(new Rect(r.x, r.y, r.width, 1f), border);
            DrawSolid(new Rect(r.x, r.yMax - 1f, r.width, 1f), border);
            DrawSolid(new Rect(r.x, r.y, 1f, r.height), border);
            DrawSolid(new Rect(r.xMax - 1f, r.y, 1f, r.height), border);
        }
    }
}
