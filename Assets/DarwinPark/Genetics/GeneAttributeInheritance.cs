using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace DarwinPark.Genetics
{
    // ★ 修复（防Bug回归）：行动谱系的共有能力只表达一次；进化基因保留专属属性，单独存在时仍继承基础行动能力。
    public static class GeneAttributeInheritance
    {
        private sealed class PreparedSnapshot
        {
            public readonly Dictionary<string, IReadOnlyList<GeneDefinition>> Chains = new Dictionary<string, IReadOnlyList<GeneDefinition>>();
            public readonly Dictionary<string, IReadOnlyList<AttributeCurve>> Curves = new Dictionary<string, IReadOnlyList<AttributeCurve>>();
            public readonly Dictionary<string, string> FamilyRoots = new Dictionary<string, string>();
        }

        // ★ 新增：每个工作线程独立复用的累加缓冲，消除 LINQ GroupBy/SelectMany/OrderBy 分配并保证线程安全。
        private sealed class AccumulateWorkspace
        {
            public readonly List<string> FamilyRoots = new List<string>(8);
            public readonly List<List<GeneEvaluation>> Families = new List<List<GeneEvaluation>>(8);
            public readonly List<string> AttrNames = new List<string>(16);
            public readonly HashSet<string> SeenAttrs = new HashSet<string>(StringComparer.Ordinal);

            public void Reset(int familyCount)
            {
                FamilyRoots.Clear();
                AttrNames.Clear();
                SeenAttrs.Clear();
                for (int i = 0; i < Families.Count; i++) Families[i].Clear();
            }

            public List<GeneEvaluation> GetOrCreateFamily(string rootId)
            {
                for (int i = 0; i < FamilyRoots.Count; i++)
                {
                    if (string.Equals(FamilyRoots[i], rootId, StringComparison.Ordinal))
                        return Families[i];
                }
                FamilyRoots.Add(rootId);
                int idx = FamilyRoots.Count - 1;
                while (Families.Count <= idx) Families.Add(new List<GeneEvaluation>(4));
                return Families[idx];
            }
        }

        private static volatile PreparedSnapshot _snapshot = new PreparedSnapshot();
        private static readonly ThreadLocal<AccumulateWorkspace> Workspaces = new ThreadLocal<AccumulateWorkspace>(() => new AccumulateWorkspace());

        public static bool Applies(GeneDefinition definition) => definition != null && definition.Category == GeneCategory.Locomotion;

        public static IReadOnlyList<GeneDefinition> Lineage(GeneDefinition definition)
        {
            var snap = _snapshot;
            if (snap.Chains.TryGetValue(definition.Id, out var chain)) return chain;
            return new[] { definition };
        }

        public static void Prepare(IReadOnlyDictionary<string, GeneDefinition> definitions)
        {
            var next = new PreparedSnapshot();
            var rawChains = new Dictionary<string, List<GeneDefinition>>();

            foreach (var definition in definitions.Values.Where(Applies))
            {
                var chain = new List<GeneDefinition>();
                var seen = new HashSet<string>();
                var current = definition;
                while (current != null && seen.Add(current.Id))
                {
                    chain.Add(current);
                    string parent = !string.IsNullOrEmpty(current.ParentGeneId) ? current.ParentGeneId : current.BaseGeneId;
                    current = !string.IsNullOrEmpty(parent) && definitions.TryGetValue(parent, out var ancestor) && Applies(ancestor) ? ancestor : null;
                }
                rawChains[definition.Id] = chain;
                next.Chains[definition.Id] = chain.ToArray();
                next.FamilyRoots[definition.Id] = chain[chain.Count - 1].Id;
            }

            // 兼容旧世界的重复曲线，仅规范运行定义，不覆盖存档和用户的原始配置文件。
            foreach (var pair in rawChains.OrderBy(p => p.Value.Count))
            {
                var definition = pair.Value[0];
                var inherited = new Dictionary<string, AttributeCurve>();
                for (int i = pair.Value.Count - 1; i >= 1; i--)
                {
                    var ancestor = pair.Value[i];
                    foreach (var curve in ancestor.AttributeCurves) inherited[curve.attributeId] = curve;
                }
                definition.AttributeCurves.RemoveAll(c => inherited.ContainsKey(c.attributeId));
                foreach (var curve in definition.AttributeCurves) inherited[curve.attributeId] = curve;
                next.Curves[definition.Id] = inherited.Values.ToArray();
            }

            _snapshot = next;
        }

        private static IReadOnlyList<AttributeCurve> Effective(PreparedSnapshot snap, GeneDefinition definition)
            => snap.Curves.TryGetValue(definition.Id, out var curves) ? curves : definition.AttributeCurves;

        private static bool HasAttribute(IReadOnlyList<AttributeCurve> curves, string attributeId)
        {
            for (int i = 0; i < curves.Count; i++)
            {
                if (string.Equals(curves[i].attributeId, attributeId, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static AttributeCurve FindCurve(IReadOnlyList<AttributeCurve> curves, string attributeId)
        {
            for (int i = 0; i < curves.Count; i++)
            {
                if (string.Equals(curves[i].attributeId, attributeId, StringComparison.Ordinal)) return curves[i];
            }
            return default;
        }

        public static Dictionary<string, float> Accumulate(List<GeneEvaluation> genes)
        {
            var result = new Dictionary<string, float>();
            if (genes == null || genes.Count == 0) return result;

            var snap = _snapshot;
            var ws = Workspaces.Value;
            ws.Reset(0);

            for (int i = 0; i < genes.Count; i++)
            {
                var gene = genes[i];
                if (!gene.IsActive || gene.Definition == null) continue;

                if (!Applies(gene.Definition))
                {
                    var own = gene.Definition.AttributeCurves;
                    float t = Mathf.Clamp01(gene.EffectiveStrength / 100f);
                    float copy = gene.Gene.CopyStrength;
                    for (int c = 0; c < own.Count; c++)
                    {
                        var curve = own[c];
                        float value = Mathf.Lerp(curve.minValue, curve.maxValue, t) * copy;
                        gene.AttributeContributions[curve.attributeId] = value;
                        result.TryGetValue(curve.attributeId, out float prior);
                        result[curve.attributeId] = prior + value;
                    }
                }
                else
                {
                    string rootId = snap.FamilyRoots.TryGetValue(gene.Definition.Id, out var r) ? r : gene.Definition.Id;
                    ws.GetOrCreateFamily(rootId).Add(gene);
                }
            }

            for (int f = 0; f < ws.FamilyRoots.Count; f++)
            {
                var family = ws.Families[f];
                if (family.Count == 0) continue;

                ws.AttrNames.Clear();
                ws.SeenAttrs.Clear();
                for (int m = 0; m < family.Count; m++)
                {
                    var eff = Effective(snap, family[m].Definition);
                    for (int c = 0; c < eff.Count; c++)
                    {
                        string attr = eff[c].attributeId;
                        if (ws.SeenAttrs.Add(attr)) ws.AttrNames.Add(attr);
                    }
                }

                for (int a = 0; a < ws.AttrNames.Count; a++)
                {
                    string attribute = ws.AttrNames[a];
                    GeneEvaluation ownOwner = null;
                    GeneEvaluation effOwner = null;

                    for (int m = 0; m < family.Count; m++)
                    {
                        var candidate = family[m];
                        var def = candidate.Definition;
                        if (HasAttribute(def.AttributeCurves, attribute))
                        {
                            if (ownOwner == null ||
                                def.Tier < ownOwner.Definition.Tier ||
                                (def.Tier == ownOwner.Definition.Tier && string.CompareOrdinal(def.Id, ownOwner.Definition.Id) < 0))
                            {
                                ownOwner = candidate;
                            }
                        }
                        if (ownOwner == null && HasAttribute(Effective(snap, def), attribute))
                        {
                            if (effOwner == null ||
                                def.Tier > effOwner.Definition.Tier ||
                                (def.Tier == effOwner.Definition.Tier && string.CompareOrdinal(def.Id, effOwner.Definition.Id) < 0))
                            {
                                effOwner = candidate;
                            }
                        }
                    }

                    var owner = ownOwner ?? effOwner;
                    if (owner == null) continue;
                    string ownerId = owner.Definition.Id;

                    // 同一种基因的复制仍保留 CopyStrength；不同进化类型不重复叠加共有属性。
                    for (int m = 0; m < family.Count; m++)
                    {
                        var gene = family[m];
                        if (!string.Equals(gene.Definition.Id, ownerId, StringComparison.Ordinal)) continue;
                        var curve = FindCurve(Effective(snap, gene.Definition), attribute);
                        float value = Mathf.Lerp(curve.minValue, curve.maxValue, Mathf.Clamp01(gene.EffectiveStrength / 100f)) * gene.Gene.CopyStrength;
                        gene.AttributeContributions[curve.attributeId] = value;
                        result.TryGetValue(curve.attributeId, out float prior);
                        result[curve.attributeId] = prior + value;
                    }
                }
            }

            return result;
        }
    }
}
