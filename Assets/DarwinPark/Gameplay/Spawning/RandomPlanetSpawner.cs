using System.Collections;
using System;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Genetics;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Planet;
using UnityEngine;
using Random=UnityEngine.Random;

namespace DarwinPark.UI
{
    // ★ 新增：按球面方向分散实体，仅射线命中真实地表才生成；分帧限制工作量避免一键生成时卡住。
    public sealed class RandomPlanetSpawner : MonoBehaviour
    {
        // ★ 适配：取消单批 200 数量硬上限（maxCount<=0 表示不限，仅受存档实体总上限 EntityPopulationLimit 约束）。
        public int maxCount=0,attemptsPerEntity=96,attemptsPerFrame=32;
        public float spawnHeight=2,landClearance=.5f;
        public bool IsBusy {get;private set;}
        public int Spawned {get;private set;}
        public int Requested {get;private set;}
        public int PlacementAttempts{get;private set;}public int GlobalFallbacks{get;private set;}public int YieldedSlices{get;private set;}
        public string Status {get;private set;}="选择数量，一键分散到星球各处";
        private Coroutine _job;
        private string _automaticRule;
        public static RandomPlanetSpawner Ensure(GameObject host)=>host.GetComponent<RandomPlanetSpawner>()??host.AddComponent<RandomPlanetSpawner>();
        public bool StartBatch(Genome genome,int count,bool landOnly)
            =>StartRecipe(new RandomSpawnRecipe{template=RandomSpawnRecipe.Clone(genome)},count,landOnly);
        // ★ 新增：每次实际出生重新生成受约束基因组，不能把一次随机结果复制整批。
        public bool StartRecipe(RandomSpawnRecipe source,int count,bool landOnly)=>StartInternal(source,count,landOnly,null);
        private bool StartInternal(RandomSpawnRecipe source,int count,bool landOnly,PopulationMaintenanceRule automatic)
        {
            // ★ 适配：旧存档的维持规则不再隐式启动补员，手动生成仍走原授权入口。
            if(automatic!=null)return false;
            if(IsBusy||!WorldRuntimeGate.Ready||WorldRuntimeGate.Loading||(!WorldAuthority.CanEdit||GameInputGate.Blocked&&!WorldAuthority.RemoteCommand))return false;
            int requested=maxCount>0?Mathf.Clamp(count,1,maxCount):Mathf.Max(1,count);
            EcologySpawnPlan ecology=null;
            try
            {
                if(source==null)return false;
                var catalog=GeneDatabase.All.Select(d=>d.Id).ToHashSet();source.Validate(catalog);
                if(source.method==RandomSpawnMethod.Ecology&&LanSession.Instance?.IsClient!=true)
                    ecology=new EcologySpawnPlan(source.ecology,requested,landOnly,catalog,source.combination);
            }
            catch(Exception ex){Status=ex.Message;return false;}
            if(!WorldAuthority.IsReplica&&!EntityPopulationLimit.CanSpawn){Status="已达到存档实体上限";return false;}
            // ★ 适配：作弊成员也由房主生成，客户端不创建无权威来源的实体。
            if(LanSession.Instance?.IsClient==true){Requested=requested;Spawned=0;IsBusy=true;Status="已请求管理员生成…";LanSession.Instance.SendCommand(new LanCommand{kind="randomRecipe",recipe=source,count=Requested,landOnly=landOnly});return true;}
            var planet=FindFirstObjectByType<PlanetTerrainMeshBuilder>();var surface=planet!=null?planet.GetComponent<MeshCollider>():null;
            if(planet==null||planet.Data==null||surface==null){Status="地表尚未就绪";return false;}
            // ★ 适配：只有用户显式投放才切换操控/放置模式；比例规则不经过生成服务。
            GameplayPresentation.SuspendInteraction?.Invoke();
            Requested=requested;Spawned=0;PlacementAttempts=GlobalFallbacks=YieldedSlices=0;IsBusy=true;Status="随机生成中…";
            _automaticRule=automatic?.id;
            // ★ 新增：成批任务只输出开始与结束，避免数量越多日志越慢。
            Debug.Log("[生成] 全星球随机生成，数量="+Requested+"，仅陆地="+landOnly);
            var snapshot=JsonUtility.FromJson<RandomSpawnRecipe>(JsonUtility.ToJson(source));_job=StartCoroutine(Generate(planet,surface,snapshot,landOnly,ecology));return true;
        }
        private IEnumerator Generate(PlanetTerrainMeshBuilder planet,MeshCollider surface,RandomSpawnRecipe source,bool landOnly,EcologySpawnPlan ecology)
        {
            int attempted=0,budget=Requested*Mathf.Max(1,attemptsPerEntity),slice=0;
            double sliceStart=Time.realtimeSinceStartupAsDouble;
            while(Spawned<Requested&&attempted<budget)
            {
                if(!EntityPopulationLimit.CanSpawn){Finish("已达到存档实体上限，已生成 "+Spawned+" 个实体");yield break;}
                if(!WorldRuntimeGate.Ready||WorldRuntimeGate.Loading||planet==null||surface==null){Finish("已停止：世界已切换");yield break;}
                if(_automaticRule!=null)
                {
                    Finish("比例调节不再直接生成实体");yield break;
                }
                // ★ 适配：联机房主的Esc只暂停自己的输入，不应阻止其他管理员权限成员的生成任务。
                if(GameInputGate.Blocked&&!WorldAuthority.Online){yield return null;continue;}
                using(PerformanceTimings.Measure(PerformanceTimings.Area.AutomaticSpawn))
                {
                if(slice==0)sliceStart=Time.realtimeSinceStartupAsDouble;
                attempted++;slice++;PlacementAttempts++;
                var direction=Random.onUnitSphere;float outside=surface.bounds.extents.magnitude+spawnHeight;
                if(surface.Raycast(new Ray(planet.transform.position+direction*outside,-direction),out var hit,outside*2))
                {
                    float clearance=(hit.point-planet.transform.position).magnitude-planet.LocalWaterRadius(hit.point);
                    bool submerged=clearance<0;
                    bool gentleSlope=!SimulationOptimization.Current.shoreEscapeGuard||landOnly&&Vector3.Dot(hit.normal,direction)>=0.72f||!landOnly;
                    bool dry=gentleSlope&&clearance>landClearance&&DryLanding(planet,hit.point,direction);
                    // ★ 适配：若模板基因按数据驱动规则归属水生区域，即使勾选默认“仅陆地”也自动投放到水体中，彻底杜绝游泳类实体生成在陆地。
                    bool allowWaterSample=!landOnly||(ecology==null&&source.method==RandomSpawnMethod.Template&&SpawnHabitatRegistry.Resolve(source.template)==SpawnHabitat.Water);
                    if(dry||allowWaterSample&&submerged)
                    {
                        Vector3 point=hit.point+direction*(submerged?Mathf.Min(spawnHeight,-clearance*.5f):spawnHeight);
                        // ★ 适配：按数据驱动 SpawnHabitatRegistry 严格校验陆生/水生/两栖生成区域。
                        if(ecology==null)
                        {
                            var genome=source.CreateGenome();
                            var habitat=SpawnHabitatRegistry.Resolve(genome);
                            if(SpawnHabitatRegistry.Allows(habitat,submerged)&&Spawn(genome,point))Spawned++;
                        }
                        // ★ 修复（防Bug回归）：生态卡片的模板名只用于选择来源，实体本名从名库生成。
                        else if(ecology.TryCreate(Spawned,submerged,out var genome,out _,out var sourceId)&&
                            Spawn(genome,point,sourceId))Spawned++;
                    }
                }
                Status="已生成 "+Spawned+" / "+Requested;
                }
                // ★ 修复（防Bug回归）：失败尝试也消耗CPU；达到真实时间预算就让帧，不改变最终请求数、世界时间或繁殖上限。
                if(slice>=Mathf.Max(1,attemptsPerFrame)||(Time.realtimeSinceStartupAsDouble-sliceStart)*1000>=SimulationOptimization.Current.spawnFrameBudgetMilliseconds){YieldedSlices++;slice=0;yield return null;}
            }
            Finish(Spawned==Requested?"已随机生成 "+Spawned+" 个实体":"合适地表不足，已生成 "+Spawned+" / "+Requested);
        }
        private bool DryLanding(PlanetTerrainMeshBuilder planet,Vector3 point,Vector3 radial)
        {
            // ★ 修复（防Bug回归）：单点干地可能紧贴水边或横跨河道，按真实地表检查投放范围。
            var axis=Vector3.Cross(radial,Mathf.Abs(radial.y)<.9f?Vector3.up:Vector3.right).normalized;
            var side=Vector3.Cross(radial,axis);
            float radius=Mathf.Max(landClearance,spawnHeight);
            return Dry(PlanetCoordinate.At(planet,point))&&Dry(PlanetCoordinate.At(planet,point+axis*radius))&&
                Dry(PlanetCoordinate.At(planet,point-axis*radius))&&Dry(PlanetCoordinate.At(planet,point+side*radius))&&
                Dry(PlanetCoordinate.At(planet,point-side*radius));

            bool Dry(PlanetCoordinate coordinate)=>coordinate.GroundRadius-coordinate.WaterRadius>landClearance;
        }

        private bool Spawn(Genome genome,Vector3 point,string sourceId=null)
        {
            // ★ 适配：已由管理员授权的世界规则由房主推进，不借客户端生成接口执行第二份模拟。
            if(WorldAuthority.IsReplica||!WorldAuthority.CanEdit||DarwinEntity.Spawner==null||!EntityPopulationLimit.CanSpawn)return false;
            // ★ 适配：所有同步投放共用事件捕获，异常时仍退订，不再重复维护注册回调。
            var created=EntitySpawnCapture.Create(genome,point);
            if(created==null)return false;
            created.Genes.EcologySourceId=sourceId;
            // ★ 适配：手动随机投放从成年阈值开始，并标记两个已跨过的阶段，避免投放当帧改变指定基因。
            created.GetComponent<EntityLifeCycle>().RestoreProgress(LifeCycleSettings.Load().adultProgress);
            created.Genes.RestoreStageState(AgeState.Adult,(1<<(int)AgeState.Infant)|(1<<(int)AgeState.Adult),2);
            created.Genes.Recalculate();return true;
        }
        // ★ 修复（防Bug回归）：比例规则不再调用随机生成；仅保留显式手动生成入口。
        private void Finish(string status){Status=status;IsBusy=false;_job=null;_automaticRule=null;Debug.Log("[生成] "+status);}
        public void Cancel(){if(LanSession.Instance?.IsClient==true){if(WorldAuthority.CanEdit)LanSession.Instance.SendCommand(new LanCommand{kind="randomCancel"});return;}if(_job!=null)StopCoroutine(_job);_job=null;if(IsBusy)Finish("已取消，保留已生成的 "+Spawned+" 个实体");}
        public void ApplyRemoteProgress(bool busy,int spawned,int requested,string status){IsBusy=busy;Spawned=spawned;Requested=requested;Status=status??"";}
        public void ResetWorld(){if(_job!=null)StopCoroutine(_job);_job=null;IsBusy=false;Spawned=Requested=0;_automaticRule=null;}
        private void OnDisable()=>Cancel();
    }
}
