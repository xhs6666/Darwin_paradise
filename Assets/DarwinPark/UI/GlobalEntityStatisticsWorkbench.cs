using System;
using System.Collections.Generic;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：全局实体与基因统计模态页面（底栏第一页独立「全局统计」卡片打开）。
    /// 包含：全局总览（年龄结构纵向排列）、全局基因统计、基因来源株系与初始实体谱系关系。
    /// 自由模式与生存模式统一只读开放。
    /// </summary>
    public sealed partial class GlobalEntityStatisticsWorkbench : MonoBehaviour
    {
        public static GlobalEntityStatisticsWorkbench Instance { get; private set; }
        public bool Visible { get; private set; }
        public int SelectedTab { get; private set; }
        public Vector2 windowSize = new Vector2(1140f, 720f);

        private bool _running, _blocked, _cursorVisible;
        private CursorLockMode _cursorLock;
        private GameObject _inputBlocker;
        private GlobalStatisticsSnapshot _snapshot;
        private float _nextAutoRefresh;
        private float _windowInnerWidth = 1108f;

        // Tab 1: 全局基因统计
        private int _geneSortIndex;
        private int _geneTrendMetric;
        private string _geneSearch = "";
        private int _genePage;
        private string _selectedGeneId;
        private Vector2 _geneDetailScroll;

        // Tab 2: 基因来源与初始实体
        private bool _originOnlyLiving = true;
        private int _strainPage, _founderPage;
        private string _selectedOriginId, _selectedFounderId;
        private Vector2 _originDetailScroll;
        private Vector2 _playerTreeScroll;

        private static GUIStyle _titleNoWrap, _barLabelStyle, _barValueStyle;

        private static readonly string[] TabNames = { "全局总览", "全局基因统计", "基因来源与初始实体", "玩家控制谱系树" };
        private static readonly string[] GeneSortNames = { "按携带数", "按生效数", "按层级", "按变异株系数" };
        private static readonly string[] GeneTrendMetricNames = { "携带数", "生效数", "占比(%)", "均值" };

        public static GlobalEntityStatisticsWorkbench Ensure()
        {
            if (Instance == null)
                ServiceLocator.Get<UIRoot>().gameObject.AddComponent<GlobalEntityStatisticsWorkbench>();
            return Instance;
        }

        private void Awake() => Instance = this;

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            DestroyBlocker();
        }

        public void Open(int tab = 0)
        {
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading || (GameInputGate.Blocked && !Visible)) return;
            if (!Visible)
            {
                _blocked = GameInputGate.Blocked;
                var clock = ServiceLocator.Get<SimulationClock>();
                _running = clock.IsRunning;
                if (!WorldAuthority.Online) clock.Pause();
                GameInputGate.Blocked = true;
                _cursorLock = Cursor.lockState;
                _cursorVisible = Cursor.visible;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;

                _inputBlocker = UIFactory.NewRect("GlobalStatsInputBlocker", ServiceLocator.Get<UIRoot>().MainCanvas.transform, typeof(UnityEngine.UI.Image));
                UIFactory.Stretch(_inputBlocker.GetComponent<RectTransform>());
                _inputBlocker.GetComponent<UnityEngine.UI.Image>().color = Color.clear;
                _inputBlocker.transform.SetAsLastSibling();

                FindFirstObjectByType<EntityPossessionInput>()?.Suspend();
                EntityPlacementTool.Instance?.CancelPlacement();
                Visible = true;
            }
            SelectedTab = Mathf.Clamp(tab, 0, TabNames.Length - 1);
            RefreshNow();
        }

        public void Close()
        {
            if (!Visible) return;
            _activeTrendCard = OverviewTrendCard.None;
            Visible = false;
            DestroyBlocker();
            GameInputGate.Blocked = WorldRuntimeGate.Ready ? _blocked : true;
            Cursor.lockState = _cursorLock;
            Cursor.visible = _cursorVisible;
            if (_running && !WorldAuthority.Online && WorldRuntimeGate.Ready && !WorldRuntimeGate.Loading)
                ServiceLocator.Get<SimulationClock>().Play();
        }

        private void DestroyBlocker()
        {
            if (_inputBlocker == null) return;
            _inputBlocker.SetActive(false);
            Destroy(_inputBlocker);
            _inputBlocker = null;
        }

        public void RefreshNow()
        {
            _snapshot = GlobalStatisticsSnapshot.Build();
            GlobalOverviewTrendHistory.Record(_snapshot);
            _nextAutoRefresh = Time.unscaledTime + 1f;
        }

        private void Update()
        {
            TickOverviewTrendSampling();
            if (!Visible) return;
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) { Close(); return; }
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                GameInputGate.ConsumeEscape();
                if (_activeTrendCard != OverviewTrendCard.None)
                {
                    _activeTrendCard = OverviewTrendCard.None;
                    return;
                }
                Close();
                return;
            }
            if (Time.unscaledTime >= _nextAutoRefresh) RefreshNow();
        }

        private void OnGUI()
        {
            if (!Visible || _snapshot == null) return;
            GUI.depth = -950;
            RuntimeMenuTheme.Apply();

            float w = Mathf.Min(windowSize.x, Screen.width - 24f);
            float h = Mathf.Min(windowSize.y, Screen.height - 24f);
            var rect = new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h);
            _windowInnerWidth = rect.width - 32f;
            GUI.Box(rect, GUIContent.none);

            GUILayout.BeginArea(new Rect(rect.x + 16f, rect.y + 12f, rect.width - 32f, rect.height - 24f));

            // 顶栏
            EnsureStyles();
            GUILayout.BeginHorizontal(GUILayout.Height(30f));
            GUILayout.Label("全局实体与基因统计", _titleNoWrap, GUILayout.ExpandWidth(false), GUILayout.Height(28f));
            GUILayout.Space(14f);
            string modeTag = WorldAuthority.IsSurvival ? (WorldAuthority.SurvivalCheatMode ? "[生存·作弊]" : "[生存模式]") : "[自由模式]";
            GUILayout.Label($"{modeTag}   存活实体：{_snapshot.TotalAlive}", new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, wordWrap = false, alignment = TextAnchor.MiddleLeft }, GUILayout.ExpandWidth(false), GUILayout.Height(28f));
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("刷新", GUILayout.Width(68f), GUILayout.Height(28f))) RefreshNow();
            if (GUILayout.Button("关闭", GUILayout.Width(68f), GUILayout.Height(28f))) Close();
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            // 主页签栏
            GUILayout.BeginHorizontal();
            for (int i = 0; i < TabNames.Length; i++)
            {
                var style = SelectedTab == i ? RuntimeMenuTheme.Selected : GUI.skin.button;
                if (GUILayout.Button(TabNames[i], style, GUILayout.Height(30f)))
                {
                    SelectedTab = i;
                    if (i != 2) _drillGeneId = "";
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);

            switch (SelectedTab)
            {
                case 0: DrawOverviewTab(); break;
                case 1: DrawGenesTab(); break;
                case 2: DrawOriginsAndFoundersTab(); break;
                case 3: DrawPlayerLineageTreeTab(); break;
            }

            GUILayout.FlexibleSpace();
            int totalDays = Mathf.FloorToInt(_snapshot.SampleGameTime / 10f);
            int year = totalDays / 365;
            int month = (totalDays % 365) / 30 + 1;
            int day = (totalDays % 365) % 30 + 1;
            GUILayout.Label($"上次采样：第 {year} 年 {month} 月 {day} 日 · 初始始祖档案 {_snapshot.Founders.Count} · 已记录变异基因株系 {_snapshot.Strains.Count}", RuntimeMenuTheme.Muted);
            GUILayout.EndArea();

            // ★ 适配：总览页双击卡片后在工作台顶层绘制历史趋势折线图弹窗。
            if (SelectedTab == 0 && _activeTrendCard != OverviewTrendCard.None)
                DrawOverviewTrendModal(rect);
        }

        private void DrawGenesTab()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("搜索：", _barLabelStyle, GUILayout.Width(52f));
            string nextSearch = GUILayout.TextField(_geneSearch, GUILayout.Width(180f));
            if (nextSearch != _geneSearch) { _geneSearch = nextSearch; _genePage = 0; }
            GUILayout.Space(10f);
            GUILayout.Label("排序：", _barLabelStyle, GUILayout.Width(52f));
            for (int i = 0; i < GeneSortNames.Length; i++)
            {
                if (GUILayout.Button(GeneSortNames[i], _geneSortIndex == i ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Width(96f)))
                { _geneSortIndex = i; _genePage = 0; }
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            var filtered = new List<GlobalStatisticsSnapshot.GeneStatRow>();
            for (int i = 0; i < _snapshot.Genes.Count; i++)
            {
                var g = _snapshot.Genes[i];
                if (!string.IsNullOrWhiteSpace(_geneSearch) &&
                    g.DisplayName.IndexOf(_geneSearch, StringComparison.OrdinalIgnoreCase) < 0 &&
                    g.DefinitionId.IndexOf(_geneSearch, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                filtered.Add(g);
            }

            filtered.Sort((a, b) => _geneSortIndex switch
            {
                1 => b.Expressed.CompareTo(a.Expressed),
                2 => a.Tier.CompareTo(b.Tier),
                3 => b.DistinctOrigins.Count.CompareTo(a.DistinctOrigins.Count),
                _ => b.Carriers.CompareTo(a.Carriers)
            });

            if (string.IsNullOrEmpty(_selectedGeneId) && filtered.Count > 0)
                _selectedGeneId = filtered[0].DefinitionId;

            const int perPage = 13;
            int totalPages = Mathf.Max(1, Mathf.CeilToInt(filtered.Count / (float)perPage));
            _genePage = Mathf.Clamp(_genePage, 0, totalPages - 1);

            GUILayout.BeginHorizontal();
            // 左栏：基因列表
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(580f), GUILayout.Height(500f));
            GUILayout.BeginHorizontal();
            GUILayout.Label("基因名称 (Tier)", RuntimeMenuTheme.Muted, GUILayout.Width(190f));
            GUILayout.Label("携带数", RuntimeMenuTheme.Muted, GUILayout.Width(90f));
            GUILayout.Label("生效 / 失效", RuntimeMenuTheme.Muted, GUILayout.Width(100f));
            GUILayout.Label("变异株系", RuntimeMenuTheme.Muted, GUILayout.Width(76f));
            GUILayout.Label("均值", RuntimeMenuTheme.Muted);
            GUILayout.EndHorizontal();

            int start = _genePage * perPage;
            int end = Mathf.Min(filtered.Count, start + perPage);
            int totalAlive = Mathf.Max(1, _snapshot.TotalAlive);
            for (int i = start; i < end; i++)
            {
                var g = filtered[i];
                bool selected = g.DefinitionId == _selectedGeneId;
                var rowStyle = selected ? RuntimeMenuTheme.Selected : GUI.skin.button;
                GUILayout.BeginHorizontal();
                if (GUILayout.Button($"{g.DisplayName} · T{g.Tier}", rowStyle, GUILayout.Width(190f), GUILayout.Height(28f)))
                    _selectedGeneId = g.DefinitionId;
                GUILayout.Label($"{g.Carriers} ({g.Carriers * 100f / totalAlive:F0}%)", GUILayout.Width(90f));
                GUILayout.Label($"{g.Expressed} / {g.Failed}", GUILayout.Width(100f));
                GUILayout.Label($"{g.DistinctOrigins.Count} 株", GUILayout.Width(76f));
                GUILayout.Label(g.Carriers > 0 ? g.AverageValue.ToString("F1") : "-", GUILayout.Width(50f));
                GUILayout.EndHorizontal();
            }

            GUILayout.FlexibleSpace();
            DrawPager(ref _genePage, totalPages);
            GUILayout.EndVertical();

            GUILayout.Space(10f);

            // 右栏：基因详情
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.ExpandWidth(true), GUILayout.Height(500f));
            var detail = filtered.Find(g => g.DefinitionId == _selectedGeneId) ?? (filtered.Count > 0 ? filtered[0] : null);
            if (detail == null)
            {
                GUILayout.Label("暂无匹配的基因数据", RuntimeMenuTheme.Muted);
            }
            else
            {
                EnsureOverviewStyles();
                _geneDetailScroll = GUILayout.BeginScrollView(_geneDetailScroll);
                GUILayout.Label($"{detail.DisplayName}（T{detail.Tier} · {GeneInspectorUI.CategoryName(detail.Category)}）", RuntimeMenuTheme.Title);
                GUILayout.Space(4f);
                // 4 张紧凑 KPI 小卡片（携带 / 生效 / 失效 / 均值）
                GUILayout.BeginHorizontal();
                DrawMiniGeneKpi("携带实体", detail.Carriers.ToString(), ColCardBorder, Color.white);
                GUILayout.Space(6f);
                DrawMiniGeneKpi("生效", detail.Expressed.ToString(), ColInfant, ColInfant);
                GUILayout.Space(6f);
                DrawMiniGeneKpi("失效", detail.Failed.ToString(), detail.Failed > 0 ? UIVisualTheme.Danger : ColCardBorder, detail.Failed > 0 ? UIVisualTheme.Danger : Color.white);
                GUILayout.Space(6f);
                DrawMiniGeneKpi("均值", detail.Carriers > 0 ? detail.AverageValue.ToString("F1") : "-", ColAdult, ColAdult);
                GUILayout.EndHorizontal();

                GUILayout.Space(8f);
                GUILayout.Label("变化趋势（随时间）", RuntimeMenuTheme.Title);
                GUILayout.BeginHorizontal();
                for (int m = 0; m < GeneTrendMetricNames.Length; m++)
                {
                    if (GUILayout.Button(GeneTrendMetricNames[m], _geneTrendMetric == m ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Height(24f)))
                        _geneTrendMetric = m;
                }
                GUILayout.EndHorizontal();
                DrawGeneTrendChart(detail.DefinitionId);

                GUILayout.Space(8f);
                // 底部左右分栏：状态分支分布 | 主要失效原因 Top 3
                GUILayout.BeginHorizontal();
                GUILayout.BeginVertical(GUI.skin.box, GUILayout.ExpandWidth(true), GUILayout.MinHeight(92f));
                GUILayout.Label("状态分支分布", RuntimeMenuTheme.Title);
                if (detail.StateCounts.Count == 0)
                    GUILayout.Label("当前无激活状态分布", RuntimeMenuTheme.Muted);
                else
                    foreach (var st in detail.StateCounts.OrderByDescending(k => k.Value))
                        DrawCompactBarRow(st.Key, st.Value, Mathf.Max(1, detail.Expressed), ColInfant);
                GUILayout.EndVertical();

                GUILayout.Space(8f);

                GUILayout.BeginVertical(GUI.skin.box, GUILayout.ExpandWidth(true), GUILayout.MinHeight(92f));
                GUILayout.Label("主要失效原因 Top 3", RuntimeMenuTheme.Title);
                if (detail.FailureReasons.Count == 0)
                    GUILayout.Label("当前无失效个体", RuntimeMenuTheme.Muted);
                else
                    foreach (var r in detail.FailureReasons.OrderByDescending(k => k.Value).Take(3))
                        GUILayout.Label($"• {r.Key}：{r.Value}");
                GUILayout.EndVertical();
                GUILayout.EndHorizontal();

                GUILayout.Space(10f);
                if (GUILayout.Button($"查看该基因的变异来源株系（{detail.DistinctOrigins.Count} 株） →", RuntimeMenuTheme.Primary, GUILayout.Height(32f)))
                {
                    _drillGeneId = detail.DefinitionId;
                    _originOnlyLiving = false;
                    _selectedOriginId = "";
                    _strainPage = 0;
                    SelectedTab = 2;
                }
                GUILayout.EndScrollView();
            }
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
        }

        private static void DrawMiniGeneKpi(string label, string value, Color borderColor, Color valueColor)
        {
            var r = GUILayoutUtility.GetRect(60f, 54f, GUILayout.ExpandWidth(true), GUILayout.Height(54f));
            DrawFramedRect(r, ColCardBg, borderColor);
            var lblStyle = new GUIStyle(RuntimeMenuTheme.Muted) { fontSize = 11, alignment = TextAnchor.MiddleCenter };
            var valStyle = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            valStyle.normal.textColor = valueColor;
            GUI.Label(new Rect(r.x + 2f, r.y + 6f, r.width - 4f, 16f), label, lblStyle);
            GUI.Label(new Rect(r.x + 2f, r.y + 24f, r.width - 4f, 24f), value, valStyle);
        }

        private void DrawFounderSubView()
        {
            var list = _snapshot.Founders;
            const int perPage = 11;
            int totalPages = Mathf.Max(1, Mathf.CeilToInt(list.Count / (float)perPage));
            _founderPage = Mathf.Clamp(_founderPage, 0, totalPages - 1);
            if (string.IsNullOrEmpty(_selectedFounderId) && list.Count > 0) _selectedFounderId = list[0].FounderHexId;

            int totalAlive = Mathf.Max(1, _snapshot.TotalAlive);

            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(450f), GUILayout.Height(490f));
            GUILayout.Label($"初始实体始祖谱系（共 {list.Count} 个始祖）", RuntimeMenuTheme.Muted);
            int start = _founderPage * perPage;
            int end = Mathf.Min(list.Count, start + perPage);
            for (int i = start; i < end; i++)
            {
                var f = list[i];
                bool sel = f.FounderHexId == _selectedFounderId;
                string status = f.FounderAlive ? "始祖存活" : "始祖已故";
                if (GUILayout.Button($"{f.FounderName}（{f.TemplateName}） [{status}]\n现存后代 {f.LivingDescendants} ({f.LivingDescendants * 100f / totalAlive:F1}%) · 最高第 {f.MaxGeneration} 代 · 衍生突变 {f.OriginatedStrainCount} 株", sel ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Height(38f)))
                    _selectedFounderId = f.FounderHexId;
            }
            GUILayout.FlexibleSpace();
            DrawPager(ref _founderPage, totalPages);
            GUILayout.EndVertical();

            GUILayout.Space(10f);

            GUILayout.BeginVertical(GUI.skin.box, GUILayout.ExpandWidth(true), GUILayout.Height(490f));
            var detail = list.Find(f => f.FounderHexId == _selectedFounderId) ?? (list.Count > 0 ? list[0] : null);
            if (detail == null)
            {
                GUILayout.Label("暂无初始实体谱系数据", RuntimeMenuTheme.Muted);
            }
            else
            {
                _originDetailScroll = GUILayout.BeginScrollView(_originDetailScroll);
                GUILayout.Label($"初始始祖：{detail.FounderName}（{detail.TemplateName}）", RuntimeMenuTheme.Title);
                GUILayout.Label($"始祖状态：{(detail.FounderAlive ? "存活" : "已故")}  |  现存后代：{detail.LivingDescendants}（占全图 {detail.LivingDescendants * 100f / totalAlive:F1}%）  |  最高世代：第 {detail.MaxGeneration} 代");

                GUILayout.Space(8f);
                int fTotal = Mathf.Max(1, detail.LivingDescendants);
                GUILayout.Label("后代年龄结构（纵向）", RuntimeMenuTheme.Muted);
                DrawBarRow("幼年", detail.Infants, fTotal, new Color(0.35f, 0.85f, 0.72f));
                DrawBarRow("成年", detail.Adults, fTotal, UIVisualTheme.Accent);
                DrawBarRow("老年", detail.Elders, fTotal, new Color(0.85f, 0.68f, 0.35f));

                GUILayout.Space(8f);
                GUILayout.Label($"由本始祖谱系最早变异出的基因株系（{detail.OriginatedStrains.Count} 株）", RuntimeMenuTheme.Title);
                if (detail.OriginatedStrains.Count == 0)
                {
                    GUILayout.Label("本谱系暂未演化出新变异基因株系", RuntimeMenuTheme.Muted);
                }
                else
                {
                    foreach (var st in detail.OriginatedStrains.Take(10))
                    {
                        if (GUILayout.Button($"{st.ReadableLabel}  ·  现存携带 {st.LivingCarriers}（跨谱系流出 {st.CrossFounderCarriers}）", GUILayout.Height(26f)))
                        {
                            _drillGeneId = st.DefinitionId;
                            _selectedOriginId = st.OriginGeneId;
                        }
                    }
                }

                GUILayout.Space(8f);
                GUILayout.Label($"本谱系后代携带来自其他始祖的外来变异基因实例：{detail.ForeignOriginGenesCarried}", RuntimeMenuTheme.Muted);
                GUILayout.EndScrollView();
            }
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
        }

        private void DrawPlayerLineageTreeTab()
        {
            var nodes = PlayerLineageTracker.Nodes;
            var aliveMap = new Dictionary<string, DarwinEntity>(StringComparer.Ordinal);
            foreach (var e in EntityRegistry.All)
            {
                if (EcologyQueries.Alive(e) && !string.IsNullOrEmpty(e.EntityHexId))
                    aliveMap[e.EntityHexId] = e;
            }

            int totalNodes = nodes.Count;
            int aliveCount = 0;
            int maxGen = 0;
            foreach (var n in nodes.Values)
            {
                if (aliveMap.ContainsKey(n.hexId)) aliveCount++;
                if (n.generation > maxGen) maxGen = n.generation;
            }

            string initName = !string.IsNullOrEmpty(PlayerLineageTracker.InitialEntityHexId) && nodes.TryGetValue(PlayerLineageTracker.InitialEntityHexId, out var initNode)
                ? initNode.displayName : "尚未分配";
            string primaryName = !string.IsNullOrEmpty(PlayerLineageTracker.PrimaryEntityHexId) && nodes.TryGetValue(PlayerLineageTracker.PrimaryEntityHexId, out var priNode)
                ? priNode.displayName : "无";

            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.BeginHorizontal();
            GUILayout.Label($"初始控制实体：{initName}", _titleNoWrap);
            GUILayout.Space(16f);
            GUILayout.Label($"当前主控：{primaryName}", new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, wordWrap = false });
            GUILayout.FlexibleSpace();
            GUILayout.Label($"谱系累计 {totalNodes} 个体 · 现存 {aliveCount} · 最高第 {maxGen} 代", RuntimeMenuTheme.Muted);
            GUILayout.EndHorizontal();
            if (WorldAuthority.IsSurvival)
                GUILayout.Label("生存模式规则：仅可控制本种群实体，或当前主控实体 3 代以内的后代。双击实体卡片可打开信息面板。", RuntimeMenuTheme.Muted);
            else
                GUILayout.Label("提示：双击存活实体卡片可直接打开该实体的基因与信息面板。", RuntimeMenuTheme.Muted);
            GUILayout.EndVertical();

            GUILayout.Space(6f);

            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Height(465f));
            if (totalNodes == 0)
            {
                GUILayout.Label("尚未记录玩家控制谱系。\n在世界中进入任意实体操控（或生存模式开局自动分配）后，此处将自动构建该实体及其全部后代的谱系树。", RuntimeMenuTheme.Muted);
                GUILayout.EndVertical();
                return;
            }

            // 构建 parent -> children 组织架构树结构
            var childrenMap = new Dictionary<string, List<PlayerLineageNode>>(StringComparer.Ordinal);
            var roots = new List<PlayerLineageNode>();
            foreach (var n in nodes.Values)
            {
                if (string.IsNullOrEmpty(n.parentHexId) || !nodes.ContainsKey(n.parentHexId))
                {
                    roots.Add(n);
                }
                else
                {
                    if (!childrenMap.TryGetValue(n.parentHexId, out var list))
                    {
                        list = new List<PlayerLineageNode>();
                        childrenMap[n.parentHexId] = list;
                    }
                    list.Add(n);
                }
            }
            roots.Sort((a, b) => a.birthGameTime.CompareTo(b.birthGameTime));
            foreach (var list in childrenMap.Values)
                list.Sort((a, b) => a.birthGameTime.CompareTo(b.birthGameTime));

            // 计算组织架构图每个节点的子树宽度与二维坐标（增大卡片尺寸确保文字与按钮不裁切）
            const float cardW = 216f, cardH = 128f, gapX = 24f, gapY = 44f, pad = 24f;
            var subtreeWidth = new Dictionary<string, float>(StringComparer.Ordinal);
            var nodeRects = new Dictionary<string, Rect>(StringComparer.Ordinal);
            var orderedNodes = new List<PlayerLineageNode>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            int maxDepth = 0;

            float MeasureWidth(PlayerLineageNode node, int depth)
            {
                if (node == null || !visited.Add(node.hexId)) return 0f;
                if (depth > maxDepth) maxDepth = depth;
                if (!childrenMap.TryGetValue(node.hexId, out var kids) || kids.Count == 0)
                {
                    subtreeWidth[node.hexId] = cardW;
                    return cardW;
                }
                float sum = 0f;
                int validKids = 0;
                for (int i = 0; i < kids.Count; i++)
                {
                    float w = MeasureWidth(kids[i], depth + 1);
                    if (w > 0f)
                    {
                        if (validKids > 0) sum += gapX;
                        sum += w;
                        validKids++;
                    }
                }
                float width = Mathf.Max(cardW, sum);
                subtreeWidth[node.hexId] = width;
                return width;
            }

            float totalRootWidth = 0f;
            for (int i = 0; i < roots.Count; i++)
            {
                float w = MeasureWidth(roots[i], 0);
                if (w > 0f)
                {
                    if (i > 0) totalRootWidth += gapX * 1.5f;
                    totalRootWidth += w;
                }
            }

            var placed = new HashSet<string>(StringComparer.Ordinal);
            void LayoutNode(PlayerLineageNode node, float left, int depth)
            {
                if (node == null || !placed.Add(node.hexId) || !subtreeWidth.TryGetValue(node.hexId, out float mySpan)) return;
                float x = left + (mySpan - cardW) * 0.5f;
                float y = pad + depth * (cardH + gapY);
                nodeRects[node.hexId] = new Rect(x, y, cardW, cardH);
                orderedNodes.Add(node);

                if (!childrenMap.TryGetValue(node.hexId, out var kids) || kids.Count == 0) return;
                float kidsTotal = 0f;
                int count = 0;
                for (int i = 0; i < kids.Count; i++)
                {
                    if (!subtreeWidth.TryGetValue(kids[i].hexId, out float cw)) continue;
                    if (count > 0) kidsTotal += gapX;
                    kidsTotal += cw;
                    count++;
                }
                float cursor = left + (mySpan - kidsTotal) * 0.5f;
                for (int i = 0; i < kids.Count; i++)
                {
                    if (!subtreeWidth.TryGetValue(kids[i].hexId, out float cw)) continue;
                    LayoutNode(kids[i], cursor, depth + 1);
                    cursor += cw + gapX;
                }
            }

            var viewRect = GUILayoutUtility.GetRect(100f, 445f, GUILayout.ExpandWidth(true), GUILayout.Height(445f));
            float contentW = Mathf.Max(viewRect.width - 18f, totalRootWidth + pad * 2f);
            float contentH = Mathf.Max(viewRect.height - 18f, pad * 2f + (maxDepth + 1) * cardH + maxDepth * gapY);

            float rootStartX = (contentW - totalRootWidth) * 0.5f;
            float rootCursor = rootStartX;
            for (int i = 0; i < roots.Count; i++)
            {
                if (!subtreeWidth.TryGetValue(roots[i].hexId, out float rw)) continue;
                LayoutNode(roots[i], rootCursor, 0);
                rootCursor += rw + gapX * 1.5f;
            }

            _playerTreeScroll = GUI.BeginScrollView(viewRect, _playerTreeScroll, new Rect(0f, 0f, contentW, contentH));

            // 1) 绘制组织架构正交连线（父节点底中 → 水平总线 → 各子节点顶中）
            Color lineColor = new Color(0.35f, 0.72f, 0.85f, 0.78f);
            for (int i = 0; i < orderedNodes.Count; i++)
            {
                var parent = orderedNodes[i];
                if (!nodeRects.TryGetValue(parent.hexId, out var pRect)) continue;
                if (!childrenMap.TryGetValue(parent.hexId, out var kids) || kids.Count == 0) continue;

                float pMidX = pRect.x + pRect.width * 0.5f;
                float pBottomY = pRect.yMax;
                float busY = pBottomY + gapY * 0.5f;

                float minChildX = float.MaxValue, maxChildX = float.MinValue;
                int drawnKids = 0;
                for (int k = 0; k < kids.Count; k++)
                {
                    if (!nodeRects.TryGetValue(kids[k].hexId, out var cRect)) continue;
                    float cMidX = cRect.x + cRect.width * 0.5f;
                    if (cMidX < minChildX) minChildX = cMidX;
                    if (cMidX > maxChildX) maxChildX = cMidX;
                    DrawLineRect(new Rect(cMidX - 1f, busY, 2f, cRect.y - busY), lineColor);
                    drawnKids++;
                }
                if (drawnKids > 0)
                {
                    DrawLineRect(new Rect(pMidX - 1f, pBottomY, 2f, busY - pBottomY), lineColor);
                    float leftX = Mathf.Min(pMidX, minChildX);
                    float rightX = Mathf.Max(pMidX, maxChildX);
                    DrawLineRect(new Rect(leftX - 1f, busY - 1f, rightX - leftX + 2f, 2f), lineColor);
                }
            }

            // 2) 绘制每个实体节点卡片
            for (int i = 0; i < orderedNodes.Count; i++)
            {
                var node = orderedNodes[i];
                if (!nodeRects.TryGetValue(node.hexId, out var r)) continue;
                if (DrawOrgChartCard(node, r, aliveMap))
                {
                    GUI.EndScrollView();
                    GUILayout.EndVertical();
                    return;
                }
            }

            GUI.EndScrollView();
            GUILayout.EndVertical();
        }

        private static void DrawLineRect(Rect rect, Color color)
        {
            Color prev = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = prev;
        }

        private bool DrawOrgChartCard(PlayerLineageNode node, Rect rect, Dictionary<string, DarwinEntity> aliveMap)
        {
            bool alive = aliveMap.TryGetValue(node.hexId, out var liveEntity);
            bool isInitial = node.hexId == PlayerLineageTracker.InitialEntityHexId;
            bool isPrimary = node.hexId == PlayerLineageTracker.PrimaryEntityHexId;
            int dist = PlayerLineageTracker.GenerationDistanceFromPrimary(node.hexId);
            bool canControl = alive && PlayerLineageTracker.CanControlInSurvival(liveEntity, out _);

            Color accent = isPrimary
                ? UIVisualTheme.Accent
                : isInitial
                    ? new Color(0.95f, 0.75f, 0.28f)
                    : alive
                        ? new Color(0.32f, 0.68f, 0.85f)
                        : new Color(0.42f, 0.46f, 0.52f);

            // 卡片底框与顶部状态色条
            GUI.Box(rect, GUIContent.none);
            DrawLineRect(new Rect(rect.x + 1f, rect.y + 1f, rect.width - 2f, 4f), accent);

            // ★ 新增：双击谱系卡片打开对应实体的基因与信息面板。
            if (alive && liveEntity != null &&
                Event.current.type == EventType.MouseDown &&
                Event.current.button == 0 &&
                Event.current.clickCount == 2 &&
                rect.Contains(Event.current.mousePosition))
            {
                Event.current.Use();
                Close();
                FindFirstObjectByType<GeneInspectorUI>()?.ShowEntityInfo(liveEntity);
                return true;
            }

            // ★ 修复（防Bug回归）：在 GUI.BeginScrollView 内禁止嵌套 GUILayout.BeginArea，改用绝对 Rect 绘制文本与按钮，并留足高度与内边距防止文字裁切。
            float ix = rect.x + 12f;
            float iw = rect.width - 24f;
            var nameStyle = new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 14,
                wordWrap = false,
                clipping = TextClipping.Clip,
                alignment = TextAnchor.MiddleLeft
            };
            GUI.Label(new Rect(ix, rect.y + 10f, iw, 24f), node.displayName, alive ? nameStyle : RuntimeMenuTheme.Muted);

            string tag = $"第{node.generation}代 · " +
                         (isPrimary ? "主控" : isInitial ? "初始" : alive ? "存活" : "已故");
            if (alive && WorldAuthority.IsSurvival && dist >= 0 && dist <= PlayerLineageTracker.MaxControlGenerationDistance && !isPrimary)
                tag += $" · {dist}代内";
            GUI.Label(new Rect(ix, rect.y + 36f, iw, 20f), tag, _barLabelStyle);

            if (alive && liveEntity.Genes != null)
            {
                string age = liveEntity.Genes.CurrentAge == AgeState.Infant ? "幼年" : liveEntity.Genes.CurrentAge == AgeState.Adult ? "成年" : "老年";
                GUI.Label(new Rect(ix, rect.y + 58f, iw, 20f), $"{age} · {liveEntity.Genes.Genome.Genes.Count}基因", RuntimeMenuTheme.Muted);

                float btnY = rect.yMax - 36f;
                float btnH = 28f;
                bool showPrimary = !isPrimary && canControl;
                int btnCount = showPrimary ? 3 : 2;
                float btnGap = 6f;
                float btnW = (iw - btnGap * (btnCount - 1)) / btnCount;
                float bx = ix;
                var cardBtnStyle = new GUIStyle(GUI.skin.button) { fontSize = 12, padding = new RectOffset(4, 4, 2, 2), alignment = TextAnchor.MiddleCenter };
                var cardPrimaryStyle = new GUIStyle(RuntimeMenuTheme.Primary) { fontSize = 12, padding = new RectOffset(4, 4, 2, 2), alignment = TextAnchor.MiddleCenter };

                if (showPrimary)
                {
                    if (GUI.Button(new Rect(bx, btnY, btnW, btnH), "主控", cardBtnStyle))
                        PlayerLineageTracker.SetPrimary(liveEntity);
                    bx += btnW + btnGap;
                }

                GUI.enabled = canControl;
                if (GUI.Button(new Rect(bx, btnY, btnW, btnH), "控制", cardPrimaryStyle))
                {
                    GUI.enabled = true;
                    Close();
                    EntityViewController.Instance?.EnterView(liveEntity);
                    return true;
                }
                GUI.enabled = true;
                bx += btnW + btnGap;

                if (GUI.Button(new Rect(bx, btnY, btnW, btnH), "定位", cardBtnStyle))
                {
                    Close();
                    EntityViewController.Instance?.ExitView();
                    Camera.main?.GetComponent<OrbitCamera>()?.FocusOn(liveEntity.transform.position);
                    return true;
                }
            }
            else
            {
                GUI.Label(new Rect(ix, rect.y + 62f, iw, 22f), "已归入历史谱系", RuntimeMenuTheme.Muted);
            }

            return false;
        }

        private static void EnsureStyles()
        {
            if (_titleNoWrap == null)
            {
                _titleNoWrap = new GUIStyle(RuntimeMenuTheme.Title) { wordWrap = false };
            }
            if (_barLabelStyle == null)
            {
                _barLabelStyle = new GUIStyle(GUI.skin.label)
                {
                    wordWrap = false,
                    clipping = TextClipping.Clip,
                    alignment = TextAnchor.MiddleLeft
                };
            }
            if (_barValueStyle == null)
            {
                _barValueStyle = new GUIStyle(GUI.skin.label)
                {
                    wordWrap = false,
                    alignment = TextAnchor.MiddleRight
                };
            }
        }

        private static void DrawBarRow(string label, int value, int total, Color barColor)
        {
            EnsureStyles();
            float pct = total > 0 ? Mathf.Clamp01((float)value / total) : 0f;
            GUILayout.BeginHorizontal(GUILayout.Height(22f));
            GUILayout.Label(label, _barLabelStyle, GUILayout.Width(148f), GUILayout.Height(20f));
            var barRect = GUILayoutUtility.GetRect(80f, 12f, GUILayout.ExpandWidth(true));
            barRect.y += 5f;
            GUI.color = new Color(0.12f, 0.20f, 0.26f, 0.9f);
            GUI.DrawTexture(barRect, Texture2D.whiteTexture);
            GUI.color = barColor;
            GUI.DrawTexture(new Rect(barRect.x, barRect.y, barRect.width * pct, barRect.height), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUILayout.Label($"{value} ({pct * 100f:F1}%)", _barValueStyle, GUILayout.Width(124f), GUILayout.Height(20f));
            GUILayout.EndHorizontal();
        }

        private void DrawGeneTrendChart(string definitionId)
        {
            var samples = GlobalGeneTrendHistory.Samples;
            var boxRect = GUILayoutUtility.GetRect(120f, 126f, GUILayout.ExpandWidth(true), GUILayout.Height(126f));
            DrawLineRect(boxRect, new Color(0.08f, 0.13f, 0.18f, 0.95f));

            if (samples.Count < 2 || string.IsNullOrEmpty(definitionId))
            {
                GUI.Label(new Rect(boxRect.x + 8f, boxRect.y + 48f, boxRect.width - 16f, 24f),
                    "正在采集时间序列样本，随模拟推进将自动绘制趋势曲线", RuntimeMenuTheme.Muted);
                return;
            }

            float minVal = float.MaxValue;
            float maxVal = float.MinValue;
            float[] values = new float[samples.Count];
            for (int i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                s.Genes.TryGetValue(definitionId, out var gp);
                float v = _geneTrendMetric switch
                {
                    1 => gp.Expressed,
                    2 => s.TotalAlive > 0 ? gp.Carriers * 100f / s.TotalAlive : 0f,
                    3 => gp.AverageValue,
                    _ => gp.Carriers
                };
                values[i] = v;
                if (v < minVal) minVal = v;
                if (v > maxVal) maxVal = v;
            }

            if (Mathf.Approximately(minVal, maxVal))
            {
                minVal = Mathf.Max(0f, minVal - 1f);
                maxVal = maxVal + 1f;
            }
            float span = Mathf.Max(0.001f, maxVal - minVal);

            var plot = new Rect(boxRect.x + 48f, boxRect.y + 10f, boxRect.width - 58f, boxRect.height - 30f);
            Color gridColor = new Color(0.22f, 0.30f, 0.36f, 0.55f);
            DrawLineRect(new Rect(plot.x, plot.y, plot.width, 1f), gridColor);
            DrawLineRect(new Rect(plot.x, plot.y + plot.height * 0.5f, plot.width, 1f), gridColor);
            DrawLineRect(new Rect(plot.x, plot.yMax, plot.width, 1f), gridColor);

            string fmt = _geneTrendMetric >= 2 ? "F1" : "F0";
            var axisStyle = new GUIStyle(RuntimeMenuTheme.Muted) { fontSize = 11, alignment = TextAnchor.MiddleRight };
            GUI.Label(new Rect(boxRect.x + 2f, plot.y - 8f, 42f, 16f), maxVal.ToString(fmt), axisStyle);
            GUI.Label(new Rect(boxRect.x + 2f, plot.yMax - 8f, 42f, 16f), minVal.ToString(fmt), axisStyle);

            Color lineColor = _geneTrendMetric switch
            {
                1 => new Color(0.32f, 0.88f, 0.55f),
                2 => new Color(0.38f, 0.78f, 0.96f),
                3 => new Color(0.95f, 0.75f, 0.32f),
                _ => UIVisualTheme.Accent
            };

            Vector2 prev = Vector2.zero;
            for (int i = 0; i < values.Length; i++)
            {
                float tx = values.Length > 1 ? i / (float)(values.Length - 1) : 0f;
                float ty = (values[i] - minVal) / span;
                var pt = new Vector2(plot.x + tx * plot.width, plot.yMax - ty * plot.height);
                if (i > 0) DrawSegment(prev, pt, lineColor, 2f);
                DrawLineRect(new Rect(pt.x - 2f, pt.y - 2f, 4f, 4f), lineColor);
                prev = pt;
            }

            var timeStyle = new GUIStyle(RuntimeMenuTheme.Muted) { fontSize = 11 };
            GUI.Label(new Rect(plot.x, plot.yMax + 2f, 120f, 16f), FormatGameDate(samples[0].GameTime), timeStyle);
            var endTimeStyle = new GUIStyle(timeStyle) { alignment = TextAnchor.MiddleRight };
            GUI.Label(new Rect(plot.xMax - 120f, plot.yMax + 2f, 120f, 16f), FormatGameDate(samples[samples.Count - 1].GameTime), endTimeStyle);
        }

        private static void DrawSegment(Vector2 a, Vector2 b, Color color, float width)
        {
            Vector2 delta = b - a;
            float len = delta.magnitude;
            if (len < 0.001f) return;
            float angle = Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg;
            Matrix4x4 saved = GUI.matrix;
            Color prev = GUI.color;
            GUIUtility.RotateAroundPivot(angle, a);
            GUI.color = color;
            GUI.DrawTexture(new Rect(a.x, a.y - width * 0.5f, len, width), Texture2D.whiteTexture);
            GUI.color = prev;
            GUI.matrix = saved;
        }

        private static string FormatGameDate(float gameTime)
        {
            int totalDays = Mathf.FloorToInt(Mathf.Max(0f, gameTime) / 10f);
            int year = totalDays / 365;
            int month = (totalDays % 365) / 30 + 1;
            int day = (totalDays % 365) % 30 + 1;
            return $"第{year}年{month}月{day}日";
        }

        private static void DrawPager(ref int page, int totalPages)
        {
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            GUI.enabled = page > 0;
            if (GUILayout.Button("上一页", GUILayout.Width(74f))) page--;
            GUI.enabled = true;
            GUILayout.Label($"第 {page + 1} / {totalPages} 页", GUILayout.Width(90f));
            GUI.enabled = page < totalPages - 1;
            if (GUILayout.Button("下一页", GUILayout.Width(74f))) page++;
            GUI.enabled = true;
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }
    }
}
