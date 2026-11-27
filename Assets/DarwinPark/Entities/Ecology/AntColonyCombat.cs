using UnityEngine;

// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：最终伤害入口执行同群识别和分工限制，玩家攻击也不能绕过工匠/王后的零战斗能力。
    public static class AntColonyCombat
    {
        public static bool CanAttack(DarwinEntity attacker,DarwinEntity target)
        {
            if(attacker==null||target==null)return true;
            if(DarwinPark.Core.OptionalComponent.Read<PopulationBehavior>(attacker)?.SameGroup(target)==true)return false;
            return AllowsOffense(attacker);
        }

        internal static bool AllowsOffense(DarwinEntity attacker)
        {
            var member=DarwinPark.Core.OptionalComponent.Read<AntColonyMember>(attacker);
            return member==null||!member.Active||member.Role==AntRole.None||IsSoldier(member);
        }
        internal static bool IsSoldier(AntColonyMember member)=>member!=null&&member.Active&&
            member.WorkingRole==AntRole.Soldier&&(!member.Young||member.EmergencyHunter);

        // ★ 修复：旧档士兵可能缺少口部伤害基因。王后授权且能行动时，分工仍提供有限的基础攻击。
        internal static float MinimumAttack(EntityGeneController genes)
        {
            var member=Simulation.ActiveSimulationBatch.Read<AntColonyMember>(genes);
            if(!IsSoldier(member)||EcologyMotion.Immobilized(genes))return 0;
            var settings=AntColonySettings.Current;
            return settings.minimumSoldierAttack*settings.Rule(AntRole.Soldier).attackMultiplier;
        }
        public static bool SettleSoldierAttack(EntityGeneController genes,DarwinEntity target,bool killed)
        {
            var member=DarwinPark.Core.OptionalComponent.Read<AntColonyMember>(genes);if(!IsSoldier(member))return false;
            // ★ 修复（防Bug回归）：尸体由死亡入口统一生成，士兵只更新巡逻状态，不能再生成第二具。
            if(killed)member.AfterKill();
            return true;
        }
    }
}
