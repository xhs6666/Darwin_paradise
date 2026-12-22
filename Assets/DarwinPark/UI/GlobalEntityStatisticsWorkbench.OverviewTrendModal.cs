using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：全局总览页「双击卡片弹出历史趋势折线图」模态窗口。
    /// 支持双击任意 4 张总览卡片查看对应多曲线趋势（时间范围筛选、图例开关、悬浮数据提示），不显示多余提示角标。
    /// </summary>
    public sealed partial class GlobalEntityStatisticsWorkbench
    {
        private enum OverviewTrendCard
        {
            None = 0,
            AgeStructure = 1,
            NicheDistribution = 2,
            HealthAndParasite = 3,
            DeathCauses = 4
        }

        private struct TrendSeriesSpec
        {
            public string Name;
            public Color Color;
            public Func<OverviewTrendSample, int> Selector;
        }

        private OverviewTrendCard _activeTrendCard = OverviewTrendCard.None;
        private int _trendRangeIndex = 2; // 0=近30天, 1=近1年, 2=全部历程
        private int _trendHiddenMask;

        private readonly List<OverviewTrendSample> _filteredTrendSamples = new(360);
        private static GUIStyle _modalTitleStyle, _modalSubStyle, _modalAxisStyle, _modalTipStyle, _modalChipStyle;

        private static readonly TrendSeriesSpec[] AgeSeries =
        {
            new() { Name = "总存活", Color = new Color(0.90f, 0.96f, 0.98f), Selector = s => s.TotalAlive },
            new() { Name = "幼年",   Color = ColInfant, Selector = s => s.Infants },
            new() { Name = "成年",   Color = ColAdult,  Selector = s => s.Adults },
            new() { Name = "老年",   Color = ColElder,  Selector = s => s.Elders }
        };

        private static readonly TrendSeriesSpec[] NicheSeries =
        {
            new() { Name = "生产者", Color = ColInfant, Selector = s => s.Producers },
            new() { Name = "消费者", Color = ColAdult,  Selector = s => s.Consumers },
            new() { Name = "分解者", Color = ColTeal,   Selector = s => s.Decomposers },
            new() { Name = "微生物", Color = ColPurple, Selector = s => s.Microbes }
        };

        private static readonly TrendSeriesSpec[] HealthSeries =
        {
            new() { Name = "健康个体", Color = ColInfant,  Selector = s => s.Healthy },
            new() { Name = "患病个体", Color = ColCrimson, Selector = s => s.Diseased },
            new() { Name = "寄生控制", Color = ColPurple,  Selector = s => s.Controlled }
        };

        private static readonly TrendSeriesSpec[] DeathSeries =
        {
            new() { Name = "饥饿",     Color = ColElder,   Selector = s => s.DeathStarvation },
            new() { Name = "寿终",     Color = ColTeal,    Selector = s => s.DeathLifespan },
            new() { Name = "战斗捕食", Color = ColCrimson, Selector = s => s.DeathCombat },
            new() { Name = "温度压力", Color = ColOrange,  Selector = s => s.DeathTemperature },
            new() { Name = "溺水窒息", Color = ColAdult,   Selector = s => s.DeathDrowning },
            new() { Name = "疾病致死", Color = ColPurple,  Selector = s => s.DeathDisease }
        };

        private static void EnsureTrendModalStyles()
        {
            if (_modalTitleStyle != null) return;
            _modalTitleStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
            _modalTitleStyle.normal.textColor = new Color(0.92f, 0.97f, 0.99f);
            _modalSubStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, alignment = TextAnchor.MiddleLeft };
            _modalSubStyle.normal.textColor = new Color(0.55f, 0.72f, 0.78f);
            _modalAxisStyle = new GUIStyle(GUI.skin.label) { fontSize = 10, alignment = TextAnchor.MiddleRight };
            _modalAxisStyle.normal.textColor = new Color(0.56f, 0.72f, 0.78f);
            _modalTipStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, alignment = TextAnchor.UpperLeft, richText = true };
            _modalTipStyle.normal.textColor = new Color(0.92f, 0.97f, 0.99f);
            _modalChipStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            _modalChipStyle.normal.textColor = Color.white;
        }

        private void CheckOverviewCardDoubleClick(Rect cardRect, OverviewTrendCard card)
        {
            if (_activeTrendCard != OverviewTrendCard.None) return;
            var evt = Event.current;
            if (evt != null && evt.type == EventType.MouseDown && evt.button == 0 && evt.clickCount >= 2 && cardRect.Contains(evt.mousePosition))
            {
                _activeTrendCard = card;
                _trendHiddenMask = 0;
                if (_snapshot != null) GlobalOverviewTrendHistory.Record(_snapshot);
                evt.Use();
            }
        }

        private static float _nextGlobalOverviewTrendSample;

        /// <summary>★ 修复（防Bug回归）：即使玩家尚未打开全局统计工作台，也在后台定期采集总览历史趋势样本，避免首次双击卡片始终显示「历史采样点积累中」。</summary>
        internal static void SampleOverviewTrendInBackground()
        {
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) return;
            if (Time.unscaledTime < _nextGlobalOverviewTrendSample) return;
            _nextGlobalOverviewTrendSample = Time.unscaledTime + 6f;
            if (ServiceLocator.TryGet<SimulationClock>(out var clock) && !clock.IsRunning) return;
            var snap = GlobalStatisticsSnapshot.Build();
            GlobalOverviewTrendHistory.Record(snap);
        }

        private void TickOverviewTrendSampling()
        {
            SampleOverviewTrendInBackground();
        }

        private void DrawOverviewTrendModal(Rect panelLocalRect)
        {
            if (_activeTrendCard == OverviewTrendCard.None) return;
            EnsureTrendModalStyles();

            var evt = Event.current;
            if (evt != null && evt.type == EventType.KeyDown && evt.keyCode == KeyCode.Escape)
            {
                _activeTrendCard = OverviewTrendCard.None;
                evt.Use();
                return;
            }

            // 半透明暗色遮罩层
            DrawLineRect(panelLocalRect, new Color(0.02f, 0.05f, 0.08f, 0.78f));

            float modalW = Mathf.Min(820f, panelLocalRect.width - 48f);
            float modalH = Mathf.Min(450f, panelLocalRect.height - 44f);
            var modalRect = new Rect(
                panelLocalRect.x + (panelLocalRect.width - modalW) * 0.5f,
                panelLocalRect.y + (panelLocalRect.height - modalH) * 0.5f,
                modalW,
                modalH);

            DrawFramedRect(modalRect, new Color(0.055f, 0.125f, 0.165f, 0.98f), new Color(0.31f, 0.90f, 0.71f, 0.55f));

            string title;
            TrendSeriesSpec[] specs;
            switch (_activeTrendCard)
            {
                case OverviewTrendCard.AgeStructure:
                    title = "实体规模与年龄结构 · 历史趋势变化";
                    specs = AgeSeries;
                    break;
                case OverviewTrendCard.NicheDistribution:
                    title = "生态位构成 · 历史趋势变化";
                    specs = NicheSeries;
                    break;
                case OverviewTrendCard.HealthAndParasite:
                    title = "健康与寄生态势 · 历史趋势变化";
                    specs = HealthSeries;
                    break;
                default:
                    title = "死亡归因累计 · 历史趋势变化";
                    specs = DeathSeries;
                    break;
            }

            // 标题栏 + 时间范围切换 + 关闭按钮
            float pad = 16f;
            GUI.Label(new Rect(modalRect.x + pad, modalRect.y + 12f, modalRect.width - 280f, 26f), title, _modalTitleStyle);

            float closeSize = 26f;
            var closeRect = new Rect(modalRect.xMax - pad - closeSize, modalRect.y + 12f, closeSize, closeSize);
            if (GUI.Button(closeRect, "×"))
            {
                _activeTrendCard = OverviewTrendCard.None;
                return;
            }

            string[] ranges = { "近30天", "近1年", "全部历程" };
            float rangeW = 62f;
            float rangeX = closeRect.x - 10f - ranges.Length * (rangeW + 4f);
            for (int r = 0; r < ranges.Length; r++)
            {
                var rRect = new Rect(rangeX + r * (rangeW + 4f), modalRect.y + 13f, rangeW, 24f);
                bool active = _trendRangeIndex == r;
                DrawFramedRect(rRect, active ? ColInfant : new Color(0.08f, 0.16f, 0.21f, 0.95f), active ? ColInfant : ColCardBorder);
                _modalChipStyle.normal.textColor = active ? new Color(0.03f, 0.12f, 0.10f) : new Color(0.70f, 0.84f, 0.88f);
                if (GUI.Button(rRect, ranges[r], _modalChipStyle)) _trendRangeIndex = r;
            }

            // 筛选时间范围样本
            BuildFilteredTrendSamples();

            // 顶部汇总条
            float stripY = modalRect.y + 48f;
            float chipX = modalRect.x + pad;
            for (int s = 0; s < specs.Length; s++)
            {
                int firstVal = _filteredTrendSamples.Count > 0 ? specs[s].Selector(_filteredTrendSamples[0]) : 0;
                int lastVal = _filteredTrendSamples.Count > 0 ? specs[s].Selector(_filteredTrendSamples[_filteredTrendSamples.Count - 1]) : 0;
                int delta = lastVal - firstVal;
                string deltaStr = delta > 0 ? $"+{delta}" : delta.ToString();
                string chipText = $"{specs[s].Name} {lastVal} ({deltaStr})";
                float cw = Mathf.Clamp(chipText.Length * 7.5f + 22f, 92f, 152f);
                if (chipX + cw > modalRect.xMax - pad) break;
                var cRect = new Rect(chipX, stripY, cw, 24f);
                DrawFramedRect(cRect, new Color(0.04f, 0.10f, 0.14f, 0.92f), ColCardBorder);
                DrawLineRect(new Rect(cRect.x + 6f, cRect.y + 8f, 8f, 8f), specs[s].Color);
                _modalChipStyle.normal.textColor = new Color(0.88f, 0.95f, 0.97f);
                GUI.Label(new Rect(cRect.x + 16f, cRect.y, cRect.width - 18f, cRect.height), chipText, _modalChipStyle);
                chipX += cw + 8f;
            }

            // 折线图主画布
            var chartOuter = new Rect(modalRect.x + pad, stripY + 32f, modalRect.width - pad * 2f, modalRect.height - 134f);
            DrawFramedRect(chartOuter, new Color(0.035f, 0.085f, 0.115f, 0.96f), new Color(0.14f, 0.30f, 0.36f, 0.85f));
            DrawMultiSeriesLineChart(chartOuter, specs);

            // 底部图例切换按钮
            float legY = modalRect.yMax - 38f;
            float legX = modalRect.x + pad;
            for (int s = 0; s < specs.Length; s++)
            {
                bool hidden = (_trendHiddenMask & (1 << s)) != 0;
                float lw = specs[s].Name.Length * 12f + 28f;
                var lRect = new Rect(legX, legY, lw, 24f);
                DrawFramedRect(lRect, hidden ? new Color(0.05f, 0.10f, 0.13f, 0.5f) : new Color(0.07f, 0.16f, 0.21f, 0.95f),
                    hidden ? ColTrack : specs[s].Color);
                DrawLineRect(new Rect(lRect.x + 7f, lRect.y + 8f, 8f, 8f), hidden ? ColTrack : specs[s].Color);
                _modalChipStyle.normal.textColor = hidden ? new Color(0.48f, 0.58f, 0.62f) : Color.white;
                if (GUI.Button(new Rect(lRect.x + 16f, lRect.y, lRect.width - 18f, lRect.height), specs[s].Name, _modalChipStyle))
                    _trendHiddenMask ^= (1 << s);
                legX += lw + 8f;
            }

            GUI.Label(new Rect(modalRect.xMax - 220f, legY, 204f, 24f), "点击图例开关曲线 · Esc 关闭", _modalAxisStyle);

            // 拦截遮罩下方的点击穿透
            if (evt != null && evt.type == EventType.MouseDown && panelLocalRect.Contains(evt.mousePosition))
            {
                if (!modalRect.Contains(evt.mousePosition))
                    _activeTrendCard = OverviewTrendCard.None;
                evt.Use();
            }
        }

        private void BuildFilteredTrendSamples()
        {
            _filteredTrendSamples.Clear();
            var all = GlobalOverviewTrendHistory.Samples;
            if (all.Count == 0) return;

            float latestTime = all[all.Count - 1].GameTime;
            float secPerDay = LifeCycleSettings.Load().secondsPerDay;
            float cutoff = _trendRangeIndex == 0 ? latestTime - 30f * secPerDay
                         : _trendRangeIndex == 1 ? latestTime - 365f * secPerDay
                         : -1f;

            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].GameTime >= cutoff)
                    _filteredTrendSamples.Add(all[i]);
            }
            if (_filteredTrendSamples.Count == 0)
                _filteredTrendSamples.Add(all[all.Count - 1]);
        }

        private void DrawMultiSeriesLineChart(Rect outer, TrendSeriesSpec[] specs)
        {
            float padL = 48f, padR = 16f, padT = 16f, padB = 26f;
            var plot = new Rect(outer.x + padL, outer.y + padT, outer.width - padL - padR, outer.height - padT - padB);
            if (plot.width < 20f || plot.height < 20f) return;

            if (_filteredTrendSamples.Count < 2)
            {
                GUI.Label(plot, "历史采样点积累中（推进游戏时间后自动生成折线趋势）", _modalSubStyle);
                return;
            }

            int maxVal = 10;
            for (int s = 0; s < specs.Length; s++)
            {
                if ((_trendHiddenMask & (1 << s)) != 0) continue;
                for (int i = 0; i < _filteredTrendSamples.Count; i++)
                {
                    int v = specs[s].Selector(_filteredTrendSamples[i]);
                    if (v > maxVal) maxVal = v;
                }
            }
            float yMax = Mathf.Ceil(maxVal * 1.12f);

            // 水平网格线与 Y 轴刻度
            Color gridCol = new Color(0.22f, 0.42f, 0.50f, 0.28f);
            for (int g = 0; g <= 4; g++)
            {
                float frac = g / 4f;
                float y = plot.yMax - plot.height * frac;
                DrawLineRect(new Rect(plot.x, y, plot.width, 1f), gridCol);
                int labelVal = Mathf.RoundToInt(yMax * frac);
                GUI.Label(new Rect(outer.x + 2f, y - 8f, padL - 8f, 16f), labelVal.ToString(), _modalAxisStyle);
            }

            // X 轴日期标签（首、中、尾 3~5 个刻度）
            int count = _filteredTrendSamples.Count;
            int ticks = Mathf.Min(5, count);
            for (int t = 0; t < ticks; t++)
            {
                int idx = ticks == 1 ? 0 : Mathf.RoundToInt((count - 1) * (t / (float)(ticks - 1)));
                float x = plot.x + plot.width * (idx / (float)(count - 1));
                string dateLbl = FormatShortGameDate(_filteredTrendSamples[idx].GameTime);
                GUI.Label(new Rect(x - 36f, plot.yMax + 4f, 72f, 18f), dateLbl, _modalAxisStyle);
            }

            // 绘制各条折线与节点
            for (int s = 0; s < specs.Length; s++)
            {
                if ((_trendHiddenMask & (1 << s)) != 0) continue;
                Color col = specs[s].Color;
                Vector2 prevPt = default;
                for (int i = 0; i < count; i++)
                {
                    float x = plot.x + plot.width * (i / (float)(count - 1));
                    float y = plot.yMax - plot.height * (specs[s].Selector(_filteredTrendSamples[i]) / yMax);
                    var pt = new Vector2(x, y);
                    if (i > 0) DrawTrendSegment(prevPt, pt, col, 2.2f);
                    if (count <= 36 || i == count - 1)
                        DrawLineRect(new Rect(pt.x - 2.5f, pt.y - 2.5f, 5f, 5f), col);
                    prevPt = pt;
                }
            }

            // 鼠标悬停指示线与浮层提示
            Vector2 mouse = Event.current != null ? Event.current.mousePosition : Vector2.zero;
            if (plot.Contains(mouse))
            {
                float norm = Mathf.Clamp01((mouse.x - plot.x) / plot.width);
                int hoverIdx = Mathf.Clamp(Mathf.RoundToInt(norm * (count - 1)), 0, count - 1);
                float hx = plot.x + plot.width * (hoverIdx / (float)(count - 1));
                DrawLineRect(new Rect(hx, plot.y, 1f, plot.height), new Color(0.31f, 0.90f, 0.71f, 0.55f));

                var sample = _filteredTrendSamples[hoverIdx];
                var sb = new System.Text.StringBuilder();
                sb.Append($"<color=#4EE5B5><b>{FormatShortGameDate(sample.GameTime)}</b></color>");
                for (int s = 0; s < specs.Length; s++)
                {
                    if ((_trendHiddenMask & (1 << s)) != 0) continue;
                    string hex = ColorUtility.ToHtmlStringRGB(specs[s].Color);
                    sb.Append($"\n<color=#{hex}>●</color> {specs[s].Name}: <b>{specs[s].Selector(sample)}</b>");
                }
                float tipW = 148f;
                float tipH = 24f + specs.Length * 16f;
                float tipX = hx + 12f + tipW <= plot.xMax ? hx + 12f : hx - tipW - 12f;
                var tipRect = new Rect(tipX, plot.y + 8f, tipW, tipH);
                DrawFramedRect(tipRect, new Color(0.04f, 0.10f, 0.14f, 0.95f), new Color(0.31f, 0.90f, 0.71f, 0.6f));
                GUI.Label(new Rect(tipRect.x + 8f, tipRect.y + 6f, tipRect.width - 16f, tipRect.height - 10f), sb.ToString(), _modalTipStyle);
            }
        }

        private static void DrawTrendSegment(Vector2 a, Vector2 b, Color color, float width)
        {
            Vector2 d = b - a;
            float len = d.magnitude;
            if (len < 0.5f) return;
            float angle = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
            Matrix4x4 prevMat = GUI.matrix;
            Color prevCol = GUI.color;
            GUI.color = color;
            GUIUtility.RotateAroundPivot(angle, a);
            GUI.DrawTexture(new Rect(a.x, a.y - width * 0.5f, len, width), Texture2D.whiteTexture);
            GUI.matrix = prevMat;
            GUI.color = prevCol;
        }

        private static string FormatShortGameDate(float gameTimeSeconds)
        {
            float secPerDay = LifeCycleSettings.Load().secondsPerDay;
            int totalDays = Mathf.Max(0, Mathf.FloorToInt(gameTimeSeconds / Mathf.Max(0.1f, secPerDay)));
            int year = totalDays / 365;
            int dayOfYear = totalDays % 365;
            int month = (dayOfYear / 30) + 1;
            int day = (dayOfYear % 30) + 1;
            return $"第{year}年{month}月{day}日";
        }
    }
}
