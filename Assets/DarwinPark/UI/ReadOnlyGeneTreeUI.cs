using System;
using System.Collections.Generic;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Simulation;
using DarwinPark.Genetics;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：游戏中按 G 键打开的只读基因树图鉴（不可拖拽节点、不可编辑连线或数值）。
    /// 高亮展示本局已解锁基因与当前操控实体持有基因，未解锁直接下级以未知前沿提示，深层基因保持锁定迷雾。
    /// </summary>
    public sealed class ReadOnlyGeneTreeUI : MonoBehaviour
    {
        private enum FilterMode { All = 0, UnlockedOnly = 1, CurrentEntityOnly = 2 }

        public static ReadOnlyGeneTreeUI Instance { get; private set; }
        public bool Visible { get; private set; }
        public SurvivalMutationPopupUI PopupOverlay { get; set; }

        private void Awake() => Instance = this;
        private void OnDestroy() { if (Instance == this) Instance = null; }

        private GeneTreeDocument _doc;
        private readonly GeneGraphViewport _view = new();
        private readonly Dictionary<string, GeneTreeNode> _nodeMap = new(StringComparer.Ordinal);
        private readonly HashSet<string> _frontierIds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, float> _currentOwnedValues = new(StringComparer.Ordinal);
        private readonly Vector2 _nodeSize = new(176f, 64f);

        private string _selectedId;
        private FilterMode _filter = FilterMode.All;
        private bool _fitPending;
        private bool _blockedInputByUs;
        private bool _pausedClockByUs;
        private Vector2 _inspectorScroll;
        private Texture2D _grid;
        private Texture2D _pixel;

        public void Open()
        {
            if (Visible) return;
            EnsureDocumentLoaded();
            RefreshStateSnapshot();
            Visible = true;
            _fitPending = true;

            if (!GameInputGate.Blocked)
            {
                GameInputGate.Blocked = true;
                _blockedInputByUs = true;
            }
            // ★ 新增：打开基因树图鉴时自动释放第一人称视角锁鼠标并唤出指针。
            EntityPossessionInput.Instance?.Suspend();
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

            if (ServiceLocator.TryGet<SimulationClock>(out var clock) && clock.IsRunning)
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
                if (PopupOverlay == null || !PopupOverlay.Visible)
                    GameInputGate.Blocked = false;
                _blockedInputByUs = false;
            }
            if (_pausedClockByUs && ServiceLocator.TryGet<SimulationClock>(out var clock))
            {
                if (PopupOverlay == null || !PopupOverlay.Visible)
                    clock.Play();
                _pausedClockByUs = false;
            }
        }

        private void OnDisable()
        {
            Close();
        }

        private void Update()
        {
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading || WorldRuntimeGate.Recording)
            {
                if (Visible) Close();
                return;
            }

            if (Visible)
            {
                // ★ 保障：打开期间保持鼠标可见且不锁定，防止视角控制器重新捕获鼠标。
                if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
                if (!Cursor.visible) Cursor.visible = true;
            }

            if (Visible && Input.GetKeyDown(KeyCode.Escape))
            {
                GameInputGate.ConsumeEscape();
                Close();
                return;
            }

            if (Input.GetKeyDown(KeyCode.G) && !IsTypingInInputField())
            {
                if (Visible)
                {
                    Close();
                }
                else
                {
                    // 允许在正常游玩态或变异/新生儿干预弹窗态按 G 查阅；主菜单遮挡时不响应
                    bool allowOpen = !GameInputGate.Blocked || (PopupOverlay != null && PopupOverlay.Visible);
                    if (allowOpen) Open();
                }
            }
        }

        private static bool IsTypingInInputField()
        {
            var es = EventSystem.current;
            if (es == null || es.currentSelectedGameObject == null) return false;
            var input = es.currentSelectedGameObject.GetComponentInParent<InputField>();
            return input != null && input.isFocused;
        }

        private void EnsureDocumentLoaded()
        {
            _doc = GeneTreeStorage.Active;
            if (_doc == null || _doc.nodes == null || _doc.nodes.Count == 0)
                _doc = GeneTreeStorage.Load();
        }

        private void RefreshStateSnapshot()
        {
            _currentOwnedValues.Clear();
            _frontierIds.Clear();

            var target = EntityViewController.Instance?.Target;
            if (target == null && !string.IsNullOrEmpty(PlayerLineageTracker.PrimaryEntityHexId))
                target = PlayerLineageTracker.FindAliveEntity(PlayerLineageTracker.PrimaryEntityHexId);

            if (target != null && EcologyQueries.Alive(target) && target.Genes?.Genome?.Genes != null)
            {
                // 确保当前主控实体自身持有的基因均已记入已解锁档案
                if (WorldAuthority.IsSurvival)
                    PlayerUnlockedGeneArchive.ObserveEntity(target, "当前持有");

                var genes = target.Genes.Genome.Genes;
                for (int i = 0; i < genes.Count; i++)
                {
                    var g = genes[i];
                    if (g == null || string.IsNullOrEmpty(g.DefinitionId)) continue;
                    if (!_currentOwnedValues.TryGetValue(g.DefinitionId, out float existing) || g.Value > existing)
                        _currentOwnedValues[g.DefinitionId] = g.Value;
                }
            }

            if (_doc?.edges != null)
            {
                for (int i = 0; i < _doc.edges.Count; i++)
                {
                    var e = _doc.edges[i];
                    if (e == null || e.value <= 0f) continue;
                    if (IsUnlocked(e.from) && !IsUnlocked(e.to))
                        _frontierIds.Add(e.to);
                }
            }
        }

        private bool IsUnlocked(string geneId)
            => !string.IsNullOrEmpty(geneId) && (PlayerUnlockedGeneArchive.IsUnlocked(geneId) || _currentOwnedValues.ContainsKey(geneId));

        private void OnGUI()
        {
            if (!Visible) return;
            EnsureDocumentLoaded();
            if (_doc == null || _doc.nodes == null) return;

            GUI.depth = -300;
            RuntimeMenuTheme.Apply();

            if (_pixel == null) _pixel = Texture2D.whiteTexture;

            // 半透明背景遮罩
            GUI.color = new Color(0.03f, 0.06f, 0.09f, 0.56f);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), _pixel);
            GUI.color = Color.white;

            // ★ 适配：窗口缩小至约屏幕 1/2 面积居中显示（宽 70% × 高 70% ≈ 49%），同时保留周边世界视野。
            float winW = Mathf.Clamp(Screen.width * 0.70f, 680f, Screen.width - 36f);
            float winH = Mathf.Clamp(Screen.height * 0.70f, 440f, Screen.height - 36f);
            var screen = new Rect((Screen.width - winW) * 0.5f, (Screen.height - winH) * 0.5f, winW, winH);
            GUI.Box(screen, GUIContent.none);

            // 顶部两行紧凑工具栏，避免较小窗口下按钮/标题文字被裁切
            var headerRect = new Rect(screen.x + 12f, screen.y + 8f, screen.width - 24f, 62f);
            GUILayout.BeginArea(headerRect);
            GUILayout.BeginHorizontal();
            GUILayout.Label("基因树图鉴", RuntimeMenuTheme.Title, GUILayout.ExpandWidth(false));
            GUILayout.Space(8f);
            GUILayout.Label("🔒 只读视图 · 无法调整", RuntimeMenuTheme.Selected, GUILayout.ExpandWidth(false));
            GUILayout.Space(10f);

            int totalNodes = _doc.nodes.Count;
            int unlockedNodes = 0;
            for (int i = 0; i < _doc.nodes.Count; i++)
                if (IsUnlocked(_doc.nodes[i].id)) unlockedNodes++;
            GUILayout.Label($"已解锁：{unlockedNodes} / {totalNodes}", GUILayout.ExpandWidth(false));

            GUILayout.FlexibleSpace();
            if (GUILayout.Button("关闭 (G)", RuntimeMenuTheme.Primary, GUILayout.Width(86f), GUILayout.Height(24f))) Close();
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("全部", _filter == FilterMode.All ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Width(54f), GUILayout.Height(24f))) _filter = FilterMode.All;
            if (GUILayout.Button("已解锁", _filter == FilterMode.UnlockedOnly ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Width(64f), GUILayout.Height(24f))) _filter = FilterMode.UnlockedOnly;
            if (GUILayout.Button("当前持有", _filter == FilterMode.CurrentEntityOnly ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Width(76f), GUILayout.Height(24f))) _filter = FilterMode.CurrentEntityOnly;
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("−", GUILayout.Width(28f), GUILayout.Height(24f))) _view.SetZoom(_view.Zoom / 1.2f, new Vector2(winW * 0.35f, winH * 0.4f));
            GUILayout.Label(Mathf.RoundToInt(_view.Zoom * 100f) + "%", GUILayout.Width(44f));
            if (GUILayout.Button("＋", GUILayout.Width(28f), GUILayout.Height(24f))) _view.SetZoom(_view.Zoom * 1.2f, new Vector2(winW * 0.35f, winH * 0.4f));
            if (GUILayout.Button("适应全图", GUILayout.Width(76f), GUILayout.Height(24f))) _fitPending = true;
            GUILayout.EndHorizontal();
            GUILayout.EndArea();

            float contentTop = headerRect.yMax + 6f;
            float contentH = Mathf.Max(120f, screen.yMax - contentTop - 10f);
            float rightW = Mathf.Clamp(screen.width * 0.30f, 220f, 290f);
            var canvasRect = new Rect(screen.x + 12f, contentTop, Mathf.Max(200f, screen.width - rightW - 32f), contentH);
            var inspectorRect = new Rect(canvasRect.xMax + 8f, contentTop, rightW, contentH);

            DrawReadOnlyCanvas(canvasRect);
            DrawReadOnlyInspector(inspectorRect);
        }

        private void DrawReadOnlyCanvas(Rect canvas)
        {
            GUI.Box(canvas, GUIContent.none);
            const float bar = 16f;
            var graphArea = new Rect(canvas.x, canvas.y, canvas.width - bar, canvas.height - bar);

            _nodeMap.Clear();
            Vector2 origin = Vector2.zero;
            Vector2 extent = new(2400f, 1800f);
            for (int i = 0; i < _doc.nodes.Count; i++)
            {
                var n = _doc.nodes[i];
                if (n == null || string.IsNullOrEmpty(n.id)) continue;
                _nodeMap[n.id] = n;
                origin = Vector2.Min(origin, n.position - Vector2.one * 40f);
                extent = Vector2.Max(extent, n.position + _nodeSize + Vector2.one * 80f);
            }

            if (_view.Origin != origin)
            {
                _view.Scroll += (_view.Origin - origin) * _view.Zoom;
                _view.Origin = origin;
            }
            if (_fitPending)
            {
                _view.Fit(_doc.nodes, _nodeSize, graphArea.size);
                _fitPending = false;
            }

            var ev = Event.current;
            bool inView = graphArea.Contains(ev.mousePosition);
            if (inView && ev.type == EventType.ScrollWheel)
            {
                _view.SetZoom(_view.Zoom * Mathf.Pow(1.12f, -ev.delta.y), ev.mousePosition - graphArea.position);
                ev.Use();
            }
            if (inView && ev.type == EventType.MouseDrag && (ev.button == 0 || ev.button == 2))
            {
                _view.Scroll -= ev.delta;
                ev.Use();
            }

            float zoom = _view.Zoom;
            var content = Vector2.Max((extent - origin) * zoom, graphArea.size);
            _view.Clamp(content, graphArea.size);

            _view.Scroll = new Vector2(
                GUI.HorizontalScrollbar(new Rect(graphArea.x, graphArea.yMax, graphArea.width, bar), _view.Scroll.x, graphArea.width, 0f, content.x),
                GUI.VerticalScrollbar(new Rect(graphArea.xMax, graphArea.y, bar, graphArea.height), _view.Scroll.y, graphArea.height, 0f, content.y));

            GUI.BeginGroup(graphArea);
            GUI.BeginGroup(new Rect(-_view.Scroll, content));
            var visible = new Rect(_view.Scroll, graphArea.size);

            if (_grid == null) _grid = Resources.Load<Texture2D>("UI/Surfaces/grid");
            if (_grid != null)
                GUI.DrawTextureWithTexCoords(visible, _grid, new Rect(visible.x / (40f * zoom), visible.y / (40f * zoom), visible.width / (40f * zoom), visible.height / (40f * zoom)));

            // 1) 绘制连线（仅只读展示，禁止编辑）
            if (_doc.edges != null)
            {
                for (int i = 0; i < _doc.edges.Count; i++)
                {
                    var edge = _doc.edges[i];
                    if (edge == null || !_nodeMap.TryGetValue(edge.from, out var from) || !_nodeMap.TryGetValue(edge.to, out var to))
                        continue;
                    if (!ShouldShowNode(from.id) || !ShouldShowNode(to.id)) continue;

                    bool fromUnlocked = IsUnlocked(from.id);
                    bool toUnlocked = IsUnlocked(to.id);
                    float alpha = (fromUnlocked && toUnlocked) ? 0.92f : (fromUnlocked ? 0.45f : 0.16f);

                    Vector2 a, b;
                    if (edge.kind == "evolution")
                    {
                        a = from.position + new Vector2(_nodeSize.x * 0.5f, _nodeSize.y);
                        b = to.position + new Vector2(_nodeSize.x * 0.5f, 0f);
                    }
                    else
                    {
                        bool right = to.position.x >= from.position.x;
                        a = from.position + new Vector2(right ? _nodeSize.x : 0f, _nodeSize.y * 0.5f);
                        b = to.position + new Vector2(right ? 0f : _nodeSize.x, _nodeSize.y * 0.5f);
                    }

                    Color c = edge.kind == "suppress" ? UIVisualTheme.Danger
                        : edge.kind == "promote" ? UIVisualTheme.Accent
                        : edge.kind == "error" ? new Color(1f, 0.72f, 0.25f)
                        : new Color(0.32f, 0.85f, 0.72f);
                    c.a = alpha;

                    Vector2 start = _view.ToView(a);
                    Vector2 end = _view.ToView(b);
                    DrawLine(start, end, c, (fromUnlocked && toUnlocked) ? 2.2f : 1.4f);

                    Vector2 dir = (b - a).normalized;
                    DrawLine(end, _view.ToView(b - dir * 13f + new Vector2(-dir.y, dir.x) * 6f), c, 2f);
                    DrawLine(end, _view.ToView(b - dir * 13f - new Vector2(-dir.y, dir.x) * 6f), c, 2f);
                }
            }

            // 2) 绘制只读节点（四态：当前持有 / 已解锁 / 未知下级前沿 / 深层锁定）
            for (int i = 0; i < _doc.nodes.Count; i++)
            {
                var node = _doc.nodes[i];
                if (node == null || !ShouldShowNode(node.id)) continue;

                var rect = new Rect(_view.ToView(node.position), _nodeSize * zoom);
                if (!visible.Overlaps(rect)) continue;

                bool owned = _currentOwnedValues.TryGetValue(node.id, out float ownedVal);
                bool unlocked = owned || IsUnlocked(node.id);
                bool frontier = !unlocked && _frontierIds.Contains(node.id);
                bool selected = node.id == _selectedId;

                Color prevColor = GUI.color;
                if (owned)
                    GUI.color = selected ? new Color(0.55f, 1f, 0.85f, 1f) : new Color(0.75f, 1f, 0.9f, 0.98f);
                else if (unlocked)
                    GUI.color = selected ? new Color(0.65f, 0.95f, 1f, 1f) : new Color(0.85f, 0.95f, 1f, 0.92f);
                else if (frontier)
                    GUI.color = new Color(0.6f, 0.72f, 0.82f, 0.65f);
                else
                    GUI.color = new Color(0.42f, 0.48f, 0.54f, 0.42f);

                string label;
                if (owned)
                    label = $"{SurvivalMutationIntervention.GeneDisplayName(node.id)}\n当前持有 · {ownedVal:F0}";
                else if (unlocked)
                    label = $"{SurvivalMutationIntervention.GeneDisplayName(node.id)}\n已解锁";
                else if (frontier)
                    label = "??? 未知下级\n待探索";
                else
                    label = "🔒 未解锁";

                var style = new GUIStyle(selected ? RuntimeMenuTheme.Selected : GUI.skin.button)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = Mathf.Max(8, Mathf.RoundToInt(13f * zoom)),
                    wordWrap = true
                };

                if (GUI.Button(rect, label, style))
                    _selectedId = node.id;

                GUI.color = prevColor;
            }

            GUI.EndGroup();
            GUI.EndGroup();
        }

        private void DrawReadOnlyInspector(Rect area)
        {
            GUI.Box(area, GUIContent.none);
            GUILayout.BeginArea(new Rect(area.x + 12f, area.y + 10f, area.width - 24f, area.height - 20f));
            _inspectorScroll = GUILayout.BeginScrollView(_inspectorScroll);

            if (string.IsNullOrEmpty(_selectedId))
            {
                GUILayout.Label("基因详情（只读）", RuntimeMenuTheme.Title);
                GUILayout.Space(8f);
                GUILayout.Label("点击左侧基因树中的任意节点查看详情。", RuntimeMenuTheme.Muted);
                GUILayout.Space(6f);
                GUILayout.Label("· 滚轮缩放画布\n· 左键或中键拖动画布\n· 按 G / ESC 关闭图鉴", RuntimeMenuTheme.Muted);
            }
            else
            {
                bool owned = _currentOwnedValues.TryGetValue(_selectedId, out float ownedVal);
                bool unlocked = owned || IsUnlocked(_selectedId);
                bool frontier = !unlocked && _frontierIds.Contains(_selectedId);

                if (unlocked)
                {
                    var def = GeneDatabase.Get(_selectedId);
                    GUILayout.Label(SurvivalMutationIntervention.GeneDisplayName(_selectedId), RuntimeMenuTheme.Title);
                    GUILayout.Label($"已解锁 · Tier {def?.Tier ?? 1}", RuntimeMenuTheme.Selected);
                    GUILayout.Space(6f);

                    if (owned)
                        GUILayout.Label($"当前操控实体持有（基因值 {ownedVal:F1} / 100）");
                    else if (PlayerUnlockedGeneArchive.TryGet(_selectedId, out var rec))
                        GUILayout.Label($"谱系历史解锁（来源：{rec.source}）", RuntimeMenuTheme.Muted);

                    if (def != null && def.AttributeCurves != null && def.AttributeCurves.Count > 0)
                    {
                        GUILayout.Space(10f);
                        GUILayout.Label("属性影响", RuntimeMenuTheme.Title);
                        for (int i = 0; i < def.AttributeCurves.Count; i++)
                        {
                            var c = def.AttributeCurves[i];
                            GUILayout.Label($"· {c.attributeId}：{c.minValue:F1} ~ {c.maxValue:F1}", RuntimeMenuTheme.Muted);
                        }
                    }

                    GUILayout.Space(10f);
                    GUILayout.Label("演化关联", RuntimeMenuTheme.Title);
                    DrawRelationsFor(_selectedId);
                }
                else
                {
                    GUILayout.Label(frontier ? "??? 未知下级基因" : "🔒 未解锁基因", RuntimeMenuTheme.Title);
                    GUILayout.Space(8f);
                    GUILayout.Label(frontier
                        ? "该基因为已解锁分支的直接下级，继续在演化中调整相关基因值或复制变异即可发现！"
                        : "该基因尚未被本局玩家谱系发现，请继续推进演化以逐步解锁。", RuntimeMenuTheme.Muted);

                    if (frontier)
                    {
                        GUILayout.Space(10f);
                        GUILayout.Label("已知上级线索：", RuntimeMenuTheme.Title);
                        if (_doc?.edges != null)
                        {
                            for (int i = 0; i < _doc.edges.Count; i++)
                            {
                                var e = _doc.edges[i];
                                if (e != null && e.to == _selectedId && IsUnlocked(e.from))
                                {
                                    string rel = e.kind == "error" ? "出错变异" : "进化";
                                    GUILayout.Label($"· 来自【{SurvivalMutationIntervention.GeneDisplayName(e.from)}】({rel})", RuntimeMenuTheme.Muted);
                                }
                            }
                        }
                    }
                }
            }

            GUILayout.EndScrollView();
            GUILayout.Space(6f);
            GUILayout.Label("🔒 生存模式图鉴仅支持查看，不可直接修改节点与数值", RuntimeMenuTheme.Muted);
            GUILayout.EndArea();
        }

        private void DrawRelationsFor(string geneId)
        {
            if (_doc?.edges == null) return;
            bool anyUp = false, anyDown = false;
            for (int i = 0; i < _doc.edges.Count; i++)
            {
                var e = _doc.edges[i];
                if (e == null || e.to != geneId) continue;
                anyUp = true;
                string fromLabel = IsUnlocked(e.from) ? SurvivalMutationIntervention.GeneDisplayName(e.from) : "???";
                string rel = e.kind == "error" ? "出错" : e.kind == "evolution" ? "进化" : e.kind == "suppress" ? "抑制" : "促进";
                GUILayout.Label($"上级：{fromLabel} → 本基因 ({rel})", RuntimeMenuTheme.Muted);
            }
            for (int i = 0; i < _doc.edges.Count; i++)
            {
                var e = _doc.edges[i];
                if (e == null || e.from != geneId) continue;
                anyDown = true;
                string toLabel = IsUnlocked(e.to) ? SurvivalMutationIntervention.GeneDisplayName(e.to) : "??? 未知下级";
                string rel = e.kind == "error" ? "出错" : e.kind == "evolution" ? "进化" : e.kind == "suppress" ? "抑制" : "促进";
                GUILayout.Label($"下级：本基因 → {toLabel} ({rel})", RuntimeMenuTheme.Muted);
            }
            if (!anyUp && !anyDown)
                GUILayout.Label("暂无演化连线。", RuntimeMenuTheme.Muted);
        }

        private bool ShouldShowNode(string geneId)
        {
            return _filter switch
            {
                FilterMode.UnlockedOnly => IsUnlocked(geneId),
                FilterMode.CurrentEntityOnly => _currentOwnedValues.ContainsKey(geneId),
                _ => true
            };
        }

        private void DrawLine(Vector2 a, Vector2 b, Color color, float width)
        {
            Vector2 delta = b - a;
            float len = delta.magnitude;
            if (len < 0.5f) return;
            float angle = Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg;
            Matrix4x4 prevMatrix = GUI.matrix;
            Color prevColor = GUI.color;
            GUI.color = color;
            GUIUtility.RotateAroundPivot(angle, a);
            GUI.DrawTexture(new Rect(a.x, a.y - width * 0.5f, len, width), _pixel);
            GUI.matrix = prevMatrix;
            GUI.color = prevColor;
        }
    }
}
