using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Logic;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using UnityEngine;
using UnityEngine.UI;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：控制栏第二页「生态位食物网」卡片入口。
    /// </summary>
    public sealed class MapEcologicalNicheUI : MonoBehaviour
    {
        public float cardWidth = 260f, cardHeight = 164f, leftOffset = 1216f, refreshInterval = 1.0f;
        public RectTransform Card => (RectTransform)transform;

        private Text _summaryText, _highlightText;
        private float _nextRefresh;

        private void Start()
        {
            UIVisualTheme.Paint(GetComponent<Image>());
            Label("Title", "生态位食物网", 4, 18, 13).color = UIVisualTheme.Muted;
            _summaryText = Label("Summary", "", 25, 25, 17);
            _summaryText.color = UIVisualTheme.Accent;
            _highlightText = Label("Highlight", "", 54, 44, 12);
            var openBtn = UIFactory.NewButton("OpenNichePanel", transform, "打开食物网视图", OpenWorkbench, new Vector2(180, 28));
            Place(openBtn.GetComponent<RectTransform>(), 128, 28, 0f, 1f);
            openBtn.GetComponentInChildren<Text>().fontSize = 12;
            RefreshCard();
        }

        private Text Label(string name, string value, float y, float height, int font)
        {
            var label = UIFactory.NewText(name, transform, value, font);
            Place(label.rectTransform, y, height);
            return label;
        }

        private static void Place(RectTransform rt, float y, float height, float left = 0f, float right = 1f)
        {
            rt.anchorMin = new Vector2(left, 1);
            rt.anchorMax = new Vector2(right, 1);
            rt.pivot = new Vector2(0.5f, 1);
            rt.offsetMin = new Vector2(10, -y - height);
            rt.offsetMax = new Vector2(-10, -y);
        }

        public void OpenWorkbench() => EcologicalNicheWorkbench.Ensure().Open();

        private void RefreshCard()
        {
            _nextRefresh = Time.unscaledTime + refreshInterval;
            int producers = 0, herbivores = 0, predators = 0, decomposers = 0, microbes = 0;
            int favCount = 0, lineageCount = 0;
            var favMgr = EntityFavoritesManager.Instance;
            string initFounder = PlayerLineageTracker.InitialEntityHexId;

            foreach (var e in EntityRegistry.All)
            {
                if (!EcologyQueries.Alive(e) || e.Genes == null) continue;
                var g = e.Genes;
                if (g.Capabilities.IsMicrobe) microbes++;
                else if (g.Capabilities.IsSessilePlant || EcologyRoles.Classify(g) == EcologyRole.Producer) producers++;
                else if (EcologyQueries.Active(g, "gene_scavenging") != null) decomposers++;
                else if (GeneCapabilities.Diet(g) == "herbivore") herbivores++;
                else predators++;

                if (favMgr != null && favMgr.IsFavorite(e)) favCount++;
                if (e.HasTrait("survival_lineage") || (!string.IsNullOrEmpty(initFounder) && e.FounderEntityHexId == initFounder))
                    lineageCount++;
            }

            if (_summaryText != null)
                _summaryText.text = $"生{producers} · 植食{herbivores} · 捕猎{predators}";
            if (_highlightText != null)
                _highlightText.text = $"食腐 {decomposers} · 微生物 {microbes}\n★收藏 {favCount} · 🧬谱系 {lineageCount}";
        }

        private void LateUpdate()
        {
            var parent = (RectTransform)transform.parent;
            if (parent == null) return;
            var anchor = new Vector2(0, 1);
            if (Card.anchorMin != anchor || Card.anchorMax != anchor || Card.pivot != anchor)
                Card.anchorMin = Card.anchorMax = Card.pivot = anchor;

            // ★ 修复：自由模式下由 RandomSpawnPanel 统筹四卡横排；生存模式隐藏生成/维持卡后紧跟种群档案（104 + 260 + 12 = 376）。
            bool sandbox = WorldAuthority.CanSandboxEdit;
            float effectiveWidth = sandbox ? cardWidth : 260f;
            float effectiveLeft = sandbox ? leftOffset : 376f;
            var point = new Vector2(Mathf.Min(effectiveLeft, Mathf.Max(12, parent.rect.width - effectiveWidth - 12)), 0);
            var size = new Vector2(effectiveWidth, cardHeight);
            if (Card.anchoredPosition != point) Card.anchoredPosition = point;
            if (Card.sizeDelta != size) Card.sizeDelta = size;
            if (Time.unscaledTime >= _nextRefresh) RefreshCard();
        }
    }

    /// <summary>
    /// ★ 升级：基因相似实体「生态位食物网」交互面板。
    /// - 节点对象：按基因相似度指纹（活跃基因掩码 + 关键表型状态）聚类后的「基因相似实体类群」（不再按种群分组）；
    /// - 布局方式：四列营养级食物网（生产者 → 初级草食 → 捕猎/杂食消费者 → 食腐分解者 & 寄生微生物），带方向能量流箭头；
    /// - 重点高亮：★ 收藏（金框）、⚑ 玩家种群（翠绿框）、🧬 谱系种群（天蓝框），点击节点高亮其上下游捕食/被捕食连线并支持定位。
    /// </summary>
    public sealed class EcologicalNicheWorkbench : MonoBehaviour
    {
        public static EcologicalNicheWorkbench Instance { get; private set; }
        public bool Visible { get; private set; }

        private enum TrophicColumn { Producer = 0, Herbivore = 1, Predator = 2, DecomposerOrMicrobe = 3 }
        private enum EdgeKind { Grazing = 0, Predation = 1, Scavenge = 2, Parasitism = 3 }

        private sealed class GeneClusterNode
        {
            public ulong SimilarityKey;
            public ulong GeneMask;
            public string Label;
            public string NicheTag;
            public string Habitat;
            public TrophicColumn Column;
            public bool IsMicrobe;
            public bool IsDecomposer;
            public int Count;
            public float AvgSize;
            public bool HasFavorite;
            public bool IsPlayerPopulation;
            public bool IsPlayerLineage;
            public DarwinEntity SampleEntity;
            public MicrobeTropismProfile MicrobeTropism;
            public Rect NodeRect;
        }

        private struct WebEdge
        {
            public int FromIndex;
            public int ToIndex;
            public EdgeKind Kind;
        }

        private readonly List<GeneClusterNode> _nodes = new(32);
        private readonly List<WebEdge> _edges = new(64);
        private static readonly float[] SharedGeneVals = new float[AntigenHashUtility.MaxGeneBits];
        private int _selectedIndex = -1;
        private bool _onlyHighlighted;
        private bool _blockedByUs;
        private bool _pausedByUs;

        // ★ 新增：支持标题栏拖动整个窗口 + 画布内左/中键拖拽平移 + 滚轮缩放
        private Vector2 _windowPos = new(-1f, -1f);
        private bool _draggingWindow;
        private Vector2 _windowDragOffset;
        private Vector2 _panOffset = Vector2.zero;
        private float _zoom = 1.0f;
        private bool _draggingCanvas;
        private bool _dragMoved;
        private Vector2 _canvasDragStartMouse;
        private Vector2 _canvasDragStartPan;

        private static Texture2D _solidTex;
        private static Texture2D _arrowHeadTex;
        private static GUIStyle _colHeaderStyle, _nodeTitleStyle, _nodeMetaStyle, _badgeStyle;

        private static readonly string[] ColumnTitles = { "第一营养级 · 生产者", "第二营养级 · 草食消费者", "第三营养级 · 捕猎/杂食", "循环与寄生 · 食腐/微生物" };
        private static readonly Color ColProducer = new(0.28f, 0.85f, 0.56f);
        private static readonly Color ColHerbivore = new(0.36f, 0.78f, 0.96f);
        private static readonly Color ColPredator = new(0.92f, 0.36f, 0.34f);
        private static readonly Color ColCycle = new(0.86f, 0.64f, 0.28f);
        private static readonly Color ColParasite = new(0.72f, 0.42f, 0.96f);

        public static EcologicalNicheWorkbench Ensure()
        {
            if (Instance != null) return Instance;
            var root = ServiceLocator.TryGet<UIRoot>(out var r) ? r.gameObject : new GameObject("EcologicalNicheWorkbench");
            return root.GetComponent<EcologicalNicheWorkbench>() ?? root.AddComponent<EcologicalNicheWorkbench>();
        }

        private void Awake() => Instance = this;
        private void OnDestroy() { if (Instance == this) Instance = null; }
        private void OnDisable() => Close();

        public void Open()
        {
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) return;
            Visible = true;
            if (!GameInputGate.Blocked)
            {
                GameInputGate.Blocked = true;
                _blockedByUs = true;
            }
            // ★ 优化：离线模式打开食物网时暂停模拟时钟，彻底消除打开面板时的卡顿。
            if (!WorldAuthority.Online && ServiceLocator.TryGet<SimulationClock>(out var clock) && clock.IsRunning)
            {
                clock.Pause();
                _pausedByUs = true;
            }
            EntityPossessionInput.Instance?.Suspend();
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            _panOffset = Vector2.zero;
            _zoom = 1.0f;
            RebuildFoodWeb();
        }

        public void Close()
        {
            if (!Visible) return;
            Visible = false;
            _draggingWindow = false;
            _draggingCanvas = false;
            if (_blockedByUs)
            {
                GameInputGate.Blocked = false;
                _blockedByUs = false;
            }
            if (_pausedByUs)
            {
                _pausedByUs = false;
                if (!WorldAuthority.Online && WorldRuntimeGate.Ready && !WorldRuntimeGate.Loading && ServiceLocator.TryGet<SimulationClock>(out var clock))
                    clock.Play();
            }
        }

        private void Update()
        {
            if (!Visible) return;
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) { Close(); return; }
            if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
            if (!Cursor.visible) Cursor.visible = true;
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                GameInputGate.ConsumeEscape();
                Close();
            }
        }

        private void RebuildFoodWeb()
        {
            ulong prevSelectedKey = (_selectedIndex >= 0 && _selectedIndex < _nodes.Count) ? _nodes[_selectedIndex].SimilarityKey : 0UL;
            _nodes.Clear();
            _edges.Clear();

            var map = new Dictionary<ulong, GeneClusterNode>();
            var favMgr = EntityFavoritesManager.Instance;
            string playerGroupId = PopulationDiplomacyManager.GetPlayerPopulationGroupId();
            string initFounder = PlayerLineageTracker.InitialEntityHexId;

            foreach (var e in EntityRegistry.All)
            {
                if (!EcologyQueries.Alive(e) || e.Genes == null) continue;
                var g = e.Genes;
                ulong mask = AntigenHashUtility.BuildHostGeneSnapshot(g.Genome, SharedGeneVals);
                var col = ClassifyColumn(g, out bool isMicrobe, out bool isDecomposer, out string nicheTag);
                var hab = SpawnHabitatRegistry.Resolve(g.Evaluation);
                string habLabel = hab == SpawnHabitat.Water ? "水生" : hab == SpawnHabitat.Amphibious ? "两栖" : "陆生";

                // ★ 按基因相似度聚类（活跃基因掩码 + 营养级 + 栖息地 + 关键形态状态），与种群无关
                ulong simKey = ComputeSimilarityKey(mask, col, hab, g);

                if (!map.TryGetValue(simKey, out var node))
                {
                    node = new GeneClusterNode
                    {
                        SimilarityKey = simKey,
                        GeneMask = mask,
                        Label = BuildClusterName(g, nicheTag, habLabel),
                        NicheTag = nicheTag,
                        Habitat = habLabel,
                        Column = col,
                        IsMicrobe = isMicrobe,
                        IsDecomposer = isDecomposer,
                        SampleEntity = e
                    };
                    if (isMicrobe)
                    {
                        var para = OptionalComponent.Read<HostParasitismBehavior>(e);
                        if (para != null) node.MicrobeTropism = para.Tropism;
                    }
                    map[simKey] = node;
                    _nodes.Add(node);
                }

                node.Count++;
                var st = e.GetComponent<EntityStats>();
                node.AvgSize += (st != null && st.TryGet("size", out float sv)) ? sv : 1f;

                if (favMgr != null && favMgr.IsFavorite(e))
                {
                    node.HasFavorite = true;
                    node.SampleEntity = e;
                }
                var pop = OptionalComponent.Read<PopulationBehavior>(e);
                if (pop != null && pop.Active && !string.IsNullOrEmpty(playerGroupId) && pop.GroupId == playerGroupId)
                    node.IsPlayerPopulation = true;
                if (e.HasTrait("survival_lineage") || (!string.IsNullOrEmpty(initFounder) && e.FounderEntityHexId == initFounder))
                    node.IsPlayerLineage = true;
            }

            for (int i = 0; i < _nodes.Count; i++)
                if (_nodes[i].Count > 0) _nodes[i].AvgSize /= _nodes[i].Count;

            // 每列内部按「重点高亮 > 数量降序」排序，且每列最多展示前 8 类（防止屏幕过密）
            _nodes.Sort((a, b) =>
            {
                if (a.Column != b.Column) return a.Column.CompareTo(b.Column);
                int sa = (a.IsPlayerPopulation ? 400 : 0) + (a.IsPlayerLineage ? 200 : 0) + (a.HasFavorite ? 100 : 0);
                int sb = (b.IsPlayerPopulation ? 400 : 0) + (b.IsPlayerLineage ? 200 : 0) + (b.HasFavorite ? 100 : 0);
                if (sa != sb) return sb.CompareTo(sa);
                return b.Count.CompareTo(a.Count);
            });

            // 裁剪每列超过 7 个的极小碎片类群，保持食物网清晰美观
            int[] colCounts = new int[4];
            for (int i = _nodes.Count - 1; i >= 0; i--)
            {
                int c = (int)_nodes[i].Column;
                colCounts[c]++;
            }
            var trimmed = new List<GeneClusterNode>(_nodes.Count);
            Array.Clear(colCounts, 0, colCounts.Length);
            for (int i = 0; i < _nodes.Count; i++)
            {
                int c = (int)_nodes[i].Column;
                if (colCounts[c] >= 7) continue;
                colCounts[c]++;
                trimmed.Add(_nodes[i]);
            }
            _nodes.Clear();
            _nodes.AddRange(trimmed);

            // 恢复选中索引
            _selectedIndex = -1;
            if (prevSelectedKey != 0UL)
            {
                for (int i = 0; i < _nodes.Count; i++)
                    if (_nodes[i].SimilarityKey == prevSelectedKey) { _selectedIndex = i; break; }
            }

            // ★ 构建真实食物网能量流边（From 被捕食/被寄生 → To 捕食者/寄生者）
            for (int to = 0; to < _nodes.Count; to++)
            {
                var consumer = _nodes[to];
                if (consumer.Column == TrophicColumn.Producer) continue;

                for (int from = 0; from < _nodes.Count; from++)
                {
                    if (from == to) continue;
                    var source = _nodes[from];

                    if (consumer.IsMicrobe)
                    {
                        if (source.IsMicrobe) continue;
                        if (!consumer.MicrobeTropism.IsValid || (source.GeneMask & consumer.MicrobeTropism.RequiredGeneMask) == consumer.MicrobeTropism.RequiredGeneMask)
                            _edges.Add(new WebEdge { FromIndex = from, ToIndex = to, Kind = EdgeKind.Parasitism });
                    }
                    else if (consumer.IsDecomposer)
                    {
                        if (!source.IsMicrobe && !source.IsDecomposer)
                            _edges.Add(new WebEdge { FromIndex = from, ToIndex = to, Kind = EdgeKind.Scavenge });
                    }
                    else if (consumer.Column == TrophicColumn.Herbivore)
                    {
                        if (source.Column == TrophicColumn.Producer)
                            _edges.Add(new WebEdge { FromIndex = from, ToIndex = to, Kind = EdgeKind.Grazing });
                    }
                    else if (consumer.Column == TrophicColumn.Predator)
                    {
                        if (source.Column == TrophicColumn.Producer)
                            _edges.Add(new WebEdge { FromIndex = from, ToIndex = to, Kind = EdgeKind.Grazing });
                        else if ((source.Column == TrophicColumn.Herbivore || source.Column == TrophicColumn.Predator)
                            && source.AvgSize <= consumer.AvgSize * 1.15f
                            && !(consumer.AvgSize >= 1.80f && source.AvgSize < consumer.AvgSize * 0.28f))
                            _edges.Add(new WebEdge { FromIndex = from, ToIndex = to, Kind = EdgeKind.Predation });
                    }
                }
            }
        }

        private static TrophicColumn ClassifyColumn(EntityGeneController g, out bool isMicrobe, out bool isDecomposer, out string tag)
        {
            isMicrobe = g.Capabilities.IsMicrobe;
            isDecomposer = false;
            if (isMicrobe) { tag = "寄生微生物"; return TrophicColumn.DecomposerOrMicrobe; }
            if (g.Capabilities.IsSessilePlant || EcologyRoles.Classify(g) == EcologyRole.Producer)
            {
                tag = g.Capabilities.IsWoody ? "木本树木" : "草本植物";
                return TrophicColumn.Producer;
            }
            if (EcologyQueries.Active(g, "gene_scavenging") != null)
            {
                isDecomposer = true;
                tag = "食腐分解者";
                return TrophicColumn.DecomposerOrMicrobe;
            }
            if (GeneCapabilities.Diet(g) == "herbivore") { tag = "草食消费者"; return TrophicColumn.Herbivore; }
            tag = "捕猎/杂食";
            return TrophicColumn.Predator;
        }

        private static ulong ComputeSimilarityKey(ulong mask, TrophicColumn col, SpawnHabitat hab, EntityGeneController g)
        {
            unchecked
            {
                ulong h = mask ^ ((ulong)col * 0x9E3779B97F4A7C15UL) ^ ((ulong)hab * 0xBF58476D1CE4E5B9UL);
                if (g.Capabilities.IsWoody) h ^= 0x1111222233334444UL;
                if (EcologyQueries.Active(g, "gene_population") != null) h ^= 0x5555666677778888UL;
                return h == 0UL ? 1UL : h;
            }
        }

        private static string BuildClusterName(EntityGeneController g, string nicheTag, string hab)
        {
            if (g.Capabilities.IsMicrobe)
            {
                var p = OptionalComponent.Read<HostParasitismBehavior>(g);
                string dName = p?.ActiveDisease?.displayName;
                return !string.IsNullOrEmpty(dName) ? $"{dName}菌株" : "游离微生物";
            }
            if (g.Capabilities.IsWoody)
            {
                var st = EcologyQueries.Active(g, "gene_woody_trunk")?.State?.DisplayName;
                return !string.IsNullOrEmpty(st) ? st : "木本乔木";
            }
            if (EcologyRoles.Classify(g) == EcologyRole.Producer)
                return hab == "水生" ? "水生藻草" : "陆生草本";
            var pop = EcologyQueries.Active(g, "gene_population")?.State?.DisplayName;
            string prefix = !string.IsNullOrEmpty(pop) ? pop + "·" : hab;
            return $"{prefix}{nicheTag}";
        }

        private void OnGUI()
        {
            if (!Visible) return;
            EnsureStyles();
            GUI.depth = -940;
            RuntimeMenuTheme.Apply();

            float w = Mathf.Min(1080f, Screen.width - 36f);
            float h = Mathf.Min(650f, Screen.height - 48f);
            if (_windowPos.x < 0f || _windowPos.y < 0f)
                _windowPos = new Vector2((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f);
            _windowPos.x = Mathf.Clamp(_windowPos.x, 8f, Mathf.Max(8f, Screen.width - w - 8f));
            _windowPos.y = Mathf.Clamp(_windowPos.y, 8f, Mathf.Max(8f, Screen.height - h - 8f));

            var rect = new Rect(_windowPos.x, _windowPos.y, w, h);
            var ev = Event.current;

            // ★ 支持拖动标题栏移动整个窗口
            var titleDragRect = new Rect(rect.x, rect.y, rect.width - 280f, 36f);
            if (ev.type == EventType.MouseDown && ev.button == 0 && titleDragRect.Contains(ev.mousePosition))
            {
                _draggingWindow = true;
                _windowDragOffset = ev.mousePosition - _windowPos;
                ev.Use();
            }
            else if (_draggingWindow && ev.type == EventType.MouseDrag)
            {
                _windowPos = ev.mousePosition - _windowDragOffset;
                ev.Use();
            }
            else if (_draggingWindow && ev.type == EventType.MouseUp)
            {
                _draggingWindow = false;
                ev.Use();
            }

            GUI.Box(rect, GUIContent.none);

            GUILayout.BeginArea(new Rect(rect.x + 16f, rect.y + 12f, rect.width - 32f, rect.height - 24f));

            // 顶栏（拆分为两行：第一行标题+操作按钮，第二行图例，彻底消除文本换行与按钮重叠）
            GUILayout.BeginHorizontal(GUILayout.Height(28f));
            GUILayout.Label("生态位食物网（按基因相似实体聚类）", RuntimeMenuTheme.Title, GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(_onlyHighlighted ? "★ 仅看重点" : "显示全部", _onlyHighlighted ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Width(86f), GUILayout.Height(26f)))
                _onlyHighlighted = !_onlyHighlighted;
            if (GUILayout.Button("重置视图", GUILayout.Width(78f), GUILayout.Height(26f))) { _panOffset = Vector2.zero; _zoom = 1f; }
            if (GUILayout.Button("刷新", GUILayout.Width(54f), GUILayout.Height(26f))) RebuildFoodWeb();
            if (GUILayout.Button("关闭", GUILayout.Width(54f), GUILayout.Height(26f))) Close();
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal(GUILayout.Height(20f));
            GUILayout.Label("★收藏(金)  ⚑玩家种群(绿)  🧬谱系(蓝)  ｜  绿=啃食  红=捕食  橙=食腐  紫=寄生  ｜  左键拖动画布 · 滚轮缩放 · 拖动顶栏移动窗口", RuntimeMenuTheme.Muted);
            GUILayout.EndHorizontal();

            // 主食物网画布（支持左/中键拖拽平移 + 滚轮缩放）
            float innerW = rect.width - 32f;
            float canvasTop = 54f;
            float canvasH = rect.height - 134f;
            var canvasRect = new Rect(0f, canvasTop, innerW, canvasH);

            // 画布拖拽与滚轮缩放事件处理（使用相对 BeginArea 的坐标）
            if (canvasRect.Contains(ev.mousePosition))
            {
                if (ev.type == EventType.ScrollWheel)
                {
                    _zoom = Mathf.Clamp(_zoom - ev.delta.y * 0.06f, 0.65f, 1.45f);
                    ev.Use();
                }
                else if (ev.type == EventType.MouseDown && (ev.button == 0 || ev.button == 2))
                {
                    _draggingCanvas = true;
                    _dragMoved = false;
                    _canvasDragStartMouse = ev.mousePosition;
                    _canvasDragStartPan = _panOffset;
                }
            }
            if (_draggingCanvas && ev.type == EventType.MouseDrag)
            {
                Vector2 delta = ev.mousePosition - _canvasDragStartMouse;
                if (delta.sqrMagnitude > 16f) _dragMoved = true;
                _panOffset = _canvasDragStartPan + delta;
                ev.Use();
            }
            else if (_draggingCanvas && ev.type == EventType.MouseUp)
            {
                _draggingCanvas = false;
            }

            float colW = (innerW / 4f) * _zoom;
            float nodeW = Mathf.Min(215f, innerW / 4f - 46f) * _zoom;
            float nodeH = 62f * _zoom;

            int[] colIdx = new int[4];
            for (int i = 0; i < _nodes.Count; i++)
            {
                var n = _nodes[i];
                if (_onlyHighlighted && !n.HasFavorite && !n.IsPlayerPopulation && !n.IsPlayerLineage)
                {
                    n.NodeRect = Rect.zero;
                    continue;
                }
                int c = (int)n.Column;
                float nx = _panOffset.x + c * colW + (colW - nodeW) * 0.5f;
                float ny = _panOffset.y + 34f * _zoom + colIdx[c] * (nodeH + 16f * _zoom);
                n.NodeRect = new Rect(nx, ny, nodeW, nodeH);
                colIdx[c]++;
            }

            GUI.BeginGroup(canvasRect);
            bool isRepaint = ev.type == EventType.Repaint;

            if (isRepaint)
            {
                DrawSolid(new Rect(0f, 0f, canvasRect.width, canvasRect.height), new Color(0.04f, 0.09f, 0.13f, 0.85f));
                // 1) 列标题与营养级背景带
                for (int c = 0; c < 4; c++)
                {
                    var band = new Rect(_panOffset.x + c * colW + 4f, 0f, colW - 8f, canvasRect.height);
                    DrawSolid(band, new Color(0.07f, 0.14f, 0.19f, 0.48f));
                    GUI.Label(new Rect(band.x, 4f, band.width, 22f), ColumnTitles[c], _colHeaderStyle);
                }

                // 2) 绘制清晰粗箭头能量流连线（仅 Repaint 阶段绘制，0 重复开销）
                for (int i = 0; i < _edges.Count; i++)
                {
                    var edge = _edges[i];
                    var fromNode = _nodes[edge.FromIndex];
                    var toNode = _nodes[edge.ToIndex];
                    if (fromNode.NodeRect.width <= 0f || toNode.NodeRect.width <= 0f) continue;

                    bool related = _selectedIndex < 0 || edge.FromIndex == _selectedIndex || edge.ToIndex == _selectedIndex;
                    Color baseCol = edge.Kind switch
                    {
                        EdgeKind.Grazing => ColProducer,
                        EdgeKind.Predation => ColPredator,
                        EdgeKind.Scavenge => ColCycle,
                        _ => ColParasite
                    };
                    baseCol.a = related ? (_selectedIndex >= 0 ? 1.0f : 0.78f) : 0.10f;
                    float thickness = related && _selectedIndex >= 0 ? 3.2f : 2.2f;

                    float fanOffset = ((i % 5) - 2) * 4.5f * _zoom;
                    Vector2 p0 = new Vector2(fromNode.NodeRect.xMax, Mathf.Clamp(fromNode.NodeRect.center.y + fanOffset, fromNode.NodeRect.y + 8f, fromNode.NodeRect.yMax - 8f));
                    Vector2 p1 = new Vector2(toNode.NodeRect.xMin, Mathf.Clamp(toNode.NodeRect.center.y + fanOffset, toNode.NodeRect.y + 8f, toNode.NodeRect.yMax - 8f));
                    if (fromNode.Column == toNode.Column)
                    {
                        p0 = new Vector2(fromNode.NodeRect.xMax, fromNode.NodeRect.center.y);
                        p1 = new Vector2(toNode.NodeRect.xMax + 14f, toNode.NodeRect.center.y);
                    }
                    // ★ 修复：Unity IMGUI 旋转矩阵会绕过 BeginGroup 硬件裁剪，绘制前用 Liang-Barsky 线段裁剪至画布内部，彻底杜绝箭头溢出窗口。
                    var clipRect = new Rect(2f, 2f, canvasRect.width - 4f, canvasRect.height - 4f);
                    bool endInside = clipRect.Contains(p1);
                    if (ClipLineToRect(ref p0, ref p1, clipRect))
                        DrawClearArrow(p0, p1, baseCol, thickness, related && endInside);
                }
            }

            // 3) 绘制基因相似实体节点卡片与点击选中
            int totalAlive = Math.Max(1, EntityRegistry.All.Count);
            for (int i = 0; i < _nodes.Count; i++)
            {
                var n = _nodes[i];
                if (n.NodeRect.width <= 0f) continue;

                bool selected = i == _selectedIndex;
                Color border = n.IsPlayerPopulation ? new Color(0.28f, 0.94f, 0.72f)
                    : n.IsPlayerLineage ? new Color(0.32f, 0.78f, 1.0f)
                    : n.HasFavorite ? new Color(0.98f, 0.78f, 0.24f)
                    : (n.Column == TrophicColumn.Producer ? ColProducer : n.Column == TrophicColumn.Herbivore ? ColHerbivore : n.Column == TrophicColumn.Predator ? ColPredator : ColCycle);

                if (isRepaint)
                {
                    Color fill = selected ? new Color(0.14f, 0.30f, 0.38f, 0.97f) : new Color(0.07f, 0.14f, 0.19f, 0.94f);
                    DrawBox(n.NodeRect, fill, border, selected || n.IsPlayerPopulation || n.IsPlayerLineage || n.HasFavorite ? 2.2f : 1.2f);
                }

                string badges = (n.IsPlayerPopulation ? "⚑" : "") + (n.IsPlayerLineage ? "🧬" : "") + (n.HasFavorite ? "★" : "");
                string title = string.IsNullOrEmpty(badges) ? n.Label : $"{badges} {n.Label}";
                _nodeTitleStyle.normal.textColor = (n.IsPlayerPopulation || n.IsPlayerLineage || n.HasFavorite) ? border : Color.white;
                GUI.Label(new Rect(n.NodeRect.x + 8f, n.NodeRect.y + 4f, n.NodeRect.width - 14f, 20f), title, _nodeTitleStyle);

                float pct = n.Count * 100f / totalAlive;
                string tier = EntityAgeSizeModifiers.SizeTierName(n.AvgSize);
                GUI.Label(new Rect(n.NodeRect.x + 8f, n.NodeRect.y + 24f * _zoom, n.NodeRect.width - 14f, 16f),
                    $"{n.Count}只 ({pct:F1}%) · {n.Habitat} · {tier}", _nodeMetaStyle);
                GUI.Label(new Rect(n.NodeRect.x + 8f, n.NodeRect.y + 40f * _zoom, n.NodeRect.width - 14f, 16f),
                    $"均体型 {n.AvgSize:F2} · {n.NicheTag}", _nodeMetaStyle);

                if (ev.type == EventType.MouseUp && ev.button == 0 && !_dragMoved && n.NodeRect.Contains(ev.mousePosition))
                {
                    _selectedIndex = selected ? -1 : i;
                    ev.Use();
                }
            }

            GUI.EndGroup();

            // 底部详情与一键定位条
            var footerRect = new Rect(0f, rect.height - 62f, innerW, 34f);
            if (isRepaint)
                DrawBox(footerRect, new Color(0.07f, 0.14f, 0.19f, 0.94f), new Color(0.20f, 0.40f, 0.50f, 0.8f), 1f);
            if (_selectedIndex >= 0 && _selectedIndex < _nodes.Count)
            {
                var sel = _nodes[_selectedIndex];
                string hl = (sel.IsPlayerPopulation ? "[⚑玩家种群] " : "") + (sel.IsPlayerLineage ? "[🧬谱系] " : "") + (sel.HasFavorite ? "[★收藏] " : "");
                GUI.Label(new Rect(footerRect.x + 12f, footerRect.y + 6f, footerRect.width - 120f, 22f),
                    $"已选类群：{hl}{sel.Label}（{sel.Count}只 · {sel.Habitat} · 平均体型 {sel.AvgSize:F2}）", _nodeTitleStyle);
                if (GUI.Button(new Rect(footerRect.xMax - 102f, footerRect.y + 4f, 92f, 26f), "定位该类群"))
                {
                    if (sel.SampleEntity != null && EcologyQueries.Alive(sel.SampleEntity))
                    {
                        Close();
                        EntityViewController.Instance?.ExitView();
                        Camera.main?.GetComponent<OrbitCamera>()?.FocusOn(sel.SampleEntity.transform.position);
                    }
                }
            }
            else
            {
                GUI.Label(new Rect(footerRect.x + 12f, footerRect.y + 6f, footerRect.width - 24f, 22f),
                    $"共聚类 {_nodes.Count} 个基因相似类群 · {_edges.Count} 条能量流（左键拖动画布平移，滚轮缩放，拖动标题栏移动窗口）", RuntimeMenuTheme.Muted);
            }

            GUILayout.EndArea();
        }

        /// <summary>★ 修复：Liang-Barsky 2D 线段裁剪，防止旋转箭头在 IMGUI 中越界绘制到画布窗口外部。</summary>
        private static bool ClipLineToRect(ref Vector2 a, ref Vector2 b, Rect r)
        {
            float dx = b.x - a.x;
            float dy = b.y - a.y;
            float t0 = 0f, t1 = 1f;

            bool ClipEdge(float p, float q)
            {
                if (Mathf.Abs(p) < 1e-6f) return q >= 0f;
                float t = q / p;
                if (p < 0f) { if (t > t1) return false; if (t > t0) t0 = t; }
                else { if (t < t0) return false; if (t < t1) t1 = t; }
                return true;
            }

            if (!ClipEdge(-dx, a.x - r.xMin)) return false;
            if (!ClipEdge(dx, r.xMax - a.x)) return false;
            if (!ClipEdge(-dy, a.y - r.yMin)) return false;
            if (!ClipEdge(dy, r.yMax - a.y)) return false;

            Vector2 origA = a;
            a = new Vector2(origA.x + dx * t0, origA.y + dy * t0);
            b = new Vector2(origA.x + dx * t1, origA.y + dy * t1);
            return true;
        }

        /// <summary>★ 升级：高清晰度方向箭头（起点圆点 + 粗线干 + 13px 实心三角箭头）。</summary>
        private static void DrawClearArrow(Vector2 a, Vector2 b, Color color, float width, bool drawHead)
        {
            Vector2 delta = b - a;
            float len = delta.magnitude;
            if (len < 6f) return;
            float angle = Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg;
            float headSize = drawHead ? 13f : 0f;
            float shaftLen = Mathf.Max(2f, len - headSize * 0.72f);

            Matrix4x4 prevMat = GUI.matrix;
            Color prevCol = GUI.color;
            GUI.color = color;
            GUIUtility.RotateAroundPivot(angle, a);
            // 起点高亮圆点 + 粗线干
            GUI.DrawTexture(new Rect(a.x - 2.5f, a.y - 2.5f, 5f, 5f), _solidTex);
            GUI.DrawTexture(new Rect(a.x, a.y - width * 0.5f, shaftLen, width), _solidTex);
            // 实心三角箭头
            if (drawHead && _arrowHeadTex != null)
                GUI.DrawTexture(new Rect(a.x + len - headSize, a.y - headSize * 0.5f, headSize, headSize), _arrowHeadTex);
            GUI.matrix = prevMat;
            GUI.color = prevCol;
        }

        private static Texture2D BuildArrowHeadTexture()
        {
            const int s = 24;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var px = new Color32[s * s];
            float half = (s - 1) * 0.5f;
            for (int y = 0; y < s; y++)
            {
                for (int x = 0; x < s; x++)
                {
                    float u = x / (float)(s - 1); // 0 = 底部, 1 = 箭尖
                    float maxDist = (1f - u) * half;
                    float dist = Mathf.Abs(y - half);
                    float alpha = Mathf.Clamp01(maxDist - dist + 1.0f);
                    px[y * s + x] = new Color32(255, 255, 255, (byte)(alpha * 255f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        private static void DrawSolid(Rect r, Color c)
        {
            Color prev = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, _solidTex);
            GUI.color = prev;
        }

        private static void DrawBox(Rect r, Color fill, Color border, float borderW)
        {
            DrawSolid(r, fill);
            DrawSolid(new Rect(r.x, r.y, r.width, borderW), border);
            DrawSolid(new Rect(r.x, r.yMax - borderW, r.width, borderW), border);
            DrawSolid(new Rect(r.x, r.y, borderW, r.height), border);
            DrawSolid(new Rect(r.xMax - borderW, r.y, borderW, r.height), border);
        }

        private static void EnsureStyles()
        {
            if (_solidTex == null)
            {
                _solidTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _solidTex.SetPixel(0, 0, Color.white);
                _solidTex.Apply();
            }
            if (_arrowHeadTex == null) _arrowHeadTex = BuildArrowHeadTexture();
            if (_colHeaderStyle != null) return;
            _colHeaderStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = false };
            _colHeaderStyle.normal.textColor = new Color(0.75f, 0.90f, 0.96f);
            _nodeTitleStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip };
            _nodeMetaStyle = new GUIStyle(GUI.skin.label) { fontSize = 10, alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip };
            _nodeMetaStyle.normal.textColor = new Color(0.76f, 0.86f, 0.90f);
            _badgeStyle = new GUIStyle(_nodeMetaStyle) { fontStyle = FontStyle.Bold };
        }
    }
}
