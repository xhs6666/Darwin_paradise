using System;
using System.Collections.Generic;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>★ 新增：分部位受击区域分类。</summary>
    public enum HitZone : byte
    {
        Torso = 0,
        Head = 1,          // 头部/眼/口器/触角：要害暴击 1.45x
        Armor = 2,         // 护甲/树皮甲/树干：减伤 0.65x
        Limb = 3,          // 四肢/鳍/尾：0.80x
        Storage = 4,       // 储囊/颊囊：1.00x + 震落额外储粮
        FoliageOrFruit = 5 // 叶片/树冠/果实：0.55x 血量磨损 + 1.25x 采食收益
    }

    public struct HitPartResult
    {
        public HitZone Zone;
        public string ZoneLabel;
        public float DamageMultiplier;
        public float GrazingMultiplier;
        public bool IsCritical;
    }

    /// <summary>
    /// ★ 新增：分部位命中判定器（零 GC，O(N) 局部空间最近部件匹配；无视图/AI 攻击时自动走躯干默认或按高度区段估算）。
    /// 通过静态委托由表现层注册实时 ExpressedPart 列表读取，保持 Entities 程序集不反向依赖 UI。
    /// </summary>
    public static class HitPartResolver
    {
        public static Func<DarwinEntity, IReadOnlyList<ExpressedPart>> PartsProvider;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => PartsProvider = null;

        public static HitPartResult Resolve(DarwinEntity victim, Vector3? worldHitPoint)
        {
            if (victim == null || !worldHitPoint.HasValue)
                return Make(HitZone.Torso);

            Vector3 localHit = victim.transform.InverseTransformPoint(worldHitPoint.Value);
            var parts = PartsProvider?.Invoke(victim);
            if (parts != null && parts.Count > 0)
            {
                float bestScore = float.MaxValue;
                ExpressedPart best = null;
                for (int i = 0; i < parts.Count; i++)
                {
                    var p = parts[i];
                    if (p == null) continue;
                    Vector3 diff = localHit - p.position;
                    // 按部件缩放归一化距离，避免大躯干完全吞掉小头部/獠牙的命中判定
                    float rx = Mathf.Max(0.14f, Mathf.Abs(p.scale.x) * 0.6f);
                    float ry = Mathf.Max(0.14f, Mathf.Abs(p.scale.y) * 0.6f);
                    float rz = Mathf.Max(0.14f, Mathf.Abs(p.scale.z) * 0.6f);
                    float nx = diff.x / rx, ny = diff.y / ry, nz = diff.z / rz;
                    float score = nx * nx + ny * ny + nz * nz;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = p;
                    }
                }
                if (best != null) return Make(ClassifyPart(best));
            }

            // 无部件列表时的局部空间兜底（前上方=头部/树冠，下方=肢体/树干，其余=躯干）
            bool isPlant = victim.Genes != null && victim.Genes.Capabilities.IsSessilePlant;
            if (isPlant)
                return localHit.y > 0.25f ? Make(HitZone.FoliageOrFruit) : Make(HitZone.Armor);
            if (localHit.z > 0.28f && localHit.y > -0.1f) return Make(HitZone.Head);
            if (localHit.y < -0.25f) return Make(HitZone.Limb);
            return Make(HitZone.Torso);
        }

        private static HitZone ClassifyPart(ExpressedPart part)
        {
            string pid = part.partId ?? "";
            string sid = part.slotId ?? "";
            if (sid == "head" || pid == "head_basic" || pid == "eye_basic" || pid == "mouth_basic"
                || pid == "fang_basic" || pid == "fruit_beak" || pid == "beak_scavenge" || pid == "antenna_basic" || pid == "crest_leader")
                return HitZone.Head;
            if (pid == "bark_ridge" || pid == "cover_basic" || pid == "tree_trunk_basic")
                return HitZone.Armor;
            if (pid == "storage_basic" || pid == "cheek_pouch")
                return HitZone.Storage;
            if (pid == "leaf_basic" || pid == "canopy_cone_basic" || pid == "canopy_cluster_basic"
                || pid == "herb_stem_basic" || sid.StartsWith("tree_fruit_"))
                return HitZone.FoliageOrFruit;
            if (pid == "leg_basic" || pid == "fin_basic" || pid == "fin_dorsal" || pid == "tail_basic" || pid == "limb_reach")
                return HitZone.Limb;
            return HitZone.Torso;
        }

        private static HitPartResult Make(HitZone zone) => zone switch
        {
            HitZone.Head => new HitPartResult { Zone = zone, ZoneLabel = "头部·要害", DamageMultiplier = 1.45f, GrazingMultiplier = 1.0f, IsCritical = true },
            HitZone.Armor => new HitPartResult { Zone = zone, ZoneLabel = "护甲/主干", DamageMultiplier = 0.65f, GrazingMultiplier = 0.85f, IsCritical = false },
            HitZone.Limb => new HitPartResult { Zone = zone, ZoneLabel = "肢体", DamageMultiplier = 0.80f, GrazingMultiplier = 1.0f, IsCritical = false },
            HitZone.Storage => new HitPartResult { Zone = zone, ZoneLabel = "储囊", DamageMultiplier = 1.00f, GrazingMultiplier = 1.15f, IsCritical = false },
            HitZone.FoliageOrFruit => new HitPartResult { Zone = zone, ZoneLabel = "叶冠/果实", DamageMultiplier = 0.55f, GrazingMultiplier = 1.25f, IsCritical = false },
            _ => new HitPartResult { Zone = HitZone.Torso, ZoneLabel = "躯干", DamageMultiplier = 1.00f, GrazingMultiplier = 1.0f, IsCritical = false }
        };
    }
}
