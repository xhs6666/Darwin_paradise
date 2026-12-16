using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities
{
    /// <summary>
    /// ★ 新增：动态体型与视觉缩放同步系统。
    /// 根据实体基因组（生长/储能/木本/运动/异养基因表达与个体差异）及当前年龄阶段计算真实体型，
    /// 同步写入 EntityStats["size"]、Evaluation["sys_size"] 与 Transform.localScale，
    /// 彻底解决所有实体体型恒定 1.0、部件大小固定一致的问题。
    /// </summary>
    public static class EntityBodySizeSystem
    {
        private const float MinSize = 0.45f;
        private const float MaxSize = 3.0f;

        public static float ComputeTargetSize(EntityGeneController genes, GenomeEvaluation evaluation)
        {
            if (genes == null || genes.Genome == null || evaluation == null) return 1f;

            float growthFactor = 1f;
            float storageFactor = 1f;
            float roleFactor = 1f;
            bool isWoody = false;

            uint hash = 2166136261u;
            var list = evaluation.Genes;
            for (int i = 0; i < list.Count; i++)
            {
                var ge = list[i];
                if (ge == null || !ge.IsActive || ge.Definition == null) continue;
                string id = ge.Definition.Id;
                float val = ge.Gene != null ? Mathf.Clamp(ge.Gene.Value, 0f, 100f) : 50f;
                unchecked
                {
                    hash = (hash ^ (uint)Mathf.RoundToInt(val * 10f)) * 16777619u;
                    hash = (hash ^ (uint)id.GetHashCode()) * 16777619u;
                }

                if (id == "gene_growth")
                    growthFactor = Mathf.Lerp(0.76f, 1.44f, val / 100f);
                else if (id == "gene_storage")
                    storageFactor = Mathf.Lerp(0.92f, 1.18f, val / 100f);
                else if (id == "gene_woody_trunk")
                {
                    isWoody = true;
                    roleFactor = Mathf.Max(roleFactor, Mathf.Lerp(1.25f, 1.85f, val / 100f));
                }
                else if (id == "gene_heterotrophy" || id == "gene_locomotion")
                    roleFactor = Mathf.Max(roleFactor, Mathf.Lerp(0.90f, 1.24f, val / 100f));
            }

            // 确定性个体骨架微调（±12%），避免同模板同代个体呈现完全克隆的固定尺寸
            float microVar = 0.88f + ((hash & 0xFFFFu) / 65535f) * 0.24f;

            float ageFactor = genes.CurrentAge switch
            {
                AgeState.Infant => 0.62f,
                AgeState.Elder => isWoody ? 1.16f : 1.08f,
                _ => 1.00f
            };

            return Mathf.Clamp(growthFactor * storageFactor * roleFactor * microVar * ageFactor, MinSize, MaxSize);
        }

        public static void Sync(EntityGeneController genes, GenomeEvaluation evaluation)
        {
            if (genes == null || evaluation == null) return;
            float targetSize = ComputeTargetSize(genes, evaluation);

            var stats = genes.GetComponent<EntityStats>();
            if (stats != null)
            {
                if (!stats.TryGet("size", out float current) || Mathf.Abs(current - targetSize) > 0.01f)
                    stats.Modify("size", targetSize - current, false);
            }

            evaluation.Attributes["sys_size"] = targetSize;

            // 孵化中的卵保持蛋形缩放，避免覆盖 EggIncubation 的蛋体比例
            var egg = OptionalComponent.Read<EggIncubation>(genes);
            if (egg != null && egg.Incubating) return;

            float visualScale = Mathf.Clamp(Mathf.Pow(targetSize, 0.72f), 0.55f, 2.25f);
            Vector3 desired = new Vector3(visualScale, visualScale, visualScale);
            if ((genes.transform.localScale - desired).sqrMagnitude > 0.0004f)
                genes.transform.localScale = desired;
        }
    }
}
