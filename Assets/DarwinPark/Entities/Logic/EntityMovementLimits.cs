using DarwinPark.Entities.Stats;
using UnityEngine;

namespace DarwinPark.Entities.Logic
{
    // ★ 新增：AI、玩家与实际跳跃共用体型和上限规则，不能只限制面板数值而让刚体无限加速。
    public static class EntityMovementLimits
    {
        // ★ 调优：统一按 locomotion_settings.moveSpeedScale（0.62×）与上限 6.0 放慢整体移动节奏，新旧存档与 AI/玩家同步生效。
        public static float Speed(float value)
        {
            var settings = LocomotionSettings.Load();
            float scale = settings.moveSpeedScale > 0.05f ? settings.moveSpeedScale : 0.62f;
            return Mathf.Clamp(value * scale, 0f, settings.maximumMoveSpeed);
        }
        public static float Attribute(EntityGeneController genes,string id,float value)
        {
            // ★ 修复（防Bug回归）：演化方向决定形态，不可凭“游泳”方向禁用陆地速度或跳跃；实际能力只读取属性。
            if(id=="moveSpeed")
            {
                bool wet=Simulation.ActiveSimulationBatch.Read<Vitals.EntityEnvironmentHazard>(genes)?.IsSubmerged==true;
                if(!wet)return Speed(value);
                float swimming=genes.GetAttribute("swimSpeed");
                if(swimming<=0)
                    swimming=Simulation.ActiveSimulationBatch.Read<EntityManualControl>(genes)?.SwimmingSpeed??0;
                // ★ 修复：无游泳基因的陆生实体落水后，只要水中体力条尚未耗尽，允许以 0.55x 陆地速度应急游泳与脱困；体力耗尽后才无法移动。
                if(swimming<=0)
                {
                    var stamina=Simulation.ActiveSimulationBatch.Read<Vitals.EntityWaterStamina>(genes);
                    if(stamina!=null&&!stamina.IsExempt&&!stamina.IsExhausted)
                        swimming=value*0.55f;
                }
                return Speed(swimming);
            }
            if(id!="jumpAbility")return value;
            var settings=LocomotionSettings.Load();var stats=genes.GetComponent<EntityStats>();
            float size=stats!=null&&stats.TryGet("size",out float actual)?actual:1;
            return Mathf.Clamp(value/Mathf.Pow(Mathf.Max(settings.minimumMovementSize,size),settings.jumpSizeExponent),0,settings.maximumJumpSpeed);
        }
    }
}
