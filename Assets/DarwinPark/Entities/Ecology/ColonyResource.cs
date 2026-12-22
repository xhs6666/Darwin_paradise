using System;
using System.Collections.Generic;
using System.Linq;
using DarwinPark.Entities.Stats;
using UnityEngine;

// ★ 适配：降低获取速度时只扣实际转移量，避免营养凭空损失。
namespace DarwinPark.Entities.Ecology
{
    // ★ 适配：通用能量块独立于育幼/成年专用补给，旧存档枚举编号保持不变。
    public enum ColonyResourceKind { Corpse,Nursery,Supply,Energy }
    [Serializable] public sealed class ColonyResourceSave
    {
        public string sourceName;public float sourceSize;
        public CorpseEntityRecord source; // ★ 新增：旧尸体可缺省，新尸体保留生前只读信息。
        public string id,group,claim;public ColonyResourceKind kind;public Vector3 local,scale;public float energy;
        // ★ 新增：果实/资源防御与营养属性（果实外壳防御与基础营养价值）。
        public float defense,nutrient;
    }
    // ★ 新增：尸体与能量块是独立世界物件；能量只能由尸体/被搬运植株转换，不能重复领取击杀奖励。
    public sealed class ColonyResource : MonoBehaviour
    {
        private static readonly List<ColonyResource> ResourcesInWorld=new List<ColonyResource>();
        private static readonly Dictionary<string,ColonyResource> ById=new Dictionary<string,ColonyResource>();
        // ★ 新增（阶段 3.2 对象池）：复用高频短命尸体物件与静态 MaterialPropertyBlock，消除数千次 CreatePrimitive/Destroy 与材质块 GC。
        private static readonly Stack<ColonyResource> CorpsePool=new Stack<ColonyResource>(64);
        private static readonly MaterialPropertyBlock SharedBlock=new MaterialPropertyBlock();
        private const int MaxPooledCorpses=128;
        private static Material _material;private ColonyResourcePresentation _presentation;
        public ColonyResourceSave State {get;private set;}
        // ★ 适配：食腐只读领取状态；资源归属与独占状态共用同一判断。
        public bool HasLiveClaim=>ColonyCorpseAccess.HasLiveClaim(this);
        public static IEnumerable<ColonyResource> All=>ResourcesInWorld.Where(r=>r!=null&&r.isActiveAndEnabled&&r.State.energy>0);
        public static ColonyResource Find(string id)=>!string.IsNullOrEmpty(id)&&ById.TryGetValue(id,out var resource)&&resource!=null&&resource.isActiveAndEnabled&&resource.State.energy>0?resource:null;
        // ★ 适配：出生、读档和启停同步维护能量块索引，资源尚未绑定State时由Create补登记。
        private void OnEnable(){if(!ResourcesInWorld.Contains(this))ResourcesInWorld.Add(this);if(State!=null){ById[State.id]=this;ColonyFoodSources.Register(this);ResourceCoordinates.Observe(this);CorpseInstanceRenderer.Register(this);}}
        private void OnDisable(){CorpseInstanceRenderer.Remove(this);ResourcesInWorld.Remove(this);ColonyFoodSources.Remove(this);ResourceCoordinates.Remove(this);if(State!=null)ById.Remove(State.id);}
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] private static void Reset(){ResourcesInWorld.Clear();ById.Clear();CorpsePool.Clear();_material=null;}
        public static float Biomass(DarwinEntity entity)
        {
            var settings=AntColonySettings.Current;var stats=entity.GetComponent<EntityStats>();stats.TryGet("size",out float size);stats.TryGet("nutrient",out float food);stats.TryGet("storedNutrient",out float reserve);
            return Mathf.Max(settings.minimumBiomass,size*settings.biomassPerSize+Mathf.Max(0,food)+Mathf.Max(0,reserve));
        }
        public static ColonyResource LeaveCorpse(DarwinEntity victim,string group)
        {
            // ★ 适配：尸体保存可核实的生前名称与体型，旧尸体允许缺省，不生成虚假的活体基因。
            victim.GetComponent<EntityStats>().TryGet("size",out float size);
            return Create(new ColonyResourceSave{source=CorpseEntityRecord.Capture(victim),sourceName=victim.DisplayName,sourceSize=size,id=Guid.NewGuid().ToString("N"),group=group,kind=ColonyResourceKind.Corpse,
                local=EcologyQueries.ToLocal(victim.transform.position),scale=victim.transform.lossyScale,energy=Biomass(victim)});
        }
        public static ColonyResource Create(ColonyResourceSave data)
        {
            data.source=CorpseEntityRecord.Normalize(data.source);
            if(data.kind==ColonyResourceKind.Corpse)
            {
                while(CorpsePool.Count>0)
                {
                    var pooled=CorpsePool.Pop();
                    if(pooled==null)continue;
                    if(EcologyQueries.Planet!=null&&pooled.transform.parent!=EcologyQueries.Planet.transform)
                        pooled.transform.SetParent(EcologyQueries.Planet.transform,false);
                    pooled.transform.position=EcologyQueries.ToWorld(data.local);
                    pooled.transform.localScale=data.scale;
                    pooled.State=data;
                    pooled.gameObject.SetActive(true);
                    pooled._presentation?.Align();
                    return pooled;
                }
            }
            var obj=GameObject.CreatePrimitive(data.kind==ColonyResourceKind.Corpse?PrimitiveType.Sphere:PrimitiveType.Cube);
            obj.name=data.kind==ColonyResourceKind.Corpse?"可搬运尸体":data.kind==ColonyResourceKind.Energy?"能量块":"种群能量块";
            var collider=obj.GetComponent<Collider>();collider.enabled=false;Destroy(collider);
            if(EcologyQueries.Planet!=null)obj.transform.SetParent(EcologyQueries.Planet.transform,false);
            obj.transform.position=EcologyQueries.ToWorld(data.local);obj.transform.localScale=data.kind==ColonyResourceKind.Corpse?data.scale:Vector3.one*AntColonySettings.Current.energyBlockSize;
            if(_material==null)
            {
                var shader=Shader.Find("Universal Render Pipeline/Lit")??Shader.Find("Standard");
                if(shader==null)throw new InvalidOperationException("能量块缺少可用材质 Shader");
                _material=new Material(shader){name="Colony Resource",enableInstancing=DarwinPark.Core.SimulationOptimization.Current.resourceInstancing};_material.EnableKeyword("_EMISSION");
            }
            var renderer=obj.GetComponent<Renderer>();renderer.sharedMaterial=_material;SharedBlock.Clear();
            ColorUtility.TryParseHtmlString(AntColonySettings.Current.energyColor,out var energy);
            var color=data.kind==ColonyResourceKind.Corpse?new Color(.28f,.25f,.2f):energy;
            SharedBlock.SetColor("_BaseColor",color);SharedBlock.SetColor("_Color",color);SharedBlock.SetColor("_EmissionColor",data.kind==ColonyResourceKind.Corpse?Color.black:energy*AntColonySettings.Current.glowIntensity);renderer.SetPropertyBlock(SharedBlock);
            if(data.kind!=ColonyResourceKind.Corpse)
            {var light=obj.AddComponent<Light>();light.type=LightType.Point;light.color=energy;light.intensity=AntColonySettings.Current.glowIntensity;light.range=AntColonySettings.Current.glowRange;light.shadows=LightShadows.None;}
            var resource=obj.AddComponent<ColonyResource>();resource.State=data;ById[data.id]=resource;
            // ★ 适配：统一资源坐标索引在State绑定后登记。
            ColonyFoodSources.Register(resource);ResourceCoordinates.Observe(resource);
            // ★ 适配：尸体增加无碰撞的明确标记；右键几何拾取不增加物理负担。
            if(data.kind==ColonyResourceKind.Corpse){resource._presentation=obj.AddComponent<ColonyResourcePresentation>();resource._presentation.Build();CorpseInstanceRenderer.Register(resource);}
            // ★ 适配：仅能量块挂载等级外观，尸体保留原标记；按剩余能量恢复等级。
            else obj.AddComponent<EnergyBlockGradeVisual>().Refresh();return resource;
        }
        public bool Claim(AntColonyMember worker)
        {
            // ★ 修复（防Bug回归）：中立/灭绝种群遗留尸体也能搬运，不能仅接收自己士兵标记的尸体。
            if(!ColonyCorpseAccess.Available(this,worker))return false;
            // ★ 适配：同一工匠继续领取已有目标时，资源所有权和位置索引无需重复登记。
            if(State.claim==worker.Id&&State.group==worker.GroupId)return true;
            if(!string.IsNullOrEmpty(State.claim)&&State.claim!=worker.Id)
            {
                // ★ 适配：领取者按持久 ID 直接定位，竞争一具尸体时不再让每名工匠扫描全部种群。
                if(HasLiveClaim)return false;
            }
            State.claim=worker.Id;State.group=worker.GroupId;ResourceCoordinates.Observe(this);return true;
        }
        public void Release(string owner){if(State.claim==owner)State.claim=null;}
        public void CarryTo(Vector3 point){transform.position=point;State.local=EcologyQueries.ToLocal(point);_presentation?.Align();ResourceCoordinates.Observe(this);}
        public static ColonyResource Convert(string group,Vector3 point,float energy,bool nursery)
        {
            var kind=nursery?ColonyResourceKind.Nursery:ColonyResourceKind.Supply;
            // ★ 适配：转换查种群能量块坐标，不再遍历尸体。
            ColonyResource existing=null;foreach(var item in ResourceGroups.Read(group))if(item.resource.State.kind==kind&&item.resource.State.energy>0&&EcologyQueries.Distance(item.position,point)<=AntColonySettings.Current.arrivalDistance){existing=item.resource;break;}
            if(existing!=null){existing.State.energy+=energy;ColonyFoodQueryCache.AddedEnergy();return existing;}
            return Create(new ColonyResourceSave{id=Guid.NewGuid().ToString("N"),group=group,kind=kind,energy=energy,local=EcologyQueries.ToLocal(point),scale=Vector3.one});
        }
        public static void Feed(AntColonyMember member,float dt)
        {
            // ★ 修复（防Bug回归）：补给目的地与实际吸收条件必须一致，受抑制营养基因不影响共享能量的直接进食。
            if(dt<=0)return;
            var resource=ColonyFeeding.Find(member,true);
            if(resource==null)return;
            var stats=member.GetComponent<EntityStats>();var settings=AntColonySettings.Current;
            // ★ 修复（防Bug回归）：按实际剩余容量扣块能量，不能让满仓的成员吞掉共享储备。
            float room=stats.CapacityRemaining("nutrient")+stats.CapacityRemaining("storedNutrient");
            float amount=Mathf.Min(ColonyFeeding.AvailableEnergy(resource,member),settings.feedRate*dt*DarwinPark.Core.GameplayTuning.Current.nutritionGainMultiplier,room);if(amount<=0)return;
            // ★ 修复（防Bug回归）：只有实际抵达进食才领取废弃资源，寻路预览不能抢走别群正在回收的补给；新归属沿原存档字段保存。
            resource.State.group=member.GroupId;ResourceCoordinates.Observe(resource);
            resource.State.energy-=amount;stats.Feed(amount);if(resource.State.energy<=0)resource.Remove();
        }
        public void Remove()
        {
            if(State!=null&&State.kind==ColonyResourceKind.Corpse&&CorpsePool.Count<MaxPooledCorpses)
            {
                State.energy=0f;
                gameObject.SetActive(false);
                CorpsePool.Push(this);
                return;
            }
            gameObject.SetActive(false);
            Destroy(gameObject);
        }
        public static void ClearWorld()
        {
            foreach(var resource in All.ToArray()){resource.gameObject.SetActive(false);Destroy(resource.gameObject);}
            while(CorpsePool.Count>0){var p=CorpsePool.Pop();if(p!=null)Destroy(p.gameObject);}
            ResourcesInWorld.Clear();ById.Clear();ColonyFoodSources.Clear();ResourceCoordinates.Clear();
        }
        public ColonyResourceSave Capture(){State.local=EcologyQueries.ToLocal(transform.position);return JsonUtility.FromJson<ColonyResourceSave>(JsonUtility.ToJson(State));}
    }
}
