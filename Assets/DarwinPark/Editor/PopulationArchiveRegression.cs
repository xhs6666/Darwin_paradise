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
using DarwinPark.Planet;
using DarwinPark.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using Object=UnityEngine.Object;

namespace DarwinPark.EditorTools
{
    // ★ 新增：真实离群建群、磁盘存档、图表口径、第二页入口及门控回归，不以界面文字代替谱系和持久化。
    [InitializeOnLoad] public static class PopulationArchiveRegression
    {
        private const string Key="DarwinPark.PopulationArchiveReview";private static bool _started;
        private static readonly BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
        private static readonly List<string> Passed=new List<string>();
        private static string Folder=>Path.GetFullPath("Artifacts/PopulationArchiveReview");
        static PopulationArchiveRegression(){EditorApplication.update+=()=>{if(!_started&&Application.isPlaying&&SessionState.GetBool(Key,false)&&LanSession.Instance!=null){_started=true;LanSession.Instance.StartCoroutine(Guard());}};}
        public static void RunBatch(){Application.runInBackground=true;SessionState.SetBool(Key,true);EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");EditorApplication.EnterPlaymode();}
        public static void RunNamingBatch(){SessionState.SetBool(Key+".Naming",true);RunBatch();}
        public static void RunSexTraitsBatch(){SessionState.SetBool(Key+".SexTraits",true);RunBatch();}
        public static void RunTrendBatch(){SessionState.SetBool(Key+".Trend",true);RunBatch();}
        private static void Check(bool value,string text){if(!value)throw new InvalidOperationException(text);Passed.Add(text);File.WriteAllText(Path.Combine(Folder,"progress.txt"),string.Join("\n",Passed));}
        private static IEnumerator Guard()
        {
            Directory.CreateDirectory(Folder);string error=null;var stack=new Stack<IEnumerator>();stack.Push(Run());
            while(stack.Count>0){bool next=false;object current=null;try{next=stack.Peek().MoveNext();if(next)current=stack.Peek().Current;}catch(Exception ex){error=ex.ToString();Debug.LogException(ex);break;}if(!next){stack.Pop();continue;}if(current is IEnumerator nested)stack.Push(nested);else yield return current;}
            File.WriteAllText(Path.Combine(Folder,"result.txt"),(error==null?"PASS":"FAIL")+"\n"+error+"\n"+string.Join("\n",Passed));SessionState.SetBool(Key,false);Debug.Log("[PopulationArchive] "+(error==null?"PASS":"FAIL")+" "+Passed.Count);EditorApplication.Exit(error==null?0:1);
        }
        private static DarwinEntity Spawn(Vector3 point,string group,AntRole role,AgeState age=AgeState.Adult)
        {
            var genome=new Genome();foreach(var def in new[]{("gene_growth",50f),("gene_nervous_system",50f),("gene_locomotion",50f),("gene_population",20f)})genome.Add(GeneInstance.Create(def.Item1,def.Item2,GeneDatabase.Get(def.Item1).Tier));
            var before=EntityRegistry.All.ToArray();DarwinEntity.Spawner(genome,point,"档案验证实体");var entity=EntityRegistry.All.Single(e=>!before.Contains(e));entity.Genes.mutationChance=0;entity.GetComponent<EntityLifeCycle>().RestoreProgress(age==AgeState.Infant?0:age==AgeState.Adult?LifeCycleSettings.Load().adultProgress:LifeCycleSettings.Load().elderProgress);entity.Genes.RestoreStageState(age,3,2);entity.Genes.Recalculate();
            foreach(var component in entity.GetComponents<MonoBehaviour>())if(component is EntityGeneController||component is DarwinPark.Entities.Vitals.EntityVitals||component is DarwinPark.Entities.Vitals.EntityEnvironmentHazard||component is PlanetGravity||component is EntitySurfaceAnchor||component is PopulationBehavior||component is TerritoryBehavior||component.GetType().Name=="EntityAIController")component.enabled=false;
            entity.GetComponent<Rigidbody>().isKinematic=true;entity.DisplayName=role==AntRole.Queen?"山谷蚁群":"成员 "+role;
            AntColonyMember.Ensure(entity.GetComponent<PopulationBehavior>()).Assign(role,group);return entity;
        }
        private static IEnumerator Capture(string file)
        {
            yield return null;
            // ★ 适配：批处理编辑器不会派发帧末事件，继续执行功能回归。
            if(Application.isBatchMode)yield break;
            yield return new WaitForEndOfFrame();
            ScreenCapture.CaptureScreenshot(Path.Combine(Folder,file+".png"));
            yield return null;
            yield return null;
        }
        // ★ 新增：检查实际身体材质槽的颜色，避免只验证配置字段却漏掉渲染或共享材质污染。
        private static Renderer Body(DarwinEntity entity)=>entity.GetComponentsInChildren<Renderer>(true).First(r=>r is MeshRenderer||r is SkinnedMeshRenderer);
        private static Color BodyColor(Renderer renderer)
        {var block=new MaterialPropertyBlock();renderer.GetPropertyBlock(block,0);if(block.isEmpty)renderer.GetPropertyBlock(block);return block.HasColor("_BaseColor")?block.GetColor("_BaseColor"):block.HasColor("_Color")?block.GetColor("_Color"):renderer.sharedMaterial.color;}
        private static IEnumerator Run()
        {
            if(SessionState.GetBool(Key+".Trend",false))
            {
                SessionState.SetBool(Key+".Trend",false);
                yield return VerifyTrend();
                yield break;
            }
            if(SessionState.GetBool(Key+".SexTraits",false))
            {
                SessionState.SetBool(Key+".SexTraits",false);
                yield return VerifySexTraits();
                yield break;
            }
            if(SessionState.GetBool(Key+".Naming",false))
            {
                SessionState.SetBool(Key+".Naming",false);
                yield return VerifyNaming();
                yield break;
            }
            // ★ 修复（防Bug回归）：日期必须与底栏日历一致，整日/月/年切换不按小数天数四舍五入。
            Check(PopulationWorkbench.Day(6818)=="第 1 年 11 月 17 日","累计681.8天显示为游戏年月日");
            Check(PopulationWorkbench.Day(0)=="第 0 年 1 月 1 日"&&PopulationWorkbench.Day(299.9f)=="第 0 年 1 月 30 日"&&PopulationWorkbench.Day(300)=="第 0 年 2 月 1 日"&&PopulationWorkbench.Day(3650)=="第 1 年 1 月 1 日","日期起点、跨月及跨年与底栏一致");
            yield return null;var session=Object.FindFirstObjectByType<WorldSessionManager>();var builder=Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();builder.subdivisions=24;typeof(WorldSessionManager).GetField("_initialTerrain",Private).SetValue(session,JsonUtility.ToJson(builder));PlanetClimateMap.Instance.mapResolution=64;PlanetOreSystem.Instance.mapResolution=32;
            session.Create("种群档案与谱系验证",20261104,.5f,20,44);double start=EditorApplication.timeSinceStartup;while(session.Busy){if(EditorApplication.timeSinceStartup-start>100)throw new TimeoutException("加载超时");yield return null;}var clock=ServiceLocator.Get<SimulationClock>();clock.Pause();foreach(var e in EntityRegistry.All.ToArray())Object.DestroyImmediate(e.gameObject);ColonyResource.ClearWorld();PopulationArchive.Clear();
            var root=ServiceLocator.Get<UIRoot>();var control=Object.FindFirstObjectByType<SimulationControlPanel>();var switchPage=typeof(SimulationControlPanel).GetMethod("SwitchPage",Private);var page1=root.MainCanvas.transform.Find("BottomPanel/ContentArea/Page1");var page2=root.MainCanvas.transform.Find("BottomPanel/ContentArea/Page2");
            Check(page1.Find("PopulationList")==null&&page1.GetComponentInChildren<MapPopulationListUI>(true)==null,"第一页不再包含种群列表或入口");
            switchPage.Invoke(control,new object[]{1});yield return null;yield return null;var list=page2.GetComponentInChildren<MapPopulationListUI>(true);Check(list!=null&&list.Card.gameObject.activeInHierarchy,"完整种群入口位于第二页");
            WorldAuthority.CanEdit=false;yield return null;Check(list.gameObject.activeInHierarchy&&!page2.Find("EntitySpawnPanel").gameObject.activeSelf,"普通成员第二页仍可查看种群档案");WorldAuthority.CanEdit=true;
            Vector3 home=EcologyQueries.Surface(builder.transform.position+Vector3.up*(builder.radius+builder.heightScale));string parent=Guid.NewGuid().ToString("N");var queen=Spawn(home,parent,AntRole.Queen);var infant=Spawn(home,parent,AntRole.Worker,AgeState.Infant);var elder=Spawn(home,parent,AntRole.Soldier,AgeState.Elder);
            PopulationArchive.Observe();var record=PopulationArchive.Find(parent);Check(record!=null&&record.current==3&&record.peak==3,"真实成员生成种群统计与峰值");Check(!record.originKnown&&record.events[0].text.Contains("此前历史未记录"),"已有种群首次建档不编造过去");
            var ages=PopulationDistributions.Ages(parent);Check(ages.Select(a=>a.Count).SequenceEqual(new[]{1,1,1}),"年龄阶段分布精确统计幼年成年老年");
            queen.Genes.Genome.Add(GeneInstance.Create("gene_growth",50,GeneDatabase.Get("gene_growth").Tier));queen.Genes.Recalculate();PopulationArchive.Observe();var genes=PopulationDistributions.Genes(parent,false);Check(genes.Single(g=>g.Label==GeneDatabase.Get("gene_growth").DisplayName).Count==3,"复制基因按实体去重统计携带率");Check(PopulationDistributions.Genes(parent,true).All(g=>g.Count<=3),"生效基因人数不超过群体人数");
            list.RefreshNow();Check(list.GroupCount==1&&list.MemberCount==3,"全部种群列表包含当前群体");clock.Play();list.OpenList();var workbench=PopulationWorkbench.Instance;Check(workbench!=null&&workbench.Visible&&GameInputGate.Blocked&&!clock.IsRunning,"档案界面正确暂停并屏蔽游戏输入");workbench.Select(parent,1);yield return Capture("genes-pie");
            var hits=new List<UnityEngine.EventSystems.RaycastResult>();UnityEngine.EventSystems.EventSystem.current.RaycastAll(new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current){position=RectTransformUtility.WorldToScreenPoint(null,list.Card.position)},hits);
            Check(hits.Count>0&&hits[0].gameObject.name=="PopulationWorkbenchInputBlocker","详情窗口实际射线阻止点击穿透到底栏");
            typeof(PopulationWorkbench).GetField("_pie",Private).SetValue(workbench,false);yield return Capture("genes-bars");workbench.Select(parent,2);yield return Capture("ages-bars");typeof(PopulationWorkbench).GetField("_pie",Private).SetValue(workbench,true);yield return Capture("ages-pie");
            Check(PopulationWorkbench.Instance.SelectedTab==2,"同一详情支持基因和年龄扇形/柱状切换");
            workbench.Select(parent,6);Check(!workbench.ApplyDisplay("not-a-color",true),"无效颜色被拒绝");Check(workbench.ApplyDisplay("#D13F82",true),"独立显示配置可应用并实际保存");Check(ColorUtility.ToHtmlStringRGB(ColonyAppearance.ColorFor(parent))=="D13F82","范围和标记使用自定义颜色");
            // ★ 新增：不透明度含旧档默认、端点、非法值、真实渲染数据及磁盘/联机往返。
            Check(PopulationArchive.Find(parent).rangeOpacity== -1&&PopulationArchive.OpacityFor(parent)==GameplayTuning.Current.populationFillOpacity&&JsonUtility.FromJson<PopulationRecord>("{}").rangeOpacity== -1,"旧档不透明度缺字段继续采用外部默认值");
            Check(!workbench.ApplyDisplay("#D13F82",true,null,float.NaN)&&!workbench.ApplyDisplay("#D13F82",true,null,1.1f),"非有限和越界不透明度不修改配置");
            Check(workbench.ApplyDisplay("#D13F82",true,null,0)&&PopulationArchive.OpacityFor(parent)==0&&workbench.ApplyDisplay("#D13F82",true,null,1)&&PopulationArchive.OpacityFor(parent)==1,"不透明度支持完全透明与完全不透明端点");workbench.ApplyDisplay("#D13F82",true,null,.37f);
            var body=Body(queen);var shared=body.sharedMaterial;Color native=BodyColor(body),sharedColor=shared.color;
            Check(!PopulationArchive.Find(parent).syncEntityColor,"旧档和未配置种群默认保留实体原色");
            var preserved=new MaterialPropertyBlock();body.GetPropertyBlock(preserved,0);preserved.SetFloat("_PopulationRegressionSentinel",.42f);body.SetPropertyBlock(preserved,0);
            Check(workbench.ApplyDisplay("#D13F82",true,true),"显示设置可保存同步实体颜色开关");yield return null;yield return null;
            Check(ColorUtility.ToHtmlStringRGB(BodyColor(body))=="D13F82"&&ColorUtility.ToHtmlStringRGB(BodyColor(Body(infant)))=="D13F82","同群实体身体实际使用种群颜色");
            body.GetPropertyBlock(preserved,0);Check(body.sharedMaterial==shared&&shared.color==sharedColor&&Mathf.Approximately(preserved.GetFloat("_PopulationRegressionSentinel"),.42f),"同步不实例化或污染共享材质且保留其他属性");
            queen.GetComponent<EntityStats>().Modify("health",-.1f);Check(ColorUtility.ToHtmlStringRGB(BodyColor(body))=="FF0000","同步配色仍保留受击红色反馈");yield return new WaitForSecondsRealtime(.22f);Check(ColorUtility.ToHtmlStringRGB(BodyColor(body))=="D13F82","受击结束恢复当前种群颜色");
            workbench.ApplyDisplay("#D13F82",true,false);yield return null;yield return null;Check(BodyColor(body)==native,"关闭同步恢复实体原本颜色");workbench.ApplyDisplay("#D13F82",true,true);
            PopulationRangeLayer.SetVisible(true);yield return new WaitForSecondsRealtime(.7f);var block=new MaterialPropertyBlock();builder.GetComponent<MeshRenderer>().GetPropertyBlock(block);var texture=block.GetTexture("_PopulationData") as Texture2D;Check(texture!=null&&texture.GetPixels().Any(c=>Mathf.Abs(c.r-209/255f)<.001f&&Mathf.Abs(c.g-63/255f)<.001f&&Mathf.Abs(c.b-130/255f)<.001f),"真实范围Shader收到新颜色");
            Check(texture.width==3&&Mathf.Approximately(texture.GetPixel(2,0).r,.37f)&&builder.GetComponent<MeshRenderer>().sharedMaterial.shader.isSupported,"真实范围Shader收到每群独立不透明度且可渲染");
            Check(workbench.ApplyDisplay("#D13F82",false),"显示配置支持隐藏单个种群");yield return new WaitForSecondsRealtime(.7f);Check(PopulationRangeLayer.ActiveCircleCount==0,"隐藏配置实际移除该群地图范围");workbench.ApplyDisplay("#D13F82",true);
            WorldAuthority.IsReplica=true;Check(!workbench.ApplyDisplay("#FFFFFF",true)&&ColorUtility.ToHtmlStringRGB(ColonyAppearance.ColorFor(parent))=="D13F82","成员副本不能越权保存颜色");WorldAuthority.IsReplica=false;workbench.Close();Check(!GameInputGate.Blocked&&clock.IsRunning,"关闭档案恢复原模拟和输入状态");clock.Pause();
            var reproductive=Spawn(home,parent,AntRole.Reproductive);PopulationArchive.Observe();var member=reproductive.GetComponent<AntColonyMember>();member.Advance(.1f);string child=member.GroupId;Check(child!=parent&&member.Role==AntRole.Queen&&PopulationArchive.Find(child)?.parentId==parent,"真实离群建群记录来源种群");Check(PopulationArchive.Find(parent).events.Any(e=>e.text.Contains("离群建立")),"来源种群留下衍生事件");PopulationArchive.Observe();Check(PopulationArchive.Find(child).originKnown,"新建衍生种群具有真实成立记录");
            yield return null;yield return null;Check(BodyColor(Body(reproductive))==Body(reproductive).sharedMaterial.color,"新种群未开启同步时保持独立原色");
            workbench.Open(child,6);workbench.ApplyDisplay("#3267CD",true,true,.81f);workbench.Close();clock.Pause();yield return null;yield return null;Check(ColorUtility.ToHtmlStringRGB(BodyColor(Body(reproductive)))=="3267CD"&&ColorUtility.ToHtmlStringRGB(BodyColor(body))=="D13F82","各个种群的实体同步配色互不影响");
            Check(PopulationArchive.OpacityFor(parent)==.37f&&PopulationArchive.OpacityFor(child)==.81f,"不同种群不透明度独立且不改变实体配色");
            var second=Spawn(home,child,AntRole.Reproductive).GetComponent<AntColonyMember>();second.Advance(.1f);string grandchild=second.GroupId;Check(PopulationArchive.Find(grandchild)?.parentId==child,"多代发展链记录准确");PopulationArchive.Observe();
            var changing=queen.GetComponent<PopulationBehavior>();changing.Advance(.1f);queen.Genes.Genome.Genes.First(g=>g.DefinitionId=="gene_population").Value=80;queen.Genes.Recalculate();changing.Advance(.1f);string wolf=changing.GroupId;
            Check(wolf!=parent&&PopulationArchive.Find(wolf)?.parentId==parent,"种群状态变化独立成群保留原来源");
            var offspring=Genome.Copy(queen.Genes.Genome);
            var beforeBirth=new HashSet<string>(PopulationArchive.All.Select(r=>r.id));EcologyReproduction.Spawn(queen.Genes,offspring,ColonyActivityRange.Boundary(new ActivityCircle("test",home,150),0));
            Check(PopulationArchive.All.Any(r=>!beforeBirth.Contains(r.id)&&r.parentId==wolf),"非蚁群后代在外独立成群也记录真实来源");PopulationArchive.Observe();
            workbench.Open(parent,4);yield return Capture("descendants");workbench.Select(parent,3);yield return Capture("history");workbench.Select(parent,5);yield return Capture("members");workbench.Select(parent,6);yield return Capture("display-settings");workbench.Close();
            var beforeSamples=PopulationArchive.Find(parent).samples.Count;clock.RestoreState(clock.GameTime+PopulationArchiveSettings.Current.sampleGameSeconds+1,1);PopulationArchive.Observe();Check(PopulationArchive.Find(parent).samples.Count>beforeSamples,"发展历史按模拟时间推进采样");
            foreach(var entity in PopulationArchive.Members(parent))Object.DestroyImmediate(entity.gameObject);PopulationArchive.Observe();list.RefreshNow();Check(PopulationArchive.Find(parent).current==0&&list.GroupCount>=3&&list.Groups.Any(g=>g.Id==parent),"灭绝种群仍在完整列表中保留");Check(PopulationDistributions.Ages(parent).Sum(v=>v.Count)>0&&PopulationDistributions.Genes(parent,false).Count>0,"灭绝后保留最后存活分布快照");
            session.SaveNow(false);var data=WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id));Check(data.colony.population.groups.Single(g=>g.id==grandchild).parentId==child&&data.colony.population.groups.Single(g=>g.id==parent).color=="#D13F82","磁盘写读成对保存谱系、历史和颜色");
            var frame=LanWorldSnapshot.Frame(1,true);Check(frame.population!=null&&frame.population.groups.Single(r=>r.id==grandchild).parentId==child&&frame.population.groups.Single(r=>r.id==parent).color=="#D13F82","低频联机快照包含历史、谱系和显示配置");
            Check(data.colony.population.groups.Single(g=>g.id==child).syncEntityColor&&frame.population.groups.Single(g=>g.id==child).syncEntityColor,"同步实体颜色开关真实写盘并包含在联机快照");
            Check(data.colony.population.groups.Single(g=>g.id==child).rangeOpacity==.81f&&frame.population.groups.Single(g=>g.id==child).rangeOpacity==.81f,"范围不透明度真实写盘并包含在联机快照");
            var invalid=JsonUtility.FromJson<WorldSaveData>(JsonUtility.ToJson(data));invalid.colony.population.groups.Single(g=>g.id==parent).parentId=grandchild;bool rejected=false;try{WorldSaveStore.Validate(invalid);}catch(InvalidDataException){rejected=true;}Check(rejected,"循环谱系在清场前拒绝");
            invalid=JsonUtility.FromJson<WorldSaveData>(JsonUtility.ToJson(data));invalid.colony.population.groups[0].samples[0].time=float.NaN;rejected=false;try{WorldSaveStore.Validate(invalid);}catch(InvalidDataException){rejected=true;}Check(rejected,"非有限历史采样在清场前拒绝");
            invalid=JsonUtility.FromJson<WorldSaveData>(JsonUtility.ToJson(data));invalid.colony.population.groups[0].rangeOpacity= -2;rejected=false;try{WorldSaveStore.Validate(invalid);}catch(InvalidDataException){rejected=true;}Check(rejected,"损坏不透明度在清场前拒绝");
            session.Open(data);start=EditorApplication.timeSinceStartup;while(session.Busy){if(EditorApplication.timeSinceStartup-start>100)throw new TimeoutException("读档超时");yield return null;}clock.Pause();Check(PopulationArchive.Find(parent).current==0&&PopulationArchive.Find(grandchild).parentId==child&&ColorUtility.ToHtmlStringRGB(ColonyAppearance.ColorFor(parent))=="D13F82","真实重载恢复已灭绝档案、后代和颜色");
            yield return null;yield return null;Check(PopulationArchive.Find(child).syncEntityColor&&PopulationArchive.Members(child).All(e=>ColorUtility.ToHtmlStringRGB(BodyColor(Body(e)))=="3267CD"),"读档后自动恢复存活成员的同步外观");
            Check(PopulationArchive.OpacityFor(child)==.81f,"读档恢复独立种群不透明度");
            var legacy=JsonUtility.FromJson<WorldSaveData>(JsonUtility.ToJson(data));legacy.colony.population=null;session.Open(legacy);while(session.Busy)yield return null;clock.Pause();PopulationArchive.Observe();Check(PopulationArchive.All.All(g=>!g.originKnown&&string.IsNullOrEmpty(g.parentId)),"旧存档缺档案时兼容且不伪造历史和谱系");
            yield return ParthenogenesisRegression.Verify(session,builder,clock,Check);
            var menu=Object.FindFirstObjectByType<GameMainMenu>();menu.ShowPause();menu.ReturnToMainMenu();yield return null;Check(!PopulationArchive.All.Any()&&!workbench.Visible,"卸载世界清理档案及独立窗口");
        }

        private static IEnumerator VerifyTrend()
        {
            var session=Object.FindFirstObjectByType<WorldSessionManager>();
            var planet=Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();
            planet.subdivisions=24;
            typeof(WorldSessionManager).GetField("_initialTerrain",Private).SetValue(session,JsonUtility.ToJson(planet));
            PlanetClimateMap.Instance.mapResolution=64;PlanetOreSystem.Instance.mapResolution=32;
            session.Create("种群发展趋势验证",20261121,.5f,20,44);
            double deadline=EditorApplication.timeSinceStartup+100;
            while(session.Busy){if(EditorApplication.timeSinceStartup>deadline)throw new TimeoutException("趋势世界加载超时");yield return null;}
            session.GetComponent<NaturalWorldSeeder>()?.StopAllCoroutines();
            var clock=ServiceLocator.Get<SimulationClock>();clock.Pause();
            foreach(var entity in EntityRegistry.All.ToArray())Object.DestroyImmediate(entity.gameObject);
            PopulationArchive.Clear();
            var home=EcologyQueries.Surface(planet.transform.position+Vector3.up*(planet.radius+planet.heightScale));
            string id=Guid.NewGuid().ToString("N");
            var queen=Spawn(home,id,AntRole.Queen);
            PopulationArchive.Observe();
            var record=PopulationArchive.Find(id);
            Check(record.samples.Count==1&&record.samples[0].adults==1,"真实档案保留首条成年样本");
            clock.RestoreState(13,1);
            var worker=Spawn(home,id,AntRole.Worker,AgeState.Infant);
            PopulationArchive.Observe();
            Check(record.samples.Count==2&&record.samples[1].members==2&&record.samples[1].infants==1,"趋势样本沿用真实年龄分布");
            Check(PopulationWorkbench.TrendDelta(record.samples[0],record.samples[1]).StartsWith("+1 (")&&
                PopulationWorkbench.TrendDelta(new PopulationSample(),record.samples[1])=="+2","净变化使用相邻样本，零基数显示人数");

            var workbench=PopulationWorkbench.Ensure();workbench.Open(id,3);
            Check(workbench.Visible&&workbench.SelectedTab==3,"进入独立发展趋势页");
            var charts=(PopulationCharts)typeof(PopulationWorkbench).GetField("_charts",Private).GetValue(workbench);
            var prepare=typeof(PopulationCharts).GetMethod("PrepareTrend",Private);
            prepare.Invoke(charts,new object[]{record.samples,0});
            var texture=(Texture2D)typeof(PopulationCharts).GetField("_trend",Private).GetValue(charts);
            uint version=texture.updateCount;
            prepare.Invoke(charts,new object[]{record.samples,0});
            Check(texture.updateCount==version,"数据未变时不重传趋势贴图");
            clock.RestoreState(51,1);
            Object.DestroyImmediate(queen.gameObject);Object.DestroyImmediate(worker.gameObject);
            PopulationArchive.Observe();
            prepare.Invoke(charts,new object[]{record.samples,0});
            Check(texture.updateCount>version&&record.samples.Last().members==0,"灭绝零点刷新同一趋势贴图");
            workbench.RefreshNow();
            Check(((List<DarwinEntity>)typeof(PopulationWorkbench).GetField("_members",Private).GetValue(workbench)).Count==0,"趋势页不构建活体成员列表");
            workbench.Close();
            session.SaveNow(false);
            var saved=WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id)).colony.population.groups.Single(g=>g.id==id);
            Check(saved.samples.Select(s=>s.members).SequenceEqual(new[]{1,2,0})&&saved.samples.Last().time==51,"真实存档保留增长、年龄与灭绝样本");
        }

        private static IEnumerator VerifySexTraits()
        {
            yield return null;
            var session=Object.FindFirstObjectByType<WorldSessionManager>();
            var builder=Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();builder.subdivisions=24;
            typeof(WorldSessionManager).GetField("_initialTerrain",Private).SetValue(session,JsonUtility.ToJson(builder));
            PlanetClimateMap.Instance.mapResolution=64;PlanetOreSystem.Instance.mapResolution=32;
            session.Create("性别与条件部件验证",20261120,.5f,20,44);
            while(session.Busy)yield return null;
            var clock=ServiceLocator.Get<SimulationClock>();clock.Pause();
            foreach(var entity in EntityRegistry.All.ToArray())Object.DestroyImmediate(entity.gameObject);
            NaturalPopulationPace.Current.enabled=false;
            Check(SexTraits.FromGametes("paternal",true,true)==ReproductiveSex.Male&&
                SexTraits.FromGametes("maternal",true,true)==ReproductiveSex.Female&&
                SexTraits.FromGametes("paternal",false,false)==ReproductiveSex.Female&&
                SexTraits.FromGametes("maternal",false,false)==ReproductiveSex.Male,"父系读父方 Y，母系读母方 W");
            var femaleGenome=new Genome{Sex=ReproductiveSex.Female};
            foreach(string id in new[]{"gene_growth","gene_nutrition","gene_heterotrophy","gene_locomotion","gene_reproduction","gene_asexual","gene_storage",SexTraits.GeneId})
                femaleGenome.Add(GeneInstance.Create(id,50,GeneDatabase.Get(id).Tier));
            var maleGenome=Genome.Copy(femaleGenome);maleGenome.Sex=ReproductiveSex.Male;
            var femaleEvaluation=GeneValueResolver.Resolve(femaleGenome);var maleEvaluation=GeneValueResolver.Resolve(maleGenome);
            Check(maleEvaluation.Attributes["attack"]==femaleEvaluation.Attributes["attack"]+2&&
                maleEvaluation.Attributes["moveSpeed"]==femaleEvaluation.Attributes["moveSpeed"]+1,"雄性只增强已具有的攻击与移动能力");
            var femaleParts=MorphologyExpression.Resolve(femaleGenome,femaleEvaluation);
            var maleParts=MorphologyExpression.Resolve(maleGenome,maleEvaluation);
            Check(femaleParts.Any(part=>part.slotId=="uterus"&&MorphologyRegistry.Part(part.partId).hidden)&&
                !maleParts.Any(part=>part.slotId=="uterus"),"雌性激活隐藏子宫，雄性无该部件");
            Check(Mathf.Approximately(maleParts[0].color.r,.72f*femaleParts[0].color.r),"雄性条件参数使身体颜色变深");
            Check(SexTraits.CanGestate(femaleGenome,femaleEvaluation)&&!SexTraits.CanGestate(maleGenome,maleEvaluation)&&
                SexTraits.AcceptsMate(femaleEvaluation,maleEvaluation)&&!SexTraits.AcceptsMate(femaleEvaluation,femaleEvaluation),
                "隐藏子宫提供孕育资格，有性雌性只接受雄性配偶");
            var saved=new MorphologyExpression.Resolver().Capture(femaleGenome,femaleEvaluation);
            Check(new MorphologyExpression.Resolver().Resolve(maleGenome,maleEvaluation,null,saved).All(part=>part.slotId!="uterus"),
                "复用形体缓存不会把另一性别的器官带入");
            var prior=JsonUtility.FromJson<MorphologySnapshot>(MorphologyRegistry.Capture());
            prior.settings.sexTraitVersion=0;prior.settings.parts.Remove("uterus_internal");
            prior.parts.RemoveAll(part=>part.id=="uterus_internal");
            var body=prior.bodies.Single(item=>item.id=="organism_basic");
            body.slots.RemoveAll(slot=>slot.id=="uterus");body.stateModifiers.Clear();
            body.stateModifiers.Add(new PartModifier{slotId="body",parameter="scaleX",minimum=1.2f,maximum=1.2f,
                activation=new PartActivation{trait="geneState",requireGene=SexTraits.GeneId,value="paternal"}});
            MorphologyRegistry.UseSnapshot(JsonUtility.ToJson(prior));
            Check(SexTraits.CanGestate(femaleGenome,femaleEvaluation),"旧体型快照补齐条件部件");
            var alternate=Genome.Copy(femaleGenome);
            alternate.Genes.Single(gene=>gene.DefinitionId==SexTraits.GeneId).Value=75;
            Check(Mathf.Approximately(MorphologyExpression.Resolve(femaleGenome,femaleEvaluation)[0].scale.x,
                1.2f*MorphologyExpression.Resolve(alternate,GeneValueResolver.Resolve(alternate))[0].scale.x),
                "同一注册表可按指定基因状态修改部件参数");

            Vector3 home=EcologyQueries.Surface(builder.transform.position+Vector3.up*(builder.radius+builder.heightScale));
            var female=EntitySpawnCapture.Create(femaleGenome,home,"雌性回归");
            var male=EntitySpawnCapture.Create(maleGenome,home,"雄性回归");
            if(Camera.main!=null)Camera.main.transform.position=home+Vector3.up;
            female.GetComponent<EntityBodyView>().Rebuild();male.GetComponent<EntityBodyView>().Rebuild();
            Check(female.GetComponent<EntityBodyView>().Parts.Any(part=>part.slotId=="uterus")&&
                female.GetComponent<MeshFilter>().sharedMesh.vertexCount==male.GetComponent<MeshFilter>().sharedMesh.vertexCount,
                "隐藏子宫纳入身体表达，但不增加合并网格几何");
            foreach(var entity in new[]{female,male})
            {
                entity.GetComponent<EntityLifeCycle>().RestoreProgress(LifeCycleSettings.Load().adultProgress);
                entity.Genes.RestoreStageState(AgeState.Adult,3,2);entity.Genes.Recalculate();
                entity.GetComponent<EntityStats>().Modify("storedNutrient",1000,false);
                foreach(var gene in entity.Genes.Genome.Genes)
                    if(entity.Genes.GetLogic(gene) is DarwinPark.Entities.Logic.ReproductionGeneLogic logic)logic.OnUpdate(.1f);
            }
            Check(female.Genes.IsGestating&&!male.Genes.IsGestating,"正常繁殖入口允许有子宫雌性开始孕育，拒绝雄性");
            var children=EntityRegistry.All.ToHashSet();
            Check(EcologyReproduction.Spawn(female.Genes,Genome.Copy(female.Genes.Genome),home,true)&&
                EntityRegistry.All.Single(entity=>!children.Contains(entity)).Genes.Genome.Sex!=ReproductiveSex.Unspecified,"真实出生写入子代性别");
            female.Genes.Genome.Add(GeneInstance.Create("gene_oviparous",50,GeneDatabase.Get("gene_oviparous").Tier));female.Genes.Recalculate();
            children=EntityRegistry.All.ToHashSet();
            Check(EcologyReproduction.Spawn(female.Genes,Genome.Copy(female.Genes.Genome),home,true)&&
                EntityRegistry.All.Single(entity=>!children.Contains(entity)).GetComponent<EggIncubation>()?.Incubating==true,
                "有效卵生基因仍能产出带性别的独立卵");
            session.SaveNow(false);
            var world=WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id));
            Check(world.entities.Single(entity=>entity.name=="雌性回归").genome.Sex==ReproductiveSex.Female&&
                LanWorldSnapshot.Frame(1).actors.Any(actor=>actor.state.name=="雄性回归"&&actor.state.genome.Sex==ReproductiveSex.Male),
                "性别写入世界文件和联机实体快照");
            session.Open(world);while(session.Busy)yield return null;clock.Pause();
            Check(EntityRegistry.All.Single(entity=>entity.DisplayName=="雌性回归").Genes.Evaluation.Sex==ReproductiveSex.Female,
                "实际读档保留性别与形体能力");
        }

        // ★ 新增：无图形批处理覆盖真实出生、衍生、改名、收藏、灭绝、谱系层级和重载。
        private static IEnumerator VerifyNaming()
        {
            yield return null;
            var session=Object.FindFirstObjectByType<WorldSessionManager>();
            var builder=Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();builder.subdivisions=24;
            typeof(WorldSessionManager).GetField("_initialTerrain",Private).SetValue(session,JsonUtility.ToJson(builder));
            PlanetClimateMap.Instance.mapResolution=64;PlanetOreSystem.Instance.mapResolution=32;
            session.Create("种群命名与收藏验证",20261120,.5f,20,44);
            while(session.Busy)yield return null;
            var clock=ServiceLocator.Get<SimulationClock>();clock.Pause();
            foreach(var entity in EntityRegistry.All.ToArray())Object.DestroyImmediate(entity.gameObject);
            PopulationArchive.Clear();
            Vector3 home=EcologyQueries.Surface(builder.transform.position+Vector3.up*(builder.radius+builder.heightScale));

            var genome=new Genome();
            genome.Add(GeneInstance.Create("gene_growth",50,GeneDatabase.Get("gene_growth").Tier));
            var mother=EntitySpawnCapture.Create(Genome.Copy(genome),home,"母名测试");
            var lone=Born(mother,genome);
            Check(lone.DisplayName==lone.GivenName+"·"+mother.GivenName&&lone.MaternalName==mother.GivenName,
                "独居后代使用本名与母亲本名");

            string rootId=Guid.NewGuid().ToString("N"),rivalId=Guid.NewGuid().ToString("N");
            var queen=Spawn(home,rootId,AntRole.Queen);
            Spawn(home,rivalId,AntRole.Queen);Spawn(home,rivalId,AntRole.Worker);Spawn(home,rivalId,AntRole.Soldier);
            PopulationArchive.Observe();
            var root=PopulationArchive.Find(rootId);
            Check(PopulationNameTable.Names.Contains(root.name)&&root.name==root.givenName&&
                queen.DisplayName==queen.GivenName+"·"+root.givenName,"初始种群使用表内单名，王后和成员采用种群本名");
            queen.Rename("改名后的王后");
            Check(root.name==root.givenName&&queen.DisplayName=="改名后的王后·"+root.givenName,"王后改名不会改写种群名");
            var newborn=Born(queen,queen.Genes.Genome);
            var newbornPopulation=newborn.GetComponent<PopulationBehavior>();
            Check(newbornPopulation.GroupId==rootId&&newborn.DisplayName==newborn.GivenName+"·"+root.givenName,
                "同群新生后代使用种群本名作为后缀");
            // ★ 适配：繁殖个体允许改基因，避免被工匠或士兵的锁定基因还原测试变更。
            newborn.GetComponent<AntColonyMember>().Assign(AntRole.Reproductive);
            newborn.Genes.Genome.Genes.Single(gene=>gene.DefinitionId=="gene_population").Enabled=false;
            newborn.Genes.Recalculate();newbornPopulation.Advance(.1f);
            Check(newborn.DisplayName==newborn.GivenName+"·"+queen.GivenName,"失去种群资格后恢复母名");

            var founder=Spawn(home,rootId,AntRole.Reproductive).GetComponent<AntColonyMember>();founder.Advance(.1f);
            string childId=founder.GroupId;var child=PopulationArchive.Find(childId);
            var pioneer=Spawn(home,childId,AntRole.Reproductive).GetComponent<AntColonyMember>();pioneer.Advance(.1f);
            string grandchildId=pioneer.GroupId;var grandchild=PopulationArchive.Find(grandchildId);
            Check(child.parentId==rootId&&child.name==child.givenName+"·"+root.givenName&&
                grandchild.parentId==childId&&grandchild.name==grandchild.givenName+"·"+child.givenName&&
                pioneer.Entity.DisplayName==pioneer.Entity.GivenName+"·"+grandchild.givenName,
                "两代衍生群只拼接直属来源本名，迁群成员使用新群本名");

            var workbench=PopulationWorkbench.Ensure();workbench.Open(rootId,4);
            var rows=workbench.LineageRows(rootId);
            Check(rows.Select(row=>(row.record.id,row.depth)).SequenceEqual(new[]{(rootId,0),(childId,1),(grandchildId,2)}),
                "真实衍生群在谱系树按父子深度排列");
            Check(workbench.ApplyFavorite(true)&&PopulationArchive.Ordered(PopulationArchive.All).First().id==rootId,
                "收藏后小型种群排在未收藏的大型存活种群前");
            workbench.Close();clock.Pause();
            clock.RestoreState(10,1);RemoveMembers(rootId);
            clock.RestoreState(20,1);RemoveMembers(rivalId);
            Check(PopulationArchive.Find(rootId).ExtinctionTime==10&&PopulationArchive.Find(rivalId).ExtinctionTime==20&&
                PopulationArchive.Ordered(PopulationArchive.All).First(record=>record.current==0).id==rootId,
                "较早灭绝的收藏种群排在灭绝区最前");
            workbench.Open(rootId,4);Check(workbench.ApplyFavorite(false)&&
                PopulationArchive.Ordered(PopulationArchive.All).First(record=>record.current==0).id==rivalId,
                "取消收藏后按灭绝时间从近到远排列");
            workbench.ApplyFavorite(true);workbench.Close();

            var data=WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id));
            string pioneerId=EcologyIdentity.Of(pioneer.Entity);
            var frame=LanWorldSnapshot.Frame(1,true);
            Check(data.colony.population.groups.Single(record=>record.id==rootId).favorite&&
                frame.population.groups.Single(record=>record.id==rootId).favorite&&
                data.entities.Any(entity=>entity.name==lone.DisplayName&&entity.maternalName==mother.GivenName),
                "收藏和母名实际进入存档，收藏同步到联机快照");
            session.Open(data);while(session.Busy)yield return null;clock.Pause();
            Check(PopulationArchive.Find(rootId).favorite&&PopulationArchive.Find(rootId).ExtinctionTime==10&&
                PopulationArchive.Find(grandchildId).name==grandchild.name,"存档重载恢复收藏、灭绝时间与衍生名");

            var savedPioneer=data.entities.Single(entity=>entity.ecology?.id==pioneerId);
            savedPioneer.lineageNameSaved=false;
            savedPioneer.name="蚁群创始王后·潜渊3";
            data.colony.population.groups.Single(record=>record.id==grandchildId).givenName="潜渊3";
            session.Open(data);while(session.Busy)yield return null;clock.Pause();
            var repaired=PopulationArchive.Members(grandchildId).Single();
            var namePool=JsonUtility.FromJson<NamePoolJson>(Resources.Load<TextAsset>("Names/name_pool").text);
            Check(namePool.givenNames.Contains(repaired.GivenName)&&
                repaired.DisplayName==repaired.GivenName+"·"+PopulationArchive.Find(grandchildId).givenName&&
                !PopulationArchive.Find(grandchildId).givenName.Any(char.IsDigit),"旧档修复模板前缀和带数字的种群名");
            savedPioneer.lineageNameSaved=true;
            savedPioneer.name="蚁群创始王后·潜渊3";
            session.Open(data);while(session.Busy)yield return null;clock.Pause();
            Check(PopulationArchive.Members(grandchildId).Single().GivenName=="蚁群创始王后","保留新档明确保存的同名手动改名");

            foreach(var record in data.colony.population.groups){record.givenName=null;record.name="旧王后名";}
            session.Open(data);while(session.Busy)yield return null;clock.Pause();
            var migrated=PopulationArchive.Find(grandchildId);
            Check(migrated.givenName!="旧王后名"&&migrated.name==migrated.givenName+"·"+PopulationArchive.Find(childId).givenName&&
                PopulationArchive.Members(grandchildId).All(entity=>entity.DisplayName.EndsWith("·"+migrated.givenName,StringComparison.Ordinal)),
                "旧存档恢复时迁移种群与成员名称，保留谱系关联");

            DarwinEntity Born(DarwinEntity source,Genome genes)
            {
                var before=EntityRegistry.All.ToHashSet();
                if(!EcologyReproduction.Spawn(source.Genes,Genome.Copy(genes),home))
                    throw new InvalidOperationException("验证用后代生成失败");
                return EntityRegistry.All.Single(entity=>!before.Contains(entity));
            }
            void RemoveMembers(string id)
            {
                foreach(var entity in PopulationArchive.Members(id))Object.DestroyImmediate(entity.gameObject);
                PopulationArchive.Observe();
            }
        }
    }
}
