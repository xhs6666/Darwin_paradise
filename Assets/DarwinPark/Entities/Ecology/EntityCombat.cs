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
        // ★ 新增：玩家可持续放牧与主动交互反馈事件（供 UI 毛玻璃提示订阅，解耦生态层与 UI 层）。
        public static event Action<string,bool> PlayerGrazingFeedback;
        // ★ 新增：全局受击事件（attacker, victim, hitPart, actualDamage）——统一驱动受击闪红特效与玩家准星命中反馈，确保命中必有视觉反馈。
        public static event Action<DarwinEntity,DarwinEntity,HitPartResult,float> OnHitResolved;
        public static void EmitPlayerFeedback(string text,bool isWarning)=>PlayerGrazingFeedback?.Invoke(text,isWarning);
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetEvents(){PlayerGrazingFeedback=null;OnHitResolved=null;}
        public static EntityCombat Ensure(GameObject obj)=>obj.GetComponent<EntityCombat>()??obj.AddComponent<EntityCombat>();
        // ★ 适配：手动和自主近战均按物理身体间隙判断距离。
        internal static float Gap(Vector3 attacker,Vector3 target,Collider a,Collider b)
        {
            if(a==null||b==null)return Vector3.Distance(attacker,target);
            return Vector3.Distance(a.ClosestPoint(b.bounds.center),b.ClosestPoint(a.bounds.center));
        }
        public float Receive(DarwinEntity attacker,float damage)=>Receive(attacker,damage,null);

        public float Receive(DarwinEntity attacker,float damage,Vector3? worldHitPoint)
        {
            // ★ 适配：最终入口统一同群与角色限制，手动攻击和旧目标缓存不能绕过。
            var victim=GetComponent<DarwinEntity>();
            if(!AntColonyCombat.CanAttack(attacker,victim))return 0;
            if(GetComponent<EntityGeneController>()!=null&&DarwinPark.Core.OptionalComponent.Read<CombatIntent>(this)==null)gameObject.AddComponent<CombatIntent>();
            var stats=GetComponent<EntityStats>();if(damage<=0||!stats.TryGet("health",out float hp)||hp<=0)return 0;
            var genes=GetComponent<EntityGeneController>();
            // ★ 新增：分部位命中判定（头部要害 1.45x / 护甲主干 0.65x / 肢体 0.80x / 储囊额外震落储粮 / 叶冠果实高采食低磨损）。
            var hitPart=HitPartResolver.Resolve(victim,worldHitPoint);
            float defense=DarwinPark.Core.OptionalComponent.Read<TerritoryBehavior>(this)?.Defense??0;
            var eggComp=DarwinPark.Core.OptionalComponent.Read<EggIncubation>(this);
            if(eggComp?.Incubating==true)defense+=Mathf.Max(eggComp.EggDefense,genes!=null?genes.GetAttribute("eggDefense"):0f);
            if(attacker!=null&&genes!=null)defense+=genes.Plant?.DefenseOnAttack()??0;
            // ★ 适配：木本植物（gene_woody_trunk）按木质硬度提供物理减伤；若同时结有肉质果实（fleshy_fruit），采果免除 60%（拥有伸展前肢 limb_reach 免除 85%）木质减伤。
            bool hasFleshyFruit=genes!=null&&genes.Capabilities.IsWoody&&EcologyQueries.Active(genes,"gene_fruit_seed")?.State?.StateId=="fleshy_fruit";
            var attackerProfile=attacker!=null&&attacker.Genes!=null?attacker.Genes.OrganProfile:default;
            bool attackerHasReach=attackerProfile.HasCapability(Genetics.OrganCapabilities.LimbReach);
            if(genes!=null&&genes.Capabilities.IsWoody)
            {
                float woodyDef=Mathf.Clamp(genes.GetAttribute("woodyHardness"),10f,80f)*3.5f;
                if(hasFleshyFruit)woodyDef*=attackerHasReach?0.15f:0.40f;
                defense+=woodyDef;
            }
            // ★ 新增（阶段 1.4 + Phase A/C 器官护甲与矿质门控）：树皮甲/甲壳护甲由器官烘焙系数驱动；缺矿质钙磷时护甲效能衰减 35%。
            if(genes!=null&&genes.Capabilities.IsSessilePlant&&EcologyQueries.Active(genes,"gene_bark_armor")!=null)
                defense+=Mathf.Max(0f,genes.GetAttribute("barkArmor"))*2.5f;
            if(genes!=null&&genes.OrganProfile.ArmorFactor>0f)
                defense+=genes.OrganProfile.ArmorFactor*(stats.HasNutrientDeficit(Genetics.NutrientGateFlags.LowMineral)?0.65f:1f);
            // ★ 新增（Phase A/C 獠牙破甲与蛋白门控 + 分部位伤害倍率）：
            float effectiveDamage=damage*hitPart.DamageMultiplier;
            if(attacker!=null&&attacker.Genes!=null)
            {
                if(attackerProfile.BitePierceMult>1f)defense/=attackerProfile.BitePierceMult;
                var atkStats=attacker.CachedStats;
                if(atkStats!=null&&atkStats.HasNutrientDeficit(Genetics.NutrientGateFlags.LowProtein)&&Logic.GeneCapabilities.Diet(attacker.Genes)=="hunt")
                    effectiveDamage*=0.80f;
            }
            float actual=Mathf.Min(hp,effectiveDamage/(1+Mathf.Max(0,defense)/100));
            // ★ 适配：可持续放牧保护——对固着草本/树木，优先抽取其可再生营养（含部分富余储粮）并将生命伤害大幅折减，兼顾草木再生与消费者饱腹繁衍。
            if(attacker!=null&&genes!=null&&genes.Capabilities.IsSessilePlant)
            {
                bool isPlayerControlled=attacker.Genes?.ManualControl?.IsControlled==true;
                var attackerStats=isPlayerControlled?attacker.GetComponent<EntityStats>():null;
                float playerRoom=isPlayerControlled?NutritionTransfer.Room(attackerStats):float.PositiveInfinity;
                // ★ 修复：玩家操控实体已吃饱时仍触发 OnHitResolved（0 伤无损反馈）与安心提示，彻底解决“吃饱后攻击草完全无响应”的错觉。
                if(isPlayerControlled&&playerRoom<=0.15f)
                {
                    PlayerGrazingFeedback?.Invoke("✓ 已吃饱，无需继续啃食，可安心探索或求偶",false);
                    OnHitResolved?.Invoke(attacker,victim,hitPart,0f);
                    return 0f;
                }

                bool hasRenewableNutrient=stats.TryGet("nutrient",out float plantNut)&&plantNut>4.5f;
                if(hasRenewableNutrient)
                {
                    float drainScale=ProducerConsumerCoupling.PlantGrazingDrainMultiplier;
                    float maxWanted=isPlayerControlled?Mathf.Min(8f*drainScale,playerRoom*1.25f):8f*drainScale;
                    float grazed=Mathf.Min(plantNut-4f,maxWanted);
                    stats.Modify("nutrient",-grazed,false);
                    if(!isPlayerControlled&&stats.TryGet("storedNutrient",out float plantRes)&&plantRes>3f)
                    {
                        float extra=Mathf.Min(plantRes-2f,4f*drainScale);
                        stats.Modify("storedNutrient",-extra,false);
                        grazed+=extra;
                    }
                    // ★ 新增（乔木落果补给 + Phase B 采果部件倍率）：肉质果乔木额外提供可再生落果营养，果喙/伸展前肢进一步放大采果收益，并直充生殖果糖与繁殖储粮。
                    if(hasFleshyFruit)
                    {
                        float fruitMult=attackerProfile.FruitHarvestMult>0.5f?attackerProfile.FruitHarvestMult:1f;
                        float fruitBonus=Mathf.Clamp(genes.GetAttribute("fruitProductionRate")*3.5f,1.0f,4.5f)*fruitMult;
                        grazed+=fruitBonus;
                    }
                    grazed*=hitPart.GrazingMultiplier;
                    NutritionTransfer.Digest(attacker,grazed);
                    // ★ 新增（Phase B 五维营养）：按植物器官烘焙配方补充特殊营养（草本补植化素、肉质果补生殖果糖）。
                    attacker.CachedStats?.FeedSpecial(genes.OrganProfile.SpecialYield, grazed);
                    // ★ 新增（阶段 1.2）：啃食肉质果实植物时吞入种子，消化延迟后异地排出幼苗。
                    SeedCarrier.TryIngestFromPlant(attacker,GetComponent<DarwinEntity>());
                    actual*=hasFleshyFruit?0.10f:0.20f;
                }
                else if(isPlayerControlled)
                {
                    PlayerGrazingFeedback?.Invoke("🌱 该植物嫩叶已采完，请换一株或等待再生",true);
                }

                if(stats.TryGet("maxHealth",out float maxHp)&&maxHp>0f)
                {
                    if(isPlayerControlled)
                    {
                        // ★ 新增：玩家防手滑保护——普通啃食保留固着植物至少 25% 根系血量供快速光合再生。
                        float rootFloor=maxHp*0.25f;
                        if(hp<=rootFloor)actual=0f;
                        else if(hp-actual<rootFloor)actual=Mathf.Max(0f,hp-rootFloor);
                    }
                    else if(hp<maxHp*0.35f)
                    {
                        actual=Mathf.Min(hp,actual*0.15f);
                        if(hasRenewableNutrient&&actual>=hp)actual=Mathf.Max(0f,hp-1f);
                    }
                }
            }
            stats.Modify("health",-actual);
            // ★ 新增：命中动物储囊时额外震落 12% 储粮反哺攻击者。
            if(attacker!=null&&hitPart.Zone==HitZone.Storage&&genes!=null&&!genes.Capabilities.IsSessilePlant
                &&stats.TryGet("storedNutrient",out float victimStored)&&victimStored>2f)
            {
                float spilled=Mathf.Min(victimStored*0.12f,6f);
                stats.Modify("storedNutrient",-spilled,false);
                NutritionTransfer.Digest(attacker,spilled);
                attacker.CachedStats?.FeedSpecial(genes.OrganProfile.SpecialYield,spilled);
            }
            // ★ 统一触发受击视觉反馈事件（同时驱动 EntityBodyView 闪红/暴击闪金 与 玩家准星命中提示）。
            OnHitResolved?.Invoke(attacker,victim,hitPart,actual);
            if(attacker!=null)
            {
                // ★ 新增（阶段 2.3）：体型差战斗击退——攻击者体型达到受击移动动物 1.25 倍以上时，沿地表切线施加击退冲量。
                if(actual>0f&&genes!=null&&!genes.Capabilities.IsSessilePlant&&!genes.Capabilities.IsMicrobe)
                    ApplySizeKnockback(attacker,stats);
                Attacked?.Invoke(attacker,actual);
                // ★ 新增：通知种群外交系统，触发同群 28m 内战斗单位自动反击与种群战争记录。
                PopulationDiplomacyManager.OnEntityAttacked(GetComponent<DarwinEntity>(),attacker,actual);
            }
            // ★ 适配：致死攻击先统一消化/尸体结算，其他调用者不再复制击杀营养奖励；同时按猎物器官配方补充动物蛋白/矿质。
            if(actual>=hp)
            {
                if(attacker!=null&&genes!=null&&!genes.Capabilities.IsSessilePlant)
                    attacker.CachedStats?.FeedSpecial(genes.OrganProfile.SpecialYield, 8f);
                EntityDeathSettlement.Die(GetComponent<DarwinEntity>(),attacker);
            }
            return actual;
        }

        private void ApplySizeKnockback(DarwinEntity attacker, EntityStats defenderStats)
        {
            var rb = GetComponent<Rigidbody>();
            if (rb == null || rb.isKinematic) return;
            var attackerStats = attacker.GetComponent<EntityStats>();
            if (attackerStats == null || !attackerStats.TryGet("size", out float atkSize) || !defenderStats.TryGet("size", out float defSize)) return;
            float ratio = atkSize / Mathf.Max(0.35f, defSize);
            if (ratio < 1.25f) return;

            Vector3 up = EcologyQueries.Up(transform.position);
            Vector3 push = Vector3.ProjectOnPlane(transform.position - attacker.transform.position, up);
            if (push.sqrMagnitude < 1e-4f) push = Vector3.ProjectOnPlane(attacker.transform.forward, up);
            if (push.sqrMagnitude < 1e-4f) return;

            float impulse = Mathf.Clamp((ratio - 1.0f) * 3.2f, 1.8f, 6.5f);
            rb.AddForce(push.normalized * impulse, ForceMode.VelocityChange);
        }
    }
}
