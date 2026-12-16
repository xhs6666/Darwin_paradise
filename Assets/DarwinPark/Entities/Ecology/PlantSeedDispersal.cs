using DarwinPark.Genetics;
using DarwinPark.Planet;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：植物种子与果实模拟分布器（风媒 + 坡度滚落 + 扩散半径）。
    /// 解决固着植物仅在亲本脚下原地堆叠、无法向远方陆地自然扩散的问题。
    /// </summary>
    public static class PlantSeedDispersal
    {
        public static bool TrySampleSeedLandingPosition(EntityGeneController parent, out Vector3 landingPos)
        {
            landingPos = parent != null ? parent.transform.position : Vector3.zero;
            var planet = EcologyQueries.Planet;
            if (parent == null || planet == null || planet.Data == null) return false;

            Vector3 origin = parent.transform.position;
            Vector3 up = (origin - planet.transform.position).normalized;
            Vector3 refAxis = Mathf.Abs(up.y) > 0.92f ? Vector3.right : Vector3.up;
            Vector3 t1 = Vector3.Cross(up, refAxis).normalized;
            Vector3 t2 = Vector3.Cross(up, t1).normalized;

            // 读取风媒/种子扩散半径：携带 gene_fruit_seed 时大幅扩大扩散距离（10~28m），普通草本为 5~16m
            float attrRadius = parent.GetAttribute("seedSpreadRadius");
            bool hasWindSeed = EcologyQueries.Active(parent, "gene_fruit_seed")?.State?.StateId == "wind_seed";
            float minDist = hasWindSeed ? 8f : 4.5f;
            float maxDist = attrRadius > 2f ? Mathf.Clamp(attrRadius * (hasWindSeed ? 1.35f : 1.0f), 8f, 34f) : 16f;

            // 结合星球环流盛行风方向，使种子呈真实顺风扇形分布
            Vector3 windTangent = Vector3.zero;
            var climate = PlanetClimateSystem.Instance;
            if (climate != null && climate.config != null)
            {
                Vector3 localDir = planet.transform.InverseTransformDirection(up).normalized;
                Vector3 windLocal = EarthClimateRules.Wind(localDir, climate.config);
                windTangent = Vector3.ProjectOnPlane(planet.transform.TransformDirection(windLocal), up).normalized;
            }

            var habitat = SpawnHabitatRegistry.Resolve(parent.Evaluation);
            var settings = LifeCycleSettings.Load();

            for (int attempt = 0; attempt < 8; attempt++)
            {
                float dist = Random.Range(minDist, maxDist);
                float angle = Random.Range(0f, Mathf.PI * 2f);
                Vector3 randDir = t1 * Mathf.Cos(angle) + t2 * Mathf.Sin(angle);
                // 55% 顺风偏移 + 45% 随机散射，既有风向廊道也能向四周拓殖
                Vector3 moveDir = windTangent.sqrMagnitude > 0.25f
                    ? (windTangent * 0.55f + randDir * 0.45f).normalized
                    : randDir;

                Vector3 candDir = (origin - planet.transform.position + moveDir * dist).normalized;
                Vector3 surf = EcologyQueries.Surface(planet.transform.position + candDir * (planet.radius + planet.heightScale));
                bool submerged = planet.IsSubmerged(surf);
                if (!SpawnHabitatRegistry.Allows(habitat, submerged)) continue;
                // ★ 修复（防Bug回归）：陆生固着植物种子禁止落在水线 1.2m 缓冲带内，根治“新芽落水秒死”导致的数千例无效溺亡与 GC。
                if (!submerged && parent.Capabilities.WaterBreathing <= 0f)
                {
                    if ((surf - planet.transform.position).magnitude <= planet.LocalWaterRadius(surf) + 0.6f) continue;
                    Vector3 localDir = planet.transform.InverseTransformPoint(surf).normalized;
                    if (planet.Data.Navigation != null && !EntityWaterNavigation.HasSafeShoreBuffer(planet.Data.Navigation, localDir, 1.2f)) continue;
                }

                landingPos = surf + candDir * settings.birthHeight;
                return true;
            }
            return false;
        }
    }
}
