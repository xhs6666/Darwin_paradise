using System;
using System.Collections.Generic;
using UnityEngine;

namespace DarwinPark.Genetics
{
    /// <summary>
    /// ★ 新增：基于基因优先级的冲突变异解析器，以及双亲共存基因在复制时的共同下级出错变异逻辑。
    /// 优先级越高（数值越大）越先参与判定；同优先级仍按原边权重随机抽取。
    /// </summary>
    public static class PriorityMutationResolver
    {
        public static int GetPriority(string geneId)
        {
            if (string.IsNullOrEmpty(geneId)) return 0;
            var catalog = CompiledGeneCatalog.Current;
            if (catalog != null && catalog.TryGetEntry(geneId, out var entry))
                return entry.Priority;
            return GeneDatabase.Get(geneId)?.Priority ?? 0;
        }

        public static string SelectByPriority(List<GeneTreeEdge> edges, string id, string kind, float sourceValue, Genome genome)
        {
            var rng = default(DeterministicRng);
            return SelectInternal(edges, id, kind, sourceValue, genome, false, ref rng);
        }

        public static string SelectByPriority(List<GeneTreeEdge> edges, string id, string kind, float sourceValue, Genome genome, ref DeterministicRng rng)
        {
            return SelectInternal(edges, id, kind, sourceValue, genome, true, ref rng);
        }

        public static string SelectDuplicateTarget(List<GeneTreeEdge> edges, string id, float sourceValue, Genome genome)
        {
            var rng = default(DeterministicRng);
            return SelectDuplicateInternal(edges, id, sourceValue, genome, false, ref rng);
        }

        public static string SelectDuplicateTarget(List<GeneTreeEdge> edges, string id, float sourceValue, Genome genome, ref DeterministicRng rng)
        {
            return SelectDuplicateInternal(edges, id, sourceValue, genome, true, ref rng);
        }

        private static float Next01(bool useDeterministic, ref DeterministicRng rng)
            => useDeterministic ? rng.NextFloat01() : UnityEngine.Random.value;

        private static string SelectInternal(List<GeneTreeEdge> edges, string id, string kind, float sourceValue, Genome genome, bool useDeterministic, ref DeterministicRng rng)
        {
            if (edges == null || edges.Count == 0) return null;

            int minPriority = int.MaxValue;
            int maxPriority = int.MinValue;
            int count = 0;

            for (int i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                if (e.value <= 0f || !string.Equals(e.from, id, StringComparison.Ordinal) || !string.Equals(e.kind, kind, StringComparison.Ordinal))
                    continue;
                if (!GeneEvolutionRules.Allows(id, e.to, kind, sourceValue, genome))
                    continue;
                int p = GetPriority(e.to);
                if (p < minPriority) minPriority = p;
                if (p > maxPriority) maxPriority = p;
                count++;
            }

            if (count == 0) return null;

            // 无优先级冲突时走快速路径，完全保持原权重分布。
            if (minPriority == maxPriority)
                return PickWeightedAtPriority(edges, id, kind, sourceValue, genome, maxPriority, false, useDeterministic, ref rng);

            // 有优先级冲突时，按优先级从高到低依次判定。
            int current = maxPriority;
            while (current >= minPriority)
            {
                string picked = PickWeightedAtPriority(edges, id, kind, sourceValue, genome, current, true, useDeterministic, ref rng);
                if (picked != null) return picked;

                int nextLower = int.MinValue;
                for (int i = 0; i < edges.Count; i++)
                {
                    var e = edges[i];
                    if (e.value <= 0f || !string.Equals(e.from, id, StringComparison.Ordinal) || !string.Equals(e.kind, kind, StringComparison.Ordinal))
                        continue;
                    if (!GeneEvolutionRules.Allows(id, e.to, kind, sourceValue, genome))
                        continue;
                    int p = GetPriority(e.to);
                    if (p < current && p > nextLower) nextLower = p;
                }
                if (nextLower == int.MinValue) break;
                current = nextLower;
            }
            return null;
        }

        private static string PickWeightedAtPriority(List<GeneTreeEdge> edges, string id, string kind, float sourceValue, Genome genome, int priority, bool allowFallthrough, bool useDeterministic, ref DeterministicRng rng)
        {
            float sum = 0f;
            string lastAllowed = null;
            float maxChance = 0f;

            for (int i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                if (e.value <= 0f || !string.Equals(e.from, id, StringComparison.Ordinal) || !string.Equals(e.kind, kind, StringComparison.Ordinal))
                    continue;
                if (!GeneEvolutionRules.Allows(id, e.to, kind, sourceValue, genome))
                    continue;
                if (GetPriority(e.to) != priority) continue;

                float chance = GeneEvolutionRules.GetDuplicateErrorChance(id, e.to);
                if (chance > maxChance) maxChance = chance;
                sum += e.value;
                lastAllowed = e.to;
            }

            if (sum <= 0f || lastAllowed == null) return null;

            // 若该优先级层为概率触发的共同下级出错分支，未命中时允许回落到更低优先级分支。
            if (allowFallthrough && maxChance > 0f && maxChance < 1f)
            {
                if (Next01(useDeterministic, ref rng) >= maxChance)
                    return null;
            }

            float roll = Next01(useDeterministic, ref rng) * sum;
            for (int i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                if (e.value <= 0f || !string.Equals(e.from, id, StringComparison.Ordinal) || !string.Equals(e.kind, kind, StringComparison.Ordinal))
                    continue;
                if (!GeneEvolutionRules.Allows(id, e.to, kind, sourceValue, genome))
                    continue;
                if (GetPriority(e.to) != priority) continue;

                roll -= e.value;
                if (roll <= 0f) return e.to;
            }
            return lastAllowed;
        }

        private static string SelectDuplicateInternal(List<GeneTreeEdge> edges, string id, float sourceValue, Genome genome, bool useDeterministic, ref DeterministicRng rng)
        {
            if (edges == null || edges.Count == 0) return null;

            int minPriority = int.MaxValue;
            int maxPriority = int.MinValue;
            int count = 0;

            for (int i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                if (e.value <= 0f || !string.Equals(e.from, id, StringComparison.Ordinal))
                    continue;

                bool isEvolution = string.Equals(e.kind, "evolution", StringComparison.Ordinal);
                bool isSharedError = string.Equals(e.kind, "error", StringComparison.Ordinal)
                    && GeneEvolutionRules.GetDuplicateErrorChance(id, e.to) > 0f;
                if (!isEvolution && !isSharedError) continue;
                if (!GeneEvolutionRules.Allows(id, e.to, e.kind, sourceValue, genome)) continue;

                int p = GetPriority(e.to);
                if (p < minPriority) minPriority = p;
                if (p > maxPriority) maxPriority = p;
                count++;
            }

            if (count == 0) return null;

            int current = maxPriority;
            while (current >= minPriority)
            {
                // 同优先级先判概率型共同下级出错，再判正常进化分支。
                float errSum = 0f;
                float errMaxChance = 0f;
                string errLast = null;
                float evoSum = 0f;
                string evoLast = null;

                for (int i = 0; i < edges.Count; i++)
                {
                    var e = edges[i];
                    if (e.value <= 0f || !string.Equals(e.from, id, StringComparison.Ordinal)) continue;
                    if (GetPriority(e.to) != current) continue;

                    if (string.Equals(e.kind, "error", StringComparison.Ordinal))
                    {
                        float chance = GeneEvolutionRules.GetDuplicateErrorChance(id, e.to);
                        if (chance > 0f && GeneEvolutionRules.Allows(id, e.to, "error", sourceValue, genome))
                        {
                            errSum += e.value;
                            if (chance > errMaxChance) errMaxChance = chance;
                            errLast = e.to;
                        }
                    }
                    else if (string.Equals(e.kind, "evolution", StringComparison.Ordinal)
                        && GeneEvolutionRules.Allows(id, e.to, "evolution", sourceValue, genome))
                    {
                        evoSum += e.value;
                        evoLast = e.to;
                    }
                }

                if (errSum > 0f && errLast != null && Next01(useDeterministic, ref rng) < Mathf.Clamp01(errMaxChance))
                {
                    float roll = Next01(useDeterministic, ref rng) * errSum;
                    for (int i = 0; i < edges.Count; i++)
                    {
                        var e = edges[i];
                        if (e.value <= 0f || !string.Equals(e.from, id, StringComparison.Ordinal) || !string.Equals(e.kind, "error", StringComparison.Ordinal)) continue;
                        if (GetPriority(e.to) != current) continue;
                        if (GeneEvolutionRules.GetDuplicateErrorChance(id, e.to) <= 0f) continue;
                        if (!GeneEvolutionRules.Allows(id, e.to, "error", sourceValue, genome)) continue;
                        roll -= e.value;
                        if (roll <= 0f) return e.to;
                    }
                    return errLast;
                }

                if (evoSum > 0f && evoLast != null)
                {
                    float roll = Next01(useDeterministic, ref rng) * evoSum;
                    for (int i = 0; i < edges.Count; i++)
                    {
                        var e = edges[i];
                        if (e.value <= 0f || !string.Equals(e.from, id, StringComparison.Ordinal) || !string.Equals(e.kind, "evolution", StringComparison.Ordinal)) continue;
                        if (GetPriority(e.to) != current) continue;
                        if (!GeneEvolutionRules.Allows(id, e.to, "evolution", sourceValue, genome)) continue;
                        roll -= e.value;
                        if (roll <= 0f) return e.to;
                    }
                    return evoLast;
                }

                int nextLower = int.MinValue;
                for (int i = 0; i < edges.Count; i++)
                {
                    var e = edges[i];
                    if (e.value <= 0f || !string.Equals(e.from, id, StringComparison.Ordinal)) continue;
                    bool isEvolution = string.Equals(e.kind, "evolution", StringComparison.Ordinal);
                    bool isSharedError = string.Equals(e.kind, "error", StringComparison.Ordinal)
                        && GeneEvolutionRules.GetDuplicateErrorChance(id, e.to) > 0f;
                    if (!isEvolution && !isSharedError) continue;
                    if (!GeneEvolutionRules.Allows(id, e.to, e.kind, sourceValue, genome)) continue;
                    int p = GetPriority(e.to);
                    if (p < current && p > nextLower) nextLower = p;
                }
                if (nextLower == int.MinValue) break;
                current = nextLower;
            }
            return null;
        }
    }
}
