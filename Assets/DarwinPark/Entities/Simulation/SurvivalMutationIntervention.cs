using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using DarwinPark.Genetics;
using DarwinPark.Genetics.Mutation;
using UnityEngine;

namespace DarwinPark.Entities.Simulation
{
    public enum SurvivalInterventionKind
    {
        Mutation = 0,
        NewbornGeneConfig = 1
    }

    public enum PlayerMutationOptionKind
    {
        ValueShift = 0,          // 3/4 (75%)：自由选 1 个基因，在当前值基础上 ±20
        Duplicate = 1,           // 1/12 (8.33%)：指定 1 个基因复制（满足条件时自动进化）
        Deletion = 2,            // 1/12 (8.33%)：指定 1 个非受保护基因缺失
        ConditionalOrError = 3   // 1/12 (8.33%)：出错或达成条件时指定目标变异基因
    }

    public sealed class ConditionalMutationCandidate
    {
        public string SourceInstanceId;
        public string SourceGeneId;
        public string TargetGeneId;
        public string RelationKind; // "error" / "evolution"
    }

    public sealed class SurvivalInterventionRequest
    {
        public SurvivalInterventionKind Kind;
        public DarwinEntity Entity;
        public string EntityHexId;
        public int GenerationDistance;
        public PlayerMutationOptionKind MutationKind;
        public bool FallbackFromEmpty;
        public string FallbackReason;
        public List<ConditionalMutationCandidate> ConditionalCandidates = new();
    }

    /// <summary>
    /// ★ 新增：生存模式玩家演化干预核心控制器。
    /// 1) 拦截主控实体三代以内发生的基因变异，按「3/4 基因值变异(±20)、其余 1/4 均分给复制/缺失/出错或条件变异」抽取供玩家决策；
    /// 2) 监听主控实体三代以内新出生个体，允许玩家为其添加已解锁基因类型（所有基因值严格锁定不可改，继承基因保留遗传值并照常自然变异）；
    /// 3) 统一维护待处理事件队列，支持批量跳过与无头模式自动放行。
    /// </summary>
    public static class SurvivalMutationIntervention
    {
        private const int MaxQueueSize = 12;
        public const float ValueShiftLimit = 20f;

        private static readonly Queue<SurvivalInterventionRequest> Queue = new();
        private static SurvivalInterventionRequest _current;
        private static bool _hooked;

        public static bool Enabled { get; set; } = true;
        public static SurvivalInterventionRequest Current => _current;
        public static int PendingCount => (_current != null ? 1 : 0) + Queue.Count;
        public static bool HasPending => _current != null || Queue.Count > 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnReload()
        {
            Queue.Clear();
            _current = null;
            _hooked = false;
            PlayerLineageTracker.OnSurvivalLineageBirth -= OnSurvivalBirth;
        }

        public static void EnsureInitialized()
        {
            if (_hooked) return;
            _hooked = true;
            PlayerLineageTracker.OnSurvivalLineageBirth -= OnSurvivalBirth;
            PlayerLineageTracker.OnSurvivalLineageBirth += OnSurvivalBirth;
        }

        public static void ClearAll()
        {
            Queue.Clear();
            _current = null;
        }

        public static bool IsWithinThreeGenerations(DarwinEntity entity, out int genDist)
        {
            genDist = -1;
            if (entity == null || !EcologyQueries.Alive(entity) || entity.Genes?.Genome == null || entity.Genes.Genome.Genes.Count == 0)
                return false;

            string hex = entity.EnsureEntityHexId();
            var primaryHex = PlayerLineageTracker.PrimaryEntityHexId;
            if (!string.IsNullOrEmpty(primaryHex) && string.Equals(hex, primaryHex, StringComparison.Ordinal))
            {
                genDist = 0;
                return true;
            }

            genDist = PlayerLineageTracker.GenerationDistanceFromPrimary(hex);
            return genDist >= 0 && genDist <= PlayerLineageTracker.MaxControlGenerationDistance;
        }

        private static bool CanInterruptPlayer()
        {
            if (!Enabled || Application.isBatchMode) return false;
            if (!WorldAuthority.IsSurvival || WorldAuthority.IsReplica) return false;
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading || WorldRuntimeGate.Recording) return false;
            return true;
        }

        private static bool AlreadyQueued(string entityHexId, SurvivalInterventionKind kind)
        {
            if (_current != null && _current.Kind == kind && string.Equals(_current.EntityHexId, entityHexId, StringComparison.Ordinal))
                return true;
            foreach (var item in Queue)
            {
                if (item.Kind == kind && string.Equals(item.EntityHexId, entityHexId, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>在 MutationRoundController 中拦截主控三代以内实体的变异，交由玩家决策。</summary>
        public static bool TryInterceptMutation(DarwinEntity entity)
        {
            EnsureInitialized();
            if (!CanInterruptPlayer()) return false;
            if (PendingCount >= MaxQueueSize) return false;
            if (!IsWithinThreeGenerations(entity, out int genDist)) return false;

            string hex = entity.EnsureEntityHexId();
            if (AlreadyQueued(hex, SurvivalInterventionKind.Mutation)) return false;

            var req = BuildMutationRequest(entity, hex, genDist);
            EnqueueRequest(req);
            return true;
        }

        private static void OnSurvivalBirth(DarwinEntity child)
        {
            if (!CanInterruptPlayer()) return;
            if (PendingCount >= MaxQueueSize) return;
            if (PlayerUnlockedGeneArchive.Count == 0) return;
            if (!IsWithinThreeGenerations(child, out int genDist)) return;

            // 若新生儿已拥有所有已解锁基因，则无需弹窗打扰
            if (!HasAddableUnlockedGene(child)) return;

            string hex = child.EnsureEntityHexId();
            if (AlreadyQueued(hex, SurvivalInterventionKind.NewbornGeneConfig)) return;

            EnqueueRequest(new SurvivalInterventionRequest
            {
                Kind = SurvivalInterventionKind.NewbornGeneConfig,
                Entity = child,
                EntityHexId = hex,
                GenerationDistance = genDist
            });
        }

        public static bool HasAddableUnlockedGene(DarwinEntity entity)
        {
            var genes = entity?.Genes?.Genome?.Genes;
            if (genes == null) return false;
            foreach (var kv in PlayerUnlockedGeneArchive.All)
            {
                string id = kv.Key;
                if (GeneDatabase.Get(id) == null) continue;
                bool owned = false;
                for (int i = 0; i < genes.Count; i++)
                {
                    if (genes[i] != null && string.Equals(genes[i].DefinitionId, id, StringComparison.Ordinal))
                    {
                        owned = true;
                        break;
                    }
                }
                if (!owned) return true;
            }
            return false;
        }

        private static void EnqueueRequest(SurvivalInterventionRequest req)
        {
            if (_current == null) _current = req;
            else Queue.Enqueue(req);
        }

        /// <summary>确保当前队头实体仍然存活有效；失效则自动推进到下一条。</summary>
        public static SurvivalInterventionRequest EnsureValidCurrent()
        {
            while (_current != null && (_current.Entity == null || !EcologyQueries.Alive(_current.Entity) || _current.Entity.Genes?.Genome == null))
            {
                _current = Queue.Count > 0 ? Queue.Dequeue() : null;
            }
            if (_current == null && Queue.Count > 0)
            {
                _current = Queue.Dequeue();
                return EnsureValidCurrent();
            }
            return _current;
        }

        private static void AdvanceQueue()
        {
            _current = Queue.Count > 0 ? Queue.Dequeue() : null;
            EnsureValidCurrent();
        }

        private static SurvivalInterventionRequest BuildMutationRequest(DarwinEntity entity, string hex, int genDist)
        {
            var genome = entity.Genes.Genome;
            var req = new SurvivalInterventionRequest
            {
                Kind = SurvivalInterventionKind.Mutation,
                Entity = entity,
                EntityHexId = hex,
                GenerationDistance = genDist
            };

            // ★ 核心权重：基因值变异 = 3/4 (75%)；复制 / 缺失 / 出错或条件进化 平分剩余 1/4（各 1/12 ≈ 8.33%）
            float roll = UnityEngine.Random.value;
            if (roll < 0.75f)
                req.MutationKind = PlayerMutationOptionKind.ValueShift;
            else if (roll < 0.75f + 1f / 12f)
                req.MutationKind = PlayerMutationOptionKind.Duplicate;
            else if (roll < 0.75f + 2f / 12f)
                req.MutationKind = PlayerMutationOptionKind.Deletion;
            else
                req.MutationKind = PlayerMutationOptionKind.ConditionalOrError;

            if (req.MutationKind == PlayerMutationOptionKind.Deletion)
            {
                bool hasDeletable = false;
                for (int i = 0; i < genome.Genes.Count; i++)
                {
                    if (!IsLastBaseCopy(genome, genome.Genes[i]))
                    {
                        hasDeletable = true;
                        break;
                    }
                }
                if (!hasDeletable)
                {
                    req.MutationKind = PlayerMutationOptionKind.ValueShift;
                    req.FallbackFromEmpty = true;
                    req.FallbackReason = "当前所有基因均受基础保护无法缺失，已自动转为基因值变异";
                }
            }
            else if (req.MutationKind == PlayerMutationOptionKind.ConditionalOrError)
            {
                CollectConditionalCandidates(genome, req.ConditionalCandidates);
                if (req.ConditionalCandidates.Count == 0)
                {
                    req.MutationKind = PlayerMutationOptionKind.ValueShift;
                    req.FallbackFromEmpty = true;
                    req.FallbackReason = "当前暂无满足出错/条件进化的基因分支，已自动转为基因值变异";
                }
            }

            return req;
        }

        public static bool IsLastBaseCopy(Genome genome, GeneInstance gene)
        {
            if (genome == null || gene == null || !GeneMutationSettings.IsProtected(gene.DefinitionId))
                return false;
            int count = 0;
            var list = genome.Genes;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null && string.Equals(list[i].DefinitionId, gene.DefinitionId, StringComparison.Ordinal))
                {
                    count++;
                    if (count > 1) return false;
                }
            }
            return true;
        }

        public static void CollectConditionalCandidates(Genome genome, List<ConditionalMutationCandidate> results)
        {
            results.Clear();
            if (genome == null || genome.Genes.Count == 0) return;

            var doc = GeneTreeStorage.Active;
            if (doc == null || doc.edges == null || doc.edges.Count == 0)
                doc = GeneTreeStorage.Load();
            if (doc?.edges == null || doc.edges.Count == 0) return;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var genes = genome.Genes;
            var edges = doc.edges;

            for (int i = 0; i < genes.Count; i++)
            {
                var gene = genes[i];
                if (gene == null || !gene.Enabled) continue;
                bool protectedCopy = IsLastBaseCopy(genome, gene);

                for (int e = 0; e < edges.Count; e++)
                {
                    var edge = edges[e];
                    if (edge == null || edge.value <= 0f) continue;
                    if (!string.Equals(edge.from, gene.DefinitionId, StringComparison.Ordinal)) continue;

                    bool isError = string.Equals(edge.kind, "error", StringComparison.Ordinal);
                    bool isEvolution = string.Equals(edge.kind, "evolution", StringComparison.Ordinal);
                    if (!isError && !isEvolution) continue;
                    if (isError && protectedCopy) continue;
                    if (GeneDatabase.Get(edge.to) == null) continue;
                    if (!GeneEvolutionRules.Allows(gene.DefinitionId, edge.to, edge.kind, gene.Value, genome))
                        continue;

                    string dedup = gene.InstanceId + "|" + edge.to + "|" + edge.kind;
                    if (!seen.Add(dedup)) continue;

                    results.Add(new ConditionalMutationCandidate
                    {
                        SourceInstanceId = gene.InstanceId,
                        SourceGeneId = gene.DefinitionId,
                        TargetGeneId = edge.to,
                        RelationKind = edge.kind
                    });
                }
            }
        }

        /// <summary>应用 ① 基因值变异（严格限制在当前值 ±20 且 [0, 100] 区间内）。</summary>
        public static bool ApplyValueShift(SurvivalInterventionRequest req, string instanceId, float targetValue)
        {
            if (req == null || req.Entity == null || !EcologyQueries.Alive(req.Entity)) { AdvanceQueue(); return false; }
            var genes = req.Entity.Genes;
            var gene = genes?.Genome?.Genes.Find(g => g != null && g.InstanceId == instanceId);
            if (gene == null) return false;

            float min = Mathf.Max(0f, gene.Value - ValueShiftLimit);
            float max = Mathf.Min(100f, gene.Value + ValueShiftLimit);
            gene.Value = Mathf.Clamp(targetValue, min, max);
            genes.Recalculate();
            PlayerUnlockedGeneArchive.ObserveEntity(req.Entity, "玩家干预变异");
            AdvanceQueue();
            return true;
        }

        /// <summary>应用 ② 基因复制（指定基因，满足条件时按基因树自动进化出下级基因）。</summary>
        public static bool ApplyDuplicate(SurvivalInterventionRequest req, string instanceId)
        {
            if (req == null || req.Entity == null || !EcologyQueries.Alive(req.Entity)) { AdvanceQueue(); return false; }
            var genes = req.Entity.Genes;
            var genome = genes?.Genome;
            var gene = genome?.Genes.Find(g => g != null && g.InstanceId == instanceId);
            if (gene == null) return false;

            var settings = GeneMutationSettings.CreateDefault();
            var copy = GeneInstance.Create(gene.DefinitionId, gene.Value, gene.Tier);
            copy.CopyStrength = UnityEngine.Random.Range(settings.DuplicateMinStrength, settings.DuplicateMaxStrength);
            copy.OriginGeneId = gene.OriginGeneId;

            string entityHex = req.Entity.EnsureEntityHexId();
            string next = GeneTreeStorage.DuplicateSuccessor(gene.DefinitionId, gene.Value, genome);
            if (!string.IsNullOrEmpty(next) && GeneDatabase.Get(next) != null)
            {
                copy.DefinitionId = next;
                copy.Tier = GeneDatabase.Get(next).Tier;
                copy.OriginGeneId = GeneInstance.FormatOriginGeneId(entityHex, next);
                if (SkinColorGene.IsMultiPartColor(next))
                    SkinColorGene.InitializeForGenome(copy, genome, randomizeColors: true);
            }
            else if (string.IsNullOrEmpty(copy.OriginGeneId))
            {
                copy.OriginGeneId = GeneInstance.FormatOriginGeneId(entityHex, copy.DefinitionId);
            }

            genome.Add(copy);
            genes.Recalculate();
            GlobalGeneOriginArchive.ObserveEntityGenes(req.Entity, MutationType.Duplicate.ToString());
            PlayerUnlockedGeneArchive.ObserveEntity(req.Entity, "玩家指定复制");
            AdvanceQueue();
            return true;
        }

        /// <summary>应用 ③ 基因缺失（指定非受保护基因移除）。</summary>
        public static bool ApplyDeletion(SurvivalInterventionRequest req, string instanceId)
        {
            if (req == null || req.Entity == null || !EcologyQueries.Alive(req.Entity)) { AdvanceQueue(); return false; }
            var genes = req.Entity.Genes;
            var genome = genes?.Genome;
            var gene = genome?.Genes.Find(g => g != null && g.InstanceId == instanceId);
            if (gene == null || IsLastBaseCopy(genome, gene)) return false;

            genome.Remove(gene.InstanceId);
            genes.Recalculate();
            AdvanceQueue();
            return true;
        }

        /// <summary>应用 ④ 出错 / 达成条件变异（指定目标基因分支）。</summary>
        public static bool ApplyConditionalOrError(SurvivalInterventionRequest req, ConditionalMutationCandidate cand)
        {
            if (req == null || cand == null || req.Entity == null || !EcologyQueries.Alive(req.Entity)) { AdvanceQueue(); return false; }
            var genes = req.Entity.Genes;
            var genome = genes?.Genome;
            var gene = genome?.Genes.Find(g => g != null && g.InstanceId == cand.SourceInstanceId);
            var targetDef = GeneDatabase.Get(cand.TargetGeneId);
            if (gene == null || targetDef == null) return false;

            string entityHex = req.Entity.EnsureEntityHexId();
            if (string.Equals(cand.RelationKind, "error", StringComparison.Ordinal) && !IsLastBaseCopy(genome, gene))
            {
                gene.DefinitionId = targetDef.Id;
                gene.Tier = targetDef.Tier;
                gene.OriginGeneId = GeneInstance.FormatOriginGeneId(entityHex, targetDef.Id);
                if (SkinColorGene.IsMultiPartColor(targetDef.Id))
                    SkinColorGene.InitializeForGenome(gene, genome, randomizeColors: true);
            }
            else
            {
                var evolved = GeneInstance.Create(targetDef.Id, gene.Value, targetDef.Tier);
                evolved.OriginGeneId = GeneInstance.FormatOriginGeneId(entityHex, targetDef.Id);
                if (SkinColorGene.IsMultiPartColor(targetDef.Id))
                    SkinColorGene.InitializeForGenome(evolved, genome, randomizeColors: true);
                genome.Add(evolved);
            }

            genes.Recalculate();
            GlobalGeneOriginArchive.ObserveEntityGenes(req.Entity, MutationType.Error.ToString());
            PlayerUnlockedGeneArchive.ObserveEntity(req.Entity, "玩家定向变异");
            AdvanceQueue();
            return true;
        }

        /// <summary>
        /// 应用新生个体基因类型配置：
        /// 仅允许添加本局已解锁的基因类型，所有基因值严格禁止手动修改；
        /// 新添加基因基于已继承上级基因值（或中位基础值 50）叠加小幅自然遗传漂移，原有继承基因保持原遗传值不变。
        /// </summary>
        public static bool ApplyNewbornGeneTypes(SurvivalInterventionRequest req, IReadOnlyList<string> addedGeneIds)
        {
            if (req == null || req.Entity == null || !EcologyQueries.Alive(req.Entity)) { AdvanceQueue(); return false; }
            var genes = req.Entity.Genes;
            var genome = genes?.Genome;
            if (genome == null) { AdvanceQueue(); return false; }

            if (addedGeneIds != null && addedGeneIds.Count > 0)
            {
                string entityHex = req.Entity.EnsureEntityHexId();
                bool changed = false;
                for (int i = 0; i < addedGeneIds.Count; i++)
                {
                    string id = addedGeneIds[i];
                    if (!PlayerUnlockedGeneArchive.IsUnlocked(id)) continue;
                    var def = GeneDatabase.Get(id);
                    if (def == null) continue;

                    bool exists = false;
                    for (int g = 0; g < genome.Genes.Count; g++)
                    {
                        if (genome.Genes[g] != null && string.Equals(genome.Genes[g].DefinitionId, id, StringComparison.Ordinal))
                        {
                            exists = true;
                            break;
                        }
                    }
                    if (exists) continue;

                    // 基因值不可由玩家手动设定：优先继承同源上级基因值，否则取 50，再附加正常自然遗传小幅变异
                    float baseVal = 50f;
                    if (!string.IsNullOrEmpty(def.ParentGeneId))
                    {
                        var parentGene = genome.Genes.Find(g => g != null && string.Equals(g.DefinitionId, def.ParentGeneId, StringComparison.Ordinal));
                        if (parentGene != null) baseVal = parentGene.Value;
                    }
                    float initialVal = Mathf.Clamp(baseVal + UnityEngine.Random.Range(-6f, 6f), 0f, 100f);

                    var instance = GeneInstance.Create(def.Id, initialVal, def.Tier);
                    instance.OriginGeneId = GeneInstance.FormatOriginGeneId(entityHex, def.Id);
                    if (SkinColorGene.IsMultiPartColor(def.Id))
                        SkinColorGene.InitializeForGenome(instance, genome, randomizeColors: true);
                    genome.Add(instance);
                    changed = true;
                }

                if (changed)
                {
                    genes.Recalculate();
                    PlayerUnlockedGeneArchive.ObserveEntity(req.Entity, "新生儿基因配置");
                }
            }

            AdvanceQueue();
            return true;
        }

        /// <summary>放弃当前条干预（变异事件按原系统自然随机结算，新生儿事件保持默认继承）。</summary>
        public static void SkipCurrent(bool resolveMutationRandomly = true)
        {
            if (_current != null)
            {
                if (resolveMutationRandomly && _current.Kind == SurvivalInterventionKind.Mutation)
                    ResolveRandomMutation(_current.Entity);
            }
            AdvanceQueue();
        }

        /// <summary>一键跳过当前与剩余全部待处理队列。</summary>
        public static void SkipAll(bool resolveMutationRandomly = true)
        {
            if (_current != null && resolveMutationRandomly && _current.Kind == SurvivalInterventionKind.Mutation)
                ResolveRandomMutation(_current.Entity);
            _current = null;
            while (Queue.Count > 0)
            {
                var item = Queue.Dequeue();
                if (resolveMutationRandomly && item.Kind == SurvivalInterventionKind.Mutation)
                    ResolveRandomMutation(item.Entity);
            }
        }

        private static void ResolveRandomMutation(DarwinEntity entity)
        {
            if (entity == null || !EcologyQueries.Alive(entity) || entity.Genes?.Genome == null) return;
            var settings = GeneMutationSettings.CreateDefault();
            AdaptiveMutationPressure.Apply(entity, settings);
            var res = GeneMutator.Mutate(entity.Genes.Genome, settings, entity.EnsureEntityHexId());
            if (res.Success)
            {
                GlobalGeneOriginArchive.ObserveEntityGenes(entity, res.Type.ToString());
                PlayerUnlockedGeneArchive.ObserveEntity(entity, "自然变异");
            }
            entity.Genes.Recalculate();
        }

        public static string RelationLabel(int genDist)
        {
            return genDist switch
            {
                0 => "当前主控实体",
                1 => "主控三代以内 · 第 1 代近亲/子女",
                2 => "主控三代以内 · 第 2 代祖孙/同辈",
                3 => "主控三代以内 · 第 3 代后代",
                _ => "玩家谱系成员"
            };
        }

        public static string GeneDisplayName(string geneId)
        {
            if (string.IsNullOrEmpty(geneId)) return "未知基因";
            var def = GeneDatabase.Get(geneId);
            return def != null && !string.IsNullOrEmpty(def.DisplayName) ? def.DisplayName : geneId;
        }
    }
}
