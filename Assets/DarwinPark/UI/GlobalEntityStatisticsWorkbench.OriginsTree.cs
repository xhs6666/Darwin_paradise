using System;
using System.Collections.Generic;
using System.Linq;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.UI
{
    // ★ 新增：「基因来源与初始实体」重设计实现：分实体/种群查看自上而下正交基因树，双击基因节点页内下钻突变株详情。
    public sealed partial class GlobalEntityStatisticsWorkbench
    {
        private static readonly Color ColAmber = new(0.96f, 0.65f, 0.14f);
        private static readonly Color ColAmberBg = new(0.17f, 0.14f, 0.08f, 0.96f);
        private static readonly Color ColTealBg = new(0.08f, 0.19f, 0.23f, 0.96f);
        private static readonly Color ColTealBorder = new(0.18f, 0.42f, 0.47f, 0.95f);

        private int _originViewMode; // 0 = 按实体查看, 1 = 按种群查看, 2 = 初始始祖谱系
        private bool _originOnlyMutated;
        private string _originSearch = "";
        private string _selectedEntityHexId = "";
        private string _selectedPopGroupId = "";
        private string _drillGeneId = "";
        private Vector2 _originListScroll, _originTreeScroll;

        private sealed class PopulationGroupSummary
        {
            public string GroupId;
            public string DisplayName;
            public Color Color;
            public int MemberCount;
            public readonly Dictionary<string, int> GeneCarriers = new(StringComparer.Ordinal);
            public readonly HashSet<string> MutatedGeneIds = new(StringComparer.Ordinal);
        }

        private void DrawOriginsAndFoundersTab()
        {
            EnsureOverviewStyles();

            // 若当前已双击下钻到某基因的突变株详情，直接渲染页内下钻视图
            if (!string.IsNullOrEmpty(_drillGeneId))
            {
                DrawGeneStrainDrilldown();
                return;
            }

            // 始祖完整谱系子视图（由突变株详情跳转进入）
            if (_originViewMode == 2)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("← 返回基因树", GUILayout.Width(116f), GUILayout.Height(28f)))
                    _originViewMode = 0;
                GUILayout.Space(10f);
                GUILayout.Label("初始实体始祖完整谱系", _titleNoWrap);
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                GUILayout.Space(6f);
                DrawFounderSubView();
                return;
            }

            bool isEntityMode = _originViewMode == 0;

            // 顶部子工具栏：实体/种群切换 + 仅看有突变 + 搜索
            GUILayout.BeginHorizontal(GUILayout.Height(28f));
            if (GUILayout.Button(isEntityMode ? "● 按实体查看" : "○ 按实体查看", isEntityMode ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Width(124f), GUILayout.Height(26f)))
                _originViewMode = 0;
            if (GUILayout.Button(!isEntityMode ? "● 按种群查看" : "○ 按种群查看", !isEntityMode ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Width(124f), GUILayout.Height(26f)))
                _originViewMode = 1;
            GUILayout.FlexibleSpace();
            _originOnlyMutated = GUILayout.Toggle(_originOnlyMutated, " 仅看有突变", GUILayout.Width(104f), GUILayout.Height(24f));
            GUILayout.Space(8f);
            GUILayout.Label("搜索：", _compactBarLbl, GUILayout.Width(42f), GUILayout.Height(24f));
            _originSearch = GUILayout.TextField(_originSearch ?? "", GUILayout.Width(170f), GUILayout.Height(24f));
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);

            if (isEntityMode) DrawEntityGeneTreeView();
            else DrawPopulationGeneTreeView();
        }

        private void DrawEntityGeneTreeView()
        {
            var entities = new List<GlobalStatisticsSnapshot.EntityRow>();
            for (int i = 0; i < _snapshot.Entities.Count; i++)
            {
                var e = _snapshot.Entities[i];
                if (_originOnlyMutated && e.MutatedGeneIds.Count == 0) continue;
                if (!string.IsNullOrWhiteSpace(_originSearch) &&
                    (e.DisplayName == null || e.DisplayName.IndexOf(_originSearch, StringComparison.OrdinalIgnoreCase) < 0))
                    continue;
                entities.Add(e);
            }
            entities.Sort((a, b) =>
            {
                int cmp = b.MutatedGeneIds.Count.CompareTo(a.MutatedGeneIds.Count);
                return cmp != 0 ? cmp : string.Compare(a.DisplayName, b.DisplayName, StringComparison.Ordinal);
            });

            if ((string.IsNullOrEmpty(_selectedEntityHexId) || !entities.Exists(e => e.EntityHexId == _selectedEntityHexId)) && entities.Count > 0)
                _selectedEntityHexId = entities[0].EntityHexId;

            var selected = entities.Find(e => e.EntityHexId == _selectedEntityHexId);

            GUILayout.BeginHorizontal();
            // 左侧实体列表（280px）
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(280f), GUILayout.Height(488f));
            GUILayout.Label($"实体列表（{entities.Count}）", RuntimeMenuTheme.Muted);
            _originListScroll = GUILayout.BeginScrollView(_originListScroll);
            for (int i = 0; i < entities.Count; i++)
            {
                var e = entities[i];
                bool sel = selected != null && e.EntityHexId == selected.EntityHexId;
                string age = e.Age == AgeState.Infant ? "幼年" : e.Age == AgeState.Adult ? "成年" : "老年";
                string mutTag = e.MutatedGeneIds.Count > 0 ? $"  [{e.MutatedGeneIds.Count} 突变]" : "  [0 突变]";
                if (GUILayout.Button($"{e.DisplayName}{mutTag}\n第{e.Generation}代 · {age} · {e.GeneIds.Count}基因",
                        sel ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Height(44f)))
                {
                    _selectedEntityHexId = e.EntityHexId;
                }
            }
            if (entities.Count == 0)
                GUILayout.Label("当前无符合条件的实体", RuntimeMenuTheme.Muted);
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            GUILayout.Space(10f);

            // 右侧实体基因树画布
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.ExpandWidth(true), GUILayout.Height(488f));
            if (selected == null)
            {
                GUILayout.Label("选择左侧实体以查看其基因树", RuntimeMenuTheme.Muted);
            }
            else
            {
                DrawGeneTreeHeader($"实体「{selected.DisplayName}」基因树");
                DrawTopDownGeneTreeCanvas(selected.GeneIds, selected.MutatedGeneIds, null, 1);
                GUILayout.Label("提示：双击任意基因节点，在当前页展开该基因的突变株详情（初始自带基因无突变株）。", RuntimeMenuTheme.Muted);
            }
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
        }

        private void DrawPopulationGeneTreeView()
        {
            var groupMap = new Dictionary<string, PopulationGroupSummary>(StringComparer.Ordinal);
            for (int i = 0; i < _snapshot.Entities.Count; i++)
            {
                var e = _snapshot.Entities[i];
                string gid = string.IsNullOrEmpty(e.GroupId) ? "__free__" : e.GroupId;
                if (!groupMap.TryGetValue(gid, out var g))
                {
                    var rec = gid == "__free__" ? null : PopulationArchive.Find(gid);
                    g = new PopulationGroupSummary
                    {
                        GroupId = gid,
                        DisplayName = gid == "__free__" ? "自由散居" : (rec != null && !string.IsNullOrWhiteSpace(rec.givenName) ? rec.givenName : $"种群 {gid.Substring(0, Math.Min(4, gid.Length))}"),
                        Color = gid == "__free__" ? new Color(0.45f, 0.56f, 0.62f) : ColonyAppearance.ColorFor(gid)
                    };
                    groupMap[gid] = g;
                }
                g.MemberCount++;
                foreach (var geneId in e.GeneIds)
                {
                    g.GeneCarriers.TryGetValue(geneId, out int c);
                    g.GeneCarriers[geneId] = c + 1;
                }
                foreach (var mutId in e.MutatedGeneIds)
                    g.MutatedGeneIds.Add(mutId);
            }

            var groups = new List<PopulationGroupSummary>();
            foreach (var g in groupMap.Values)
            {
                if (_originOnlyMutated && g.MutatedGeneIds.Count == 0) continue;
                if (!string.IsNullOrWhiteSpace(_originSearch) &&
                    g.DisplayName.IndexOf(_originSearch, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                groups.Add(g);
            }
            groups.Sort((a, b) =>
            {
                if (a.GroupId == "__free__" && b.GroupId != "__free__") return 1;
                if (b.GroupId == "__free__" && a.GroupId != "__free__") return -1;
                return b.MemberCount.CompareTo(a.MemberCount);
            });

            if ((string.IsNullOrEmpty(_selectedPopGroupId) || !groups.Exists(g => g.GroupId == _selectedPopGroupId)) && groups.Count > 0)
                _selectedPopGroupId = groups[0].GroupId;

            var selected = groups.Find(g => g.GroupId == _selectedPopGroupId);

            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(280f), GUILayout.Height(488f));
            GUILayout.Label($"种群列表（{groups.Count}）", RuntimeMenuTheme.Muted);
            _originListScroll = GUILayout.BeginScrollView(_originListScroll);
            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                bool sel = selected != null && g.GroupId == selected.GroupId;
                if (GUILayout.Button($"● {g.DisplayName}\n{g.MemberCount} 个体 · {g.MutatedGeneIds.Count} 突变基因",
                        sel ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Height(44f)))
                {
                    _selectedPopGroupId = g.GroupId;
                }
            }
            if (groups.Count == 0)
                GUILayout.Label("当前无符合条件的种群", RuntimeMenuTheme.Muted);
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            GUILayout.Space(10f);

            GUILayout.BeginVertical(GUI.skin.box, GUILayout.ExpandWidth(true), GUILayout.Height(488f));
            if (selected == null)
            {
                GUILayout.Label("选择左侧种群以查看该种群的基因树", RuntimeMenuTheme.Muted);
            }
            else
            {
                DrawGeneTreeHeader($"种群「{selected.DisplayName}」基因树（{selected.MemberCount} 个体）");
                var geneSet = new HashSet<string>(selected.GeneCarriers.Keys, StringComparer.Ordinal);
                DrawTopDownGeneTreeCanvas(geneSet, selected.MutatedGeneIds, selected.GeneCarriers, selected.MemberCount);
                GUILayout.Label("节点数值为种群携带率 · 双击任意基因节点展开该基因的突变株详情。", RuntimeMenuTheme.Muted);
            }
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
        }

        private static void DrawGeneTreeHeader(string title)
        {
            GUILayout.BeginHorizontal(GUILayout.Height(26f));
            GUILayout.Label(title, _titleNoWrap, GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();
            var d1 = GUILayoutUtility.GetRect(10f, 18f, GUILayout.Width(10f));
            DrawLineRect(new Rect(d1.x, d1.y + 5f, 8f, 8f), ColInfant);
            GUILayout.Label("初始基因", _compactBarLbl, GUILayout.ExpandWidth(false));
            GUILayout.Space(10f);
            var d2 = GUILayoutUtility.GetRect(10f, 18f, GUILayout.Width(10f));
            DrawLineRect(new Rect(d2.x, d2.y + 5f, 8f, 8f), ColAmber);
            GUILayout.Label("后续突变", _compactBarLbl, GUILayout.ExpandWidth(false));
            GUILayout.EndHorizontal();
        }

        private void DrawTopDownGeneTreeCanvas(HashSet<string> geneIds, HashSet<string> mutatedIds, Dictionary<string, int> carrierCounts, int memberTotal)
        {
            var viewRect = GUILayoutUtility.GetRect(100f, 416f, GUILayout.ExpandWidth(true), GUILayout.Height(416f));
            DrawLineRect(viewRect, new Color(0.05f, 0.10f, 0.14f, 0.95f));

            if (geneIds == null || geneIds.Count == 0)
            {
                GUI.Label(new Rect(viewRect.x + 16f, viewRect.y + 16f, viewRect.width - 32f, 24f), "暂无基因数据", RuntimeMenuTheme.Muted);
                return;
            }

            // 按基因 Tier 分层排布（T0 → T1 → T2 → T3）
            var byTier = new SortedDictionary<int, List<GeneDefinition>>();
            foreach (var id in geneIds)
            {
                var def = GeneDatabase.Get(id);
                if (def == null) continue;
                if (!byTier.TryGetValue(def.Tier, out var list))
                {
                    list = new List<GeneDefinition>();
                    byTier[def.Tier] = list;
                }
                list.Add(def);
            }
            foreach (var list in byTier.Values)
                list.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.Ordinal));

            const float nodeW = 134f, nodeH = 58f, gapX = 16f, gapY = 46f, padX = 24f, padY = 22f;
            int maxCols = 1;
            foreach (var list in byTier.Values)
                if (list.Count > maxCols) maxCols = list.Count;

            float contentW = Mathf.Max(viewRect.width - 18f, padX * 2f + maxCols * nodeW + (maxCols - 1) * gapX);
            float contentH = Mathf.Max(viewRect.height - 18f, padY * 2f + byTier.Count * nodeH + Mathf.Max(0, byTier.Count - 1) * gapY);

            var rects = new Dictionary<string, Rect>(StringComparer.Ordinal);
            int rowIdx = 0;
            foreach (var kv in byTier)
            {
                var row = kv.Value;
                float rowW = row.Count * nodeW + (row.Count - 1) * gapX;
                float startX = (contentW - rowW) * 0.5f;
                float y = padY + rowIdx * (nodeH + gapY);
                for (int i = 0; i < row.Count; i++)
                    rects[row[i].Id] = new Rect(startX + i * (nodeW + gapX), y, nodeW, nodeH);
                rowIdx++;
            }

            // 预统计各基因突变株数
            var strainCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < _snapshot.Strains.Count; i++)
            {
                var st = _snapshot.Strains[i];
                strainCounts.TryGetValue(st.DefinitionId, out int sc);
                strainCounts[st.DefinitionId] = sc + 1;
            }

            _originTreeScroll = GUI.BeginScrollView(viewRect, _originTreeScroll, new Rect(0f, 0f, contentW, contentH));

            // 1) 绘制正交阶梯连线（父底中 → 中间水平线 → 子顶中）
            var edges = GeneTreeStorage.Active?.edges;
            var drawnEdges = new HashSet<string>(StringComparer.Ordinal);
            if (edges != null)
            {
                for (int i = 0; i < edges.Count; i++)
                {
                    var e = edges[i];
                    if (e.kind != "evolution" && e.kind != "error") continue;
                    if (!rects.TryGetValue(e.from, out var pr) || !rects.TryGetValue(e.to, out var cr)) continue;
                    if (cr.y <= pr.y) continue;
                    if (!drawnEdges.Add(e.from + "->" + e.to)) continue;
                    Color lineCol = mutatedIds != null && mutatedIds.Contains(e.to) ? new Color(0.96f, 0.65f, 0.14f, 0.85f) : new Color(0.28f, 0.66f, 0.74f, 0.8f);
                    DrawOrthogonalConnector(pr, cr, lineCol);
                }
            }
            // 兜底：若基因声明了 ParentGeneId 但树边未绘制，补绘连线
            foreach (var kv in rects)
            {
                var def = GeneDatabase.Get(kv.Key);
                if (def == null || string.IsNullOrEmpty(def.ParentGeneId)) continue;
                if (!rects.TryGetValue(def.ParentGeneId, out var pr)) continue;
                if (kv.Value.y <= pr.y || !drawnEdges.Add(def.ParentGeneId + "->" + kv.Key)) continue;
                Color lineCol = mutatedIds != null && mutatedIds.Contains(kv.Key) ? new Color(0.96f, 0.65f, 0.14f, 0.85f) : new Color(0.28f, 0.66f, 0.74f, 0.8f);
                DrawOrthogonalConnector(pr, kv.Value, lineCol);
            }

            // 2) 绘制基因节点卡片并监听双击下钻
            var nodeTitleStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = false, clipping = TextClipping.Clip };
            var nodeSubStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, alignment = TextAnchor.MiddleCenter, wordWrap = false, clipping = TextClipping.Clip };

            foreach (var kv in rects)
            {
                string gid = kv.Key;
                Rect r = kv.Value;
                var def = GeneDatabase.Get(gid);
                bool isMut = mutatedIds != null && mutatedIds.Contains(gid);
                strainCounts.TryGetValue(gid, out int sc);

                DrawFramedRect(r, isMut ? ColAmberBg : ColTealBg, isMut ? ColAmber : ColTealBorder);
                nodeTitleStyle.normal.textColor = isMut ? new Color(1f, 0.90f, 0.68f) : new Color(0.88f, 0.96f, 0.98f);
                GUI.Label(new Rect(r.x + 6f, r.y + 6f, r.width - 12f, 20f), def != null ? def.DisplayName : gid, nodeTitleStyle);

                if (carrierCounts != null && memberTotal > 0)
                {
                    carrierCounts.TryGetValue(gid, out int c);
                    float pct = Mathf.Clamp01(c / (float)memberTotal);
                    nodeSubStyle.normal.textColor = isMut ? ColAmber : ColInfant;
                    string sub = isMut ? $"{pct * 100f:F0}% · 突变株×{Mathf.Max(1, sc)}" : $"{pct * 100f:F0}%";
                    GUI.Label(new Rect(r.x + 6f, r.y + 26f, r.width - 12f, 18f), sub, nodeSubStyle);
                    var bar = new Rect(r.x + 10f, r.yMax - 9f, r.width - 20f, 4f);
                    DrawLineRect(bar, ColTrack);
                    DrawLineRect(new Rect(bar.x, bar.y, bar.width * pct, bar.height), isMut ? ColAmber : ColInfant);
                }
                else
                {
                    nodeSubStyle.normal.textColor = isMut ? ColAmber : new Color(0.55f, 0.72f, 0.78f);
                    string sub = isMut ? $"后续突变 · {Mathf.Max(1, sc)}株" : "初始基因";
                    GUI.Label(new Rect(r.x + 6f, r.y + 28f, r.width - 12f, 20f), sub, nodeSubStyle);
                }

                // 双击任意基因节点，页内下钻查看该基因突变株详情
                if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && Event.current.clickCount == 2 && r.Contains(Event.current.mousePosition))
                {
                    Event.current.Use();
                    _drillGeneId = gid;
                    _selectedOriginId = "";
                    _strainPage = 0;
                    GUI.EndScrollView();
                    return;
                }
            }

            GUI.EndScrollView();
        }

        private static void DrawOrthogonalConnector(Rect parent, Rect child, Color color)
        {
            float px = parent.x + parent.width * 0.5f;
            float py = parent.yMax;
            float cx = child.x + child.width * 0.5f;
            float cy = child.y;
            float midY = (py + cy) * 0.5f;
            DrawLineRect(new Rect(px - 1f, py, 2f, midY - py), color);
            float minX = Mathf.Min(px, cx);
            float maxX = Mathf.Max(px, cx);
            DrawLineRect(new Rect(minX - 1f, midY - 1f, maxX - minX + 2f, 2f), color);
            DrawLineRect(new Rect(cx - 1f, midY, 2f, cy - midY), color);
        }

        private void DrawGeneStrainDrilldown()
        {
            var geneDef = GeneDatabase.Get(_drillGeneId);
            string geneName = geneDef != null ? geneDef.DisplayName : _drillGeneId;

            var list = new List<GlobalStatisticsSnapshot.OriginStrainRow>();
            for (int i = 0; i < _snapshot.Strains.Count; i++)
            {
                var s = _snapshot.Strains[i];
                if (!string.Equals(s.DefinitionId, _drillGeneId, StringComparison.Ordinal)) continue;
                if (_originOnlyLiving && s.LivingCarriers <= 0) continue;
                list.Add(s);
            }

            // 顶部面包屑栏
            GUILayout.BeginHorizontal(GUILayout.Height(28f));
            if (GUILayout.Button("← 返回基因树", GUILayout.Width(116f), GUILayout.Height(26f)))
            {
                _drillGeneId = "";
                return;
            }
            GUILayout.Space(10f);
            GUILayout.Label($"「{geneName}」突变株详情（共 {list.Count} 株）", _titleNoWrap, GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();
            _originOnlyLiving = GUILayout.Toggle(_originOnlyLiving, " 仅看现存携带", GUILayout.Width(120f), GUILayout.Height(24f));
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);

            if (list.Count == 0)
            {
                GUILayout.BeginVertical(GUI.skin.box, GUILayout.Height(488f));
                GUILayout.Label($"「{geneName}」为初始自带基因或暂无后续突变株记录。", RuntimeMenuTheme.Muted);
                GUILayout.EndVertical();
                return;
            }

            const int perPage = 10;
            int totalPages = Mathf.Max(1, Mathf.CeilToInt(list.Count / (float)perPage));
            _strainPage = Mathf.Clamp(_strainPage, 0, totalPages - 1);
            if (string.IsNullOrEmpty(_selectedOriginId) || !list.Exists(s => s.OriginGeneId == _selectedOriginId))
                _selectedOriginId = list[0].OriginGeneId;

            var detail = list.Find(s => s.OriginGeneId == _selectedOriginId) ?? list[0];

            GUILayout.BeginHorizontal();
            // 左侧突变株卡片列表（360px）
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(360f), GUILayout.Height(488f));
            int start = _strainPage * perPage;
            int end = Mathf.Min(list.Count, start + perPage);
            for (int i = start; i < end; i++)
            {
                var s = list[i];
                bool sel = s.OriginGeneId == detail.OriginGeneId;
                string badge = s.OriginEntityAlive ? "起源存活" : "起源已故";
                if (GUILayout.Button($"{s.ReadableLabel}  [{badge}]\n源自始祖「{s.FounderName}」 · 现存携带 {s.LivingCarriers}",
                        sel ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Height(40f)))
                {
                    _selectedOriginId = s.OriginGeneId;
                }
            }
            GUILayout.FlexibleSpace();
            DrawPager(ref _strainPage, totalPages);
            GUILayout.EndVertical();

            GUILayout.Space(10f);

            // 右侧详情（横向三步演化关系链 + 始祖归属与跨谱系流动）
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.ExpandWidth(true), GUILayout.Height(488f));
            _originDetailScroll = GUILayout.BeginScrollView(_originDetailScroll);

            GUILayout.BeginHorizontal();
            GUILayout.Label(detail.ReadableLabel, _titleNoWrap, GUILayout.ExpandWidth(false));
            GUILayout.Space(12f);
            GUILayout.Label($"变异类型：{(string.IsNullOrEmpty(detail.MutationKind) ? "自然变异" : detail.MutationKind)}  |  {(detail.OriginEntityAlive ? "起源存活" : "起源已故")}", RuntimeMenuTheme.Muted);
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label("演化关系链", RuntimeMenuTheme.Title);
            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            DrawTimelineStep("初始始祖", detail.FounderName, $"{detail.FounderTemplate} · 第 0 代", ColAdult);
            GUILayout.Label("➜", new GUIStyle(RuntimeMenuTheme.Muted) { alignment = TextAnchor.MiddleCenter, fontSize = 16 }, GUILayout.Width(24f), GUILayout.Height(72f));
            DrawTimelineStep("最早变异", detail.OriginEntityName, $"第 {detail.Generation} 代首次产生", ColAmber);
            GUILayout.Label("➜", new GUIStyle(RuntimeMenuTheme.Muted) { alignment = TextAnchor.MiddleCenter, fontSize = 16 }, GUILayout.Width(24f), GUILayout.Height(72f));
            DrawTimelineStep("现存携带", $"{detail.LivingCarriers} 个体", $"覆盖 {detail.GroupIds.Count} 个种群", ColInfant);
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.Space(10f);
            int cTotal = Mathf.Max(1, detail.LivingCarriers);
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label("初始始祖归属与跨谱系流动", RuntimeMenuTheme.Title);
            GUILayout.Space(4f);
            DrawBarRow($"直系始祖「{detail.FounderName}」", detail.DirectFounderCarriers, cTotal, ColInfant);
            DrawBarRow("跨始祖杂交流入", detail.CrossFounderCarriers, cTotal, ColAmber);

            if (detail.FounderBreakdown.Count > 0)
            {
                GUILayout.Space(6f);
                GUILayout.Label("各初始始祖谱系分布", RuntimeMenuTheme.Muted);
                foreach (var kv in detail.FounderBreakdown.OrderByDescending(x => x.Value).Take(6))
                    DrawBarRow(kv.Key, kv.Value, cTotal, ColAdult);
            }
            GUILayout.EndVertical();

            GUILayout.Space(12f);
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button($"查看始祖「{detail.FounderName}」完整谱系 →", RuntimeMenuTheme.Primary, GUILayout.Width(240f), GUILayout.Height(32f)))
            {
                _drillGeneId = "";
                _originViewMode = 2;
                _selectedFounderId = detail.FounderHexId;
            }
            GUILayout.EndHorizontal();

            GUILayout.EndScrollView();
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
        }

        private static void DrawTimelineStep(string stepTag, string mainText, string subText, Color accent)
        {
            var r = GUILayoutUtility.GetRect(120f, 74f, GUILayout.ExpandWidth(true), GUILayout.Height(74f));
            DrawFramedRect(r, new Color(accent.r * 0.14f, accent.g * 0.14f, accent.b * 0.14f, 0.9f), new Color(accent.r, accent.g, accent.b, 0.55f));
            var tagStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, fontStyle = FontStyle.Bold, wordWrap = false };
            tagStyle.normal.textColor = accent;
            var mainStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, wordWrap = false, clipping = TextClipping.Clip };
            mainStyle.normal.textColor = Color.white;
            GUI.Label(new Rect(r.x + 10f, r.y + 8f, r.width - 20f, 16f), stepTag, tagStyle);
            GUI.Label(new Rect(r.x + 10f, r.y + 26f, r.width - 20f, 22f), mainText, mainStyle);
            GUI.Label(new Rect(r.x + 10f, r.y + 48f, r.width - 20f, 18f), subText, RuntimeMenuTheme.Muted);
        }
    }
}
