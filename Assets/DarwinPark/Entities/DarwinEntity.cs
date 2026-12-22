using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities
{
    [RequireComponent(typeof(Collider), typeof(EntityGeneController))]
    public class DarwinEntity : MonoBehaviour
    {
        public string DisplayName;
        public string MaternalName {get;internal set;}
        // ★ 新增：8位16进制随机实体标识，用于拼接隐藏基因来源 ID（entityHexId_geneId），随存档持久化。
        public string EntityHexId {get;internal set;}
        // ★ 新增：初始始祖实体标识、初始模板名与世代数，用于全局统计回溯与初始实体关系。
        public string FounderEntityHexId {get;internal set;}
        public string FounderTemplateName {get;internal set;}
        public string ParentEntityHexId {get;internal set;}
        public int Generation {get;internal set;}
        public string EnsureEntityHexId()
        {
            if(string.IsNullOrEmpty(EntityHexId)||EntityHexId.Length!=8)
                EntityHexId=Guid.NewGuid().ToString("N").Substring(0,8);
            if(string.IsNullOrEmpty(FounderEntityHexId))
                FounderEntityHexId=EntityHexId;
            return EntityHexId;
        }
        public void AssignFounder(string founderHexId,string templateName,int generation)
        {
            EnsureEntityHexId();
            FounderEntityHexId=string.IsNullOrEmpty(founderHexId)?EntityHexId:founderHexId;
            if(!string.IsNullOrEmpty(templateName))FounderTemplateName=templateName;
            Generation=Mathf.Max(0,generation);
        }
        public string GivenName=>FirstName(DisplayName);

        public static string FirstName(string name)
        {
            if(string.IsNullOrWhiteSpace(name))return "";
            int divider=name.IndexOf('·');
            return (divider>0?name.Substring(0,divider):name).Trim();
        }

        // ★ 新增：种群姓氏随入退群更新，母名独立保存以便离群后恢复。
        internal void ApplyLineageName(string populationName=null)
        {
            string given=GivenName;
            string suffix=string.IsNullOrEmpty(populationName)?MaternalName:populationName;
            DisplayName=string.IsNullOrEmpty(suffix)?given:given+"·"+suffix;
        }

        public void Rename(string name)
        {
            DisplayName=name;
            var population=OptionalComponent.Read<Ecology.PopulationBehavior>(this);
            string group=population!=null&&population.Active?Ecology.PopulationArchive.Find(population.GroupId)?.givenName:null;
            if(!string.IsNullOrEmpty(group)||!string.IsNullOrEmpty(MaternalName))ApplyLineageName(group);
        }

        public EntityGeneController Genes { get; private set; }
        // ★ Phase II：关联至非托管 SoA 仿真内核的轻量句柄（8 字节），用于跨阶段平滑过渡到去 GameObject 化。
        public CoreSim.EntityHandle SimHandle { get; private set; }

        // ★ 新增（阶段 3.3 实体组件集中缓存 EntityContext）：缓存高频组件引用，消除批外重复 GetComponent/TryGetComponent 跨界调用。
        private Stats.EntityStats _cachedStats;
        private Rigidbody _cachedRigidbody;
        private Collider _cachedCollider;
        private EntityLifeCycle _cachedLifeCycle;
        private Ecology.EntityDiseaseHost _cachedDiseaseHost;
        private Ecology.SpecificImmunityBank _cachedImmunityBank;

        public Stats.EntityStats CachedStats => _cachedStats != null ? _cachedStats : (_cachedStats = GetComponent<Stats.EntityStats>());
        public Rigidbody CachedRigidbody => _cachedRigidbody != null ? _cachedRigidbody : (_cachedRigidbody = GetComponent<Rigidbody>());
        public Collider CachedCollider => _cachedCollider != null ? _cachedCollider : (_cachedCollider = GetComponent<Collider>());
        public EntityLifeCycle CachedLifeCycle => _cachedLifeCycle != null ? _cachedLifeCycle : (_cachedLifeCycle = GetComponent<EntityLifeCycle>());
        public Ecology.EntityDiseaseHost CachedDiseaseHost => _cachedDiseaseHost != null ? _cachedDiseaseHost : (_cachedDiseaseHost = OptionalComponent.Read<Ecology.EntityDiseaseHost>(this));
        public Ecology.SpecificImmunityBank CachedImmunityBank => _cachedImmunityBank != null ? _cachedImmunityBank : (_cachedImmunityBank = OptionalComponent.Read<Ecology.SpecificImmunityBank>(this));

        public IReadOnlyCollection<string> Traits => _traits;
        private readonly HashSet<string> _traits = new();
        private float _energy;

        /// <summary>繁殖请求：子代 Genome 就绪时触发。</summary>
        public event Action<DarwinEntity, Genome> OnOffspringReady;

        // ★ 关键修改 1：定义一个静态委托，让上层（GameBootstrap）把生成逻辑注入进来
        public static Action<Genome, Vector3, string> Spawner;
        // ★ 新增：表现安装由客户端注册，实体/专服程序集不引用模型表现代码。
        public static Action<DarwinEntity> PreparePresentation;

        private void Awake()
        {
            Genes = GetComponent<EntityGeneController>();
            _cachedStats = GetComponent<Stats.EntityStats>();
            _cachedRigidbody = GetComponent<Rigidbody>();
            _cachedCollider = GetComponent<Collider>();
            _cachedLifeCycle = GetComponent<EntityLifeCycle>();
            EnsureEntityHexId();
        }

        private void OnEnable()
        {
            EntityRegistry.Register(this);
            SimHandle = CoreSim.EntitySimStore.Register(this);
        }

        private void OnDisable()
        {
            CoreSim.EntityPhysicsProxyBudget.Unregister(this);
            CoreSim.EntitySimStore.Unregister(this);
            SimHandle = default;
            EntityRegistry.Unregister(this);
        }

        public void EnableTrait(string id) { if (!string.IsNullOrEmpty(id)) _traits.Add(id); }
        public void DisableTrait(string id) { if (!string.IsNullOrEmpty(id)) _traits.Remove(id); }
        public bool HasTrait(string id) => _traits.Contains(id);

        public void AddEnergy(float amount) => _energy += amount;
        public float Energy => _energy;

        public void RequestReproduction(DarwinEntity partner, Genome offspringGenome)
        {
            if (OnOffspringReady == null)
            {
                SpawnOffspring(offspringGenome, name + "_child");
                return;
            }
            OnOffspringReady.Invoke(partner, offspringGenome);
        }

        public void SpawnOffspring(Genome genome, string childName)
        {
            if (genome == null)
            {
                Log.Warn(Log.Tag.Entity, $"{name} 子代基因组为空，跳过");
                return;
            }

            // ★ 关键修改 2：删掉原有的 EntityFactory 调用，改为通过委托触发
            if (Spawner != null)
            {
                var child=EntitySpawnCapture.Create(genome,transform.position+UnityEngine.Random.insideUnitSphere*1.5f,childName);
                if(child!=null){child.MaternalName=GivenName;child.ApplyLineageName();}
            }
            else
            {
                Log.Error(Log.Tag.Entity, "尚未注入实体生成器 (Spawner)，请检查 GameBootstrap 是否初始化");
            }
        }
    }
}
