using System;
using System.Collections.Generic;
using System.Threading;
using DarwinPark.Genetics;

namespace DarwinPark.Entities.Stats
{
    public static class EntityAttributeProcessor
    {
        // ★ 新增：工作线程本地可复用缓冲，彻底消除 5 段 LINQ 查询与每实体临时列表/哈希表分配。
        private sealed class ProcessorWorkspace
        {
            public readonly HashSet<string> SeenLocomotionIds = new HashSet<string>(StringComparer.Ordinal);
            public readonly HashSet<AttributeLinkage> SeenLocomotionLinkages = new HashSet<AttributeLinkage>();
            public readonly List<AttributeLinkage> AddLinks = new List<AttributeLinkage>(16);
            public readonly List<AttributeLinkage> MulDivLinks = new List<AttributeLinkage>(16);
            public readonly List<AttributeLinkage> OverrideLinks = new List<AttributeLinkage>(8);
            public readonly List<AttributeLinkage> LocAddLinks = new List<AttributeLinkage>(8);
            public readonly List<AttributeLinkage> LocMulDivLinks = new List<AttributeLinkage>(8);
            public readonly List<AttributeLinkage> LocOverrideLinks = new List<AttributeLinkage>(4);

            public void Clear()
            {
                SeenLocomotionIds.Clear();
                SeenLocomotionLinkages.Clear();
                AddLinks.Clear();
                MulDivLinks.Clear();
                OverrideLinks.Clear();
                LocAddLinks.Clear();
                LocMulDivLinks.Clear();
                LocOverrideLinks.Clear();
            }

            public static void Bucket(in AttributeLinkage link, List<AttributeLinkage> add, List<AttributeLinkage> mulDiv, List<AttributeLinkage> ovr)
            {
                if (link.mode == "Add") add.Add(link);
                else if (link.mode == "Multiply" || link.mode == "Divide") mulDiv.Add(link);
                else if (link.mode == "Override") ovr.Add(link);
            }
        }

        private static readonly ThreadLocal<ProcessorWorkspace> Workspaces = new ThreadLocal<ProcessorWorkspace>(() => new ProcessorWorkspace());

        public static Dictionary<string, float> Process(
            Dictionary<string, float> baseAttributes,
            List<GeneEvaluation> activeGenes,
            AgeState ageState,
            float size,
            bool isGestating)
        {
            var finalAttrs = new Dictionary<string, float>(baseAttributes);
            ProcessInto(finalAttrs, activeGenes, ageState, size, isGestating);
            return finalAttrs;
        }

        // ★ 新增：零额外外层字典拷贝的重载，供纯计算流水线原地写入目标属性表。
        internal static void ProcessInto(
            Dictionary<string, float> finalAttrs,
            List<GeneEvaluation> activeGenes,
            AgeState ageState,
            float size,
            bool isGestating)
        {
            // ================= 1. 注入系统级虚拟属性 =================
            float ageMult = ageState switch
            {
                AgeState.Infant => 0.5f,
                AgeState.Adult => 1.2f,
                AgeState.Elder => 0.8f,
                _ => 1.0f
            };
            finalAttrs["sys_age_mult"] = ageMult;
            finalAttrs["sys_size"] = size;
            finalAttrs["sys_gestating"] = isGestating ? 1f : 0f;

            var ws = Workspaces.Value;
            ws.Clear();

            // ================= 2. 单遍注入激活基因并分桶收集联动规则 =================
            // ★ 修复（防Bug回归）：行动谱系继承的体型联动只执行一次，不能因行动、领地、种群共存反复除体型或叠加攻击。
            // 行动谱系规则先暂存再按原顺序合并到非行动规则之后，确保覆盖/乘算顺序与原版完全一致。
            for (int i = 0; i < activeGenes.Count; i++)
            {
                var eval = activeGenes[i];
                if (!eval.IsActive || eval.Definition == null) continue;

                var def = eval.Definition;
                bool isLocomotion = GeneAttributeInheritance.Applies(def);

                if (!string.IsNullOrEmpty(def.Id))
                {
                    finalAttrs[def.Id] = 1f;
                    if (isLocomotion)
                    {
                        var lineage = GeneAttributeInheritance.Lineage(def);
                        for (int a = 0; a < lineage.Count; a++)
                        {
                            var ancestor = lineage[a];
                            finalAttrs[ancestor.Id] = 1f;
                            if (ws.SeenLocomotionIds.Add(ancestor.Id) && ancestor.Linkages != null)
                            {
                                var links = ancestor.Linkages;
                                for (int l = 0; l < links.Count; l++)
                                {
                                    var link = links[l];
                                    if (ws.SeenLocomotionLinkages.Add(link))
                                        ProcessorWorkspace.Bucket(in link, ws.LocAddLinks, ws.LocMulDivLinks, ws.LocOverrideLinks);
                                }
                            }
                        }
                        continue;
                    }
                }

                if (!isLocomotion && def.Linkages != null)
                {
                    var links = def.Linkages;
                    for (int l = 0; l < links.Count; l++)
                        ProcessorWorkspace.Bucket(links[l], ws.AddLinks, ws.MulDivLinks, ws.OverrideLinks);
                }
            }

            if (ws.LocAddLinks.Count > 0) ws.AddLinks.AddRange(ws.LocAddLinks);
            if (ws.LocMulDivLinks.Count > 0) ws.MulDivLinks.AddRange(ws.LocMulDivLinks);
            if (ws.LocOverrideLinks.Count > 0) ws.OverrideLinks.AddRange(ws.LocOverrideLinks);

            // ================= 3. 按优先级执行联动 =================
            // 优先级：Add (加算) -> Multiply/Divide (乘除) -> Override (覆盖归零/锁定)

            // 3.1 先执行所有加算
            for (int i = 0; i < ws.AddLinks.Count; i++)
            {
                var link = ws.AddLinks[i];
                if (!finalAttrs.TryGetValue(link.sourceAttributeId, out float sourceVal)) continue;
                finalAttrs.TryGetValue(link.targetAttributeId, out float priorVal);
                finalAttrs[link.targetAttributeId] = priorVal + sourceVal * link.factor;
            }

            // 3.2 再执行所有乘除算
            for (int i = 0; i < ws.MulDivLinks.Count; i++)
            {
                var link = ws.MulDivLinks[i];
                if (!finalAttrs.TryGetValue(link.sourceAttributeId, out float sourceVal)) continue;
                if (!finalAttrs.TryGetValue(link.targetAttributeId, out float targetVal)) continue;

                float effectVal = sourceVal * link.factor;
                if (link.mode == "Multiply")
                {
                    // ★ 修复：允许乘数为 0
                    finalAttrs[link.targetAttributeId] = targetVal * effectVal;
                }
                else if (effectVal > 0.01f)
                {
                    finalAttrs[link.targetAttributeId] = targetVal / effectVal;
                }
            }

            // 3.3 ★ 核心修复：最后执行所有覆盖（强制归零/改变）
            for (int i = 0; i < ws.OverrideLinks.Count; i++)
            {
                var link = ws.OverrideLinks[i];
                if (!finalAttrs.TryGetValue(link.sourceAttributeId, out float sourceVal)) continue;
                // 直接覆盖，完全无视前面加了多少
                finalAttrs[link.targetAttributeId] = sourceVal * link.factor;
            }
        }
    }
}
