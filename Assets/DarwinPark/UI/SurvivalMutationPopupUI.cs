using System;
using System.Collections.Generic;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Simulation;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：生存模式玩家干预弹窗（覆盖「主控三代以内基因变异干预」与「新生个体基因类型配置」两种模态）。
    /// 弹出期间自动暂停 SimulationClock 并接管输入门控，处理完成后自动恢复原时间流速；
    /// 弹窗期间支持按 G 键临时打开只读基因树图鉴辅助决策。
    /// </summary>
    public sealed class SurvivalMutationPopupUI : MonoBehaviour
    {
        public static SurvivalMutationPopupUI Instance { get; private set; }
        public bool Visible { get; private set; }
        public ReadOnlyGeneTreeUI TreeOverlay { get; set; }

        private void Awake() => Instance = this;
        private void OnDestroy() { if (Instance == this) Instance = null; }

        private bool _pausedClockByUs;
        private bool _blockedInputByUs;
        private SurvivalInterventionRequest _boundRequest;

        // 变异干预状态
        private string _selectedInstanceId;
        private float _draftValue;
        private int _selectedCandidateIndex;

        // 新生儿基因配置状态（仅允许添加已解锁基因类型，禁止修改任何基因值）
        private readonly List<string> _stagedNewbornGenes = new();

        private Vector2 _leftScroll;
        private Vector2 _rightScroll;

        private void OnEnable()
        {
            SurvivalMutationIntervention.EnsureInitialized();
        }

        private void OnDisable()
        {
            ReleaseModalLocks();
        }

        private void Update()
        {
            if (!WorldAuthority.IsSurvival || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading)
            {
                if (Visible) ReleaseModalLocks();
                Visible = false;
                _boundRequest = null;
                return;
            }

            var req = SurvivalMutationIntervention.EnsureValidCurrent();
            if (req == null)
            {
                if (Visible) ReleaseModalLocks();
                Visible = false;
                _boundRequest = null;
                return;
            }

            // 若当前已有其他全屏主菜单阻挡输入，则延后显示弹窗
            if (!Visible && GameInputGate.Blocked && (TreeOverlay == null || !TreeOverlay.Visible))
                return;

            if (!Visible)
            {
                Visible = true;
                AcquireModalLocks();
            }

            if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
            if (!Cursor.visible) Cursor.visible = true;

            if (_boundRequest != req)
                BindRequest(req);
        }

        private void BindRequest(SurvivalInterventionRequest req)
        {
            _boundRequest = req;
            _leftScroll = Vector2.zero;
            _rightScroll = Vector2.zero;
            _selectedInstanceId = null;
            _selectedCandidateIndex = 0;
            _stagedNewbornGenes.Clear();

            var genes = req.Entity?.Genes?.Genome?.Genes;
            if (req.Kind == SurvivalInterventionKind.Mutation && genes != null && genes.Count > 0)
            {
                if (req.MutationKind == PlayerMutationOptionKind.Deletion)
                {
                    var deletable = genes.FirstOrDefault(g => g != null && !SurvivalMutationIntervention.IsLastBaseCopy(req.Entity.Genes.Genome, g));
                    if (deletable != null) _selectedInstanceId = deletable.InstanceId;
                }
                else
                {
                    var first = genes.FirstOrDefault(g => g != null);
                    if (first != null)
                    {
                        _selectedInstanceId = first.InstanceId;
                        _draftValue = first.Value;
                    }
                }
            }
        }

        private void AcquireModalLocks()
        {
            if (!_blockedInputByUs)
            {
                GameInputGate.Blocked = true;
                _blockedInputByUs = true;
            }
            // ★ 新增：弹出变异/新生儿干预弹窗时自动挂起附身视角锁鼠标并唤出指针。
            EntityPossessionInput.Instance?.Suspend();
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            if (!_pausedClockByUs && ServiceLocator.TryGet<SimulationClock>(out var clock) && clock.IsRunning)
            {
                clock.Pause();
                _pausedClockByUs = true;
            }
        }

        private void ReleaseModalLocks()
        {
            MutationPreviewTurntable.Hide();
            if (_blockedInputByUs)
            {
                if (TreeOverlay == null || !TreeOverlay.Visible)
                    GameInputGate.Blocked = false;
                _blockedInputByUs = false;
            }
            if (_pausedClockByUs && ServiceLocator.TryGet<SimulationClock>(out var clock))
            {
                if (TreeOverlay == null || !TreeOverlay.Visible)
                    clock.Play();
                _pausedClockByUs = false;
            }
        }

        private void OnGUI()
        {
            if (!Visible || _boundRequest == null) return;
            // 若只读基因树图鉴正覆盖在最上层，则先由图鉴接管画面
            if (TreeOverlay != null && TreeOverlay.Visible) return;

            GUI.depth = -260;
            RuntimeMenuTheme.Apply();

            // 半透明暗色遮罩
            GUI.color = new Color(0.03f, 0.06f, 0.09f, 0.68f);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = Color.white;

            float w = Mathf.Min(920f, Screen.width - 48f);
            float h = Mathf.Min(610f, Screen.height - 48f);
            var panel = new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h);
            GUI.Box(panel, GUIContent.none);

            GUILayout.BeginArea(new Rect(panel.x + 18f, panel.y + 14f, panel.width - 36f, panel.height - 28f));
            if (_boundRequest.Kind == SurvivalInterventionKind.Mutation)
                DrawMutationModal(_boundRequest, panel.width - 36f, panel.height - 28f);
            else
                DrawNewbornModal(_boundRequest, panel.width - 36f, panel.height - 28f);
            GUILayout.EndArea();
        }

        private void DrawMutationModal(SurvivalInterventionRequest req, float innerW, float innerH)
        {
            var genome = req.Entity?.Genes?.Genome;
            if (genome == null)
            {
                SurvivalMutationIntervention.SkipCurrent(false);
                return;
            }

            // 顶部标题栏
            GUILayout.BeginHorizontal();
            GUILayout.Label("生存模式 · 基因变异干预", RuntimeMenuTheme.Title);
            GUILayout.Space(10f);
            GUILayout.Label("⏸ 时间已自动暂停", RuntimeMenuTheme.Muted);
            GUILayout.FlexibleSpace();
            GUILayout.Label($"{req.Entity.DisplayName}（{SurvivalMutationIntervention.RelationLabel(req.GenerationDistance)}）", RuntimeMenuTheme.Muted);
            if (SurvivalMutationIntervention.PendingCount > 1)
            {
                GUILayout.Space(8f);
                GUILayout.Label($"待处理队列：1 / {SurvivalMutationIntervention.PendingCount}", RuntimeMenuTheme.Selected);
            }
            GUILayout.EndHorizontal();

            // 本次随机触发的变异类型徽章行
            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            DrawTypePill("基因值变异 (3/4)", req.MutationKind == PlayerMutationOptionKind.ValueShift);
            DrawTypePill("基因复制 (1/12)", req.MutationKind == PlayerMutationOptionKind.Duplicate);
            DrawTypePill("基因缺失 (1/12)", req.MutationKind == PlayerMutationOptionKind.Deletion);
            DrawTypePill("出错/条件进化 (1/12)", req.MutationKind == PlayerMutationOptionKind.ConditionalOrError);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            // ★ 阶段 C（C2 变异 3D 旋转展台）：在右上角嵌入 84×84 实时低模旋转预览（弹窗关闭自动停用，零游戏内开销）
            var previewTex = MutationPreviewTurntable.RenderPreview(req.Entity);
            if (previewTex != null)
            {
                var prevRect = new Rect(innerW - 88f, 28f, 84f, 84f);
                GUI.DrawTexture(prevRect, previewTex, ScaleMode.ScaleToFit, false);
            }

            if (req.FallbackFromEmpty && !string.IsNullOrEmpty(req.FallbackReason))
            {
                GUILayout.Space(4f);
                GUILayout.Label("⚠ " + req.FallbackReason, RuntimeMenuTheme.Muted);
            }

            GUILayout.Space(10f);
            float bodyH = Mathf.Max(220f, innerH - 132f);
            GUILayout.BeginHorizontal(GUILayout.Height(bodyH));

            if (req.MutationKind == PlayerMutationOptionKind.ConditionalOrError)
                DrawConditionalBody(req, innerW, bodyH);
            else
                DrawStandardGeneBody(req, genome, innerW, bodyH);

            GUILayout.EndHorizontal();

            // 底部按钮栏
            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal();
            if (TreeOverlay != null && GUILayout.Button("[G] 查看已解锁基因树图鉴", GUILayout.Width(195f), GUILayout.Height(30f)))
                TreeOverlay.Open();
            GUILayout.FlexibleSpace();
            if (SurvivalMutationIntervention.PendingCount > 1 && GUILayout.Button("全部随机结算", GUILayout.Width(118f), GUILayout.Height(30f)))
                SurvivalMutationIntervention.SkipAll(resolveMutationRandomly: true);
            if (GUILayout.Button("放弃干预（随机结算）", GUILayout.Width(160f), GUILayout.Height(30f)))
                SurvivalMutationIntervention.SkipCurrent(resolveMutationRandomly: true);

            bool canConfirm = CanConfirmMutation(req, genome);
            GUI.enabled = canConfirm;
            if (GUILayout.Button("确认应用变异", RuntimeMenuTheme.Primary, GUILayout.Width(140f), GUILayout.Height(30f)))
                ConfirmMutation(req);
            GUI.enabled = true;
            GUILayout.EndHorizontal();
        }

        private void DrawStandardGeneBody(SurvivalInterventionRequest req, Genome genome, float innerW, float bodyH)
        {
            float leftW = Mathf.Clamp(innerW * 0.38f, 240f, 340f);

            // 左栏：实体基因列表
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(leftW), GUILayout.Height(bodyH));
            string listTitle = req.MutationKind switch
            {
                PlayerMutationOptionKind.ValueShift => "选择要调整数值的基因",
                PlayerMutationOptionKind.Duplicate => "选择要复制的基因",
                PlayerMutationOptionKind.Deletion => "选择要缺失（移除）的基因",
                _ => "当前持有基因"
            };
            GUILayout.Label(listTitle, RuntimeMenuTheme.Title);
            _leftScroll = GUILayout.BeginScrollView(_leftScroll);
            var genes = genome.Genes;
            for (int i = 0; i < genes.Count; i++)
            {
                var g = genes[i];
                if (g == null) continue;
                bool selected = g.InstanceId == _selectedInstanceId;
                bool protectedForDelete = req.MutationKind == PlayerMutationOptionKind.Deletion && SurvivalMutationIntervention.IsLastBaseCopy(genome, g);
                string name = SurvivalMutationIntervention.GeneDisplayName(g.DefinitionId);
                string suffix = protectedForDelete ? " [🔒基础保护]" : $" ({g.Value:F0})";

                GUI.enabled = !protectedForDelete;
                var style = selected ? RuntimeMenuTheme.Selected : GUI.skin.button;
                if (GUILayout.Button($"{name}{suffix}", style, GUILayout.Height(32f)))
                {
                    _selectedInstanceId = g.InstanceId;
                    _draftValue = g.Value;
                }
                GUI.enabled = true;
            }
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            GUILayout.Space(12f);

            // 右栏：操作与预览区
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.ExpandWidth(true), GUILayout.Height(bodyH));
            var selectedGene = genome.Genes.Find(g => g != null && g.InstanceId == _selectedInstanceId);
            if (selectedGene == null)
            {
                GUILayout.Label("请在左侧选择一个基因。", RuntimeMenuTheme.Muted);
            }
            else
            {
                var def = GeneDatabase.Get(selectedGene.DefinitionId);
                string name = SurvivalMutationIntervention.GeneDisplayName(selectedGene.DefinitionId);
                GUILayout.Label($"{name}  (Tier {selectedGene.Tier})", RuntimeMenuTheme.Title);
                GUILayout.Space(6f);

                if (req.MutationKind == PlayerMutationOptionKind.ValueShift)
                {
                    float minV = Mathf.Max(0f, selectedGene.Value - SurvivalMutationIntervention.ValueShiftLimit);
                    float maxV = Mathf.Min(100f, selectedGene.Value + SurvivalMutationIntervention.ValueShiftLimit);
                    _draftValue = Mathf.Clamp(_draftValue, minV, maxV);
                    float delta = _draftValue - selectedGene.Value;
                    string sign = delta >= 0f ? "+" : "";

                    GUILayout.Label($"当前基因值：{selectedGene.Value:F1}  →  调整后：{_draftValue:F1} ({sign}{delta:F1})");
                    GUILayout.Label($"可调范围：±20（{minV:F0} ~ {maxV:F0}）", RuntimeMenuTheme.Muted);
                    GUILayout.Space(6f);

                    _draftValue = GUILayout.HorizontalSlider(_draftValue, minV, maxV);
                    GUILayout.Space(8f);

                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("-20")) _draftValue = Mathf.Clamp(selectedGene.Value - 20f, minV, maxV);
                    if (GUILayout.Button("-10")) _draftValue = Mathf.Clamp(_draftValue - 10f, minV, maxV);
                    if (GUILayout.Button("-5")) _draftValue = Mathf.Clamp(_draftValue - 5f, minV, maxV);
                    if (GUILayout.Button("重置")) _draftValue = selectedGene.Value;
                    if (GUILayout.Button("+5")) _draftValue = Mathf.Clamp(_draftValue + 5f, minV, maxV);
                    if (GUILayout.Button("+10")) _draftValue = Mathf.Clamp(_draftValue + 10f, minV, maxV);
                    if (GUILayout.Button("+20")) _draftValue = Mathf.Clamp(selectedGene.Value + 20f, minV, maxV);
                    GUILayout.EndHorizontal();

                    GUILayout.Space(12f);
                    DrawEvolutionHintForGene(selectedGene.DefinitionId, _draftValue, genome);
                }
                else if (req.MutationKind == PlayerMutationOptionKind.Duplicate)
                {
                    GUILayout.Label($"当前基因值：{selectedGene.Value:F1}", RuntimeMenuTheme.Muted);
                    GUILayout.Space(8f);
                    string nextEvo = GeneTreeStorage.DuplicateSuccessor(selectedGene.DefinitionId, selectedGene.Value, genome);
                    if (!string.IsNullOrEmpty(nextEvo))
                    {
                        GUILayout.Label($"★ 复制将触发下级进化 → 【{SurvivalMutationIntervention.GeneDisplayName(nextEvo)}】", RuntimeMenuTheme.Selected);
                        GUILayout.Label("新副本将直接分化为该下级基因，并自动记入已解锁图鉴。", RuntimeMenuTheme.Muted);
                    }
                    else
                    {
                        GUILayout.Label("★ 复制结果：新增同类型基因副本（获得 CopyStrength 叠加增益）", RuntimeMenuTheme.Title);
                        GUILayout.Label("该基因当前未触发下级分化条件，将保留同源双份以增强表达与后续演化冗余。", RuntimeMenuTheme.Muted);
                    }
                }
                else if (req.MutationKind == PlayerMutationOptionKind.Deletion)
                {
                    GUILayout.Label($"当前基因值：{selectedGene.Value:F1}", RuntimeMenuTheme.Muted);
                    GUILayout.Space(8f);
                    GUILayout.Label("⚠ 确认后将从该个体基因组中永久移除此基因实例。", RuntimeMenuTheme.Title);
                    GUILayout.Label("可用于精简不必要的耗能性状或剔除不利变异分支。", RuntimeMenuTheme.Muted);
                }

                if (def != null && def.AttributeCurves != null && def.AttributeCurves.Count > 0)
                {
                    GUILayout.Space(10f);
                    GUILayout.Label("关联属性：", RuntimeMenuTheme.Title);
                    for (int i = 0; i < Mathf.Min(4, def.AttributeCurves.Count); i++)
                    {
                        var c = def.AttributeCurves[i];
                        GUILayout.Label($"· {c.attributeId}（区间 {c.minValue:F1} ~ {c.maxValue:F1}）", RuntimeMenuTheme.Muted);
                    }
                }
            }
            GUILayout.EndVertical();
        }

        private void DrawConditionalBody(SurvivalInterventionRequest req, float innerW, float bodyH)
        {
            float leftW = Mathf.Clamp(innerW * 0.48f, 280f, 420f);
            var list = req.ConditionalCandidates;

            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(leftW), GUILayout.Height(bodyH));
            GUILayout.Label("选择要变异成的目标基因分支", RuntimeMenuTheme.Title);
            _leftScroll = GUILayout.BeginScrollView(_leftScroll);
            for (int i = 0; i < list.Count; i++)
            {
                var c = list[i];
                string kindTag = c.RelationKind == "error" ? "[出错替换]" : "[条件进化]";
                string label = $"{kindTag} {SurvivalMutationIntervention.GeneDisplayName(c.SourceGeneId)} → {SurvivalMutationIntervention.GeneDisplayName(c.TargetGeneId)}";
                var style = i == _selectedCandidateIndex ? RuntimeMenuTheme.Selected : GUI.skin.button;
                if (GUILayout.Button(label, style, GUILayout.Height(34f)))
                    _selectedCandidateIndex = i;
            }
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            GUILayout.Space(12f);

            GUILayout.BeginVertical(GUI.skin.box, GUILayout.ExpandWidth(true), GUILayout.Height(bodyH));
            if (_selectedCandidateIndex >= 0 && _selectedCandidateIndex < list.Count)
            {
                var c = list[_selectedCandidateIndex];
                var targetDef = GeneDatabase.Get(c.TargetGeneId);
                GUILayout.Label($"{SurvivalMutationIntervention.GeneDisplayName(c.TargetGeneId)}  (Tier {targetDef?.Tier ?? 1})", RuntimeMenuTheme.Title);
                GUILayout.Space(6f);
                GUILayout.Label($"演化路径：{SurvivalMutationIntervention.GeneDisplayName(c.SourceGeneId)} → {SurvivalMutationIntervention.GeneDisplayName(c.TargetGeneId)}");
                GUILayout.Label(c.RelationKind == "error"
                    ? "变异方式：侧向出错变异（将源基因替换为目标基因）"
                    : "变异方式：达成条件进化（沿演化树获得目标下级基因）", RuntimeMenuTheme.Muted);

                if (targetDef != null && targetDef.AttributeCurves != null && targetDef.AttributeCurves.Count > 0)
                {
                    GUILayout.Space(10f);
                    GUILayout.Label("目标基因关联属性：", RuntimeMenuTheme.Title);
                    for (int i = 0; i < Mathf.Min(5, targetDef.AttributeCurves.Count); i++)
                    {
                        var curve = targetDef.AttributeCurves[i];
                        GUILayout.Label($"· {curve.attributeId}（{curve.minValue:F1} ~ {curve.maxValue:F1}）", RuntimeMenuTheme.Muted);
                    }
                }
            }
            GUILayout.EndVertical();
        }

        private void DrawNewbornModal(SurvivalInterventionRequest req, float innerW, float innerH)
        {
            var genome = req.Entity?.Genes?.Genome;
            if (genome == null)
            {
                SurvivalMutationIntervention.SkipCurrent(false);
                return;
            }

            // 标题栏
            GUILayout.BeginHorizontal();
            GUILayout.Label("生存模式 · 新生个体基因配置", RuntimeMenuTheme.Title);
            GUILayout.Space(10f);
            GUILayout.Label("⏸ 时间已自动暂停", RuntimeMenuTheme.Muted);
            GUILayout.FlexibleSpace();
            GUILayout.Label($"{req.Entity.DisplayName}（{SurvivalMutationIntervention.RelationLabel(req.GenerationDistance)}）", RuntimeMenuTheme.Muted);
            if (SurvivalMutationIntervention.PendingCount > 1)
            {
                GUILayout.Space(8f);
                GUILayout.Label($"待处理队列：1 / {SurvivalMutationIntervention.PendingCount}", RuntimeMenuTheme.Selected);
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);
            GUILayout.Label("🔒 规则：只能添加本局已解锁的基因类型；所有基因值严格锁定不可手动修改（保留遗传值并照常自然变异）。", RuntimeMenuTheme.Muted);
            GUILayout.Space(8f);

            float bodyH = Mathf.Max(220f, innerH - 120f);
            float colW = (innerW - 12f) * 0.5f;

            GUILayout.BeginHorizontal(GUILayout.Height(bodyH));

            // 左栏：新生儿当前基因组（继承 + 本次新添加）
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(colW), GUILayout.Height(bodyH));
            GUILayout.Label($"新生儿当前基因组（共 {genome.Genes.Count + _stagedNewbornGenes.Count} 个）", RuntimeMenuTheme.Title);
            _leftScroll = GUILayout.BeginScrollView(_leftScroll);
            var ownedIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < genome.Genes.Count; i++)
            {
                var g = genome.Genes[i];
                if (g == null) continue;
                ownedIds.Add(g.DefinitionId);
                GUILayout.BeginHorizontal(GUI.skin.box);
                GUILayout.Label($"{SurvivalMutationIntervention.GeneDisplayName(g.DefinitionId)} [遗传]");
                GUILayout.FlexibleSpace();
                GUILayout.Label($"🔒 值 {g.Value:F0} (不可改)", RuntimeMenuTheme.Muted);
                GUILayout.EndHorizontal();
            }
            for (int i = _stagedNewbornGenes.Count - 1; i >= 0; i--)
            {
                string addedId = _stagedNewbornGenes[i];
                ownedIds.Add(addedId);
                GUILayout.BeginHorizontal(GUI.skin.box);
                GUILayout.Label($"★ {SurvivalMutationIntervention.GeneDisplayName(addedId)} [新添加]", RuntimeMenuTheme.Selected);
                GUILayout.FlexibleSpace();
                GUILayout.Label("🔒 自然遗传值", RuntimeMenuTheme.Muted);
                if (GUILayout.Button("移除", GUILayout.Width(48f), GUILayout.Height(22f)))
                    _stagedNewbornGenes.RemoveAt(i);
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            GUILayout.Space(12f);

            // 右栏：本局已解锁基因库（点击添加）
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(colW), GUILayout.Height(bodyH));
            GUILayout.Label($"已解锁基因库 · 点击添加（已解锁 {PlayerUnlockedGeneArchive.Count} 项）", RuntimeMenuTheme.Title);
            _rightScroll = GUILayout.BeginScrollView(_rightScroll);
            int availableCount = 0;
            foreach (var kv in PlayerUnlockedGeneArchive.All.OrderBy(x => x.Key))
            {
                string id = kv.Key;
                if (ownedIds.Contains(id)) continue;
                var def = GeneDatabase.Get(id);
                if (def == null) continue;
                availableCount++;
                GUILayout.BeginHorizontal(GUI.skin.box);
                GUILayout.Label($"{SurvivalMutationIntervention.GeneDisplayName(id)} (Tier {def.Tier})");
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("+ 添加", RuntimeMenuTheme.Primary, GUILayout.Width(68f), GUILayout.Height(24f)))
                    _stagedNewbornGenes.Add(id);
                GUILayout.EndHorizontal();
            }
            if (availableCount == 0)
                GUILayout.Label("所有已解锁基因均已包含在该新生儿基因组中。", RuntimeMenuTheme.Muted);
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            GUILayout.EndHorizontal();

            // 底部按钮栏
            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal();
            if (TreeOverlay != null && GUILayout.Button("[G] 查看已解锁基因树图鉴", GUILayout.Width(195f), GUILayout.Height(30f)))
                TreeOverlay.Open();
            GUILayout.FlexibleSpace();
            if (SurvivalMutationIntervention.PendingCount > 1 && GUILayout.Button("跳过全部队列", GUILayout.Width(110f), GUILayout.Height(30f)))
                SurvivalMutationIntervention.SkipAll(resolveMutationRandomly: true);
            if (GUILayout.Button("保持默认继承", GUILayout.Width(120f), GUILayout.Height(30f)))
                SurvivalMutationIntervention.SkipCurrent(resolveMutationRandomly: false);
            if (GUILayout.Button("确认并应用基因配置", RuntimeMenuTheme.Primary, GUILayout.Width(160f), GUILayout.Height(30f)))
                SurvivalMutationIntervention.ApplyNewbornGeneTypes(req, _stagedNewbornGenes);
            GUILayout.EndHorizontal();
        }

        private static void DrawEvolutionHintForGene(string geneId, float candidateValue, Genome genome)
        {
            var doc = GeneTreeStorage.Active;
            if (doc?.edges == null || doc.edges.Count == 0) return;

            int shown = 0;
            for (int i = 0; i < doc.edges.Count && shown < 2; i++)
            {
                var e = doc.edges[i];
                if (e == null || e.value <= 0f || !string.Equals(e.from, geneId, StringComparison.Ordinal)) continue;
                if (e.kind != "evolution" && e.kind != "error") continue;
                bool unlocked = PlayerUnlockedGeneArchive.IsUnlocked(e.to);
                string targetLabel = unlocked ? $"【{SurvivalMutationIntervention.GeneDisplayName(e.to)}】" : "【??? 未知下级】";
                bool allows = GeneEvolutionRules.Allows(geneId, e.to, e.kind, candidateValue, genome);
                string stateText = allows ? "当前数值已满足演化条件" : "调整数值可探索该方向";
                GUILayout.Label($"💡 演化提示：{targetLabel}（{stateText}）", RuntimeMenuTheme.Muted);
                shown++;
            }
        }

        private static void DrawTypePill(string text, bool active)
        {
            GUILayout.Label(active ? "★ " + text : text, active ? RuntimeMenuTheme.Selected : RuntimeMenuTheme.Muted, GUILayout.Height(24f));
            GUILayout.Space(6f);
        }

        private bool CanConfirmMutation(SurvivalInterventionRequest req, Genome genome)
        {
            if (req.MutationKind == PlayerMutationOptionKind.ConditionalOrError)
                return _selectedCandidateIndex >= 0 && _selectedCandidateIndex < req.ConditionalCandidates.Count;
            if (string.IsNullOrEmpty(_selectedInstanceId)) return false;
            var g = genome.Genes.Find(x => x != null && x.InstanceId == _selectedInstanceId);
            if (g == null) return false;
            if (req.MutationKind == PlayerMutationOptionKind.Deletion && SurvivalMutationIntervention.IsLastBaseCopy(genome, g))
                return false;
            return true;
        }

        private void ConfirmMutation(SurvivalInterventionRequest req)
        {
            switch (req.MutationKind)
            {
                case PlayerMutationOptionKind.ValueShift:
                    SurvivalMutationIntervention.ApplyValueShift(req, _selectedInstanceId, _draftValue);
                    break;
                case PlayerMutationOptionKind.Duplicate:
                    SurvivalMutationIntervention.ApplyDuplicate(req, _selectedInstanceId);
                    break;
                case PlayerMutationOptionKind.Deletion:
                    SurvivalMutationIntervention.ApplyDeletion(req, _selectedInstanceId);
                    break;
                case PlayerMutationOptionKind.ConditionalOrError:
                    if (_selectedCandidateIndex >= 0 && _selectedCandidateIndex < req.ConditionalCandidates.Count)
                        SurvivalMutationIntervention.ApplyConditionalOrError(req, req.ConditionalCandidates[_selectedCandidateIndex]);
                    break;
            }
        }
    }
}
