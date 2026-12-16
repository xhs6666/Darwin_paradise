using System;
using DarwinPark.Entities.Stats;
using UnityEngine;
// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：真实攻击显式携带攻击者，饥饿/气候扣血不误触发领地驱逐；收益使用实际伤害。
    [RequireComponent(typeof(EntityStats))]
    public sealed class EntityCombat : MonoBehaviour
    {
        public event Action<DarwinEntity,float> Attacked;
        public static EntityCombat Ensure(GameObject obj)=>obj.GetComponent<EntityCombat>()??obj.AddComponent<EntityCombat>();
        // ★ 适配：手动和自主近战均按物理身体间隙判断距离。
        internal static float Gap(Vector3 attacker,Vector3 target,Collider a,Collider b)
        {
            if(a==null||b==null)return Vector3.Distance(attacker,target);
            return Vector3.Distance(a.ClosestPoint(b.bounds.center),b.ClosestPoint(a.bounds.center));
        }
        public float Receive(DarwinEntity attacker,float damage)
        {
            // ★ 适配：最终入口统一同群与角色限制，手动攻击和旧目标缓存不能绕过。
            if(!AntColonyCombat.CanAttack(attacker,GetComponent<DarwinEntity>()))return 0;
            if(GetComponent<EntityGeneController>()!=null&&DarwinPark.Core.OptionalComponent.Read<CombatIntent>(this)==null)gameObject.AddComponent<CombatIntent>();
            var stats=GetComponent<EntityStats>();if(damage<=0||!stats.TryGet("health",out float hp)||hp<=0)return 0;
            var genes=GetComponent<EntityGeneController>();
            float defense=DarwinPark.Core.OptionalComponent.Read<TerritoryBehavior>(this)?.Defense??0;
            var eggComp=DarwinPark.Core.OptionalComponent.Read<EggIncubation>(this);
            if(eggComp?.Incubating==true)defense+=Mathf.Max(eggComp.EggDefense,genes!=null?genes.GetAttribute("eggDefense"):0f);
            if(attacker!=null&&genes!=null)defense+=genes.Plant?.DefenseOnAttack()??0;
            // ★ 适配：木本植物（gene_woody_trunk）按木质硬度提供 40%~75% 物理减伤，防止草食动物 5 秒内啃死成年乔木。
            if(genes!=null&&genes.Capabilities.IsWoody)
                defense+=Mathf.Clamp(genes.GetAttribute("woodyHardness"),12f,90f)*3.5f;
            float actual=Mathf.Min(hp,damage/(1+Mathf.Max(0,defense)/100));
            // ★ 适配：可持续放牧保护——对固着草本/树木，优先抽取其可再生营养（含部分富余储粮）并将生命伤害大幅折减，兼顾草木再生与消费者饱腹繁衍。
            if(attacker!=null&&genes!=null&&genes.Capabilities.IsSessilePlant)
            {
                bool hasRenewableNutrient=stats.TryGet("nutrient",out float plantNut)&&plantNut>4.5f;
                if(hasRenewableNutrient)
                {
                    float drainScale=ProducerConsumerCoupling.PlantGrazingDrainMultiplier;
                    float grazed=Mathf.Min(plantNut-4f,8f*drainScale);
                    stats.Modify("nutrient",-grazed,false);
                    if(stats.TryGet("storedNutrient",out float plantRes)&&plantRes>3f)
                    {
                        float extra=Mathf.Min(plantRes-2f,4f*drainScale);
                        stats.Modify("storedNutrient",-extra,false);
                        grazed+=extra;
                    }
                    NutritionTransfer.Digest(attacker,grazed);
                    actual*=0.20f;
                }
                if(stats.TryGet("maxHealth",out float maxHp)&&maxHp>0f&&hp<maxHp*0.35f)
                {
                    actual=Mathf.Min(hp,actual*0.15f);
                    if(hasRenewableNutrient&&actual>=hp)actual=Mathf.Max(0f,hp-1f);
                }
            }
            stats.Modify("health",-actual);
            if(attacker!=null)
            {
                Attacked?.Invoke(attacker,actual);
                // ★ 新增：通知种群外交系统，触发同群 28m 内战斗单位自动反击与种群战争记录。
                PopulationDiplomacyManager.OnEntityAttacked(GetComponent<DarwinEntity>(),attacker,actual);
            }
            // ★ 适配：致死攻击先统一消化/尸体结算，其他调用者不再复制击杀营养奖励。
            if(actual>=hp)EntityDeathSettlement.Die(GetComponent<DarwinEntity>(),attacker);
            return actual;
        }
    }
}
