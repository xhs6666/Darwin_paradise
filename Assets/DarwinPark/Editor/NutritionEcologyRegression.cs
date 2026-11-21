using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using DarwinPark.Genetics.Mutation;
using DarwinPark.Planet;
using DarwinPark.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using Object=UnityEngine.Object;

namespace DarwinPark.EditorTools
{
    // ★ 新增：用真实世界和实际存档覆盖营养守恒、寄生生命周期、外来卵、工匠运输以及展开后的下拉菜单。
    [InitializeOnLoad] public static class NutritionEcologyRegression
    {
        private const string Key="DarwinPark.NutritionEcologyReview";
        private static bool _started;
        private static readonly List<string> Passed=new List<string>();
        private static readonly BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        private static string Folder=>Path.GetFullPath("Artifacts/NutritionEcologyReview");
        static NutritionEcologyRegression()
        {
            EditorApplication.update+=()=>
            {
                if(_started||!Application.isPlaying||!SessionState.GetBool(Key,false)||LanSession.Instance==null)return;
                _started=true;LanSession.Instance.StartCoroutine(Guard());
            };
        }
        public static void RunBatch()
        {
            Application.runInBackground=true;SessionState.SetBool(Key,true);
            EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");EditorApplication.EnterPlaymode();
        }
        public static void RunStarvationBatch(){SessionState.SetBool(Key+".Starvation",true);RunBatch();}
        public static void RunRecoveryBatch(){SessionState.SetBool(Key+".Recovery",true);RunBatch();}
        public static void RunPopulationRecoveryBatch(){SessionState.SetBool(Key+".PopulationRecovery",true);RunBatch();}
        public static void RunGeneValueBatch(){SessionState.SetBool(Key+".GeneValue",true);RunBatch();}
        private static void Check(bool value,string message){if(!value)throw new InvalidOperationException(message);Passed.Add(message);}
        private static void Near(float a,float b,string message)=>Check(Mathf.Abs(a-b)<.002f,message+" ["+a+" / "+b+"]");
        private static IEnumerator Guard()
        {
            Directory.CreateDirectory(Folder);File.WriteAllText(Path.Combine(Folder,"result.txt"),"RUNNING");
            string error=null;var stack=new Stack<IEnumerator>();stack.Push(Run());
            while(stack.Count>0)
            {
                bool next=false;object current=null;
                try{next=stack.Peek().MoveNext();if(next)current=stack.Peek().Current;}
                catch(Exception ex){error=ex.ToString();Debug.LogException(ex);break;}
                if(!next){stack.Pop();continue;}
                if(current is IEnumerator nested)stack.Push(nested);else yield return current;
            }
            File.WriteAllText(Path.Combine(Folder,"result.txt"),(error==null?"PASS":"FAIL")+"\n"+error+"\n"+string.Join("\n",Passed));
            SessionState.SetBool(Key,false);Debug.Log("[NutritionEcologyReview] "+(error==null?"PASS":"FAIL")+" "+Passed.Count);
            EditorApplication.Exit(error==null?0:1);
        }
        private static DarwinEntity Spawn(Vector3 point,params (string id,float value)[] definitions)
        {
            var genome=new Genome();foreach(var def in definitions)genome.Add(GeneInstance.Create(def.id,def.value,GeneDatabase.Get(def.id).Tier));
            var before=EntityRegistry.All.ToArray();DarwinEntity.Spawner(genome,point,"营养回归实体");var entity=EntityRegistry.All.Single(e=>!before.Contains(e));
            entity.Genes.mutationChance=0;entity.GetComponent<EntityLifeCycle>().RestoreProgress(0);entity.Genes.RestoreStageState(AgeState.Infant,1,1);entity.Genes.Recalculate();
            foreach(var component in entity.GetComponents<MonoBehaviour>())
                if(component is EntityGeneController||component is DarwinPark.Entities.Vitals.EntityVitals||component is DarwinPark.Entities.Vitals.EntityEnvironmentHazard||component is PlanetGravity||component is EntitySurfaceAnchor||component is PopulationBehavior||component is TerritoryBehavior||component.GetType().Name=="EntityAIController")component.enabled=false;
            entity.GetComponent<Rigidbody>().isKinematic=true;return entity;
        }
        private static EntityStats Stats(DarwinEntity entity)=>entity.GetComponent<EntityStats>();
        private static float Food(DarwinEntity entity){Stats(entity).TryGet("nutrient",out float food);Stats(entity).TryGet("storedNutrient",out float stored);return food+stored;}
        private static void Fill(DarwinEntity entity,float food,float stored=0)
        {var stats=Stats(entity);stats.TryGet("nutrient",out float a);stats.TryGet("storedNutrient",out float b);stats.Modify("nutrient",food-a,false);stats.Modify("storedNutrient",stored-b,false);}
        private static void Clear(){foreach(var e in EntityRegistry.All.ToArray())Object.DestroyImmediate(e.gameObject);ColonyResource.ClearWorld();}
        private static IEnumerator Capture(string name){yield return null;yield return new WaitForEndOfFrame();ScreenCapture.CaptureScreenshot(Path.Combine(Folder,name+".png"));yield return null;yield return null;}

        private static IEnumerator VerifyGeneValueEditing(WorldSessionManager session,SimulationClock clock,Vector3 home)
        {
            session.GetComponent<NaturalWorldSeeder>()?.StopAllCoroutines();
            const string nutrition="gene_nutrition",food="gene_feeding_preference";
            var actor=Spawn(home,(nutrition,20),("gene_nutrient_parasitism",50),(food,25));
            var worker=Spawn(home+Vector3.right,(nutrition,20),("gene_population",20),("gene_locomotion",70),("gene_nervous_system",50));
            var colony=AntColonyMember.Ensure(worker.GetComponent<PopulationBehavior>());
            colony.Assign(AntRole.Worker,Guid.NewGuid().ToString("N"));
            string actorId=EcologyIdentity.Of(actor),workerId=EcologyIdentity.Of(worker);
            session.SaveNow(false);
            string path=WorldSaveStore.FileFor(session.Current.id);
            var data=WorldSaveStore.Read(path);
            var definition=data.definitions.Single(g=>g.id==nutrition);
            var old=JsonUtility.FromJson<GeneDefinitionJson>(definition.json);
            old.states[0].displayName="基础代谢";old.states[0].stateId="metabolism";
            old.states.RemoveRange(1,old.states.Count-1);
            definition.json=JsonUtility.ToJson(old);
            var preference=data.definitions.Single(g=>g.id==food);
            preference.json=preference.json.Insert(1,"\"explicitState\":true,\"defaultStateId\":\"hunt\",");
            data.entities.Single(e=>e.ecology.id==actorId).genome.Genes.Single(g=>g.DefinitionId==food).StateId="hunt";
            session.Open(data);
            while(session.Busy)yield return null;
            clock.Pause();

            actor=EcologyIdentity.Find(actorId);worker=EcologyIdentity.Find(workerId);
            Check(GeneDatabase.Get(nutrition).States.Select(state=>state.StateId).SequenceEqual(new[]{"chemo","photo","hetero"}),
                "旧世界基础代谢定义读入后恢复三种营养状态");
            GeneInstance Find(DarwinEntity entity,string id)=>entity.Genes.Genome.Genes.Single(g=>g.DefinitionId==id);
            string State(DarwinEntity entity,string id)=>entity.Genes.GetEvaluation(Find(entity,id))?.State?.StateId;
            Check(State(actor,food)=="herbivore","旧世界显式状态和实例旧选项均不能覆盖数值");
            var inspector=Object.FindFirstObjectByType<GeneInspectorUI>();
            inspector.ShowEntityInfo(actor);
            var panel=(GameObject)typeof(GeneInspectorUI).GetField("_panel",Private).GetValue(inspector);
            var row=panel.GetComponentsInChildren<RectTransform>().Single(rect=>rect.name.StartsWith("Block_"+nutrition+"_",StringComparison.Ordinal));
            var editor=row.GetComponentInChildren<InputField>();
            var stateText=row.Find("Row2/StateTxt").GetComponent<Text>();
            Check(panel.GetComponentsInChildren<Dropdown>().All(dropdown=>dropdown.name!="GeneMode")&&stateText.text.Contains("矿石自养"),
                "真实详情面板只显示状态文本，没有基因状态下拉");
            editor.text="50.5";editor.onEndEdit.Invoke(editor.text);
            Check(Find(actor,nutrition).Value==50.5f&&State(actor,nutrition)=="photo"&&stateText.text.Contains("阳光自养"),
                "详情面板提交小数基因值并原地刷新成阳光自养");
            editor.text="80";editor.onEndEdit.Invoke(editor.text);
            Check(Find(actor,nutrition).Value==80&&State(actor,nutrition)=="hetero","营养值 80 进入异养");
            Check(!LanEditActions.Submit(new LanCommand{kind="geneState",entity=actorId,gene=Find(actor,food).InstanceId,name="hunt"})&&
                LanEditActions.SetGene(actor,Find(actor,food).InstanceId,75)&&State(actor,food)=="hunt",
                "旧状态命令失效，修改食性基因值才会转为捕猎");

            var frozen=worker.GetComponent<AntColonyMember>();
            Check(frozen.Frozen&&LanEditActions.SetGene(worker,Find(worker,nutrition).InstanceId,66),"工匠基因锁允许权威手动修改数值");
            worker.Genes.Recalculate();
            Check(Find(worker,nutrition).Value==66,"重复重算保留工匠的手动修改");
            Find(worker,nutrition).Value=22;worker.Genes.Recalculate();
            Check(Find(worker,nutrition).Value==66,"工匠遗传锁仍还原未经授权的值变化");
            session.SaveNow(false);
            data=WorldSaveStore.Read(path);
            session.Open(data);
            while(session.Busy)yield return null;
            Check(Find(EcologyIdentity.Find(workerId),nutrition).Value==66&&Find(EcologyIdentity.Find(actorId),nutrition).Value==80&&
                State(EcologyIdentity.Find(actorId),nutrition)=="hetero","真实存档重载后保留修复定义和手动修改的基因值");
        }

        private static void VerifyStarvation(PlanetTerrainMeshBuilder planet)
        {
            // ★ 新增：在真实可通行陆地上，从缓存巡逻意图切到捕食、伤害和营养结算。
            var graph=planet.Data.Navigation;
            var direction=graph.Directions.First(d=>graph.Dry(d));
            var home=EcologyQueries.Surface(planet.transform.TransformPoint(direction*planet.radius));
            var hunter=Spawn(home,("gene_growth",20),("gene_nutrition",80),("gene_heterotrophy",75),
                ("gene_locomotion",75),("gene_nervous_system",50),("gene_observation",80),("gene_territory",50));
            var prey=Spawn(home+EcologyQueries.Up(home)*.2f,("gene_growth",20),("gene_locomotion",75));
            var territory=hunter.GetComponent<TerritoryBehavior>();
            territory.Restore(EcologyQueries.ToLocal(home),true,0,Vector3.zero);
            hunter.GetComponent<Rigidbody>().isKinematic=false;
            Stats(prey).TryGet("health",out float health);
            Stats(prey).Modify("health",1-health,false);
            Physics.SyncTransforms();
            Fill(hunter,10);
            hunter.Genes.AdvanceSimulation(.02f);
            Check(EcologyQueries.Alive(prey),"非饥饿的领地实体不主动攻击");
            Check(NutritionTransfer.CanDigest(hunter.Genes)&&hunter.Genes.CurrentAge==AgeState.Infant,"幼年测试实体具有有效消化和攻击能力");
            Fill(hunter,0);
            hunter.Genes.AdvanceSimulation(.02f);
            Check(!EcologyQueries.Alive(prey)&&Food(hunter)>0,"幼年异养实体口粮归零后同一模拟批击杀可见猎物并获得营养");
            var summary=new GameObject("断粮实体详情回归",typeof(RectTransform));
            var refresh=EntitySummaryView.Build(summary.transform,hunter);
            var activity=summary.transform.Find("Activity").GetComponent<Text>();
            refresh();
            Check(activity.text.Contains("捕猎"),"详情状态显示实际捕猎");
            Fill(hunter,0);
            hunter.Genes.AdvanceSimulation(.02f);
            refresh();
            Check(activity.text.Contains("寻找猎物"),"无存活猎物时详情显示寻找猎物");
            Fill(hunter,10);
            hunter.Genes.AdvanceSimulation(.02f);
            refresh();
            Check(!activity.text.Contains("捕猎")&&!activity.text.Contains("寻找猎物"),"恢复饱食后详情清除旧觅食状态");
            Object.DestroyImmediate(summary);

            var herbivore=Spawn(home,("gene_growth",20),("gene_nutrition",80),("gene_heterotrophy",75),
                ("gene_locomotion",75),("gene_nervous_system",50),("gene_observation",80),("gene_feeding_preference",25));
            herbivore.Genes.Genome.Genes.Single(g=>g.DefinitionId=="gene_feeding_preference").Value=25;
            herbivore.Genes.Recalculate();
            var mover=Spawn(home,("gene_locomotion",75));
            Check(!NutritionTransfer.FoodTargetAllowed(herbivore.Genes,mover),"食草偏好仍排除移动猎物");
            Check(!NutritionTransfer.CanHuntForFood(mover.Genes),"只有行动能力仍不授予营养捕猎资格");
            Fill(mover,0);
            Check(EntityStatePresentation.Current(mover)=="饥饿","无异养能力的独立实体显示饥饿");

            Clear();
            var soldier=Spawn(home,("gene_growth",20),("gene_nutrition",80),("gene_heterotrophy",75),
                ("gene_locomotion",75),("gene_nervous_system",50),("gene_observation",80),("gene_population",20));
            soldier.Genes.RestoreStageState(AgeState.Adult,3,2);
            var member=AntColonyMember.Ensure(soldier.GetComponent<PopulationBehavior>());
            member.Assign(AntRole.Soldier,Guid.NewGuid().ToString("N"));
            var target=Spawn(home+EcologyQueries.Up(home)*.2f,("gene_growth",20));
            Physics.SyncTransforms();
            EntityPerceptionHub.Notice(soldier.Genes,target);
            Check(!member.Young&&PerceivedTargets.Valid(soldier.Genes,target,false,out _),"成年士兵已发现种群范围内可抵达的外群猎物");
            member.AfterKill();Fill(soldier,0);
            member.Advance(.02f);
            member.Destination(out _,out var acquired,out _);
            Check(acquired==target&&member.Activity==ColonyActivity.Hunt,"成年士兵断粮且没有补给时立即结束击杀后的巡逻等待");
        }

        private static void VerifyRecovery(PlanetTerrainMeshBuilder planet)
        {
            var graph=planet.Data.Navigation;
            Vector3 south=graph.Directions.Where(graph.Dry).OrderBy(d=>d.y).First();
            Vector3 home=EcologyQueries.Surface(planet.transform.TransformPoint(south*planet.radius));
            var plant=Spawn(home,("gene_growth",20),("gene_nutrition",50),("gene_photosynthesis",50));
            var sun=Object.FindFirstObjectByType<SunSystem>();
            Fill(plant,0);
            double best=double.NegativeInfinity;float daylight=0;
            for(int angle=0;angle<360;angle++)
            {
                float value=Vector3.Dot(SunSystem.DirectionAt(angle),EcologyQueries.Up(home));
                if(value>best){best=value;daylight=angle;}
            }
            Check(SunSystem.DirectionAt(0).y>.3f&&SunSystem.DirectionAt(180).y<-.3f,"太阳轨道为南北半球交替提供直射");
            sun.OrbitAngle=daylight+180;sun.SendMessage("Update");plant.Genes.AdvanceSimulation(.1f);
            Near(Food(plant),0,"阳光自养在背光面不产生食物");
            sun.OrbitAngle=daylight;sun.SendMessage("Update");plant.Genes.AdvanceSimulation(.1f);
            Check(Food(plant)>0,"南部陆地光合植物口粮归零后在进入光照时恢复增长");

            Clear();
            var lone=Spawn(home,("gene_growth",20),("gene_nutrition",80),("gene_heterotrophy",75),("gene_locomotion",75),("gene_nervous_system",50));
            var prey=Spawn(home+EcologyQueries.Up(home)*.2f,("gene_growth",20));
            lone.GetComponent<Rigidbody>().isKinematic=false;Fill(lone,0);
            Stats(prey).Modify("health",-99,false);Physics.SyncTransforms();
            lone.Genes.AdvanceSimulation(.02f);
            Check(!EcologyQueries.Alive(prey)&&Food(lone)>0,"缺少远距观察基因的独立异养实体可捕食贴身活体");

            Clear();
            var scavenger=Spawn(home,("gene_growth",20),("gene_nutrition",80),("gene_heterotrophy",75),("gene_scavenging",75));
            var corpse=EntityDeathSettlement.Die(Spawn(home,("gene_growth",20)));
            float energy=corpse.State.energy;Fill(scavenger,0);
            scavenger.GetComponent<CorpseFeeding>().Advance(.2f);
            Check(Food(scavenger)>0&&corpse.State.energy<energy,"唯一一具尸体可被有食腐能力的独立实体利用");
            Near(Food(scavenger)+corpse.State.energy,energy,"单尸体的食腐能量守恒");

            Clear();
            var founder=EcologyDefaults.Template("ant_founder");
            DarwinEntity SpawnLegacyAnt(Vector3 point)=>Spawn(point,founder.template.Genes.Where(g=>g.DefinitionId!="gene_heterotrophy").Select(g=>(g.DefinitionId,g.Value)).ToArray());
            string group=Guid.NewGuid().ToString("N");
            var queen=SpawnLegacyAnt(home).GetComponent<AntColonyMember>();queen.Assign(AntRole.Queen,group);
            var worker=SpawnLegacyAnt(home).GetComponent<AntColonyMember>();worker.Assign(AntRole.Worker,group);
            var soldier=SpawnLegacyAnt(home).GetComponent<AntColonyMember>();soldier.Assign(AntRole.Soldier,group);
            var target=Spawn(home+EcologyQueries.Up(home)*.2f,("gene_growth",20),("gene_locomotion",75));Stats(target).Modify("health",-99,false);
            Fill(queen.Entity,0);Fill(worker.Entity,0);Fill(soldier.Entity,0);Physics.SyncTransforms();
            EntityPerceptionHub.Notice(soldier.Genes,target);
            queen.Population.Advance(.1f);
            soldier.Destination(out _,out var acquired,out _);
            Check(soldier.WorkingRole==AntRole.Soldier&&soldier.Genes.GetAttribute("attack")>0,"王后授权幼年旧士兵，缺少旧档口部属性时仍有分工攻击");
            Check(acquired==target,"王后已给临时士兵指定可达猎物");
            soldier.GetComponent<Rigidbody>().isKinematic=false;soldier.Genes.AdvanceSimulation(.02f);
            var cargo=ColonyResource.All.Single(r=>r.State.kind==ColonyResourceKind.Corpse);
            Check(!EcologyQueries.Alive(target)&&cargo.State.group==group,"受王后派遣的士兵实际击杀并留下同群尸体");
            worker.State.scan=0;queen.Population.Advance(.65f);
            Check(worker.State.carriedResource==cargo.State.id,"断粮工匠接受王后派工并领取士兵留下的尸体");
            worker.transform.position=EcologyQueries.ToWorld(worker.State.deliveryPoint);
            queen.Population.Advance(.1f);
            var stock=ColonyResource.All.Single(r=>r.State.kind==ColonyResourceKind.Nursery);
            Check(ColonyResource.Find(cargo.State.id)==null&&stock.State.energy>0,"工匠将尸体转为真实补给");
            queen.Population.Advance(.1f);
            Check(Food(queen.Entity)>0,"饥饿王后自动吸收新补给");

            Clear();
            group=Guid.NewGuid().ToString("N");
            queen=SpawnLegacyAnt(home).GetComponent<AntColonyMember>();queen.Assign(AntRole.Queen,group);
            var workers=new[]{SpawnLegacyAnt(home).GetComponent<AntColonyMember>(),SpawnLegacyAnt(home).GetComponent<AntColonyMember>()};
            foreach(var adult in workers){adult.Genes.RestoreStageState(AgeState.Adult,3,2);adult.Assign(AntRole.Worker,group);}
            queen.Population.Advance(.1f);
            Check(workers.Count(x=>x.WorkingRole==AntRole.Soldier)==1&&workers.All(x=>x.Role==AntRole.Worker),"缺士兵时王后只调一个空闲工匠，留一人负责采集");
            soldier=SpawnLegacyAnt(home).GetComponent<AntColonyMember>();soldier.Genes.RestoreStageState(AgeState.Adult,3,2);soldier.Assign(AntRole.Soldier,group);
            queen.Population.Advance(.1f);
            Check(workers.All(x=>x.WorkingRole==AntRole.Worker),"成年士兵加入时临时士兵恢复工匠分工");
        }

        private static IEnumerator VerifySavedPlant(WorldSessionManager session,string path)
        {
            // 实际用户存档由外部复制到隔离目录，打开时再换 ID，避免回写原始世界。
            var data=WorldSaveStore.Read(path);
            var saved=data.entities.First(e=>e.name=="赤焰·游侠"&&e.genome.Genes.Any(g=>g.DefinitionId=="gene_photosynthesis"&&g.Value==50)&&
                e.genome.Genes.Any(g=>g.DefinitionId=="gene_growth"&&g.Value==20)&&e.stats.Any(s=>s.id=="nutrient"&&s.value==0));
            data.id=Guid.NewGuid().ToString("N");data.running=false;
            session.Open(data);
            while(session.Busy)yield return null;
            ServiceLocator.Get<SimulationClock>().Pause();
            var plant=EcologyIdentity.Find(saved.ecology.id);var sun=Object.FindFirstObjectByType<SunSystem>();
            Check(plant!=null&&Food(plant)==0,"原存档副本重载后，截图所示光合实体确为零口粮");
            Check(AntColonySettings.Current.minimumSoldierAttack>0,"旧蚁群规则没有基础攻击字段时读取默认分工攻击");
            var vitals=plant.GetComponent<DarwinPark.Entities.Vitals.EntityVitals>();
            var hazard=plant.GetComponent<DarwinPark.Entities.Vitals.EntityEnvironmentHazard>();
            float phase=sun.OrbitAngle;
            for(int i=0;i<100;i++)
            {
                sun.OrbitAngle=phase+(i+1)*3.6f;sun.SendMessage("Update");
                plant.Genes.AdvanceSimulation(.1f);hazard.AdvanceShared(.1f);vitals.AdvanceShared(.1f);
            }
            Check(Food(plant)>0,"截图实体按一整轮日照、温差损耗与实际代谢推进后取得净营养 "+Food(plant).ToString("F3"));
        }

        // ★ 修复（防Bug回归）：用实际成年、孕育、出生与实体注册逻辑，验证缺粮和待产期间都有恢复路径。
        private static void VerifyPopulationRecovery(PlanetTerrainMeshBuilder planet)
        {
            Check(NaturalPopulationPace.Parse("{\"version\":1}").chronicStressReferenceSecondsPerDay==1,"旧自然节奏配置缺少参考日长时使用新默认");
            var pioneer=EcologyDefaults.Template(NaturalPopulationPace.Current.mobileTemplate).CreateGenome();
            Check(pioneer.Genes.Any(g=>g.DefinitionId=="gene_photosynthesis")&&pioneer.Genes.All(g=>g.DefinitionId!="gene_heterotrophy"),"新世界默认移动先驱具备光合来源，起步时无需猎物");
            var graph=planet.Data.Navigation;
            var direction=graph.Directions.First(d=>graph.Dry(d)&&graph.Segment(d,(d+Vector3.Cross(d,Vector3.right)*.02f).normalized));
            var home=EcologyQueries.Surface(planet.transform.TransformPoint(direction*planet.radius));
            var ocean=planet.Data.Vertices.OrderBy(v=>v.sqrMagnitude).First();
            var submerged=planet.transform.TransformPoint(ocean);
            Check(!OffspringPlacement.TryGetPosition(submerged,false,out _,true)&&OffspringPlacement.TryGetPosition(submerged,false,out _,false),"纯水下地表拒绝陆生后代，水生落点继续可用");
            var parent=Spawn(home,("gene_growth",20),("gene_nutrition",50),("gene_reproduction",45));
            Fill(parent,0);
            var vitals=parent.GetComponent<DarwinPark.Entities.Vitals.EntityVitals>();
            vitals.AdvanceShared(110);
            Stats(parent).TryGet("health",out float hp);
            Check(Mathf.Abs(hp-(100-110*GameplayTuning.Current.starvationDamagePerSecond*NaturalPopulationPace.ChronicStressScale))<.02f,"断粮损耗按自然日长推进");
            Check(EcologyQueries.Alive(parent),"日照或补给恢复前幼体仍有存活窗口");
            var life=parent.GetComponent<EntityLifeCycle>();
            float maturity=LifeCycleSettings.Load().adultProgress/NaturalPopulationPace.LifeSpeed(parent.Genes);
            life.Advance(maturity+1);
            Check(parent.Genes.CurrentAge==AgeState.Adult,"实体按自然生命周期真正跨入成年");
            Fill(parent,10,100);
            var gene=parent.Genes.Genome.Genes.Single(g=>g.DefinitionId=="gene_reproduction");
            var reproduction=(DarwinPark.Entities.Logic.ReproductionGeneLogic)parent.Genes.GetLogic(gene);
            reproduction.OnUpdate(.1f);
            var started=reproduction.CaptureState();
            Check(parent.Genes.IsGestating&&started.gestation>0,"储粮充足的成年实体开始真实无性孕育");
            var spawner=DarwinEntity.Spawner;
            try
            {
                DarwinEntity.Spawner=null;
                reproduction.OnUpdate(started.gestation);
                float afterGestation=Food(parent);
                Check(Stats(parent).TryGet("nutrient",out float meal)&&meal>0&&EntityRegistry.All.Count==1,"长孕育完成后仍保有饱食度，生成入口不可用时保留待产");
                reproduction.OnUpdate(10);
                Near(Food(parent),afterGestation,"待产重试不重复扣孕育口粮");
            }
            finally{DarwinEntity.Spawner=spawner;}
            for(int attempt=0;attempt<16&&parent.Genes.IsGestating;attempt++)reproduction.OnUpdate(1);
            Check(!parent.Genes.IsGestating&&EntityRegistry.All.Count==2,"可用陆地恢复后实际出生，活体由 1 增为 2");
            var child=EntityRegistry.All.Single(e=>e!=parent);
            Check(!planet.IsSubmerged(child.transform.position),"陆生后代出生在真实水位以上");
        }

        private static IEnumerator Run()
        {
            yield return null;yield return null;
            var session=Object.FindFirstObjectByType<WorldSessionManager>();var builder=Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();var clock=ServiceLocator.Get<SimulationClock>();
            builder.subdivisions=24;typeof(WorldSessionManager).GetField("_initialTerrain",Private).SetValue(session,JsonUtility.ToJson(builder));
            PlanetClimateMap.Instance.mapResolution=64;PlanetOreSystem.Instance.mapResolution=32;
            session.Create("营养生态专项回归",20261101,.5f,20,44);double start=EditorApplication.timeSinceStartup;
            while(session.Busy){if(EditorApplication.timeSinceStartup-start>100)throw new TimeoutException("生成世界超时");yield return null;}
            Check(session.Current!=null,"真实世界初始化");clock.Pause();Clear();
            var home=EcologyQueries.Surface(builder.transform.position+Vector3.up*(builder.radius+builder.heightScale));
            Vector3 At(float x)=>EcologyQueries.Surface(home+Vector3.right*x);
            if(SessionState.GetBool(Key+".GeneValue",false))
            {
                SessionState.SetBool(Key+".GeneValue",false);
                yield return VerifyGeneValueEditing(session,clock,home);
                yield break;
            }
            if(SessionState.GetBool(Key+".PopulationRecovery",false))
            {
                SessionState.SetBool(Key+".PopulationRecovery",false);
                VerifyPopulationRecovery(builder);
                yield break;
            }
            if(SessionState.GetBool(Key+".Starvation",false))
            {
                SessionState.SetBool(Key+".Starvation",false);
                VerifyStarvation(builder);
                yield break;
            }
            if(SessionState.GetBool(Key+".Recovery",false))
            {
                SessionState.SetBool(Key+".Recovery",false);
                VerifyRecovery(builder);
                string path=System.Environment.GetEnvironmentVariable("DARWIN_RECOVERY_SAVE");
                if(!string.IsNullOrWhiteSpace(path))yield return VerifySavedPlant(session,path);
                yield break;
            }

            var catalog=GeneTreeStorage.ReadCatalog();var oldTree=JsonUtility.FromJson<GeneTreeDocument>(Resources.Load<TextAsset>("Genetics/default_tree").text);
            oldTree.nutritionVersion=0;oldTree.nodes.RemoveAll(n=>n.id=="gene_heterotrophy"||n.id=="gene_scavenging");oldTree.edges.RemoveAll(e=>e.to=="gene_heterotrophy"||e.to=="gene_scavenging");
            NutritionEvolutionUpgrade.Apply(oldTree,catalog);
            Check(oldTree.edges.Any(e=>e.from=="gene_nutrition"&&e.to=="gene_heterotrophy"&&e.kind=="evolution")&&oldTree.edges.Any(e=>e.from=="gene_heterotrophy"&&e.to=="gene_scavenging"&&e.kind=="error"),"旧树在基因库已包含新基因时仍补齐分支");
            int count=oldTree.edges.Count;NutritionEvolutionUpgrade.Apply(oldTree,catalog);Check(oldTree.edges.Count==count,"重复迁移不复制连线");
            oldTree.edges.RemoveAll(e=>e.to=="gene_scavenging");NutritionEvolutionUpgrade.Apply(oldTree,catalog);Check(oldTree.edges.All(e=>e.to!="gene_scavenging"),"完成迁移后保留用户主动删除的关系");
            var oldEgg=JsonUtility.FromJson<GeneDefinitionJson>(catalog["gene_parasitic"]);oldEgg.logicScriptId="ParasiticGeneLogic";oldEgg.displayName="寄生基因";catalog[oldEgg.id]=JsonUtility.ToJson(oldEgg);NutritionEvolutionUpgrade.Apply(oldTree,catalog);
            Check(JsonUtility.FromJson<GeneDefinitionJson>(catalog[oldEgg.id]).logicScriptId=="EggParasiticGeneLogic","旧寄生定义升级为卵寄生，保留ID");
            Check(GeneEvolutionRules.Allows("gene_heterotrophy","gene_scavenging","error",50)&&!GeneEvolutionRules.Allows("gene_nutrition","gene_scavenging","evolution",80),"食腐只能来自异养出错路径");
            var mutationGenome=new Genome();mutationGenome.Add(GeneInstance.Create("gene_heterotrophy",75,1));
            GeneMutator.Mutate(mutationGenome,new GeneMutationSettings{ErrorWeight=1,DuplicateWeight=0,DeletionWeight=0});Check(mutationGenome.Genes[0].DefinitionId=="gene_scavenging","真实出错变异产生食腐基因");

            var natural=Spawn(At(0),("gene_growth",50));float biomass=ColonyResource.Biomass(natural);var corpse=EntityDeathSettlement.Die(natural);
            Near(corpse.State.energy,biomass,"自然死亡保留全部营养");Check(EntityDeathSettlement.Die(natural)==null&&ColonyResource.All.Count()==1,"同帧重复死亡只留一具尸体");
            var eater=Spawn(At(1),("gene_growth",50),("gene_nutrition",80),("gene_heterotrophy",75),("gene_locomotion",75),("gene_feeding_preference",50));Fill(eater,0);
            var prey=Spawn(At(2),("gene_growth",50));float available=ColonyResource.Biomass(prey);float beforeFood=Food(eater);
            EntityCombat.Ensure(prey.gameObject).Receive(eater,1);Near(Food(eater),beforeFood,"非致死攻击不凭空产粮");
            EntityCombat.Ensure(prey.gameObject).Receive(eater,1000);float gain=Food(eater)-beforeFood;var remains=ColonyResource.All.Single(r=>r!=corpse);
            Near(gain+remains.State.energy,available,"消化收入与剩余尸体严格守恒");Check(gain>0,"消化状态击败后实际吸收营养");
            Fill(eater,10,100000);var fullPrey=Spawn(At(3),("gene_growth",50));available=ColonyResource.Biomass(fullPrey);int beforeCorpses=ColonyResource.All.Count();EntityCombat.Ensure(fullPrey.gameObject).Receive(eater,1000);
            var fullCorpse=ColonyResource.All.Last();Near(fullCorpse.State.energy,available,"满仓击败保留全部营养为尸体");Check(ColonyResource.All.Count()==beforeCorpses+1,"满仓击败也只生成一具尸体");
            Fill(eater,0);Stats(eater).SetMax("nutrient",10000);Stats(eater).SetMax("storedNutrient",10000);eater.Genes.Genome.Genes.Single(g=>g.DefinitionId=="gene_heterotrophy").Value=100;eater.Genes.Recalculate();
            var allPrey=Spawn(At(4),("gene_growth",50));beforeCorpses=ColonyResource.All.Count();EntityCombat.Ensure(allPrey.gameObject).Receive(eater,1000);// ★ 适配：只有最终预算能覆盖全部营养时才无尸体；半速获取保留未消化部分。
            Check(GameplayTuning.Current.nutritionGainMultiplier>=1?ColonyResource.All.Count()==beforeCorpses:ColonyResource.All.Count()==beforeCorpses+1,"消化预算覆盖全部营养才没有尸体，否则保留剩余营养");
            var mover=Spawn(At(5),("gene_locomotion",75));Check(!NutritionTransfer.CanHuntForFood(mover.Genes),"只有行动能力不自动获得消化食性");
            var preference=eater.Genes.Genome.Genes.Single(g=>g.DefinitionId=="gene_feeding_preference");
            preference.Value=25;eater.Genes.Recalculate();
            Check(!NutritionTransfer.FoodTargetAllowed(eater.Genes,mover)&&NutritionTransfer.FoodTargetAllowed(eater.Genes,Spawn(At(6),("gene_growth",50))),"食草倾向只选择静止猎物");
            preference.Value=75;eater.Genes.Recalculate();Check(NutritionTransfer.FoodTargetAllowed(eater.Genes,mover),"捕猎倾向可选择移动猎物");

            Clear();var host=Spawn(At(0),("gene_growth",50));Stats(host).Modify("size",3,false);
            var parasite=Spawn(host.transform.position,("gene_growth",50),("gene_heterotrophy",25),("gene_locomotion",75));var feeding=parasite.GetComponent<NutritionParasite>();Fill(parasite,0);Fill(host,10);
            Check(feeding.TryAttach(host),"幼年寄生体实际附着宿主");
            Check(parasite.GetComponentsInChildren<Renderer>(true).All(r=>!r.enabled)&&parasite.GetComponentsInChildren<Collider>(true).All(c=>!c.enabled),"寄生取消渲染和碰撞");
            Check(EcologyMotion.Immobilized(parasite.Genes)&&parasite.Genes.GetAttribute("moveSpeed")==0&&parasite.Genes.GetAttribute("attack")==0,"寄生期间不能移动攻击或跳跃");
            Check(EntityStatePresentation.Current(host).EndsWith("（被寄生）"),"宿主状态以括号标记被寄生");
            host.transform.position=At(4);feeding.Advance(1);Near(Vector3.Distance(host.transform.position,parasite.transform.position),0,"寄生体只随宿主移动");Near(Food(host)+Food(parasite),10,"寄生营养转移守恒");
            feeding.Advance(1000);Stats(host).TryGet("nutrient",out float protectedFood);Stats(host).TryGet("health",out float hp);Check(protectedFood>=NutritionEcologySettings.Current.hostProtectedNutrient&&hp==100,"持续寄生保留宿主安全口粮且不直接致死");
            parasite.Genes.CurrentAge=AgeState.Adult;parasite.Genes.Recalculate();feeding.Advance(0);
            Check(feeding.Host==null&&NutritionParasite.CountOn(host)==0&&parasite.GetComponentsInChildren<Collider>(true).Any(c=>c.enabled)&&parasite.GetComponentsInChildren<Renderer>(true).Any(r=>r.enabled),"成年自动脱离并恢复渲染碰撞");Check(NutritionTransfer.CanDigest(parasite.Genes),"成年寄生食性转为独立消化");
            parasite.Genes.CurrentAge=AgeState.Infant;parasite.Genes.Recalculate();parasite.transform.position=host.transform.position;Check(feeding.TryAttach(host),"重建寄生用于失效回归");
            parasite.Genes.Genome.Genes.Single(g=>g.DefinitionId=="gene_heterotrophy").Enabled=false;parasite.Genes.Recalculate();feeding.Advance(0);Check(feeding.Host==null,"禁用基因立即退出寄生");
            parasite.Genes.Genome.Genes.Single(g=>g.DefinitionId=="gene_heterotrophy").Enabled=true;parasite.Genes.Recalculate();parasite.transform.position=host.transform.position;feeding.TryAttach(host);EntityDeathSettlement.Die(host);feeding.Advance(0);Check(feeding.Host==null&&parasite.gameObject.activeSelf,"宿主死亡后寄生体独立存活并脱离");

            Clear();var workerEntity=Spawn(At(0),("gene_growth",50),("gene_population",20));workerEntity.Genes.CurrentAge=AgeState.Adult;workerEntity.Genes.Recalculate();var worker=workerEntity.GetComponent<AntColonyMember>();worker.Assign(AntRole.Worker,Guid.NewGuid().ToString("N"));Fill(workerEntity,10,100000);
            var neutral=Spawn(worker.transform.position,("gene_growth",50));var neutralCorpse=EntityDeathSettlement.Die(neutral);available=neutralCorpse.State.energy;
            var scavenger=Spawn(worker.transform.position,("gene_scavenging",75));Fill(scavenger,0);var scavenging=scavenger.GetComponent<CorpseFeeding>();beforeFood=Food(scavenger);scavenging.Advance(.1f);Near(Food(scavenger)-beforeFood+neutralCorpse.State.energy,available,"无行动食腐体在接触范围吸收且守恒");
            available=neutralCorpse.State.energy;worker.Advance(.1f);Check(worker.State.carriedResource==neutralCorpse.State.id&&neutralCorpse.HasLiveClaim,"工匠实际领取中立自然死亡尸体");
            beforeFood=Food(scavenger);scavenging.Advance(1);Near(Food(scavenger),beforeFood,"食腐不抢食已被工匠领取的尸体");
            worker.transform.position=EcologyQueries.ToWorld(worker.State.deliveryPoint);worker.Advance(.1f);var block=ColonyResource.All.Single(r=>r.State.kind==ColonyResourceKind.Nursery||r.State.kind==ColonyResourceKind.Supply);Near(block.State.energy,available,"工匠运达后按剩余营养转换能量块");
            Check(ColonyResource.All.All(r=>r.State.kind!=ColonyResourceKind.Corpse),"转化完成移除原尸体");
            var stale=EntityDeathSettlement.Die(Spawn(worker.transform.position,("gene_growth",50)));stale.State.claim=worker.Id;Check(stale.Claim(worker),"失效旧任务不会永久锁死尸体");stale.Release(worker.Id);

            // ★ 新增：运输还要经过完整Update/FixedUpdate真实行走，不能仅靠瞬移到交货点证明AI可用。
            Clear();Vector3 liveHome=home;
            for(int i=0;i<192;i++)
            {
                float y=1-2*(i+.5f)/192,angle=i*2.399963f;var dir=new Vector3(Mathf.Sqrt(1-y*y)*Mathf.Cos(angle),y,Mathf.Sqrt(1-y*y)*Mathf.Sin(angle));
                var point=EcologyQueries.Surface(builder.transform.position+dir*(builder.radius+builder.heightScale));
                if((point-builder.transform.position).magnitude>builder.WaterRadius+5){liveHome=point;break;}
            }
            var axis=Vector3.Cross(EcologyQueries.Up(liveHome),Vector3.forward).normalized;
            Vector3 LiveAt(float distance)=>EcologyQueries.Surface(liveHome+axis*distance);
            string liveGroup=Guid.NewGuid().ToString("N");var queenEntity=Spawn(LiveAt(0),("gene_growth",50),("gene_population",20));queenEntity.Genes.CurrentAge=AgeState.Adult;queenEntity.Genes.Recalculate();queenEntity.GetComponent<AntColonyMember>().Assign(AntRole.Queen,liveGroup);
            workerEntity=Spawn(LiveAt(5),("gene_growth",50),("gene_population",20));workerEntity.Genes.CurrentAge=AgeState.Adult;workerEntity.Genes.Recalculate();worker=workerEntity.GetComponent<AntColonyMember>();worker.Assign(AntRole.Worker,liveGroup);Fill(workerEntity,10,100000);
            var liveCorpse=EntityDeathSettlement.Die(Spawn(LiveAt(11),("gene_growth",50)));string liveCorpseId=liveCorpse.State.id;float liveEnergy=liveCorpse.State.energy;Vector3 workerStart=worker.transform.position;
            worker.Genes.enabled=true;worker.Population.enabled=true;worker.GetComponent<PlanetGravity>().enabled=true;worker.GetComponent<EntitySurfaceAnchor>().enabled=true;worker.GetComponent<Rigidbody>().isKinematic=false;
            clock.SetTimeScale(2);clock.Play();start=EditorApplication.timeSinceStartup;bool pickedUp=false;
            while(ColonyResource.Find(liveCorpseId)!=null)
            {
                pickedUp|=worker.State.carriedResource==liveCorpseId;
                if(EditorApplication.timeSinceStartup-start>35)throw new TimeoutException("工匠真实运输超时："+worker.Activity+" 距尸体="+EcologyQueries.Distance(worker.transform.position,liveCorpse.transform.position));
                yield return null;
            }
            clock.Pause();Check(pickedUp&&EcologyQueries.Distance(workerStart,worker.transform.position)>.5f,"工匠真实行走接近、拾取并搬运尸体");Near(ColonyResource.All.Sum(r=>r.State.energy),liveEnergy,"真实运输交付能量守恒");

            Clear();host=Spawn(At(0),("gene_growth",50));Stats(host).Modify("size",3,false);parasite=Spawn(host.transform.position,("gene_heterotrophy",25),("gene_growth",50));feeding=parasite.GetComponent<NutritionParasite>();feeding.TryAttach(host);
            var parent=Spawn(At(1),("gene_growth",50),("gene_parasitic",75));var offspring=new Genome();offspring.Add(GeneInstance.Create("gene_growth",72,0));
            Check(EggHostPregnancy.TryDeposit(parent.Genes,offspring),"卵寄生将外来卵放入宿主");var pregnancy=host.GetComponent<EggHostPregnancy>();Check(pregnancy!=null&&pregnancy.Count==1&&!host.Genes.IsGestating,"宿主获得独立外来孕育状态");
            Check(pregnancy.Capture()[0].genome.Genes[0].Value==72&&host.Genes.Genome.Genes[0].Value==50,"卵使用亲本后代基因，与宿主基因无关");Check(EntityStatePresentation.Current(host).Contains("卵寄生孕育"),"宿主显示特殊卵寄生孕育状态");
            offspring.Genes[0].Value=1;Check(pregnancy.Capture()[0].genome.Genes[0].Value==72,"存放外来卵时深拷贝基因，避免别名改写");
            string hostId=EcologyIdentity.Of(host),parasiteId=EcologyIdentity.Of(parasite);float remaining=pregnancy.Capture()[0].remaining;
            session.SaveNow(false);string savePath=WorldSaveStore.FileFor(session.Current.id);var data=WorldSaveStore.Read(savePath);
            Check(data.entities.Single(e=>e.ecology.id==hostId).ecology.foreignEggs.Count==1&&data.entities.Single(e=>e.ecology.id==parasiteId).ecology.nutritionParasite.host==hostId,"真实写盘读回外来卵与寄生宿主关系");
            var invalid=JsonUtility.FromJson<WorldSaveData>(JsonUtility.ToJson(data));invalid.entities.Single(e=>e.ecology.id==hostId).ecology.foreignEggs[0].remaining=float.NaN;bool rejected=false;try{WorldSaveStore.Validate(invalid);}catch(InvalidDataException){rejected=true;}Check(rejected,"坏卵计时在清场前拒绝");
            data.entities.Reverse();session.Open(data);start=EditorApplication.timeSinceStartup;while(session.Busy){if(EditorApplication.timeSinceStartup-start>100)throw new TimeoutException("读档超时");yield return null;}clock.Pause();
            host=EcologyIdentity.Find(hostId);parasite=EcologyIdentity.Find(parasiteId);Check(parasite.GetComponent<NutritionParasite>().Host==host&&NutritionParasite.CountOn(host)==1,"逆序读档恢复隐藏寄生与宿主计数");pregnancy=host.GetComponent<EggHostPregnancy>();Near(pregnancy.Capture()[0].remaining,remaining,"读档保留外来卵孕育计时");
            int entities=EntityRegistry.All.Count;pregnancy.Advance(remaining+1);Check(pregnancy.Count==0&&EntityRegistry.All.Count==entities+1,"外来卵实际孵化并移除载荷");var child=EntityRegistry.All.Last();Check(child.Genes.Genome.Genes.Single().Value==72,"孵化后代保留外来卵基因");
            var replicaState=EcologySaveState.Capture(parasite);NutritionReplicaPresentation.Apply(child,replicaState);Check(child.GetComponentsInChildren<Renderer>().All(r=>!r.enabled)&&child.GetComponentsInChildren<Collider>().All(c=>!c.enabled),"成员副本隐藏寄生渲染与碰撞");NutritionReplicaPresentation.Apply(child,new EcologySaveState());Check(child.GetComponentsInChildren<Renderer>().Any(r=>r.enabled)&&child.GetComponentsInChildren<Collider>().Any(c=>c.enabled),"副本解除寄生恢复渲染与碰撞");

            var display=FrameRateDisplay.Instance;Check(display!=null&&display.backgroundOpacity<=.25f,"FPS默认背景半透明");display.backgroundOpacity=0;yield return Capture("fps-transparent");display.backgroundOpacity=.18f;
            // ★ 修复（防Bug回归）：窗口可能窄于常驻卡片布局，必须先像玩家一样打开筛选；仅把minimumWidth改为0仍可能没有可用宽度。
            typeof(SimulationControlPanel).GetMethod("SwitchPage",Private).Invoke(Object.FindFirstObjectByType<SimulationControlPanel>(),new object[]{0});
            var filter=Object.FindFirstObjectByType<MapEntityGeneFilterUI>(FindObjectsInactive.Include);filter.minimumWidth=0;
            filter.GetComponentsInChildren<Button>(true).Single(b=>b.name=="OpenEntityFilter").onClick.Invoke();filter.RefreshNow();Canvas.ForceUpdateCanvases();yield return null;yield return null;
            Check(filter.Card.gameObject.activeInHierarchy,"窄窗口也通过实际筛选按钮打开卡片");
            var dropdown=filter.Card.Find("IncludeGenes").GetComponent<Dropdown>();dropdown.Show();yield return null;yield return null;
            var list=dropdown.transform.Find("Dropdown List");Check(list!=null,"实际展开组合筛选下拉菜单");Check(list.GetComponentsInChildren<Toggle>(true).All(t=>t.graphic==null||!t.graphic.enabled),"展开项没有默认绿色勾选色块");Check(list.GetComponentsInChildren<Scrollbar>(true).All(s=>s.GetComponent<Image>().sprite!=null&&s.handleRect.GetComponent<Image>().sprite!=null),"展开滚动条使用主题精灵，不出现白块");yield return Capture("dropdown-themed");dropdown.Hide();
        }
    }
}
