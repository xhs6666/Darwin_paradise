using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Logic;
using DarwinPark.Entities.Simulation;
using DarwinPark.Entities.Stats;
using DarwinPark.Entities.Vitals;
using DarwinPark.Genetics;
using DarwinPark.Planet;
using DarwinPark.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace DarwinPark.EditorTools
{
    // ★ 新增：真实实体/能量/出生/磁盘快照回归，验证共享的计算量与不能共享的个体身份。
    [InitializeOnLoad] public static class EntityPlanningMergeRegression
    {
        private const string Key="DarwinPark.PlanningMergeReview";private static bool _started;
        private static readonly List<string> Passed=new List<string>();
        private static readonly BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
        private static string Folder=>Path.GetFullPath("Artifacts/EntityPlanningMergeReview");
        static EntityPlanningMergeRegression(){EditorApplication.update+=()=>{if(!_started&&Application.isPlaying&&SessionState.GetBool(Key,false)&&LanSession.Instance!=null){_started=true;LanSession.Instance.StartCoroutine(Guard());}};}
        public static void RunBatch(){Application.runInBackground=true;SessionState.SetBool(Key,true);EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");EditorApplication.EnterPlaymode();}
        private static void Check(bool value,string message){if(!value)throw new InvalidOperationException(message);Passed.Add(message);File.WriteAllLines(Path.Combine(Folder,"progress.txt"),Passed);}
        private static IEnumerator Guard()
        {
            Directory.CreateDirectory(Folder);Passed.Clear();File.WriteAllText(Path.Combine(Folder,"result.txt"),"RUNNING");string error=null;var stack=new Stack<IEnumerator>();stack.Push(Run());
            while(stack.Count>0){bool next=false;object current=null;try{next=stack.Peek().MoveNext();if(next)current=stack.Peek().Current;}catch(Exception ex){error=ex.ToString();Debug.LogException(ex);break;}if(!next){stack.Pop();continue;}if(current is IEnumerator nested)stack.Push(nested);else yield return current;}
            File.WriteAllText(Path.Combine(Folder,"result.txt"),(error==null?"PASS":"FAIL")+"\n"+error+"\n"+string.Join("\n",Passed));SessionState.SetBool(Key,false);EditorApplication.Exit(error==null?0:1);
        }
        private static IEnumerator Wait(Func<bool> done,string name)
        {double start=EditorApplication.timeSinceStartup;while(!done()){if(EditorApplication.timeSinceStartup-start>60)throw new TimeoutException(name);yield return null;}}
        private static void Clear(){foreach(var entity in EntityRegistry.All.ToArray())Object.DestroyImmediate(entity.gameObject);ColonyResource.ClearWorld();}
        private static DarwinEntity Spawn(Genome genome,Vector3 point,AgeState age=AgeState.Adult)
        {
            DarwinEntity child=null;void Registered(DarwinEntity entity)=>child=entity;EntityRegistry.OnRegistered+=Registered;
            try{DarwinEntity.Spawner(RandomSpawnRecipe.Clone(genome),point,"共享回归");}finally{EntityRegistry.OnRegistered-=Registered;}
            if(child==null)throw new InvalidOperationException("实体生成失败");child.Genes.mutationChance=0;
            child.GetComponent<EntityLifeCycle>().RestoreProgress(age==AgeState.Adult?40:0);child.Genes.RestoreStageState(age,age==AgeState.Adult?3:1,age==AgeState.Adult?2:1);child.Genes.Recalculate();
            foreach(var behavior in child.GetComponents<MonoBehaviour>())if(behavior is PlanetGravity||behavior is EntitySurfaceAnchor||behavior is PopulationBehavior||behavior is TerritoryBehavior||behavior is EntityEnvironmentHazard||behavior.GetType().Name=="EntityAIController")behavior.enabled=false;
            child.GetComponent<Rigidbody>().isKinematic=true;return child;
        }
        private static Vector3 Land(PlanetTerrainMeshBuilder planet)
        {
            for(int i=0;i<256;i++){var direction=Quaternion.Euler(0,i*137.5f,0)*new Vector3(1,(i%10-5)*.1f,0).normalized;var point=EcologyQueries.Surface(planet.transform.position+direction*(planet.radius+planet.heightScale));if((point-planet.transform.position).magnitude>planet.WaterRadius+3)return point;}throw new InvalidOperationException("没有测试陆地");
        }
        private static ReproductionGeneLogic Reproduction(DarwinEntity entity)=>entity.Genes.Genome.Genes.Select(entity.Genes.GetLogic).OfType<ReproductionGeneLogic>().First();
        private static void Food(DarwinEntity entity,float food,float reserve)
        {var stats=entity.GetComponent<EntityStats>();stats.TryGet("nutrient",out var f);stats.TryGet("storedNutrient",out var r);stats.Modify("nutrient",food-f,false);stats.Modify("storedNutrient",reserve-r,false);}
        // ★ 修复（防Bug回归）：单独验证觅食下限，避免受长流程中其他模拟断言影响。
        private static void CheckMultipleBirthReserve(Vector3 home)
        {
            var genome = EcologyDefaults.Template("producer").CreateGenome();
            genome.Genes.RemoveAll(gene => gene.DefinitionId == "gene_reproduction");
            genome.Add(GeneInstance.Create(MultipleBirthEvolutionUpgrade.GeneId, 100, 1));
            var parent = Spawn(genome, home);
            var stats = parent.GetComponent<EntityStats>();
            var balance = EcologyBalanceSettings.Current;
            stats.TryGet(balance.sizeAttribute, out float size);
            float oneBirth = LifeCycleSettings.Load().nutrientCost * Mathf.Max(balance.minimumReproductionSize, size);
            float fullLitter = oneBirth * MultipleBirthPolicy.Count(parent.Genes);
            float appetite = balance.reserveFeedingThreshold * .5f;
            stats.SetMax(balance.reserveAttribute, fullLitter + 1);
            Food(parent, appetite, oneBirth * 1.5f);
            Check(EcologyEnergyBudget.WantsFood(parent.Genes, stats, appetite * .5f), "多胎实体有单胎储备仍继续觅食");
            Food(parent, appetite, fullLitter + .5f);
            Check(!EcologyEnergyBudget.WantsFood(parent.Genes, stats, appetite * .5f), "储粮达到整胎预算后停止额外觅食");
        }

        // ★ 新增：独立覆盖温度门限、光合/代谢、攻击、实体快照与静止组资格。
        private static void VerifyPlantPhenology(WorldSessionManager session,Vector3 home)
        {
            var rules=EntityStateRegistry.Current.plantPhenology;
            Check(rules!=null,"新版世界启用经校验的植物规则");
            var climate=PlanetClimateSystem.Instance;
            var full=climate.GetClimateAt(home);
            climate.GetTemperatureHumidity(home,out var temperature,out var humidity);
            Check(temperature==full.Temperature&&humidity==full.Humidity,"精简环境取样与完整气候读数一致");
            var genome=EcologyDefaults.Template("producer").CreateGenome();
            genome.Genes.RemoveAll(g=>g.DefinitionId=="gene_reproduction");
            var plant=Spawn(genome,home);var genes=plant.Genes;
            Check(genes.Plant!=null&&StationaryCohortKernel.Supported(genes),"固着自养实体拥有状态且保留合并资格");
            var mobile=RandomSpawnRecipe.Clone(genome);
            mobile.Add(GeneInstance.Create("gene_locomotion",50,0));
            var attacker=Spawn(mobile,home+Vector3.right*3);
            Check(attacker.Genes.Plant==null,"有效行动基因排除植物休眠");
            var hazard=plant.GetComponent<EntityEnvironmentHazard>();hazard.enabled=true;
            var reading=typeof(EntityEnvironmentHazard).GetProperty(nameof(EntityEnvironmentHazard.CurrentTemperature));
            var valid=typeof(EntityEnvironmentHazard).GetProperty("HasTemperatureReading",Private);
            void Climate(float value){reading.SetValue(hazard,value);valid.SetValue(hazard,true);}
            float window=rules.coldSeconds;
            Climate(rules.dormantBelow);genes.AdvanceSimulation(window*.5f);
            Check(!genes.Plant.Dormant,"首次低温半段不进入休眠");
            Climate(rules.resumeAbove);genes.AdvanceSimulation(window*.1f);
            Climate(rules.dormantBelow);genes.AdvanceSimulation(window*.75f);
            Check(!genes.Plant.Dormant,"中断低温重新计时");
            genes.AdvanceSimulation(window*.26f);
            Check(genes.Plant.Dormant&&Mathf.Approximately(genes.Plant.Production,rules.dormantProduction)&&Mathf.Approximately(genes.Plant.Metabolism,rules.dormantMetabolism),"达到持续低温后减少光合和基础代谢");
            Climate((rules.dormantBelow+rules.resumeAbove)*.5f);genes.AdvanceSimulation(rules.warmSeconds);
            Check(genes.Plant.Dormant,"双阈值间不反复切换");
            Climate(rules.resumeAbove);genes.AdvanceSimulation(rules.warmSeconds*.5f);
            session.SaveNow(false);
            var disk=WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id));
            var saved=disk.entities.Single(e=>e.ecology.id==EcologyIdentity.Of(plant));
            Check(EntityStateRegistry.Parse(disk.entityStateRegistry).plantPhenology!=null&&saved.ecology.plantDormant,
                "真实磁盘存档保留植物规则与休眠阶段");
            valid.SetValue(hazard,false);saved.Restore(plant);genes.AdvanceSimulation(.1f);
            Check(genes.Plant.Dormant&&EntitySaveState.Capture(plant).ecology.plantConditionSeconds==saved.ecology.plantConditionSeconds,"快照保留阶段和跨档持续进度，未采样时无损");
            Climate(rules.resumeAbove);genes.AdvanceSimulation(rules.warmSeconds*.51f);
            Check(!genes.Plant.Dormant&&genes.Plant.Production==1&&genes.Plant.Metabolism==1,"持续回暖恢复光合和代谢参数");
            float damage=EntityCombat.Ensure(plant.gameObject).Receive(attacker,4f);
            Check(damage>0&&damage<4&&genes.Plant.Metabolism>1,"有效受击提供有限防御并增加代谢成本");
            genes.AdvanceSimulation(rules.defenseSeconds+.01f);
            Check(genes.Plant.Metabolism==1,"防御到期后基础代谢恢复");
            Check(!WorldAuthority.IsReplica&&EntityStatePresentation.Current(plant).Contains(rules.growingLabel),"详情展示当前植物状态");
            var snapshot=EntityStateRegistry.CurrentJson;
            EntityStateRegistry.UseSnapshot(snapshot.Replace("\"plantPhenology\"", "\"unusedLegacySection\""));
            genes.Recalculate();
            Check(genes.Plant==null&&StationaryCohortKernel.Supported(genes),
                "旧规则快照不启用新状态，静止结算保持兼容");
            EntityStateRegistry.UseSnapshot(snapshot);
        }

        // ★ 新增：用无中枢的行动实体从真实第一人称取得射线，并经过模拟入口攻击。
        private static void VerifyManualAttack(PlanetTerrainMeshBuilder planet)
        {
            var world=Land(planet);
            var up=(world-planet.transform.position).normalized;
            var home=world+up*12;
            var genome=new Genome();
            genome.Add(GeneInstance.Create("gene_growth",50,0));
            genome.Add(GeneInstance.Create("gene_locomotion",75,0));
            var actor=Spawn(genome,home);
            var genes=actor.Genes;
            Check(!genes.Genome.Genes.Any(g=>g.DefinitionId=="gene_nervous_system")&&genes.GetAttribute("attack")==0,
                "测试对象确实只有行动能力和基础生命");
            Check(GameplayTuning.Parse("{\"version\":1}").manualUnarmedDamage>0&&
                GameplayTuning.Parse("{\"version\":1,\"manualUnarmedDamage\":0}").manualUnarmedDamage==0,"旧配置保留手动攻击默认值且允许显式关闭");
            var view=EntityViewController.Instance;
            Check(view.EnterView(actor),"真实实体视角获得玩家控制");
            var update=typeof(EntityViewController).GetMethod("LateUpdate",Private);
            update.Invoke(view,null);
            var manual=actor.GetComponent<EntityManualControl>();
            Check(manual.IsControlled&&manual.CanMove,"行动基因提供实际控制资格");

            var camera=Camera.main;
            var forward=camera.transform.forward;
            var preyGenome=new Genome();
            preyGenome.Add(GeneInstance.Create("gene_growth",50,0));
            var target=Spawn(preyGenome,actor.transform.position+forward*1.22f);
            var stats=target.GetComponent<EntityStats>();
            float Health(){stats.TryGet("health",out float value);return value;}
            void Click(float elapsed){manual.QueueAttack();manual.SetInput(Vector3.zero,false);genes.AdvanceSimulation(elapsed);}
            Physics.SyncTransforms();
            update.Invoke(view,null);
            float original=Health();Click(.05f);
            float hit=Health();
            Check(hit<original,"无中枢实体的短点击通过模拟入口造成实际伤害");
            Click(.05f);
            Check(Health()==hit,"冷却期间不重复打击");
            genes.AdvanceSimulation(LocomotionSettings.Load().attackInterval+.05f);
            Check(Health()<hit,"冷却中短点击到期后继续消费");
            float next=Health();
            var wall=GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.transform.position=camera.transform.position+forward*.69f;
            wall.transform.rotation=camera.transform.rotation;
            wall.transform.localScale=new Vector3(1.5f,1.5f,.15f);
            Physics.SyncTransforms();
            Click(LocomotionSettings.Load().attackInterval+.05f);
            Check(Health()==next,"真实墙壁仍阻挡扩展准星攻击");
            Object.DestroyImmediate(wall);
            target.transform.position+=forward*4;Physics.SyncTransforms();
            Click(.1f);
            Check(Health()==next,"较远的准星目标不会受到近战伤害");
            manual.QueueAttack();view.ExitView();
            Check(!manual.ConsumeAttack(),"退出控制清除待消费的攻击");
        }

        private static IEnumerator Run()
        {
            var session=Object.FindFirstObjectByType<WorldSessionManager>();session.autoSaveInterval=36000;var planet=Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();planet.subdivisions=24;typeof(WorldSessionManager).GetField("_initialTerrain",Private).SetValue(session,JsonUtility.ToJson(planet));PlanetClimateMap.Instance.mapResolution=64;PlanetOreSystem.Instance.mapResolution=32;
            session.Create("实体计划与合并回归",29375,.5f,20,44);yield return Wait(()=>!session.Busy,"创建世界");var clock=ServiceLocator.Get<SimulationClock>();clock.Pause();Object.FindFirstObjectByType<RandomPlanetSpawner>().enabled=false;
            // ★ 修复（防Bug回归）：自然种源仍可能跨帧进入签名缓存，受控回归只观察用例生成的实体。
            session.GetComponent<NaturalWorldSeeder>()?.StopAllCoroutines();
            PopulationMaintenance.Restore(null);Clear();GameInputGate.Blocked=false;
            if(System.Environment.GetCommandLineArgs().Contains("-darwinPlantOnly"))
            {VerifyPlantPhenology(session,Land(planet));yield break;}
            if(System.Environment.GetCommandLineArgs().Contains("-darwinManualAttackOnly"))
            {VerifyManualAttack(planet);yield break;}
            var tuning=GameplayTuning.Current;Check(tuning.baseMetabolismMultiplier==.5f&&tuning.movementMetabolismMultiplier==.5f&&tuning.nutritionGainMultiplier==.5f,"基础、行动与获取默认同时降至一半");
            Check(tuning.mergeStaggerBatches&&tuning.mergePhaseBuckets==16,"默认启用16批空间基因错峰");
            // ★ 适配：旧精确数值用例固定原结算边界；错峰的时间守恒在下方单独用真实实体连续验证。
            tuning.mergeStaggerBatches=false;
            Check(SimulationSubsteps.Count(.5000002f)==5&&SimulationSubsteps.Count(.5001f)==6&&SimulationSubsteps.Count(0)==0,"微小浮点尾数不增加整轮行为，真实超额仍增加子步");
            float sliceSum=0;int slices=SimulationSubsteps.Count(.5000002f);for(int i=0;i<slices;i++)sliceSum+=SimulationSubsteps.Slice(.5000002f,i,slices);
            Check(Mathf.Abs(sliceSum-.5000002f)<.0000001f,"尾数并入最后子步，交付时间完整保留");
            var deadlines=new HashSet<double>();for(int i=0;i<64;i++){double due=CohortDeadline.Next(10,new Vector3(i*12,0,0),1,6,.5f,16);CheckDeadline(due,10);deadlines.Add(due);}
            Check(deadlines.Count>=8,"相同基因分散空间格产生多批截止时间");
            bool invalidPhase=false;try{GameplayTuning.Parse("{\"version\":1,\"mergePhaseBuckets\":0}");}catch(InvalidDataException){invalidPhase=true;}Check(invalidPhase,"拒绝无效错峰批次数，避免除零");
            Check(GeneDatabase.Get(MultipleBirthEvolutionUpgrade.GeneId)?.LogicScriptId=="MultipleBirthGeneLogic"&&GeneTreeStorage.Active.edges.Any(e=>e.from==MultipleBirthEvolutionUpgrade.SourceGeneId&&e.to==MultipleBirthEvolutionUpgrade.GeneId&&e.kind=="error"),"多胎基因注册并接入繁殖出错树");
            if (System.Environment.GetCommandLineArgs().Contains("-darwinReserveOnly"))
            {
                CheckMultipleBirthReserve(Land(planet));
                yield break;
            }
            var home=Land(planet);var producer=EcologyDefaults.Template("producer").CreateGenome();producer.Genes.RemoveAll(g=>g.DefinitionId=="gene_reproduction");
            var scheduler=Object.FindFirstObjectByType<EntityWorkScheduler>();Check(scheduler!=null,"游戏根节点实际安装全局调度");tuning.mergeQuietSeconds=0;
            var clones=new List<DarwinEntity>();for(int i=0;i<24;i++)clones.Add(Spawn(producer,home+Vector3.right*((i%6)*.35f)+Vector3.forward*(i/6*.35f)));
            var far=Spawn(producer,home+Vector3.right*tuning.mergeRadius*4);var changed=RandomSpawnRecipe.Clone(producer);changed.Genes.First(g=>g.DefinitionId=="gene_repair").Value=61;var different=Spawn(changed,home+Vector3.forward*2);
            foreach(var entity in EntityRegistry.All)Food(entity,10,30);
            var baseline=clones.Select(EntitySaveState.Capture).ToArray();
            float beforeLife=clones[0].GetComponent<EntityLifeCycle>().Progress;long representatives=scheduler.RepresentativeSteps,shared=scheduler.SharedMemberSteps;
            scheduler.Advance(.5f);
            Check(scheduler.SharedMemberSteps-shared>=23*5&&scheduler.RepresentativeSteps-representatives<=3*5,"24个近邻共享代表基础计算，远处或不同基因分组");
            Check(clones.All(e=>Mathf.Abs(e.GetComponent<EntityLifeCycle>().Progress-clones[0].GetComponent<EntityLifeCycle>().Progress)<.0001f)&&clones[0].GetComponent<EntityLifeCycle>().Progress>beforeLife,"合并成员各自保留寿命且继续成长");
            Check(clones.Select(e=>EcologyIdentity.Of(e)).Distinct().Count()==24&&clones.Select(e=>e.Genes.Genome.Genes[0].InstanceId).Distinct().Count()==24,"合并计算不合并实体或基因实例身份");
            Check(clones.All(e=>(StationaryCohortKernel.Values(e.GetComponent<EntityStats>())-StationaryCohortKernel.Values(clones[0].GetComponent<EntityStats>())).sqrMagnitude<.00001f),"代表营养变化应用给全部兼容近邻");
            var merged=StationaryCohortKernel.Values(clones[0].GetComponent<EntityStats>());float mergedLife=clones[0].GetComponent<EntityLifeCycle>().Progress;
            for(int index=0;index<clones.Count;index++)baseline[index].Restore(clones[index]);
            for(int step=0;step<5;step++)foreach(var entity in clones){entity.Genes.AdvanceSimulation(.1f);entity.GetComponent<EntityVitals>().AdvanceShared(.1f);}
            Check((merged-StationaryCohortKernel.Values(clones[0].GetComponent<EntityStats>())).sqrMagnitude<.000001f&&Mathf.Abs(mergedLife-clones[0].GetComponent<EntityLifeCycle>().Progress)<.00001f,"相同状态下共享结算与逐体计算的营养/寿命数值一致");
            clones[1].GetComponent<EntityStats>().Modify("health",-5,false);scheduler.Advance(.1f);
            Check(!EntityWorkScheduler.Dormant(clones[1].Genes)&&clones.Skip(2).All(e=>e.GetComponent<EntityStats>().CapacityRemaining("health")==0),"受伤实体立即拆组且伤害不传播给其他成员");
            var debt=EntitySaveState.Capture(clones[2]);Check(debt.pendingSimulationTime>0&&JsonUtility.FromJson<EntitySaveState>(JsonUtility.ToJson(debt)).pendingSimulationTime==debt.pendingSimulationTime,"欠算时间进入序列化快照");
            session.SaveNow(false);var pendingDisk=WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id));Check(pendingDisk.entities.Any(e=>e.pendingSimulationTime>0),"欠算时间实际落盘并通过完整世界校验");
            scheduler.enabled=false;float old=clones[2].GetComponent<EntityLifeCycle>().Progress;EntityWorkScheduler.AdvanceUnscheduled(clones[2].Genes,.1f);Check(clones[2].Genes.PendingSimulationTime==0&&clones[2].GetComponent<EntityLifeCycle>().Progress>old,"停用合并后补清欠下时间");scheduler.enabled=true;
            clones[2].Genes.PendingSimulationTime=12;EntityWorkScheduler.AdvanceUnscheduled(clones[2].Genes,.1f);Check(Mathf.Abs(clones[2].Genes.PendingSimulationTime-7)<.0001f,"大额欠算按每次补算上限分段处理，剩余时间继续保留");
            EntityWorkScheduler.AdvanceUnscheduled(clones[2].Genes,.1f);EntityWorkScheduler.AdvanceUnscheduled(clones[2].Genes,.1f);Check(clones[2].Genes.PendingSimulationTime==0,"后续补算可以真正追平累计时间");
            WorldAuthority.IsReplica=true;old=clones[0].GetComponent<EntityLifeCycle>().Progress;scheduler.Advance(1);WorldAuthority.IsReplica=false;Check(clones[0].GetComponent<EntityLifeCycle>().Progress==old,"联机副本不独立推进共享生命");
            // 验证阶段切换不再独立变异，所有成员仍继续成年。
            foreach(var entity in clones)
            {
                entity.Genes.RestoreStageState(AgeState.Infant,1,1);
                entity.Genes.Recalculate();
                // ★ 修复（防Bug回归）：按当前自然年限把进度布置在半个验收间隔以内，固定进度差会随年限调整失效。
                float remaining=NaturalPopulationPace.LifeSpeed(entity.Genes)*.25f;
                entity.GetComponent<EntityLifeCycle>().RestoreProgress(LifeCycleSettings.Load().adultProgress-remaining);
            }
            tuning.mutationAttemptsPerFrame=100;tuning.mergeQuietSeconds=0;long attempts=MutationRoundController.Attempts;yield return null;scheduler.Advance(.5f);
            Check(MutationRoundController.Attempts==attempts&&clones.All(e=>e.Genes.CurrentAge==AgeState.Adult),"阶段切换不再单独变异，但所有合并成员照常成年");
            Check(clones.All(e=>e.GetComponent<EntityEnvironmentHazard>().CurrentTemperature==0),"共享、拆组和欠账补算尊重被禁用的环境组件");
            // 满预算时只延期，不能把其他组的时间直接丢掉。
            tuning.mergeGroupsPerFrame=1;scheduler.Advance(.5f);Check(EntityRegistry.All.Any(e=>e.Genes.PendingSimulationTime>=.49f),"全局共享预算不足时保留其他组的模拟时间");tuning.mergeGroupsPerFrame=128;
            Clear();yield return null;
            // ★ 修复（防Bug回归）：孤立实体改走逐体补算后，仍必须结清寿命/营养；热循环不能反复分配分组对象。
            var singleton=Spawn(producer,home);Food(singleton,10,30);var initialSingle=EntitySaveState.Capture(singleton);
            scheduler.Advance(.5f);int warmedPool=scheduler.CohortPoolSize;
            scheduler.Advance(.5f);scheduler.Advance(.5f);
            var singleValues=StationaryCohortKernel.Values(singleton.GetComponent<EntityStats>());float singleLife=singleton.GetComponent<EntityLifeCycle>().Progress;
            Check(scheduler.CohortPoolSize==warmedPool,"重复结算孤立实体复用分组对象，不逐帧分配新组");
            initialSingle.Restore(singleton);
            for(int i=0;i<3;i++){singleton.Genes.AdvanceSimulation(.5f);StationaryCohortKernel.AdvanceCore(singleton.Genes,.5f);}
            Check((singleValues-StationaryCohortKernel.Values(singleton.GetComponent<EntityStats>())).sqrMagnitude<.000001f&&Mathf.Abs(singleLife-singleton.GetComponent<EntityLifeCycle>().Progress)<.00001f,"孤立实体批量补算与原逐体生命/营养结算一致");
            singleton.Genes.Genome.Genes.First(g=>g.DefinitionId=="gene_repair").Value+=1;singleton.Genes.Recalculate();scheduler.Advance(.5f);
            Check(scheduler.SignatureCacheSize==1,"基因变化后签名缓存回收旧版本，只保留当前实体引用");
            Clear();scheduler.Advance(.1f);Check(scheduler.SignatureCacheSize==0,"世界清场后签名缓存不保留已注销实体");yield return null;
            // ★ 修复（防Bug回归）：连续低步长必须分散补算，寿命已推进量加欠账应等于全部交付时间。
            tuning.mergeStaggerBatches=true;var spread=new List<DarwinEntity>();for(int i=0;i<64;i++){var e=Spawn(producer,home+Vector3.right*i*tuning.mergeRadius*2);Food(e,10,30);spread.Add(e);}
            var starts=spread.Select(e=>e.GetComponent<EntityLifeCycle>().Progress).ToArray();var speeds=spread.Select(e=>StationaryCohortKernel.LifeSpeed(e.Genes)).ToArray();int peak=0,workingFrames=0;
            for(int frame=0;frame<120;frame++)
            {
                var previous=spread.Select(e=>e.Genes.PendingSimulationTime).ToArray();scheduler.Advance(1f/60);int settled=spread.Where((e,index)=>e.Genes.PendingSimulationTime<previous[index]+1f/60-.00001f).Count();peak=Math.Max(peak,settled);if(settled>0)workingFrames++;
            }
            Check(workingFrames>=16&&peak<64,"64个分散静止实体分批结算，不再全体同时补算");
            Check(spread.Select((e,index)=>Mathf.Abs(e.GetComponent<EntityLifeCycle>().Progress-starts[index]+e.Genes.PendingSimulationTime*speeds[index]-2*speeds[index])).All(error=>error<.0001f),"两秒连续错峰后每个实体已结算寿命与欠账严格守恒");
            tuning.mergeStaggerBatches=false;tuning.mergeStationaryEntities=false;scheduler.Advance(.05f);
            Check(spread.All(e=>e.Genes.PendingSimulationTime==0),"热关闭合并后所有错峰欠账完整结清");tuning.mergeStationaryEntities=true;Clear();scheduler.Advance(.1f);
            tuning.mergeStaggerBatches=true;var dense=new List<DarwinEntity>();for(int i=0;i<24;i++){var e=Spawn(producer,home);Food(e,10,30);dense.Add(e);}long denseShared=scheduler.SharedMemberSteps;
            for(int i=0;i<60;i++)scheduler.Advance(1f/60);
            Check(scheduler.SharedMemberSteps-denseShared>=23,"开启错峰后真实同格近邻仍共享代表计算");
            Check(dense.All(e=>(StationaryCohortKernel.Values(e.GetComponent<EntityStats>())-StationaryCohortKernel.Values(dense[0].GetComponent<EntityStats>())).sqrMagnitude<.00001f),"错峰共享不改变一致近邻的生命营养差异");
            tuning.mergeStaggerBatches=false;Clear();scheduler.Advance(.1f);
            var killer=Spawn(producer,home,AgeState.Infant);killer.GetComponent<EntityLifeCycle>().RestoreProgress(LifeCycleSettings.Load().adultProgress-NaturalPopulationPace.LifeSpeed(killer.Genes)*.04f);var manual=killer.gameObject.AddComponent<EntityManualControl>();manual.BeginControl(planet.transform);
            var ghost=Spawn(EcologyDefaults.Template("producer").CreateGenome(),home+Vector3.right*5);ghost.Genes.IsGestating=true;ghost.Genes.Recalculate();var ready=Reproduction(ghost).CaptureState();ready.gestation=0;Reproduction(ghost).RestoreState(ready);ghost.GetComponent<EntityStats>().Modify("health",-5,false);
            killer.Genes.OnEvaluationChanged+=_=>{if(EcologyQueries.Alive(ghost))EntityDeathSettlement.Die(ghost);};scheduler.Advance(.1f);
            Check(EntityRegistry.All.Count==1&&!ghost.gameObject.activeInHierarchy,"高优先级先处理后，已死亡的后续快照成员不能继续生产后代");
            var replicaBefore=StationaryCohortKernel.Values(killer.GetComponent<EntityStats>());WorldAuthority.IsReplica=true;clock.Play();typeof(EntityVitals).GetMethod("Update",Private).Invoke(killer.GetComponent<EntityVitals>(),null);clock.Pause();WorldAuthority.IsReplica=false;
            Check(StationaryCohortKernel.Values(killer.GetComponent<EntityStats>())==replicaBefore,"联机副本的原Vitals.Update也不重复消耗营养");
            Clear();yield return null;
            var hunter=Spawn(EcologyDefaults.Template("mobile").CreateGenome(),home);hunter.Genes.Genome.Genes.First(g=>g.DefinitionId=="gene_heterotrophy").Value=100;hunter.Genes.Recalculate();Food(hunter,0,0);
            float absorbed=NutritionTransfer.Digest(hunter,10);Check(Mathf.Abs(absorbed-5)<.001f,"完全消化的猎食者在半速获取下只吸收一半预算");
            var victim=Spawn(producer,home+Vector3.right*3);Food(hunter,0,0);float biomass=ColonyResource.Biomass(victim);var corpse=EntityDeathSettlement.Die(victim,hunter);var accepted=StationaryCohortKernel.Values(hunter.GetComponent<EntityStats>());
            Check(corpse!=null&&Mathf.Abs(accepted.y+accepted.z+corpse.State.energy-biomass)<.001f,"降低捕猎获取后实际吸收加剩余尸体仍严格守恒");
            Clear();yield return null;
            var grades=new List<ColonyResource>();foreach(float energy in new[]{10f,30,90,270,810})grades.Add(ColonyResource.Create(new ColonyResourceSave{id=Guid.NewGuid().ToString("N"),kind=ColonyResourceKind.Energy,group=Guid.NewGuid().ToString("N"),energy=energy,local=EcologyQueries.ToLocal(home+Vector3.right*grades.Count*2),scale=Vector3.one}));
            for(int i=0;i<5;i++){var block=new MaterialPropertyBlock();grades[i].GetComponent<Renderer>().GetPropertyBlock(block);ColorUtility.TryParseHtmlString(EnergyBlockGrades.Table.levels[i].color,out var color);Check(EnergyBlockGrades.Level(grades[i].State.energy)==i&&block.GetColor("_BaseColor")==color,"五级能量块实际颜色与能量范围 "+(i+1));}
            var screenshotCamera=Camera.main.GetComponent<OrbitCamera>();screenshotCamera.ReturnToEntity(grades[2].transform.position);yield return null;if(!Application.isBatchMode){yield return new WaitForEndOfFrame();ScreenCapture.CaptureScreenshot(Path.Combine(Folder,"energy-levels.png"));yield return null;}
            grades[4].State.energy=10;grades[4].GetComponent<EnergyBlockGradeVisual>().Refresh();Check(grades[4].name.Contains("Lv.1")&&grades[4].Capture().energy==10,"能量耗尽降级且存档不凭等级补能量");ColonyResource.ClearWorld();
            var parentGenome=EcologyDefaults.Template("producer").CreateGenome();parentGenome.Genes.RemoveAll(g=>g.DefinitionId=="gene_reproduction");parentGenome.Add(GeneInstance.Create(MultipleBirthEvolutionUpgrade.GeneId,100,1));var parent=Spawn(parentGenome,home);Food(parent,10,100);var mate=Spawn(parentGenome,home+Vector3.right*3);Food(mate,10,100);Physics.SyncTransforms();
            Check(parent.Genes.GetAttribute("growthSpeed")>0,"多胎分支未孕育时不常驻抑制成长");
            var reproduction=Reproduction(parent);reproduction.OnUpdate(.1f);var pregnancy=reproduction.CaptureState();Check(parent.Genes.IsGestating&&pregnancy.litter?.planned==5,"真实多胎孕育固定五胎并支付相应预算");pregnancy.gestation=0;reproduction.RestoreState(pregnancy);
            EntityPopulationLimit.UseSnapshot(new WorldGameSettings{entityLimit=4});reproduction.OnUpdate(.1f);pregnancy=reproduction.CaptureState();Check(EntityRegistry.All.Count==4&&parent.Genes.IsGestating&&pregnancy.litter.remaining==3,"数量上限只交付两胎并保留剩余三胎");
            session.SaveNow(false);var saved=WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id));string parentId=EcologyIdentity.Of(parent);Check(saved.entities.Single(e=>e.ecology.id==parentId).reproduction.Any(r=>r.litter?.remaining==3),"待出生胎数实际写入JSON磁盘存档");
            var bad=JsonUtility.FromJson<WorldSaveData>(JsonUtility.ToJson(saved));bad.entities.Single(e=>e.ecology.id==parentId).reproduction.First(r=>r.litter!=null).litter.remaining=99;bool rejected=false;try{WorldSaveStore.Validate(bad);}catch(InvalidDataException){rejected=true;}Check(rejected&&EcologyQueries.Alive(parent),"损坏胎数在清场前拒绝");
            session.Open(saved);yield return Wait(()=>!session.Busy,"读回多胎");clock.Pause();parent=EcologyIdentity.Find(parentId);reproduction=Reproduction(parent);Check(reproduction.CaptureState().litter.remaining==3,"读档恢复三胎且不重置到五胎");
            EntityPopulationLimit.UseSnapshot(new WorldGameSettings{entityLimit=20});for(int i=0;i<5&&parent.Genes.IsGestating;i++)reproduction.OnUpdate(.1f);Check(EntityRegistry.All.Count==7&&!parent.Genes.IsGestating,"释放空位后只出生剩余三胎，总共五个后代");
            Clear();yield return null;
            var queenGenome=EcologyDefaults.Template("ant_founder").CreateGenome();queenGenome.Genes.RemoveAll(g=>g.DefinitionId=="gene_reproduction");queenGenome.Add(GeneInstance.Create(MultipleBirthEvolutionUpgrade.GeneId,100,1));var queenEntity=Spawn(queenGenome,home);var queen=AntColonyMember.Ensure(queenEntity.GetComponent<PopulationBehavior>());queen.Assign(AntRole.Queen,Guid.NewGuid().ToString("N"));queen.Population.EnsureMembership();Food(queenEntity,10,100);queen.Advance(.1f);
            Check(queen.Genes.IsGestating&&queen.State.litter?.planned==5,"蚁群王后接入相同多胎策略");queen.State.reproductionTimer=0;queen.Advance(.1f);Check(EntityRegistry.All.Count>1&&queen.Capture().litter?.remaining<5,"王后实际交付多胎并保留进度");
            var workerEntity=Spawn(queenGenome,home+Vector3.right*15);var worker=AntColonyMember.Ensure(workerEntity.GetComponent<PopulationBehavior>());worker.Assign(AntRole.Worker,queen.GroupId);worker.Population.EnsureMembership();Food(workerEntity,6.9f,0);
            int capBefore=EntityPopulationLimit.Maximum;EntityPopulationLimit.UseSnapshot(new WorldGameSettings{entityLimit=EntityRegistry.All.Count+1});
            Check(EntityPopulationLimit.CanSpawn&&!ColonyContinuityPriority.CanSpawn(worker.Genes)&&ColonyContinuityPriority.CanSpawn(queen.Genes),"接近全局上限时普通繁殖让出真实空位，王后可以使用且不突破上限");EntityPopulationLimit.UseSnapshot(new WorldGameSettings{entityLimit=capBefore});
            var successorEntity=Spawn(queenGenome,home+Vector3.forward*20);var successorQueen=AntColonyMember.Ensure(successorEntity.GetComponent<PopulationBehavior>());successorQueen.Assign(AntRole.Queen,Guid.NewGuid().ToString("N"));
            for(int i=0;i<EcologyDefaults.Current.minimumWorkers;i++){var helper=Spawn(queenGenome,home+Vector3.forward*(22+i*3));AntColonyMember.Ensure(helper.GetComponent<PopulationBehavior>()).Assign(AntRole.Worker,successorQueen.GroupId);}
            Check(successorQueen.ChooseBirthRole()==AntRole.Reproductive,"首批工匠到位的小群优先培养后继繁殖个体");
            var supply=ColonyResource.Convert(queen.GroupId,worker.transform.position,100,false);worker.State.patrolRemaining=20;ColonyFeeding.Find(worker,false);string locked=worker.State.plan.supply;
            var competitor=ColonyResource.Convert(queen.GroupId,worker.transform.position+Vector3.Cross(EcologyQueries.Up(worker.transform.position),Vector3.up).normalized*4,100,false);worker.transform.position=competitor.transform.position;ColonyFeeding.Find(worker,false);Check(worker.State.plan.supply==locked,"出现更近可用补给时不抢占尚有效的原计划");
            Food(workerEntity,7.1f,0);Check(ColonyFeeding.WantsFood(worker)&&ColonyFeeding.Find(worker,false)?.State.id==locked,"越过开始补给线后仍保留本次补给和固定目标");
            for(int i=0;i<30&&ColonyFeeding.WantsFood(worker);i++)ColonyResource.Feed(worker,.1f);
            worker.GetComponent<EntityStats>().TryGet("nutrient",out float fed);Check(fed>=tuning.memberFeedResume&&!ColonyFeeding.WantsFood(worker),"吃到恢复线才释放补给任务");
            Food(workerEntity,6,0);ColonyFeeding.Find(worker,false);var depleted=ColonyResource.Find(worker.State.plan.supply);string depletedId=depleted.State.id;depleted.Remove();Check(ColonyFeeding.Find(worker,false)!=null&&worker.State.plan.supply!=depletedId,"补给耗尽失效后才选择新资源");
            Check(worker.Capture().plan!=null&&EntityTaskPlan.Priority(ColonyActivity.Feed)>EntityTaskPlan.Priority(ColonyActivity.Transport),"计划成对保存且补给优先于运输/巡逻");
            yield return null;yield return new WaitForEndOfFrame();ScreenCapture.CaptureScreenshot(Path.Combine(Folder,"runtime.png"));yield return null;
        }
        private static void CheckDeadline(double due,double after){if(due<=after||due>after+.500001)throw new InvalidOperationException("错峰截止时间必须处于下一间隔内");}
    }
}
