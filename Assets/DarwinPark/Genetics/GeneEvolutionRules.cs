using System;
using UnityEngine;

namespace DarwinPark.Genetics
{
    [Serializable]
    public sealed class EvolutionRequirement
    {
        public string source, target, kind;
        public float minValue, maxValue = 100;
        public bool minExclusive;
        public string[] requiredGenes = Array.Empty<string>();
        // ★ 修复（防Bug回归）：支持互斥基因约束，防止会行动实体进化或出错出自养基因。
        public string[] forbiddenGenes = Array.Empty<string>();
        // ★ 新增：亲本基因变异出更多基因（复制）时，出错转为该下级基因的概率（0~1）。
        public float duplicateErrorChance;
    }

    [Serializable]
    public sealed class GeneEvolutionRules
    {
        public EvolutionRequirement[] requirements = Array.Empty<EvolutionRequirement>();
        private static readonly object LoadLock = new object();
        private static volatile GeneEvolutionRules _cached;

        // ★ 新增：特殊演化条件独立配置；工具连线与自然变异使用相同约束，不能把寄生连到任意基因。
        public static GeneEvolutionRules Load()
        {
            var cached = _cached;
            if (cached != null) return cached;
            lock (LoadLock)
            {
                if (_cached != null) return _cached;
                var asset = Resources.Load<TextAsset>("Genetics/expansion_rules");
                if (asset == null) throw new InvalidOperationException("缺少 Genetics/expansion_rules");
                _cached = JsonUtility.FromJson<GeneEvolutionRules>(asset.text);
                return _cached;
            }
        }

        // ★ 新增：供多核批处理在主线程预热规则缓存。
        public static void Warmup() => _ = Load();

        public static bool Allows(string source, string target, string kind, float value, Genome genome = null)
        {
            var all = Load().requirements;
            bool hasRuleForTarget = false;
            for (int i = 0; i < all.Length; i++)
            {
                var r = all[i];
                if (!string.Equals(r.target, target, StringComparison.Ordinal)) continue;
                hasRuleForTarget = true;
                if (!string.Equals(r.source, source, StringComparison.Ordinal) || !string.Equals(r.kind, kind, StringComparison.Ordinal)) continue;
                if (!float.IsNaN(value))
                {
                    bool minOk = r.minExclusive ? value > r.minValue : value >= r.minValue;
                    if (!minOk || value > r.maxValue) continue;
                }
                if (genome != null && r.requiredGenes != null && r.requiredGenes.Length > 0)
                {
                    bool allPresent = true;
                    for (int reqIdx = 0; reqIdx < r.requiredGenes.Length; reqIdx++)
                    {
                        string reqId = r.requiredGenes[reqIdx];
                        bool found = false;
                        var genes = genome.Genes;
                        for (int gIdx = 0; gIdx < genes.Count; gIdx++)
                        {
                            var g = genes[gIdx];
                            if (g.Enabled && string.Equals(g.DefinitionId, reqId, StringComparison.Ordinal))
                            {
                                found = true;
                                break;
                            }
                        }
                        if (!found) { allPresent = false; break; }
                    }
                    if (!allPresent) continue;
                }
                if (genome != null && r.forbiddenGenes != null && r.forbiddenGenes.Length > 0)
                {
                    bool anyForbidden = false;
                    var genes = genome.Genes;
                    for (int fIdx = 0; fIdx < r.forbiddenGenes.Length && !anyForbidden; fIdx++)
                    {
                        string forbidId = r.forbiddenGenes[fIdx];
                        for (int gIdx = 0; gIdx < genes.Count; gIdx++)
                        {
                            var g = genes[gIdx];
                            if (g.Enabled && string.Equals(g.DefinitionId, forbidId, StringComparison.Ordinal))
                            {
                                anyForbidden = true;
                                break;
                            }
                        }
                    }
                    if (anyForbidden) continue;
                }
                return true;
            }
            return !hasRuleForTarget;
        }

        // ★ 新增：读取指定来源到目标基因在复制变异时的出错概率（由 expansion_rules.json 配置）。
        public static float GetDuplicateErrorChance(string source, string target)
        {
            var all = Load().requirements;
            for (int i = 0; i < all.Length; i++)
            {
                var r = all[i];
                if (string.Equals(r.source, source, StringComparison.Ordinal) &&
                    string.Equals(r.target, target, StringComparison.Ordinal) &&
                    r.duplicateErrorChance > 0f)
                {
                    return r.duplicateErrorChance;
                }
            }
            return 0f;
        }
    }
}
