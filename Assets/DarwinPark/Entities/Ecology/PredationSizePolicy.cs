using DarwinPark.Entities.Stats;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：捕食比较实际 size 数值；选目标和最终咬合都检查，猎物长大后旧目标也不能绕过限制。
    public static class PredationSizePolicy
    {
        public static bool Allows(EntityGeneController predator,DarwinEntity prey)
        {
            if(predator==null||prey==null||predator.gameObject==prey.gameObject)return false;
            // ★ 修复（防Bug回归）：体型捕食上限仅约束捕猎移动动物；固着草本与木本树木豁免体型上限，解决幼年消费者无法啃食成年草木与森林对消费者完全免疫的问题。
            if(prey.Genes!=null&&prey.Genes.Capabilities.IsSessilePlant)return true;
            var settings=EcologyBalanceSettings.Current;
            var a=predator.GetComponent<EntityStats>();var b=prey.GetComponent<EntityStats>();
            if(a==null||b==null||!a.TryGet(settings.sizeAttribute,out float own)||!b.TryGet(settings.sizeAttribute,out float other))return false;
            return AllowsValues(own,other,settings);
        }
        public static bool AllowsValues(float predatorSize,float preySize,EcologyBalanceSettings settings=null)
        {
            settings=settings??EcologyBalanceSettings.Current;
            if(float.IsNaN(predatorSize)||float.IsInfinity(predatorSize)||float.IsNaN(preySize)||float.IsInfinity(preySize)||predatorSize<settings.minimumSize||preySize<settings.minimumSize)return false;
            return preySize<=predatorSize*settings.maximumPreySizeRatio;
        }
    }
}
