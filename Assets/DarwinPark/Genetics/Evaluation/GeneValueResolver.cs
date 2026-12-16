using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace DarwinPark.Genetics
{
    // ★ 修复：补回丢失的数据类
    public class GeneEvaluation
    {
        public GeneInstance Gene;
        internal int GenomeIndex;
        public GeneDefinition Definition;
        public GeneStateDefinition State;
        public float SuppressionAmount;
        public float EffectiveStrength;
        public Dictionary<string, float> AttributeContributions = new Dictionary<string, float>();
        public const float MinimumActiveStrength = 10f;
        public float EnvironmentSuppression, RoleSuppression;
        public bool GestatingAtEvaluation;
        public bool MissingRequirements;
        public bool IsActive => EffectiveStrength >= MinimumActiveStrength && (Definition == null || Definition.States.Count == 0 || State != null);
    }

    public class GenomeEvaluation
    {
        public ReproductiveSex Sex;
        public List<GeneEvaluation> Genes = new List<GeneEvaluation>();
        public Dictionary<string, float> Attributes = new Dictionary<string, float>();
    }

    public static class GeneValueResolver
    {
        // ★ 新增：工作线程本地可复用缓冲，避免求值期间在堆上反复创建临时 Dictionary 与定义数组。
        private sealed class EvalWorkspace
        {
            public GeneDefinition[] Definitions = Array.Empty<GeneDefinition>();
            public int[] EntryIndices = Array.Empty<int>();
            public float[] SuppressionsByIndex = Array.Empty<float>();
            public int[] ActiveCountsByIndex = Array.Empty<int>();
            public int[] EvalEntryIndices = Array.Empty<int>();
            public readonly Dictionary<string, float> ExtraSuppressions = new Dictionary<string, float>(StringComparer.Ordinal);
            public readonly Dictionary<string, int> ExtraActiveCounts = new Dictionary<string, int>(StringComparer.Ordinal);

            public void Prepare(int geneCount, int catalogCount)
            {
                if (Definitions.Length < geneCount)
                {
                    Definitions = new GeneDefinition[geneCount];
                    EntryIndices = new int[geneCount];
                    EvalEntryIndices = new int[geneCount];
                }
                if (catalogCount > 0)
                {
                    if (SuppressionsByIndex.Length < catalogCount)
                    {
                        SuppressionsByIndex = new float[catalogCount];
                        ActiveCountsByIndex = new int[catalogCount];
                    }
                    else
                    {
                        Array.Clear(SuppressionsByIndex, 0, catalogCount);
                        Array.Clear(ActiveCountsByIndex, 0, catalogCount);
                    }
                }
                ExtraSuppressions.Clear();
                ExtraActiveCounts.Clear();
            }
        }

        private static readonly ThreadLocal<EvalWorkspace> Workspaces = new ThreadLocal<EvalWorkspace>(() => new EvalWorkspace());

        /// <summary>
        /// ★ 修复（防Bug回归）：默认把环境压力施加给所有基因；遗传值不受影响，
        /// 环境适应突变仍可发生。可选豁免参数仅供显式需要豁免的调用使用。
        /// </summary>
        public static GenomeEvaluation Resolve(Genome genome, bool isGestating = false,
            float globalSuppression = 0f, string suppressExemptGeneId = null, IReadOnlyDictionary<string, float> additionalSuppression = null)
        {
            // ★ 适配：仅共享纯求值结果，返回值仍绑定调用者自己的基因。
            var result = GeneExpressionCache.Resolve(genome, isGestating, globalSuppression, suppressExemptGeneId, additionalSuppression);
            SexTraits.Apply(genome, result);
            return result;
        }

        internal static GenomeEvaluation ResolveUncached(Genome genome, bool isGestating, float globalSuppression, string suppressExemptGeneId, IReadOnlyDictionary<string, float> additionalSuppression)
        {
            var result = new GenomeEvaluation();
            if (genome == null) return result;

            int geneCount = genome.Genes.Count;
            if (geneCount == 0) return result;

            GeneDatabase.EnsureLoaded();
            var catalog = CompiledGeneCatalog.Current;
            int catalogCount = catalog?.Count ?? 0;

            var ws = Workspaces.Value;
            ws.Prepare(geneCount, catalogCount);

            var definitions = ws.Definitions;
            var entryIndices = ws.EntryIndices;
            var suppressionsByIndex = ws.SuppressionsByIndex;
            var extraSuppressions = ws.ExtraSuppressions;

            // 1. 处理抑制关系
            // ★ 修复（防Bug回归）：同定义的启用实例受到相同抑制，按定义累计一次，保留原累加顺序。
            for (int index = 0; index < geneCount; index++)
            {
                var gene = genome.Genes[index];
                if (!gene.Enabled) continue;

                CompiledGeneCatalog.Entry entry = null;
                GeneDefinition def;
                int entryIndex = -1;
                if (catalog != null && catalog.TryGetEntry(gene.DefinitionId, out entry))
                {
                    def = entry.Definition;
                    entryIndex = entry.Index;
                }
                else
                {
                    def = GeneDatabase.Get(gene.DefinitionId);
                }

                definitions[index] = def;
                entryIndices[index] = entryIndex;
                if (def == null) continue;

                // 如果是繁殖基因，且不在孕育期，则不产生抑制
                // ★ 修复（防Bug回归）：新增繁殖分支也遵守孕育抑制条件，未成年时不能冻结生长。
                bool onlyGestating = entry != null
                    ? entry.SuppressionOnlyWhileGestating
                    : (gene.DefinitionId == "gene_reproduction" || def.SuppressionOnlyWhileGestating);
                if (onlyGestating && !isGestating) continue;

                if (entry != null)
                {
                    var rules = entry.SuppressionRules;
                    for (int r = 0; r < rules.Length; r++)
                    {
                        var rule = rules[r];
                        float delta = gene.Value * rule.Coefficient / 1000f;
                        if (rule.TargetIndex >= 0)
                        {
                            suppressionsByIndex[rule.TargetIndex] += delta;
                        }
                        else
                        {
                            extraSuppressions.TryGetValue(rule.TargetId, out float current);
                            extraSuppressions[rule.TargetId] = current + delta;
                        }
                    }
                }
                else if (def.SuppressionRules != null)
                {
                    var rules = def.SuppressionRules;
                    for (int r = 0; r < rules.Count; r++)
                    {
                        var rule = rules[r];
                        if (rule.TargetGeneId == null) continue;
                        extraSuppressions.TryGetValue(rule.TargetGeneId, out float current);
                        extraSuppressions[rule.TargetGeneId] = current + gene.Value * rule.Coefficient / 1000f;
                    }
                }
            }

            // 2. 逐基因计算属性
            result.Genes.Capacity = geneCount;
            bool hasRequirements = false;
            var evalEntryIndices = ws.EvalEntryIndices;
            bool hasExempt = !string.IsNullOrEmpty(suppressExemptGeneId);

            for (int index = 0; index < geneCount; index++)
            {
                var gene = genome.Genes[index];
                if (!gene.Enabled) continue;
                var def = definitions[index];
                if (def == null) continue;

                int entryIndex = entryIndices[index];
                float sup = entryIndex >= 0
                    ? suppressionsByIndex[entryIndex]
                    : (extraSuppressions.TryGetValue(gene.DefinitionId, out var extraSup) ? extraSup : 0f);

                // ★ 适配：角色表达抑制只影响有效值与属性，不改写遗传值。
                float role = 0;
                if (additionalSuppression != null && additionalSuppression.TryGetValue(gene.DefinitionId, out float extra))
                {
                    role = Mathf.Max(0, extra);
                    sup += role;
                }

                bool exempt = hasExempt && string.Equals(gene.DefinitionId, suppressExemptGeneId, StringComparison.Ordinal);
                float global = exempt ? 0f : Mathf.Max(0f, globalSuppression);
                float effectiveValue = Mathf.Max(0f, gene.Value - sup - global);

                var eval = new GeneEvaluation
                {
                    Gene = gene,
                    GenomeIndex = index,
                    Definition = def,
                    State = def.ResolveState(gene),
                    // ★ 修复（防Bug回归）：面板同时显示环境抑制，保证有效值与抑制值一致。
                    SuppressionAmount = sup + global,
                    // ★ 适配：仅记录来源数值供界面解释，不额外拼接字符串或改变求值。
                    EnvironmentSuppression = global,
                    RoleSuppression = role,
                    GestatingAtEvaluation = isGestating,
                    EffectiveStrength = effectiveValue
                };

                int evalIdx = result.Genes.Count;
                evalEntryIndices[evalIdx] = entryIndex;
                if (!hasRequirements && eval.IsActive && def.RequiresGenes != null && def.RequiresGenes.Count > 0)
                    hasRequirements = true;

                result.Genes.Add(eval);
            }

            // ★ 修复（防Bug回归）：同时记录每个表达真正贡献的属性，失效基因和被同谱系替代的共有属性不能冒用实体总值。
            // ★ 新增：先整体求组合依赖，防止前置缺失时部位和行为留下半生效属性。
            if (hasRequirements)
                RemoveUnsatisfiedExpressions(result.Genes, evalEntryIndices, catalog, ws);

            result.Attributes = GeneAttributeInheritance.Accumulate(result.Genes);
            return result;
        }

        private static void RemoveUnsatisfiedExpressions(List<GeneEvaluation> evaluations, int[] evalEntryIndices, CompiledGeneCatalog catalog, EvalWorkspace ws)
        {
            var activeCountsByIndex = ws.ActiveCountsByIndex;
            var extraCounts = ws.ExtraActiveCounts;

            for (int i = 0; i < evaluations.Count; i++)
            {
                var gene = evaluations[i];
                if (!gene.IsActive) continue;
                int entryIdx = evalEntryIndices[i];
                if (entryIdx >= 0)
                {
                    activeCountsByIndex[entryIdx]++;
                }
                else
                {
                    string id = gene.Definition.Id;
                    extraCounts.TryGetValue(id, out int c);
                    extraCounts[id] = c + 1;
                }
            }

            bool changed;
            do
            {
                changed = false;
                for (int i = 0; i < evaluations.Count; i++)
                {
                    var gene = evaluations[i];
                    if (!gene.IsActive) continue;

                    int entryIdx = evalEntryIndices[i];
                    if (catalog != null && entryIdx >= 0)
                    {
                        var reqs = catalog.Entries[entryIdx].RequiresIndices;
                        for (int r = 0; r < reqs.Length; r++)
                        {
                            int reqIdx = reqs[r];
                            if (reqIdx >= 0 && activeCountsByIndex[reqIdx] > 0) continue;
                            activeCountsByIndex[entryIdx]--;
                            gene.MissingRequirements = true;
                            gene.EffectiveStrength = 0;
                            changed = true;
                            break;
                        }
                    }
                    else
                    {
                        var reqIds = gene.Definition.RequiresGenes;
                        if (reqIds == null) continue;
                        for (int r = 0; r < reqIds.Count; r++)
                        {
                            string required = reqIds[r];
                            if (required != null && extraCounts.TryGetValue(required, out int c) && c > 0) continue;
                            string id = gene.Definition.Id;
                            if (extraCounts.TryGetValue(id, out int selfCount) && selfCount > 1) extraCounts[id] = selfCount - 1;
                            else extraCounts.Remove(id);
                            gene.MissingRequirements = true;
                            gene.EffectiveStrength = 0;
                            changed = true;
                            break;
                        }
                    }
                }
            } while (changed);
        }
    }
}
