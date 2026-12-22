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

            // ★ 升级：使用连续年龄成长曲线（幼年 0.50→0.92，成年 0.92→1.05，老年动物 1.05→0.98 / 古树 1.08→1.25）消除节点跳变。
            var life = OptionalComponent.Read<EntityLifeCycle>(genes);
            float progress = life != null ? life.Progress : (genes.CurrentAge == AgeState.Infant ? 15f : genes.CurrentAge == AgeState.Elder ? 90f : 50f);
            float ageFactor = EntityAgeSizeModifiers.AgeSizeFactor(genes.CurrentAge, progress, isWoody);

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

                // ★ 新增（Phase A 储粮基因 ↔ 储囊部件联动）：真实储粮上限由烘焙后的储藏器官总容积 StorageVolume 决定。
                if (!genes.Capabilities.IsMicrobe && genes.OrganProfile.StorageVolume > 0.1f)
                {
                    float desiredStoredMax = Mathf.Clamp(45f + genes.OrganProfile.StorageVolume * 22f, 45f, 260f);
                    if (stats.TryGetMaximum("storedNutrient", out float curMaxStored) && Mathf.Abs(curMaxStored - desiredStoredMax) > 3f)
                        stats.SetMax("storedNutrient", desiredStoredMax);
                }

                // ★ 升级：按异速生长(S^1.35)与年龄曲线同步最大生命值（跳过血量寄生中的宿主，避免覆盖寄生扣上限）。
                var diseaseHost = OptionalComponent.Read<EntityDiseaseHost>(genes);
                bool healthParasitized = diseaseHost != null && diseaseHost.ActiveDiseaseId == "disease_blood_parasite";
                if (!healthParasitized && !genes.Capabilities.IsMicrobe)
                {
                    var life = OptionalComponent.Read<EntityLifeCycle>(genes);
                    float prog = life != null ? life.Progress : (genes.CurrentAge == AgeState.Infant ? 15f : genes.CurrentAge == AgeState.Elder ? 90f : 50f);
                    float desiredMaxHp;
                    if (genes.Capabilities.IsSessilePlant)
                    {
                        // ★ 修复（v14 植物被啃灭根因）：固着植物以基因评估 maxHealth（不低于 100）为基线，
                        // 仅施加温和体型/年龄缩放，防止草本被体型公式压到 35 HP 或覆写木本乔木基因血量上限。
                        float geneHp = evaluation.Attributes.TryGetValue("maxHealth", out float evalHp) && evalHp > 100f ? evalHp : 100f;
                        float plantScale = Mathf.Clamp(Mathf.Pow(targetSize, 0.35f) * Mathf.Lerp(0.85f, 1.05f, Mathf.Clamp01(prog / 60f)), 0.85f, 1.35f);
                        float floorHp = genes.CurrentAge == AgeState.Infant ? 75f : 85f;
                        desiredMaxHp = Mathf.Clamp(geneHp * plantScale, floorHp, 480f);
                    }
                    else
                    {
                        desiredMaxHp = Mathf.Clamp(100f * EntityAgeSizeModifiers.SizeMaxHealthMultiplier(targetSize) * EntityAgeSizeModifiers.AgeHealthMultiplier(genes.CurrentAge, prog), 35f, 420f);
                    }
                    if (stats.TryGetMaximum("health", out float curMaxHp) && Mathf.Abs(curMaxHp - desiredMaxHp) > 2f)
                    {
                        float hpRatio = curMaxHp > 0.01f && stats.TryGet("health", out float curHp) ? Mathf.Clamp01(curHp / curMaxHp) : 1f;
                        stats.SetMax("health", desiredMaxHp);
                        float newHp = desiredMaxHp * hpRatio;
                        if (stats.TryGet("health", out float afterHp))
                            stats.Modify("health", newHp - afterHp, false);
                    }
                }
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
