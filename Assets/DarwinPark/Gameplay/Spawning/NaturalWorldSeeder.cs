using System.Collections;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Planet;
using UnityEngine;
namespace DarwinPark.UI
{
    // ★ 新增：仅新建世界投放一次少量种源；这不是持续补充规则，旧存档和灭绝后均不重发。
    public sealed class NaturalWorldSeeder:MonoBehaviour
    {
        public const int SurvivalInitialPopulation=100;
        // ★ 新增：生存模式初始生态投放完成后通知表现层自动分配玩家操控实体。
        public static event System.Action SurvivalWorldReady;
        public static void NotifySurvivalReady()=>SurvivalWorldReady?.Invoke();
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetEvents()=>SurvivalWorldReady=null;

        public static void Begin(WorldSessionManager session)
        {
            // ★ 适配：生存模式新世界或空世界始终按默认生态模板投放 100 初始种源，避免关闭放置入口后世界为空。
            if((!NaturalPopulationPace.Current.enabled&&!WorldAuthority.IsSurvival)||WorldAuthority.IsReplica)return;
            // ★ 修复（防Bug回归）：组件随会话复用，连续新建世界不留下多个后台种源协程。
            var seed=session.GetComponent<NaturalWorldSeeder>()??session.gameObject.AddComponent<NaturalWorldSeeder>();seed.StopAllCoroutines();seed.StartCoroutine(Seed(session));
        }
        private static IEnumerator Seed(WorldSessionManager session)
        {
            string world=session.Current.id;var cfg=NaturalPopulationPace.Current;var planet=EcologyQueries.Planet;Vector3 home=Vector3.zero;bool found=false;
            for(int i=0;i<512;i++)
            {
                float y=1-2*(i+.5f)/512,angle=i*2.39996323f;var up=new Vector3(Mathf.Sqrt(1-y*y)*Mathf.Cos(angle),y,Mathf.Sqrt(1-y*y)*Mathf.Sin(angle));var point=EcologyQueries.Surface(planet.transform.position+up*(planet.radius+planet.heightScale));var climate=PlanetClimateSystem.Instance.GetClimateAt(point);
                // ★ 修复（防Bug回归）：种源和局部落点必须避开内陆河湖，不能只检查海平面。
                if((point-planet.transform.position).magnitude>planet.LocalWaterRadius(point)+2&&climate.Temperature>8&&climate.Temperature<32){home=point;found=true;break;}if(i%32==31)yield return null;
            }
            if(!found){Debug.LogWarning("[自然种源] 没有适宜陆地，保留空世界供手动投放");if(WorldAuthority.IsSurvival)NotifySurvivalReady();yield break;}
            bool survival=WorldAuthority.IsSurvival;
            int targetCount=survival?SurvivalInitialPopulation:cfg.initialPopulation;
            int producers=Mathf.RoundToInt(targetCount*EcologyDefaults.Current.producerRatio),made=0;var templates=EcologyDefaults.Current.templates;
            for(int attempt=0;made<targetCount&&attempt<targetCount*64;attempt++)
            {
                if(session.Current?.id!=world||!WorldRuntimeGate.Ready)yield break;if(!EntityPopulationLimit.CanSpawn||DarwinEntity.Spawner==null)break;var direction=EcologyQueries.Up(home);var tangent=Vector3.ProjectOnPlane(Random.onUnitSphere,direction).normalized;var point=EcologyQueries.Surface(home+tangent*(4+Mathf.Sqrt(attempt+1)*3));
                if((point-planet.transform.position).magnitude<=planet.LocalWaterRadius(point)+1)continue;
                string id=made<producers?cfg.producerTemplate:cfg.mobileTemplate;var template=templates.FirstOrDefault(x=>x.id==id);
                if(template==null)
                {
                    var bundled=Resources.Load<TextAsset>("Entities/ecology_defaults");template=bundled==null?null:EcologyDefaults.Parse(bundled.text).templates.FirstOrDefault(x=>x.id==id);
                    if(template==null){Debug.LogWarning("[自然种源] 缺少初始模板："+id);break;}
                    Debug.LogWarning("[自然种源] 世界模板缺少"+id+"，使用内置同名种源；不覆盖世界模板");
                }
                // ★ 修复（防Bug回归）：初始种源沿用模板基因，实体名由统一工厂生成；按自然生态分布赋予幼年/成年/老年初始年龄，避免开局全员幼年导致总览年龄结构单一全绿。
                var genome=template.Recipe().CreateGenome();var child=EntitySpawnCapture.Create(genome,point);
                if(child!=null)
                {
                    AssignInitialAge(child, made);
                    child.AssignFounder(child.EnsureEntityHexId(),template.name,0);
                    GlobalGeneOriginArchive.RecordFounder(child,template.name);
                    made++;
                }
                if(!survival||made%4==0)yield return null;
            }
            if(session.Current?.id==world)
            {
                if(survival)PopulationMaintenance.EnsureSurvivalEcologyEnabled();
                session.SaveNow();
                Debug.Log("[自然种源] 已建立初始种源 "+made+"；后续依靠自然繁殖");
                if(survival)NotifySurvivalReady();
            }
        }

        private static void AssignInitialAge(DarwinEntity child, int index)
        {
            var life = LifeCycleSettings.Load();
            int bucket = index % 10;
            AgeState age;
            float progress;
            int stageMask;
            int stageChecks;
            if (bucket < 3)
            {
                age = AgeState.Infant;
                progress = Random.Range(0f, life.adultProgress * 0.7f);
                stageMask = 1;
                stageChecks = 1;
            }
            else if (bucket < 8)
            {
                age = AgeState.Adult;
                progress = Random.Range(life.adultProgress, Mathf.Lerp(life.adultProgress, life.elderProgress, 0.85f));
                stageMask = 3;
                stageChecks = 2;
            }
            else
            {
                age = AgeState.Elder;
                progress = Random.Range(life.elderProgress, Mathf.Lerp(life.elderProgress, life.deathProgress, 0.45f));
                stageMask = 7;
                stageChecks = 3;
            }
            child.GetComponent<EntityLifeCycle>().RestoreProgress(progress);
            child.Genes.RestoreStageState(age, stageMask, stageChecks);
            child.Genes.Recalculate();
        }
    }
}
