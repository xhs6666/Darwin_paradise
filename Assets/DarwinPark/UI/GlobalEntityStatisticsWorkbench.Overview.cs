using System;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using UnityEngine;

namespace DarwinPark.UI
{
    // ★ 新增：全局总览页严格按确认方案实现（左侧分段年龄条+右侧环形图、双列生态位/栖息地、三色健康状态卡、五色死亡归因条）。
    public sealed partial class GlobalEntityStatisticsWorkbench
    {
        private static readonly Color ColInfant = new(0.31f, 0.90f, 0.71f);   // #4EE5B5 翠青绿
        private static readonly Color ColAdult = new(0.22f, 0.74f, 0.97f);    // #38BDF8 天蓝
        private static readonly Color ColElder = new(0.88f, 0.68f, 0.27f);    // #E0AD44 暖金
        private static readonly Color ColTeal = new(0.24f, 0.62f, 0.59f);     // #3D9E96 青灰绿（寿终）
        private static readonly Color ColCrimson = new(0.85f, 0.27f, 0.27f);  // #D94646 绯红（战斗捕食）
        private static readonly Color ColOrange = new(0.91f, 0.48f, 0.14f);   // #E87A24 橙红（温度压力）
        private static readonly Color ColPurple = new(0.66f, 0.33f, 0.97f);   // #A855F7 紫罗兰（疾病致死）
        private static readonly Color ColCardBg = new(0.07f, 0.14f, 0.18f, 0.96f);
        private static readonly Color ColCardBorder = new(0.15f, 0.28f, 0.35f, 0.9f);
        private static readonly Color ColTrack = new(0.11f, 0.20f, 0.25f, 0.95f);

        private static GUIStyle _heroNumStyle, _heroMaxStyle, _kpiTitleStyle, _kpiValStyle, _compactBarLbl, _compactBarVal, _legendNumStyle, _compactBarValColored, _miniChipStyle, _miniChipSelStyle, _demoRateStyle;
        private static Texture2D _donutTex;
        private static int _donutInf = -1, _donutAdu = -1, _donutEld = -1;
        // ★ 新增：总览卡片 4 的时间段与动植物分组筛选状态（0=近5分, 1=近15分, 2=全程累计；0=全部, 1=动物, 2=植物）
        private int _demoWindowIndex;
        private int _demoGroupFilter = 1;
        private static readonly string[] DemoWindowLabels = { "近5分", "近15分", "累计" };
        private static readonly int[] DemoWindowMinutes = { 5, 15, 0 };
        private static readonly string[] DemoGroupLabels = { "全部", "动物", "植物" };

        private static void EnsureOverviewStyles()
        {
            if (_heroNumStyle != null) return;
            _heroNumStyle = new GUIStyle(GUI.skin.label) { fontSize = 30, fontStyle = FontStyle.Bold, wordWrap = false, alignment = TextAnchor.LowerLeft };
            _heroNumStyle.normal.textColor = new Color(0.92f, 0.97f, 0.99f);
            _heroMaxStyle = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, wordWrap = false, alignment = TextAnchor.LowerLeft };
            _heroMaxStyle.normal.textColor = new Color(0.48f, 0.64f, 0.72f);
            _kpiTitleStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = false };
            _kpiTitleStyle.normal.textColor = new Color(0.75f, 0.86f, 0.90f);
            _kpiValStyle = new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Bold, wordWrap = false };
            _kpiValStyle.normal.textColor = Color.white;
            _compactBarLbl = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft };
            _compactBarVal = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, wordWrap = false, alignment = TextAnchor.MiddleRight };
            _legendNumStyle = new GUIStyle(_compactBarLbl) { fontStyle = FontStyle.Bold };
            _compactBarValColored = new GUIStyle(_compactBarVal);
            _miniChipStyle = new GUIStyle(GUI.skin.button) { fontSize = 11, padding = new RectOffset(6, 6, 2, 2), margin = new RectOffset(2, 2, 0, 0) };
            _miniChipSelStyle = new GUIStyle(RuntimeMenuTheme.Selected) { fontSize = 11, padding = new RectOffset(6, 6, 2, 2), margin = new RectOffset(2, 2, 0, 0) };
            _demoRateStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft };
            _demoRateStyle.normal.textColor = new Color(0.84f, 0.93f, 0.96f);
        }

        private static Texture2D GetAgeDonutTexture(int infants, int adults, int elders)
        {
            if (_donutTex != null && _donutInf == infants && _donutAdu == adults && _donutEld == elders)
                return _donutTex;

            const int size = 128;
            if (_donutTex == null)
            {
                _donutTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
                {
                    name = "OverviewAgeDonut",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
            }
            _donutInf = infants; _donutAdu = adults; _donutEld = elders;

            int total = infants + adults + elders;
            float aInf = total > 0 ? infants / (float)total : 0f;
            float aAdu = total > 0 ? adults / (float)total : 0f;

            var pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            float outerR = size * 0.47f;
            float innerR = size * 0.30f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - half;
                    float dy = y - half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float alphaOuter = Mathf.Clamp01(outerR - r + 1.0f);
                    float alphaInner = Mathf.Clamp01(r - innerR + 1.0f);
                    float a = alphaOuter * alphaInner;
                    if (a <= 0.001f)
                    {
                        pixels[y * size + x] = new Color32(0, 0, 0, 0);
                        continue;
                    }

                    Color col;
                    if (total <= 0)
                    {
                        col = ColTrack;
                    }
                    else
                    {
                        // 从顶部（12点方向）顺时针计算角度 [0, 1)，多段时加入细暗色分隔缝增强辨识度
                        float ang = Mathf.Atan2(dx, dy);
                        if (ang < 0f) ang += Mathf.PI * 2f;
                        float t = ang / (Mathf.PI * 2f);
                        int activeStages = (infants > 0 ? 1 : 0) + (adults > 0 ? 1 : 0) + (elders > 0 ? 1 : 0);
                        const float gap = 0.006f;
                        bool inGap = false;
                        if (activeStages > 1)
                        {
                            if (t < gap || t > 1f - gap) inGap = true;
                            else if (infants > 0 && aInf < 1f && Mathf.Abs(t - aInf) < gap) inGap = true;
                            else if (adults > 0 && elders > 0 && Mathf.Abs(t - (aInf + aAdu)) < gap) inGap = true;
                        }
                        col = inGap ? ColCardBg : (t < aInf ? ColInfant : t < aInf + aAdu ? ColAdult : ColElder);
                    }
                    col.a = a;
                    pixels[y * size + x] = col;
                }
            }

            _donutTex.SetPixels32(pixels);
            _donutTex.Apply(false, false);
            return _donutTex;
        }

        private void DrawOverviewTab()
        {
            EnsureOverviewStyles();
            int total = Mathf.Max(1, _snapshot.TotalAlive);
            // ★ 修复（防Bug回归）：扣除双列 box 外边距，避免右侧「死亡归因累计」数值被窗口右边界裁切。
            float halfW = Mathf.Max(300f, (_windowInnerWidth - 28f) * 0.5f);

            // 第一行：两张等宽等高卡片
            GUILayout.BeginHorizontal();

            // 卡片 1：实体规模与年龄结构（左侧数字+分段条+图例，右侧环形图，底部生存谱系占比框）
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(halfW), GUILayout.Height(252f));
            GUILayout.Label("实体规模与年龄结构", RuntimeMenuTheme.Title);
            GUILayout.Space(4f);

            GUILayout.BeginHorizontal();
            // 左侧数字 + 分段进度条 + 图例
            GUILayout.BeginVertical(GUILayout.ExpandWidth(true));
            string limitStr = EntityPopulationLimit.Maximum > 0 ? EntityPopulationLimit.Maximum.ToString() : "不限";
            GUILayout.BeginHorizontal(GUILayout.Height(36f));
            GUILayout.Label(_snapshot.TotalAlive.ToString(), _heroNumStyle, GUILayout.ExpandWidth(false), GUILayout.Height(34f));
            GUILayout.Space(6f);
            GUILayout.Label($"/ {limitStr}", _heroMaxStyle, GUILayout.ExpandWidth(false), GUILayout.Height(30f));
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);
            var segRect = GUILayoutUtility.GetRect(100f, 12f, GUILayout.ExpandWidth(true), GUILayout.Height(12f));
            DrawLineRect(segRect, ColTrack);
            float rInf = _snapshot.Infants / (float)total;
            float rAdu = _snapshot.Adults / (float)total;
            float rEld = _snapshot.Elders / (float)total;
            float wInf = segRect.width * rInf;
            float wAdu = segRect.width * rAdu;
            float wEld = segRect.width * rEld;
            if (wInf > 0.5f) DrawLineRect(new Rect(segRect.x, segRect.y, wInf, segRect.height), ColInfant);
            if (wAdu > 0.5f) DrawLineRect(new Rect(segRect.x + wInf, segRect.y, wAdu, segRect.height), ColAdult);
            if (wEld > 0.5f) DrawLineRect(new Rect(segRect.x + wInf + wAdu, segRect.y, wEld, segRect.height), ColElder);

            GUILayout.Space(10f);
            GUILayout.BeginHorizontal();
            DrawAgeLegendItem("幼年", _snapshot.Infants, ColInfant);
            GUILayout.Space(12f);
            DrawAgeLegendItem("成年", _snapshot.Adults, ColAdult);
            GUILayout.Space(12f);
            DrawAgeLegendItem("老年", _snapshot.Elders, ColElder);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.Space(10f);
            // 右侧环形图
            var donutRect = GUILayoutUtility.GetRect(104f, 104f, GUILayout.Width(104f), GUILayout.Height(104f));
            GUI.DrawTexture(donutRect, GetAgeDonutTexture(_snapshot.Infants, _snapshot.Adults, _snapshot.Elders), ScaleMode.ScaleToFit, true);
            GUILayout.EndHorizontal();

            GUILayout.FlexibleSpace();
            // 底部生存操控谱系占比框
            float survRatio = _snapshot.TotalAlive > 0 ? _snapshot.SurvivalLineageCount * 100f / _snapshot.TotalAlive : 0f;
            var survBox = GUILayoutUtility.GetRect(100f, 44f, GUILayout.ExpandWidth(true), GUILayout.Height(44f));
            DrawFramedRect(survBox, new Color(0.08f, 0.16f, 0.20f, 0.95f), ColCardBorder);
            GUI.Label(new Rect(survBox.x + 12f, survBox.y + 8f, survBox.width - 96f, 20f),
                WorldAuthority.IsSurvival ? "生存操控谱系占比" : "当前模式：自由演化",
                _compactBarLbl);
            var pctStyle = new GUIStyle(_compactBarVal);
            pctStyle.normal.textColor = ColInfant;
            GUI.Label(new Rect(survBox.xMax - 82f, survBox.y + 8f, 70f, 20f),
                WorldAuthority.IsSurvival ? $"{survRatio:F1}%" : "自由", pctStyle);
            var thinBar = new Rect(survBox.x + 12f, survBox.yMax - 9f, survBox.width - 24f, 4f);
            DrawLineRect(thinBar, ColTrack);
            if (WorldAuthority.IsSurvival)
                DrawLineRect(new Rect(thinBar.x, thinBar.y, thinBar.width * Mathf.Clamp01(survRatio / 100f), thinBar.height), ColInfant);

            GUILayout.EndVertical();
            CheckOverviewCardDoubleClick(GUILayoutUtility.GetLastRect(), OverviewTrendCard.AgeStructure);

            GUILayout.Space(12f);

            // 卡片 2：生态位与栖息地分布（左右双列，配色与右对齐数值与设计图一致）
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(halfW), GUILayout.Height(252f));
            GUILayout.Label("生态位与栖息地分布", RuntimeMenuTheme.Title);
            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();

            float subColW = (halfW - 38f) * 0.5f;
            GUILayout.BeginVertical(GUILayout.Width(subColW));
            GUILayout.Label("生态位构成", RuntimeMenuTheme.Muted);
            GUILayout.Space(6f);
            DrawCompactBarRow("生产者", _snapshot.Producers, total, ColInfant, ColInfant);
            DrawCompactBarRow("消费者", _snapshot.Consumers, total, ColAdult, Color.white);
            DrawCompactBarRow("分解者", _snapshot.Decomposers, total, ColInfant, Color.white);
            DrawCompactBarRow("无实体微生物", _snapshot.Microbes, total, ColTrack, Color.white);
            GUILayout.EndVertical();

            GUILayout.Space(14f);

            GUILayout.BeginVertical(GUILayout.Width(subColW));
            GUILayout.Label("栖息地分布", RuntimeMenuTheme.Muted);
            GUILayout.Space(6f);
            DrawCompactBarRow("陆生", _snapshot.LandCount, total, ColInfant, Color.white);
            DrawCompactBarRow("水生", _snapshot.WaterCount, total, ColAdult, Color.white);
            DrawCompactBarRow("两栖", _snapshot.AmphibiousCount, total, ColInfant, Color.white);
            GUILayout.EndVertical();

            GUILayout.EndHorizontal();
            GUILayout.FlexibleSpace();
            // ★ 新增：生态位食性细分与基因等级（T1/T2/T3）实时摘要。
            GUILayout.Label(
                $"食性：草食 {_snapshot.Herbivores} / 肉食 {_snapshot.Carnivores} / 杂食 {_snapshot.Omnivores} / 食腐 {_snapshot.Scavengers} · 种群 {_snapshot.ActivePopulationCount}",
                RuntimeMenuTheme.Muted);
            GUILayout.Label(
                $"基因等级：T1 {_snapshot.Tier1DistinctTypes}种 · T2 {_snapshot.Tier2DistinctTypes}种({_snapshot.Tier2Carriers}只) · T3 {_snapshot.Tier3DistinctTypes}种({_snapshot.Tier3Carriers}只)",
                RuntimeMenuTheme.Muted);
            GUILayout.EndVertical();
            CheckOverviewCardDoubleClick(GUILayoutUtility.GetLastRect(), OverviewTrendCard.NicheDistribution);

            GUILayout.EndHorizontal();
            GUILayout.Space(12f);

            // 第二行：两张等宽等高卡片
            GUILayout.BeginHorizontal();

            // 卡片 3：健康与寄生态势
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(halfW), GUILayout.Height(264f));
            GUILayout.Label("健康与寄生态势", RuntimeMenuTheme.Title);
            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();
            DrawStatusKpiTile("健康个体", _snapshot.HealthyCount, new Color(0.11f, 0.34f, 0.28f, 0.85f), ColInfant);
            GUILayout.Space(8f);
            DrawStatusKpiTile("患病个体", _snapshot.DiseasedCount, new Color(0.34f, 0.21f, 0.18f, 0.85f), new Color(0.95f, 0.56f, 0.32f));
            GUILayout.Space(8f);
            DrawStatusKpiTile("寄生控制", _snapshot.ControlledCount, new Color(0.24f, 0.20f, 0.36f, 0.85f), new Color(0.76f, 0.52f, 0.96f));
            GUILayout.EndHorizontal();

            GUILayout.Space(12f);
            if (_snapshot.DiseaseCounts.Count == 0)
            {
                var emptyRect = GUILayoutUtility.GetRect(100f, 38f, GUILayout.ExpandWidth(true), GUILayout.Height(38f));
                DrawFramedRect(emptyRect, new Color(0.09f, 0.18f, 0.23f, 0.92f), ColCardBorder);
                var centerMuted = new GUIStyle(RuntimeMenuTheme.Muted) { alignment = TextAnchor.MiddleCenter };
                GUI.Label(emptyRect, "✓  当前无活跃疾病感染", centerMuted);
            }
            else
            {
                GUILayout.Label("当前流行疾病细分", RuntimeMenuTheme.Muted);
                foreach (var kv in _snapshot.DiseaseCounts)
                    GUILayout.Label($"• {kv.Key}：{kv.Value} 个体");
            }
            GUILayout.FlexibleSpace();
            // ★ 新增（阶段 2.1）：特异性免疫、水域/尸体传播与种子播撒紧凑遥测条。
            GUILayout.Label(
                $"抗体携带 {_snapshot.AntibodyCarrierCount} · 特异拦截 {_snapshot.SpecificBlockCount} / 交叉 {_snapshot.CrossBlockCount} / 免疫杀灭 {_snapshot.ImmuneKillCount} / 靶向拒染 {_snapshot.TropismRejectCount}",
                RuntimeMenuTheme.Muted);
            GUILayout.Label(
                $"尸传 {_snapshot.CorpseTransmissions}（登记 {_snapshot.InfectedCorpsesRegistered}）· 水传 {_snapshot.WaterTransmissions}（区 {_snapshot.WaterZonesCreated}）· 播苗 {_snapshot.DispersedSeedlings}/{_snapshot.IngestedSeeds}",
                RuntimeMenuTheme.Muted);
            GUILayout.EndVertical();
            CheckOverviewCardDoubleClick(GUILayoutUtility.GetLastRect(), OverviewTrendCard.HealthAndParasite);

            GUILayout.Space(12f);

            // 卡片 4：动植物生死率与死亡归因（★ 新增：支持近5分/近15分/累计时间段与全部/动物/植物筛选）
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(halfW), GUILayout.Height(264f));
            GUILayout.BeginHorizontal(GUILayout.Height(22f));
            GUILayout.Label("生死率与死亡归因", RuntimeMenuTheme.Title, GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();
            for (int i = 0; i < DemoWindowLabels.Length; i++)
            {
                if (GUILayout.Button(DemoWindowLabels[i], _demoWindowIndex == i ? _miniChipSelStyle : _miniChipStyle, GUILayout.Height(20f)))
                    _demoWindowIndex = i;
            }
            GUILayout.Space(4f);
            for (int i = 0; i < DemoGroupLabels.Length; i++)
            {
                if (GUILayout.Button(DemoGroupLabels[i], _demoGroupFilter == i ? _miniChipSelStyle : _miniChipStyle, GUILayout.Height(20f)))
                    _demoGroupFilter = i;
            }
            GUILayout.EndHorizontal();

            int currentAnimals = _snapshot.Consumers + _snapshot.Decomposers;
            int currentPlants = _snapshot.Producers;
            int currentMicrobes = _snapshot.Microbes;
            var demo = EcologyDemographicsTracker.QueryWindow(DemoWindowMinutes[_demoWindowIndex], currentAnimals, currentPlants, currentMicrobes);

            GUILayout.Space(4f);
            var rateBox = GUILayoutUtility.GetRect(100f, 38f, GUILayout.ExpandWidth(true), GUILayout.Height(38f));
            DrawFramedRect(rateBox, new Color(0.08f, 0.16f, 0.21f, 0.94f), ColCardBorder);
            string aNetSign = demo.AnimalNetGrowthPct >= 0f ? "+" : "";
            string pNetSign = demo.PlantNetGrowthPct >= 0f ? "+" : "";
            GUI.Label(new Rect(rateBox.x + 8f, rateBox.y + 2f, rateBox.width - 16f, 17f),
                $"动物：生 {demo.AnimalBirths}({demo.AnimalBirthRatePct:F1}%)  死 {demo.AnimalDeaths}({demo.AnimalDeathRatePct:F1}%)  净 {aNetSign}{demo.AnimalNetGrowthPct:F1}%  幼夭 {demo.AnimalJuvenileMortalityPct:F1}%",
                _demoRateStyle);
            GUI.Label(new Rect(rateBox.x + 8f, rateBox.y + 19f, rateBox.width - 16f, 17f),
                $"植物：生 {demo.PlantBirths}({demo.PlantBirthRatePct:F1}%)  死 {demo.PlantDeaths}({demo.PlantDeathRatePct:F1}%)  净 {pNetSign}{demo.PlantNetGrowthPct:F1}%  微：生{demo.MicrobeBirths}/死{demo.MicrobeDeaths}",
                _demoRateStyle);

            GUILayout.Space(4f);
            long starv, life, combat, temp, drown, disease;
            if (_demoGroupFilter == 1)
            {
                starv = demo.AnimalStarvation;
                life = demo.AnimalLifespan;
                combat = demo.AnimalCombat;
                temp = demo.AnimalTemperature;
                drown = demo.AnimalDrowning;
                disease = demo.AnimalDisease;
            }
            else if (_demoGroupFilter == 2)
            {
                starv = demo.PlantStarvation;
                life = demo.PlantLifespan;
                combat = demo.PlantCombat;
                temp = demo.PlantTemperature;
                drown = 0;
                disease = 0;
            }
            else
            {
                starv = demo.AnimalStarvation + demo.PlantStarvation;
                life = demo.AnimalLifespan + demo.PlantLifespan;
                combat = demo.AnimalCombat + demo.PlantCombat;
                temp = demo.AnimalTemperature + demo.PlantTemperature;
                drown = demo.AnimalDrowning;
                disease = demo.AnimalDisease;
            }
            long totalDeath = Math.Max(1L, starv + life + combat + temp + drown + disease);
            DrawDeathBarRow("饥饿", (int)starv, (int)totalDeath, ColElder);
            DrawDeathBarRow("寿终", (int)life, (int)totalDeath, ColTeal);
            DrawDeathBarRow("战斗捕食", (int)combat, (int)totalDeath, ColCrimson);
            DrawDeathBarRow("温度压力", (int)temp, (int)totalDeath, ColOrange);
            DrawDeathBarRow("溺水窒息", (int)drown, (int)totalDeath, ColAdult);
            DrawDeathBarRow("疾病致死", (int)disease, (int)totalDeath, ColPurple);
            GUILayout.FlexibleSpace();
            GUILayout.EndVertical();
            CheckOverviewCardDoubleClick(GUILayoutUtility.GetLastRect(), OverviewTrendCard.DeathCauses);

            GUILayout.EndHorizontal();
        }

        private static void DrawAgeLegendItem(string label, int count, Color color)
        {
            var dotRect = GUILayoutUtility.GetRect(10f, 18f, GUILayout.Width(10f), GUILayout.Height(18f));
            DrawLineRect(new Rect(dotRect.x, dotRect.y + 5f, 8f, 8f), color);
            GUILayout.Label(label, _compactBarLbl, GUILayout.ExpandWidth(false));
            _legendNumStyle.normal.textColor = color;
            GUILayout.Label(count.ToString(), _legendNumStyle, GUILayout.ExpandWidth(false));
        }

        private static void DrawCompactBarRow(string label, int value, int total, Color barColor)
            => DrawCompactBarRow(label, value, total, barColor, Color.white);

        private static void DrawCompactBarRow(string label, int value, int total, Color barColor, Color valueColor)
        {
            float pct = total > 0 ? Mathf.Clamp01((float)value / total) : 0f;
            GUILayout.BeginHorizontal(GUILayout.Height(30f));
            GUILayout.Label(label, _compactBarLbl, GUILayout.Width(80f), GUILayout.Height(24f));
            var barRect = GUILayoutUtility.GetRect(50f, 8f, GUILayout.ExpandWidth(true));
            barRect.y += 8f;
            DrawLineRect(barRect, ColTrack);
            if (pct > 0.001f) DrawLineRect(new Rect(barRect.x, barRect.y, barRect.width * pct, barRect.height), barColor);
            _compactBarValColored.normal.textColor = valueColor;
            GUILayout.Label(value.ToString(), _compactBarValColored, GUILayout.Width(34f), GUILayout.Height(24f));
            GUILayout.EndHorizontal();
        }

        private static void DrawDeathBarRow(string label, int value, int total, Color barColor)
        {
            float pct = total > 0 ? Mathf.Clamp01((float)value / total) : 0f;
            GUILayout.BeginHorizontal(GUILayout.Height(22f));
            GUILayout.Label(label, _compactBarLbl, GUILayout.Width(76f), GUILayout.Height(20f));
            var barRect = GUILayoutUtility.GetRect(80f, 8f, GUILayout.ExpandWidth(true));
            barRect.y += 6f;
            DrawLineRect(barRect, ColTrack);
            if (pct > 0.001f) DrawLineRect(new Rect(barRect.x, barRect.y, barRect.width * pct, barRect.height), barColor);
            GUILayout.Label(value.ToString(), _compactBarVal, GUILayout.Width(42f), GUILayout.Height(20f));
            GUILayout.EndHorizontal();
        }

        private static void DrawStatusKpiTile(string title, int count, Color bgColor, Color borderColor)
        {
            var r = GUILayoutUtility.GetRect(80f, 82f, GUILayout.ExpandWidth(true), GUILayout.Height(82f));
            DrawFramedRect(r, bgColor, borderColor);
            GUI.Label(new Rect(r.x + 12f, r.y + 12f, r.width - 24f, 20f), title, _kpiTitleStyle);
            GUI.Label(new Rect(r.x + 12f, r.y + 38f, r.width - 24f, 32f), count.ToString(), _kpiValStyle);
        }

        internal static void DrawFramedRect(Rect rect, Color fill, Color border)
        {
            DrawLineRect(rect, fill);
            DrawLineRect(new Rect(rect.x, rect.y, rect.width, 1f), border);
            DrawLineRect(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), border);
            DrawLineRect(new Rect(rect.x, rect.y, 1f, rect.height), border);
            DrawLineRect(new Rect(rect.xMax - 1f, rect.y, 1f, rect.height), border);
        }
    }
}
