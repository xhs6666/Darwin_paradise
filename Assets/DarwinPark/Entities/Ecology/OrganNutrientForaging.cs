using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增（基因—部件—营养一体化重构 Phase C）：
    /// 4 维特殊营养缺口轮食打分器（零 GC、零额外空间查询）。
    /// 当消费者某类特殊营养（果糖/蛋白/矿质/植化素）偏低时，对富含该营养的部件目标给予等效距离优惠，
    /// 自然驱动动物在草本、果林、猎物与矿质株间轮食，从机制底层杜绝单一物种被一直啃灭。
    /// </summary>
    public static class OrganNutrientForaging
    {
        public static float AdjustFoodDistanceSq(EntityGeneController seeker, DarwinEntity candidate, float rawDistSq)
        {
            if (seeker == null || candidate == null || candidate.Genes == null) return rawDistSq;
            var stats = seeker.GetComponent<EntityStats>();
            if (stats == null) return rawDistSq;

            Vector4 sp = stats.SpecialNutrients;
            // 计算 4 维缺口率（< 65 开始产生轮食偏好，越缺权重越高）
            float defFruit   = Mathf.Clamp01(1f - sp.x / 65f);
            float defProtein = Mathf.Clamp01(1f - sp.y / 65f);
            float defMineral = Mathf.Clamp01(1f - sp.z / 65f);
            float defPhyto   = Mathf.Clamp01(1f - sp.w / 65f);

            Vector4 yield = candidate.Genes.OrganProfile.SpecialYield;
            float match = yield.x * defFruit + yield.y * defProtein + yield.z * defMineral + yield.w * defPhyto;
            // match 越高，等效距离越短（最多缩减 45% 等效距离平方，驱动优先寻找缺口对应的食物源）
            float factor = Mathf.Clamp(1.10f - match * 0.42f, 0.55f, 1.15f);
            return rawDistSq * factor;
        }
    }
}
