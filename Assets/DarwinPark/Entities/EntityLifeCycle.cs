using DarwinPark.Entities.Stats;
using UnityEngine;

// ★ 修复（防Bug回归）：普通CPU层级确认空组件诊断字符串仍在生命/基因等高频入口分配；正常缺失改TryGet即时读取。
// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities
{
    /// <summary>★ 新增：寿命进度独立于可被抑制/复制的生长基因逻辑，避免重挂基因重置年龄或永远不死。</summary>
    [RequireComponent(typeof(EntityGeneController),typeof(EntityStats))]
    public sealed class EntityLifeCycle : MonoBehaviour
    {
        public float Progress { get; private set; }
        public bool HasDied { get; private set; }
        private bool _born;
        private float _lastSyncedProgress = -10f;
        private EntityGeneController _genes;
        private EntityStats _stats;
        private void Awake(){_genes=GetComponent<EntityGeneController>();_stats=GetComponent<EntityStats>();}
        private void Start()=>InitializeBirth();
        public void InitializeBirth()
        {
            // ★ 修复（防Bug回归）：已经出生的个体不必在每个生命小步重复查询孵化组件。
            if(_born)return;
            // ★ 适配：卵未孵化时不消耗出生阶段抽签，也不提前衰老。
            if(DarwinPark.Core.OptionalComponent.Read<Ecology.EggIncubation>(this)?.Incubating==true)return;
            _born=true;
            _genes.CurrentAge=AgeState.Infant;
            _genes.TryStageMutation(AgeState.Infant);_genes.Recalculate();
        }
        public void Advance(float dt)=>AdvanceShared(dt,null);
        // ★ 适配：相近同基因组只计算一次成长速度，个体仍独立过阶段、变异、结算死亡。
        public void AdvanceShared(float dt,float? sharedSpeed)
        {
            if(dt<=0 || HasDied)return;
            InitializeBirth();
            if(_stats.TryGet("health",out float hp) && hp<=0)return;
            var settings=LifeCycleSettings.Load();
            // 孕育仍可抑制幼年成长；老化不能因为基因失效而无限暂停。
            // ★ 适配：个体和共享结算使用同一自然年限，已保存的生命进度不重置；大体型长寿慢发育(S^0.45)，小体型短命快迭代。
            float speed=sharedSpeed??Ecology.NaturalPopulationPace.LifeSpeed(_genes);
            float size = _stats.TryGet("size", out float s) ? s : 1f;
            float lifespanMult = EntityAgeSizeModifiers.SizeLifespanMultiplier(size);
            Progress=Mathf.Min(settings.deathProgress,Progress+(speed/lifespanMult)*dt);
            if(Mathf.Abs(Progress-_lastSyncedProgress)>=6f && _genes.Evaluation!=null)
            {
                _lastSyncedProgress=Progress;
                EntityBodySizeSystem.Sync(_genes,_genes.Evaluation);
            }
            if(Progress>=settings.adultProgress && _genes.CurrentAge==AgeState.Infant)EnterStage(AgeState.Adult);
            if(Progress>=settings.elderProgress && _genes.CurrentAge==AgeState.Adult)EnterStage(AgeState.Elder);
            if(Progress>=settings.deathProgress)
            {
                // ★ 修复（防Bug回归）：寿命终点直接结算死亡，不能靠缓慢扣血与修复互相抵消。
                HasDied=true;_stats.TryGet("health",out hp);_stats.Modify("health",-Mathf.Max(0,hp),false);
                DarwinPark.Core.OptionalComponent.Read<EntityManualControl>(this)?.Release();
                // ★ 适配：寿终也留下尚未被吸收的营养；清场仍走原有显式销毁路径。
                Ecology.EntityDeathSettlement.Die(GetComponent<DarwinEntity>(),cause:Ecology.EntityLossCause.Lifespan);
            }
        }
        // ★ 适配：读档直接恢复寿命，不运行出生初始化。
        public void RestoreProgress(float progress){Progress=progress;HasDied=false;_born=true;}
        // ★ 适配：读档的卵尚未出生，孵化时仍应执行一次出生阶段初始化。
        public void WaitForHatch(){_born=false;}
        private void EnterStage(AgeState stage)
        {
            if(_genes.CurrentAge==AgeState.Infant&&stage==AgeState.Adult)
                Ecology.AnimalMateSeeking.OnJuvenileRemoved(GetComponent<DarwinEntity>()?.ParentEntityHexId);
            _genes.CurrentAge=stage;_genes.TryStageMutation(stage);_genes.Recalculate();
        }
    }
}
