using System;
using System.Collections.Generic;
using DarwinPark.Core;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    [Serializable]
    public sealed class PlayerLineageNode
    {
        public string hexId;
        public string parentHexId;
        public string displayName;
        public int generation;
        public float birthGameTime;
    }

    [Serializable]
    public sealed class PlayerLineageSave
    {
        public int version = 1;
        public string initialEntityHexId;
        public string primaryEntityHexId;
        public List<PlayerLineageNode> nodes = new();
        // ★ 新增：随玩家谱系存档持久化本局已解锁基因图鉴，兼容旧存档（默认为空列表）。
        public List<UnlockedGeneRecord> unlockedGenes = new();
    }

    /// <summary>
    /// ★ 新增：玩家控制谱系树与生存模式控制权限仲裁。
    /// 记录玩家初始控制实体及其全部后代，维护当前「主控制实体」，
    /// 并在生存模式下执行「仅可控制本种群实体或主控实体三代以内后代」的规则。
    /// </summary>
    public static class PlayerLineageTracker
    {
        public const int MaxControlGenerationDistance = 3;

        private static readonly Dictionary<string, PlayerLineageNode> _nodes = new(StringComparer.Ordinal);
        public static string InitialEntityHexId { get; private set; } = "";
        public static string PrimaryEntityHexId { get; private set; } = "";

        // 主控实体产下新后代时的待确认切换提示
        public static string PendingOffspringHexId { get; private set; } = "";
        public static string PendingOffspringName { get; private set; } = "";
        public static bool HasPendingOffspring => !string.IsNullOrEmpty(PendingOffspringHexId);

        public static IReadOnlyDictionary<string, PlayerLineageNode> Nodes => _nodes;

        public static void Clear()
        {
            _nodes.Clear();
            InitialEntityHexId = "";
            PrimaryEntityHexId = "";
            ClearPendingOffspring();
        }

        public static void ClearPendingOffspring()
        {
            PendingOffspringHexId = "";
            PendingOffspringName = "";
        }

        public static void SetInitialAndPrimary(DarwinEntity entity)
        {
            if (entity == null) return;
            string hex = entity.EnsureEntityHexId();
            if (string.IsNullOrEmpty(InitialEntityHexId))
                InitialEntityHexId = hex;
            PrimaryEntityHexId = hex;
            EnsureNode(entity, "");
            if (WorldAuthority.IsSurvival)
            {
                entity.EnableTrait("survival_lineage");
                PlayerUnlockedGeneArchive.ObserveEntity(entity, "初始实体");
            }
        }

        /// <summary>★ 新增：当玩家原谱系所有实体全部死亡后，清空旧谱系并以新分配实体开启全新谱系。</summary>
        public static void ResetAndStartNewLineage(DarwinEntity newInitial)
        {
            Clear();
            if (newInitial == null) return;
            SetInitialAndPrimary(newInitial);
        }

        public static void EnsureInitial(DarwinEntity entity)
        {
            if (entity == null) return;
            if (string.IsNullOrEmpty(InitialEntityHexId))
                SetInitialAndPrimary(entity);
            else if (string.IsNullOrEmpty(PrimaryEntityHexId))
                SetPrimary(entity);
        }

        public static bool SetPrimary(DarwinEntity entity)
        {
            if (entity == null || !EcologyQueries.Alive(entity)) return false;
            string hex = entity.EnsureEntityHexId();
            PrimaryEntityHexId = hex;
            if (!_nodes.ContainsKey(hex))
                EnsureNode(entity, entity.ParentEntityHexId ?? "");
            if (WorldAuthority.IsSurvival) entity.EnableTrait("survival_lineage");
            if (PendingOffspringHexId == hex) ClearPendingOffspring();
            return true;
        }

        public static void RecordBirth(DarwinEntity parent, DarwinEntity child)
        {
            if (parent == null || child == null) return;
            string parentHex = parent.EnsureEntityHexId();
            string childHex = child.EnsureEntityHexId();

            bool parentInTree = _nodes.ContainsKey(parentHex) ||
                                parentHex == InitialEntityHexId ||
                                parentHex == PrimaryEntityHexId ||
                                parent.HasTrait("survival_lineage");
            if (!parentInTree) return;

            if (!_nodes.ContainsKey(parentHex))
            {
                if (string.IsNullOrEmpty(InitialEntityHexId)) InitialEntityHexId = parentHex;
                EnsureNode(parent, parent.ParentEntityHexId ?? "");
            }

            int childGen = _nodes.TryGetValue(parentHex, out var pNode) ? pNode.generation + 1 : child.Generation;
            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : 0f;
            _nodes[childHex] = new PlayerLineageNode
            {
                hexId = childHex,
                parentHexId = parentHex,
                displayName = string.IsNullOrWhiteSpace(child.DisplayName) ? "后代" : child.DisplayName,
                generation = childGen,
                birthGameTime = now
            };

            if (WorldAuthority.IsSurvival || parent.HasTrait("survival_lineage"))
            {
                child.EnableTrait("survival_lineage");
                PlayerUnlockedGeneArchive.ObserveEntity(child, "后代继承");
            }

            // 若当前主控制实体产下新后代，提示玩家可选择切换主控为该新生后代
            if (!string.IsNullOrEmpty(PrimaryEntityHexId) && parentHex == PrimaryEntityHexId)
            {
                PendingOffspringHexId = childHex;
                PendingOffspringName = _nodes[childHex].displayName;
            }

            // ★ 新增：生存模式下主控三代以内诞生新个体时，通知新生儿基因类型配置事件（允许添加已解锁基因、基因值锁定）。
            if (WorldAuthority.IsSurvival)
                OnSurvivalLineageBirth?.Invoke(child);
        }

        // ★ 新增：解耦回调，由 SurvivalMutationIntervention 订阅处理主控三代以内新生儿基因类型配置。
        public static event Action<DarwinEntity> OnSurvivalLineageBirth;

        public static DarwinEntity FindAliveEntity(string hexId)
        {
            if (string.IsNullOrEmpty(hexId)) return null;
            foreach (var e in EntityRegistry.All)
            {
                if (EcologyQueries.Alive(e) && e.EntityHexId == hexId)
                    return e;
            }
            return null;
        }

        public static bool SamePopulation(DarwinEntity a, DarwinEntity b)
        {
            if (a == null || b == null) return false;
            var popA = OptionalComponent.Read<PopulationBehavior>(a);
            var popB = OptionalComponent.Read<PopulationBehavior>(b);
            if (popA != null && popB != null && popA.Active && popB.Active &&
                !string.IsNullOrEmpty(popA.GroupId) && popA.GroupId == popB.GroupId)
                return true;

            var antA = OptionalComponent.Read<AntColonyMember>(a);
            var antB = OptionalComponent.Read<AntColonyMember>(b);
            if (antA != null && antB != null && antA.Active && antB.Active &&
                !string.IsNullOrEmpty(antA.GroupId) && antA.GroupId == antB.GroupId)
                return true;

            return false;
        }

        /// <summary>
        /// 计算节点在玩家谱系树中与当前主控制实体的代际图距离（0=本人，1=父母/子女，2=祖孙/兄弟，3=三代以内，-1=不连通）。
        /// </summary>
        public static int GenerationDistanceFromPrimary(string targetHexId)
        {
            if (string.IsNullOrEmpty(PrimaryEntityHexId) || string.IsNullOrEmpty(targetHexId)) return -1;
            if (PrimaryEntityHexId == targetHexId) return 0;
            if (!_nodes.ContainsKey(PrimaryEntityHexId) || !_nodes.ContainsKey(targetHexId)) return -1;

            // 构建无向邻接表（仅限玩家谱系树，规模极小）
            var childrenMap = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var node in _nodes.Values)
            {
                if (string.IsNullOrEmpty(node.parentHexId)) continue;
                if (!childrenMap.TryGetValue(node.parentHexId, out var list))
                {
                    list = new List<string>(2);
                    childrenMap[node.parentHexId] = list;
                }
                list.Add(node.hexId);
            }

            var visited = new HashSet<string>(StringComparer.Ordinal) { PrimaryEntityHexId };
            var queue = new Queue<(string id, int dist)>();
            queue.Enqueue((PrimaryEntityHexId, 0));

            while (queue.Count > 0)
            {
                var (curr, dist) = queue.Dequeue();
                if (dist >= MaxControlGenerationDistance) continue;

                if (_nodes.TryGetValue(curr, out var cNode) && !string.IsNullOrEmpty(cNode.parentHexId) &&
                    _nodes.ContainsKey(cNode.parentHexId) && visited.Add(cNode.parentHexId))
                {
                    if (cNode.parentHexId == targetHexId) return dist + 1;
                    queue.Enqueue((cNode.parentHexId, dist + 1));
                }

                if (childrenMap.TryGetValue(curr, out var kids))
                {
                    for (int i = 0; i < kids.Count; i++)
                    {
                        string kid = kids[i];
                        if (!visited.Add(kid)) continue;
                        if (kid == targetHexId) return dist + 1;
                        queue.Enqueue((kid, dist + 1));
                    }
                }
            }
            return -1;
        }

        /// <summary>
        /// 生存模式控制权限校验：只能控制自己种群中的实体，或当前主控制实体三代以内的实体。
        /// </summary>
        public static bool CanControlInSurvival(DarwinEntity target, out string reason)
        {
            reason = null;
            // ★ 适配：生存模式作弊开启时解锁自由模式全部实体控制权限。
            if (!WorldAuthority.IsSurvival || WorldAuthority.SurvivalCheatMode) return true;
            if (target == null || !EcologyQueries.Alive(target)) { reason = "目标实体不可用"; return false; }

            string targetHex = target.EnsureEntityHexId();
            if (string.IsNullOrEmpty(PrimaryEntityHexId))
            {
                // 尚未分配主控时允许进入，并自动设为主控
                return true;
            }

            if (targetHex == PrimaryEntityHexId) return true;

            var primary = FindAliveEntity(PrimaryEntityHexId);
            if (primary != null && SamePopulation(primary, target)) return true;

            int dist = GenerationDistanceFromPrimary(targetHex);
            if (dist >= 0 && dist <= MaxControlGenerationDistance) return true;

            // 兼容：若主控已故，允许玩家接管谱系树中仍存活的最近后代，避免生存模式死锁
            if (primary == null)
            {
                if (_nodes.ContainsKey(targetHex) || target.HasTrait("survival_lineage")) return true;
                bool anyLineageAlive = false;
                foreach (var e in EntityRegistry.All)
                {
                    if (EcologyQueries.Alive(e) && (_nodes.ContainsKey(e.EntityHexId ?? "") || e.HasTrait("survival_lineage")))
                    { anyLineageAlive = true; break; }
                }
                if (!anyLineageAlive) return true;
            }

            reason = $"生存模式仅可控制本种群实体或主控实体 {MaxControlGenerationDistance} 代以内的后代";
            return false;
        }

        private static void EnsureNode(DarwinEntity entity, string parentHex)
        {
            string hex = entity.EnsureEntityHexId();
            if (_nodes.TryGetValue(hex, out var existing))
            {
                if (!string.IsNullOrWhiteSpace(entity.DisplayName)) existing.displayName = entity.DisplayName;
                return;
            }
            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : 0f;
            _nodes[hex] = new PlayerLineageNode
            {
                hexId = hex,
                parentHexId = parentHex ?? "",
                displayName = string.IsNullOrWhiteSpace(entity.DisplayName) ? "初始实体" : entity.DisplayName,
                generation = 0,
                birthGameTime = now
            };
        }

        public static PlayerLineageSave Capture()
        {
            var save = new PlayerLineageSave
            {
                initialEntityHexId = InitialEntityHexId,
                primaryEntityHexId = PrimaryEntityHexId
            };
            foreach (var n in _nodes.Values)
            {
                save.nodes.Add(new PlayerLineageNode
                {
                    hexId = n.hexId,
                    parentHexId = n.parentHexId,
                    displayName = n.displayName,
                    generation = n.generation,
                    birthGameTime = n.birthGameTime
                });
            }
            PlayerUnlockedGeneArchive.CaptureTo(save.unlockedGenes);
            return save;
        }

        public static void Restore(PlayerLineageSave save)
        {
            Clear();
            PlayerUnlockedGeneArchive.Clear();
            if (save == null) return;
            InitialEntityHexId = save.initialEntityHexId ?? "";
            PrimaryEntityHexId = save.primaryEntityHexId ?? "";
            PlayerUnlockedGeneArchive.RestoreFrom(save.unlockedGenes);
            if (save.nodes != null)
            {
                for (int i = 0; i < save.nodes.Count; i++)
                {
                    var n = save.nodes[i];
                    if (n == null || string.IsNullOrEmpty(n.hexId)) continue;
                    _nodes[n.hexId] = new PlayerLineageNode
                    {
                        hexId = n.hexId,
                        parentHexId = n.parentHexId ?? "",
                        displayName = n.displayName ?? "实体",
                        generation = n.generation,
                        birthGameTime = n.birthGameTime
                    };
                }
            }
        }
    }
}
