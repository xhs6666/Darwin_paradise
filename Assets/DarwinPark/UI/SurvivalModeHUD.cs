using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：生存模式运行时控制器与顶部进度 HUD。
    /// 负责在进入生存模式或初始 100 生态实体投放完成后自动随机分配玩家操控实体，并实时统计操控谱系占全星球存活实体总数的比例。
    /// </summary>
    public sealed class SurvivalModeHUD : MonoBehaviour
    {
        public const string LineageTrait = "survival_lineage";
        public static void NotifyDenied(string message)
        {
            // ★ 修复：关闭屏幕顶部常驻/重复提示条，改为仅输出调试日志。
            if (!string.IsNullOrEmpty(message))
                Debug.Log("[生存模式] " + message);
        }
        private readonly List<DarwinEntity> _candidates = new();
        private bool _pendingAutoAssign;
        private float _nextSampleTime;
        private int _lineageAlive;
        private int _totalAlive;
        private float _ratio;
        // ★ 新增：取消生存模式顶部常驻提示，仅在进入游戏后显示 3 秒自动隐藏。
        private const float IntroBannerDuration = 3f;
        private bool _wasWorldReady;
        private float _introBannerUntil;
        // ★ 新增：挂载生存模式变异/新生儿干预弹窗、G 键只读基因树图鉴、RTS 辅助 HUD、AI 种群大脑、战斗外交与胜利结算系统。
        private SurvivalMutationPopupUI _mutationPopup;
        private ReadOnlyGeneTreeUI _readOnlyTree;

        private void Awake()
        {
            _mutationPopup = GetComponent<SurvivalMutationPopupUI>() ?? gameObject.AddComponent<SurvivalMutationPopupUI>();
            _readOnlyTree = GetComponent<ReadOnlyGeneTreeUI>() ?? gameObject.AddComponent<ReadOnlyGeneTreeUI>();
            _mutationPopup.TreeOverlay = _readOnlyTree;
            _readOnlyTree.PopupOverlay = _mutationPopup;

            if (GetComponent<RtsHotkeyHUD>() == null) gameObject.AddComponent<RtsHotkeyHUD>();
            if (GetComponent<PopulationAiDirector>() == null) gameObject.AddComponent<PopulationAiDirector>();
            if (GetComponent<SurvivalVictoryTracker>() == null) gameObject.AddComponent<SurvivalVictoryTracker>();
            if (GetComponent<SurvivalCombatDiplomacyUI>() == null) gameObject.AddComponent<SurvivalCombatDiplomacyUI>();
            if (GetComponent<SurvivalVictoryUI>() == null) gameObject.AddComponent<SurvivalVictoryUI>();
            if (GetComponent<SurvivalDisasterBannerUI>() == null) gameObject.AddComponent<SurvivalDisasterBannerUI>();
            if (GetComponent<PlayerNutritionAlertUI>() == null) gameObject.AddComponent<PlayerNutritionAlertUI>();
        }

        private void OnEnable()
        {
            NaturalWorldSeeder.SurvivalWorldReady -= OnSurvivalWorldReady;
            NaturalWorldSeeder.SurvivalWorldReady += OnSurvivalWorldReady;
        }

        private void OnDisable()
        {
            NaturalWorldSeeder.SurvivalWorldReady -= OnSurvivalWorldReady;
        }

        private void OnSurvivalWorldReady()
        {
            _pendingAutoAssign = true;
            _nextSampleTime = 0f;
            _introBannerUntil = Time.unscaledTime + IntroBannerDuration;
        }

        private static bool HasLineage(DarwinEntity entity)
        {
            if (entity == null) return false;
            foreach (var trait in entity.Traits)
                if (trait == LineageTrait) return true;
            return false;
        }

        private void Update()
        {
            if (!WorldAuthority.IsSurvival || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading)
            {
                _wasWorldReady = false;
                return;
            }
            if (!_wasWorldReady)
            {
                _wasWorldReady = true;
                _introBannerUntil = Time.unscaledTime + IntroBannerDuration;
            }

            var viewer = EntityViewController.Instance;
            if (viewer != null && viewer.Target != null && EcologyQueries.Alive(viewer.Target))
            {
                if (!HasLineage(viewer.Target) && CountLineageAlive() == 0)
                    viewer.Target.EnableTrait(LineageTrait);
            }

            if (_pendingAutoAssign && !GameInputGate.Blocked)
            {
                if (AssignRandomEntity(preferExistingLineage: true, requireMobile: true))
                    _pendingAutoAssign = false;
            }

            if (Time.unscaledTime >= _nextSampleTime)
            {
                _nextSampleTime = Time.unscaledTime + 0.5f;
                SampleRatio();
            }
        }

        private int CountLineageAlive()
        {
            int count = 0;
            foreach (var entity in EntityRegistry.All)
                if (EcologyQueries.Alive(entity) && HasLineage(entity)) count++;
            return count;
        }

        private void SampleRatio()
        {
            int total = 0;
            int lineage = 0;
            var controlled = EntityViewController.Instance?.Target;
            foreach (var entity in EntityRegistry.All)
            {
                if (!EcologyQueries.Alive(entity)) continue;
                total++;
                if (HasLineage(entity) || entity == controlled) lineage++;
            }
            _totalAlive = total;
            _lineageAlive = lineage;
            _ratio = total > 0 ? (float)lineage / total : 0f;
            EntityPopulationLimit.RecordSurvivalPeak(_ratio);

            // ★ 新增：当玩家所在谱系所有实体全部死亡且星球仍有存活实体时，自动重新分配实体开启新谱系。
            if (WorldAuthority.IsSurvival && !_pendingAutoAssign && !GameInputGate.Blocked
                && total > 0 && lineage == 0
                && !string.IsNullOrEmpty(PlayerLineageTracker.InitialEntityHexId))
            {
                if (AssignRandomEntity(preferExistingLineage: false, requireMobile: true)
                    || AssignRandomEntity(preferExistingLineage: false, requireMobile: false))
                {
                    var newTarget = EntityViewController.Instance?.Target;
                    if (newTarget != null)
                    {
                        PlayerLineageTracker.ResetAndStartNewLineage(newTarget);
                        _introBannerUntil = Time.unscaledTime + IntroBannerDuration;
                        Debug.Log($"[生存模式] 原谱系实体已全部死亡，已自动重新分配「{newTarget.DisplayName}」开启新谱系！");
                    }
                }
            }
        }

        public bool AssignRandomEntity(bool preferExistingLineage, bool requireMobile = false)
        {
            var viewer = EntityViewController.Instance;
            if (viewer == null) return false;

            _candidates.Clear();

            if (preferExistingLineage)
            {
                foreach (var e in EntityRegistry.All)
                    if (IsControllableMobile(e) && HasLineage(e)) _candidates.Add(e);
            }

            if (_candidates.Count == 0)
            {
                // ★ 修复：严格筛选真正具备有效行动基因、未被定身、非未孵化卵且速度 > 0 的可行动实体。
                foreach (var e in EntityRegistry.All)
                    if (IsControllableMobile(e))
                        _candidates.Add(e);
            }

            if (_candidates.Count == 0 && !requireMobile)
            {
                foreach (var e in EntityRegistry.All)
                    if (CanPossess(e)) _candidates.Add(e);
            }

            if (_candidates.Count == 0) return false;

            var chosen = _candidates[Random.Range(0, _candidates.Count)];
            if (!HasLineage(chosen)) chosen.EnableTrait(LineageTrait);
            if (string.IsNullOrEmpty(PlayerLineageTracker.PrimaryEntityHexId) ||
                PlayerLineageTracker.FindAliveEntity(PlayerLineageTracker.PrimaryEntityHexId) == null)
                PlayerLineageTracker.SetInitialAndPrimary(chosen);
            bool ok = viewer.EnterView(chosen);
            SampleRatio();
            return ok;
        }

        private static bool IsControllableMobile(DarwinEntity entity)
        {
            if (!CanPossess(entity)) return false;
            var genes = entity.Genes;
            if (genes == null || genes.Evaluation == null) return false;
            if (EcologyMotion.Immobilized(genes)) return false;
            if (OptionalComponent.Read<EggIncubation>(entity)?.Incubating == true) return false;
            var action = DarwinPark.Entities.Logic.GeneCapabilities.Active(genes, DarwinPark.Entities.Logic.BiologySettings.Current.locomotionGene);
            if (action == null || !(genes.GetLogic(action.Gene) is DarwinPark.Entities.Logic.LocomotionGeneLogic)) return false;
            return genes.GetAttribute("moveSpeed") > 0.05f || genes.GetAttribute("swimSpeed") > 0.05f;
        }

        private static bool CanPossess(DarwinEntity entity)
        {
            if (entity == null || !EcologyQueries.Alive(entity)) return false;
            if (entity.GetComponent<Rigidbody>() == null || entity.Genes == null) return false;
            if (DarwinPark.Entities.Logic.MicroorganismGeneLogic.IsMicroorganism(entity.Genes)) return false;
            return true;
        }

        private static string StageLabel(float ratio)
        {
            if (ratio >= 0.80f) return "生态霸主";
            if (ratio >= 0.50f) return "主导生态";
            if (ratio >= 0.25f) return "族群繁盛";
            if (ratio >= 0.10f) return "站稳脚跟";
            return "初入生态";
        }

        private void OnGUI()
        {
            if (!WorldAuthority.IsSurvival || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading || GameInputGate.Blocked || WorldRuntimeGate.Recording)
                return;

            GUI.depth = -200;
            RuntimeMenuTheme.Apply();

            float width = Mathf.Min(460f, Screen.width - 24f);
            float height = 84f;
            var box = new Rect((Screen.width - width) * 0.5f, 10f, width, height);
            float nextY = 10f;

            // ★ 修复：取消生存模式顶部常驻提示，仅在进入游戏后显示 3 秒。
            if (Time.unscaledTime <= _introBannerUntil)
            {
                GUI.Box(box, GUIContent.none);

                GUILayout.BeginArea(new Rect(box.x + 12f, box.y + 8f, box.width - 24f, box.height - 16f));
                GUILayout.BeginHorizontal();
                GUILayout.Label($"生存模式 · {StageLabel(_ratio)}", RuntimeMenuTheme.Title, GUILayout.Width(175f));
                GUILayout.FlexibleSpace();
                float peak = EntityPopulationLimit.SurvivalPeakRatio;
                GUILayout.Label($"谱系占比 {_lineageAlive}/{_totalAlive} ({_ratio * 100f:F1}%)  最高 {peak * 100f:F1}%", new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold });
                GUILayout.EndHorizontal();

                // 占比进度条
                var barRect = GUILayoutUtility.GetRect(width - 24f, 8f);
                GUI.color = new Color(0.15f, 0.22f, 0.28f, 0.9f);
                GUI.DrawTexture(barRect, Texture2D.whiteTexture);
                GUI.color = UIVisualTheme.Accent;
                GUI.DrawTexture(new Rect(barRect.x, barRect.y, barRect.width * Mathf.Clamp01(_ratio), barRect.height), Texture2D.whiteTexture);
                GUI.color = Color.white;

                GUILayout.Space(4f);
                GUILayout.BeginHorizontal();
                var controlled = EntityViewController.Instance?.Target;
                if (controlled != null && EcologyQueries.Alive(controlled))
                {
                    GUILayout.Label($"当前操控：{controlled.DisplayName}", RuntimeMenuTheme.Muted);
                    GUILayout.FlexibleSpace();
                    GUILayout.Label("R 繁殖 · G 基因树图鉴 · 主控3代内可干预变异", RuntimeMenuTheme.Muted);
                }
                else
                {
                    GUILayout.Label(_lineageAlive > 0 ? "操控实体已脱离或死亡" : "等待附身存活生物", RuntimeMenuTheme.Muted);
                    GUILayout.FlexibleSpace();
                    string btnText = _lineageAlive > 0 ? "接替后代存活体" : "随机附身生物";
                    if (GUILayout.Button(btnText, GUILayout.Width(120f), GUILayout.Height(22f)))
                        AssignRandomEntity(preferExistingLineage: _lineageAlive > 0);
                }
                GUILayout.EndHorizontal();
                GUILayout.EndArea();

                nextY = box.yMax + 6f;
            }

            // ★ 新增：主控制实体诞生新后代时，允许玩家一键切换主控为新生后代或保持当前
            if (PlayerLineageTracker.HasPendingOffspring)
            {
                var child = PlayerLineageTracker.FindAliveEntity(PlayerLineageTracker.PendingOffspringHexId);
                if (child == null)
                {
                    PlayerLineageTracker.ClearPendingOffspring();
                }
                else
                {
                    var promptRect = new Rect(box.x, nextY, width, 36f);
                    GUI.Box(promptRect, GUIContent.none);
                    GUILayout.BeginArea(new Rect(promptRect.x + 10f, promptRect.y + 6f, promptRect.width - 20f, 24f));
                    GUILayout.BeginHorizontal();
                    GUILayout.Label($"新生后代「{PlayerLineageTracker.PendingOffspringName}」已诞生！", new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold });
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("切换为主控", RuntimeMenuTheme.Primary, GUILayout.Width(92f), GUILayout.Height(22f)))
                    {
                        PlayerLineageTracker.SetPrimary(child);
                        EntityViewController.Instance?.EnterView(child);
                    }
                    if (GUILayout.Button("保持当前", GUILayout.Width(72f), GUILayout.Height(22f)))
                    {
                        PlayerLineageTracker.ClearPendingOffspring();
                    }
                    GUILayout.EndHorizontal();
                    GUILayout.EndArea();
                    nextY = promptRect.yMax + 6f;
                }
            }
        }
    }
}
