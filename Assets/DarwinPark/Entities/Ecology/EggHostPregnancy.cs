using System;
using System.Collections.Generic;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities.Ecology
{
    [Serializable] public sealed class ForeignEggSave {public string parent,maternalName;public Genome genome;public float remaining;}
    // ★ 新增：宿主仅保存外来卵载荷，不设置宿主IsGestating，不混入宿主基因或宿主自己的孕育计时。
    public sealed class EggHostPregnancy:MonoBehaviour
    {
        private readonly List<ForeignEggSave> _eggs=new List<ForeignEggSave>();
        public int Count=>_eggs.Count;
        public static bool TryDeposit(EntityGeneController parent,Genome offspring)
        {
            // ★ 适配：副本/死亡亲本不能放卵；载荷必须已经由亲本繁殖逻辑构造，绝不回退为宿主基因。
            if(parent==null||WorldAuthority.IsReplica||!EcologyQueries.Alive(parent.GetComponent<DarwinEntity>())||offspring?.Genes==null||offspring.Genes.Count==0)return false;
            var settings=NutritionEcologySettings.Current;DarwinEntity nearest=null;float best=settings.eggHostRadius*settings.eggHostRadius;
            foreach(var host in EntityRegistry.All)
            {
                if(!EcologyQueries.Alive(host)||host.gameObject==parent.gameObject||DarwinPark.Core.OptionalComponent.Read<EggIncubation>(host)?.Incubating==true||DarwinPark.Core.OptionalComponent.Read<NutritionParasite>(host)?.Host!=null||DarwinPark.Core.OptionalComponent.Read<PopulationBehavior>(parent)?.SameGroup(host)==true||(host.GetComponent<EggHostPregnancy>()?.Count??0)>=settings.maximumEggsPerHost)continue;
                float distance=(host.transform.position-parent.transform.position).sqrMagnitude;if(distance<best){best=distance;nearest=host;}
            }
            if(nearest==null)return false;
            var pregnancy=nearest.GetComponent<EggHostPregnancy>()??nearest.gameObject.AddComponent<EggHostPregnancy>();
            var mother=parent.GetComponent<DarwinEntity>();
            pregnancy._eggs.Add(new ForeignEggSave{parent=EcologyIdentity.Of(mother),maternalName=mother.GivenName,genome=JsonUtility.FromJson<Genome>(JsonUtility.ToJson(offspring)),remaining=settings.eggIncubationSeconds/Mathf.Max(.01f,parent.GetAttribute("hatchSpeed"))});return true;
        }
        private void Update(){if(!WorldAuthority.IsReplica)Advance(ServiceLocator.TryGet<SimulationClock>(out var clock)?clock.GameDeltaTime:Time.deltaTime);}
        public void Advance(float dt)
        {
            if(dt<=0||!EcologyQueries.Alive(GetComponent<DarwinEntity>()))return;
            for(int i=_eggs.Count-1;i>=0;i--)
            {
                var egg=_eggs[i];egg.remaining=Mathf.Max(0,egg.remaining-dt);if(egg.remaining>0||!EntityPopulationLimit.CanSpawn||DarwinEntity.Spawner==null)continue;
                if(!OffspringPlacement.TryGetPosition(transform.position,false,out var point))continue;
                // ★ 适配：外来卵孵化也直接捕获生成身份，不构造全世界旧身份集合。
                var child=EntitySpawnCapture.Create(JsonUtility.FromJson<Genome>(JsonUtility.ToJson(egg.genome)),point);if(child==null)continue;
                // ★ 适配：寄生卵在成为独立实体时才进入世界出生统计。
                PopulationMaintenance.RecordBirth();
                var parent=EcologyIdentity.Find(egg.parent);
                child.MaternalName=string.IsNullOrEmpty(egg.maternalName)?parent?.GivenName:egg.maternalName;
                child.ApplyLineageName();
                if(parent!=null)AntColonyMember.OnBirth(parent.Genes,child);
                _eggs.RemoveAt(i);
            }
        }
        public List<ForeignEggSave> Capture()=>_eggs.Select(Copy).ToList();
        // ★ 修复（防Bug回归）：恢复同样深拷贝，推进运行计时不能顺带改写读入的存档/联机快照。
        public void Restore(List<ForeignEggSave> eggs)
        {_eggs.Clear();if(eggs!=null)_eggs.AddRange(eggs.Select(Copy));}
        private static ForeignEggSave Copy(ForeignEggSave egg)=>new()
        {parent=egg.parent,maternalName=egg.maternalName,genome=JsonUtility.FromJson<Genome>(JsonUtility.ToJson(egg.genome)),remaining=egg.remaining};
    }
}
