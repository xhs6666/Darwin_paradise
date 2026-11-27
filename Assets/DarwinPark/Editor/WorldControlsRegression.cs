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
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using DarwinPark.Planet;
using DarwinPark.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object=UnityEngine.Object;

namespace DarwinPark.EditorTools
{
    // ★ 新增：真实按钮、存档、生成/孕育上限以及后台重算原世界的集成回归；低分辨率夹具不作为性能基准。
    [InitializeOnLoad] public static class WorldControlsRegression
    {
        private const string Key="DarwinPark.WorldControls";private static bool _started;private static readonly List<string> Passed=new List<string>();
        private static bool? _naturalSeedEnabled;
        private static readonly BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
        private static string Folder=>Path.GetFullPath("Artifacts/WorldControlsReview");
        static WorldControlsRegression(){EditorApplication.update+=()=>{if(!_started&&Application.isPlaying&&SessionState.GetBool(Key,false)&&LanSession.Instance!=null){_started=true;LanSession.Instance.StartCoroutine(Guard());}};}
        public static void RunBatch(){Application.runInBackground=true;SessionState.SetBool(Key,true);EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");EditorApplication.EnterPlaymode();}
        private static void Check(bool condition,string text){if(!condition)throw new InvalidOperationException(text);Passed.Add(text);}
        private static IEnumerator Guard()
        {
            Directory.CreateDirectory(Folder);File.WriteAllText(Path.Combine(Folder,"result.txt"),"RUNNING");Passed.Clear();string error=null;var stack=new Stack<IEnumerator>();stack.Push(Run());
            while(stack.Count>0){bool next=false;object value=null;try{next=stack.Peek().MoveNext();if(next)value=stack.Peek().Current;}catch(Exception ex){error=ex.ToString();Debug.LogException(ex);break;}if(!next){stack.Pop();continue;}if(value is IEnumerator nested)stack.Push(nested);else yield return value;}
            if(_naturalSeedEnabled.HasValue)NaturalPopulationPace.Current.enabled=_naturalSeedEnabled.Value;
            File.WriteAllText(Path.Combine(Folder,"result.txt"),(error==null?"PASS":"FAIL")+"\n"+error+"\n"+string.Join("\n",Passed));SessionState.SetBool(Key,false);Debug.Log("[WorldControls] "+(error==null?"PASS":"FAIL")+" "+Passed.Count);EditorApplication.Exit(error==null?0:1);
        }
        private static DarwinEntity Spawn(Vector3 point)
        {
            var genome=new Genome();foreach(string id in new[]{"gene_growth","gene_nutrition","gene_reproduction","gene_environment"})genome.Add(GeneInstance.Create(id,50,GeneDatabase.Get(id).Tier));
            DarwinEntity result=null;void Added(DarwinEntity e)=>result=e;EntityRegistry.OnRegistered+=Added;try{DarwinEntity.Spawner(genome,point,"世界设置验证");}finally{EntityRegistry.OnRegistered-=Added;}
            if(result==null)return null;result.Genes.mutationChance=0;result.Genes.enabled=false;result.GetComponent<EntityLifeCycle>().RestoreProgress(LifeCycleSettings.Load().adultProgress);result.Genes.RestoreStageState(AgeState.Adult,3,2);result.Genes.Recalculate();
            result.GetComponent<Rigidbody>().isKinematic=true;result.GetComponent<DarwinPark.Entities.Vitals.EntityVitals>().enabled=false;result.GetComponent<DarwinPark.Entities.Vitals.EntityEnvironmentHazard>().enabled=false;return result;
        }
        // ★ 修复（防Bug回归）：Editor 批处理不触发帧末等待，CI 不能因截图让整套世界回归挂起。
        private static IEnumerator Capture(string name){yield return null;if(!Application.isBatchMode)yield return new WaitForEndOfFrame();ScreenCapture.CaptureScreenshot(Path.Combine(Folder,name+".png"));yield return null;yield return null;}
        private static IEnumerator WaitForUpdate(WorldParameterUpdate update)
        {double start=EditorApplication.timeSinceStartup;int frames=0;while(update.Busy){if(EditorApplication.timeSinceStartup-start>=120)throw new TimeoutException("参数更新超时");frames++;yield return null;}Check(frames>1&&update.LastStatus=="已应用","加载动画跨帧运行并完成后台更新");}
        // ★ 新增：单独验收主菜单、快捷档位、滚动坐标、坏草稿及真实地表投放。
        private static IEnumerator VerifyMenuPlacement()
        {
            var menu=Object.FindFirstObjectByType<GameMainMenu>();
            var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            var createScroll=typeof(GameMainMenu).GetField("_createScroll",flags);
            var listScroll=typeof(GameMainMenu).GetField("_scroll",flags);
            var video=menu.GetComponent<UnityEngine.Video.VideoPlayer>();
            double deadline=EditorApplication.timeSinceStartup+20;
            while(video==null||!video.isPrepared||video.frame<0)
            {
                if(EditorApplication.timeSinceStartup>deadline)throw new TimeoutException("主界面视频未播放");
                video=menu.GetComponent<UnityEngine.Video.VideoPlayer>();
                yield return null;
            }
            Check(video.width==1920&&video.height==1080&&video.frameCount==288,"主界面实际解码并播放 1080p 新录制视频");
            listScroll.SetValue(menu,new Vector2(0,120));
            createScroll.SetValue(menu,new Vector2(0,90));
            typeof(GameMainMenu).GetMethod("NewWorldForm",flags).Invoke(menu,null);
            Check((Vector2)createScroll.GetValue(menu)==Vector2.zero&&(Vector2)listScroll.GetValue(menu)==new Vector2(0,120),
                "重复打开创建页归零且保留存档列表的位置");
            yield return null;
            yield return null;

            var graph=new GeneGraphViewport{Origin=new Vector2(-190,-60),Scroll=new Vector2(300,160)};
            var anchor=new Vector2(210,80);
            var existing=graph.ToGraph(anchor);
            graph.SetZoom(1.4f,anchor);
            Check(Vector2.Distance(graph.ToGraph(anchor),existing)<.001f,"画布存在负坐标时滚轮仍保持鼠标锚点");
            graph.Clamp(new Vector2(400,260),new Vector2(320,240));
            Check(graph.Scroll==new Vector2(80,20),"两轴滚动位移限制在实际内容范围");
            var tools=(GeneTreeWorkbench)typeof(GameMainMenu).GetField("_tools",flags).GetValue(menu);
            tools.Open();
            Check(tools.Visible,"实际基因树工作台可打开");
            var menuPage=typeof(GameMainMenu).GetField("_page",flags);
            menuPage.SetValue(menu,"tools");
            yield return null;
            yield return null;
            Check(menu.Visible&&tools.Visible,"实际基因图页跨帧保持可用");
            var catalog=GeneTreeStorage.ReadCatalog();
            var doc=new GeneTreeDocument();
            doc.nodes.Add(new GeneTreeNode{id="gene_growth",position=new Vector2(float.PositiveInfinity,0)});
            bool rejected=false;
            try{GeneTreeStorage.Validate(doc,catalog);}catch(InvalidDataException){rejected=true;}
            Check(rejected,"界面加载前拒绝非有限节点位置");
            var form=new GeneValueForm();
            form.Load(catalog["gene_growth"]);
            rejected=false;
            try{form.Load("null");}catch(FormatException){rejected=true;}
            Check(rejected&&JsonUtility.FromJson<GeneDefinitionJson>(form.Export()).id=="gene_growth","损坏 JSON 无法覆盖当前合法表单");
            tools.Close();menuPage.SetValue(menu,"main");

            Check(SimulationControlPanel.AdjacentTimeSpeed(1,true)==2&&SimulationControlPanel.AdjacentTimeSpeed(3,true)==4&&
                SimulationControlPanel.AdjacentTimeSpeed(3,false)==2&&SimulationControlPanel.AdjacentTimeSpeed(16,true)==16&&
                SimulationControlPanel.AdjacentTimeSpeed(1,false)==1,"调速沿同一档位前进后退并正确限幅");
            Check(SimulationControlPanel.TimeWheelDirection(false,1)==0&&SimulationControlPanel.TimeWheelDirection(true,0)==0&&
                SimulationControlPanel.TimeWheelDirection(true,1)==1&&SimulationControlPanel.TimeWheelDirection(true,-1)==-1,
                "普通滚轮不触发调速，Ctrl 配合滚轮向上加速、向下减速");

            var session=Object.FindFirstObjectByType<WorldSessionManager>();
            var builder=Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();
            builder.subdivisions=24;typeof(WorldSessionManager).GetField("_initialTerrain",flags).SetValue(session,JsonUtility.ToJson(builder));
            PlanetClimateMap.Instance.mapResolution=64;PlanetOreSystem.Instance.mapResolution=32;
            session.Create("菜单和投放回归",7451,.5f,20,50);
            while(session.Busy)yield return null;
            var clock=ServiceLocator.Get<SimulationClock>();clock.Pause();
            var control=Object.FindFirstObjectByType<SimulationControlPanel>();
            var wheel=typeof(SimulationControlPanel).GetMethod("ApplyTimeSpeedWheel",flags);
            wheel.Invoke(control,new object[]{true,Vector2.up});
            wheel.Invoke(control,new object[]{true,Vector2.right});
            Check(clock.ConfiguredTimeScale==4&&!clock.IsRunning,"快捷键走真实时钟入口，暂停中调速保持暂停");
            yield return null;
            var badge=(RectTransform)typeof(SimulationControlPanel).GetField("_speedBadge",flags).GetValue(control);
            Check(badge.gameObject.activeSelf&&badge.GetComponentInChildren<Text>().text=="4×","倍速提示显示并使用当前配置档位");
            badge.GetComponent<Button>().onClick.Invoke();
            Check(typeof(SimulationControlPanel).GetField("_activeSpeedMenu",flags).GetValue(control)!=null,"点击倍速提示打开原档位菜单");
            wheel.Invoke(control,new object[]{true,Vector2.down});
            wheel.Invoke(control,new object[]{true,Vector2.down});
            yield return null;
            Check(clock.ConfiguredTimeScale==1&&!badge.gameObject.activeSelf,"滚轮降档回到一倍速后提示隐藏");
            var terrain=builder.Data;
            var hydro=terrain.Hydrology;
            Check(terrain.MonthlyClimate!=null&&hydro.RiverCells>0&&hydro.Accumulation.Any(value=>value==0),
                "第七版生成有干湿差异的径流和全球河网");
            Check(MonthlyPlanetClimate.Classify(Enumerable.Repeat(26f,12).ToArray(),Enumerable.Repeat(100f,12).ToArray())=="Af"&&
                MonthlyPlanetClimate.Classify(Enumerable.Repeat(26f,12).ToArray(),Enumerable.Repeat(2f,12).ToArray())=="BWh",
                "相同气温通过月降水区分热带雨林和炎热荒漠");
            var planet=builder.transform;
            var ground=builder.GetComponent<MeshCollider>();
            RaycastHit hit=default;
            Vector3 up=default;
            for(int i=0;i<256;i++)
            {
                var dir=Quaternion.Euler(0,i*137.5f,0)*new Vector3(1,(i%17-8)*.1f,0).normalized;
                if(ground.Raycast(new Ray(planet.position+dir*1200,-dir),out hit,1200)&&
                    !builder.IsSubmergedLocal(planet.InverseTransformPoint(hit.point))&&Vector3.Dot(hit.normal,dir)>.8f)
                {up=dir;break;}
            }
            Check(up!=Vector3.zero,"取得真实可用地表");
            var genome=EcologyDefaults.Template("producer").CreateGenome();
            var before=EntityRegistry.All.ToHashSet();
            Check(WorldEntityActions.SpawnBatch(genome,hit.point,up,8,1,4)==1,"手动批量入口生成一个独立实体");
            var child=EntityRegistry.All.Single(entity=>!before.Contains(entity));
            var body=child.GetComponent<Rigidbody>();
            Check(body.linearVelocity==Vector3.zero&&body.angularVelocity==Vector3.zero&&
                Vector3.Distance(body.position,hit.point)<2&&Vector3.Dot(child.transform.up,hit.normal)>.999f,
                "新实体按原点实际碰撞体贴合地表且无初始滚动速度");
            Check(!body.isKinematic&&body.constraints!=RigidbodyConstraints.FreezeAll,"投放后仍是可正常活动的物理实体");

            var view=child.GetComponent<EntityBodyView>();
            var filter=child.GetComponent<MeshFilter>();
            var renderer=child.GetComponent<MeshRenderer>();
            LanReplicaActor.Freeze(child);
            deadline=EditorApplication.timeSinceStartup+10;
            while(filter.sharedMesh==null&&EditorApplication.timeSinceStartup<deadline)yield return null;
            Check(body.isKinematic&&view.isActiveAndEnabled&&filter.sharedMesh!=null&&filter.sharedMesh.vertexCount>0,
                "冻结联机副本模拟后，外观仍由调度器实际装配");

            string original=MorphologyRegistry.Capture();
            var snapshot=JsonUtility.FromJson<MorphologySnapshot>(original);
            snapshot.parts.Find(part=>part.id=="body_basic").modelResource="Morphology/Models/MissingRegressionFixture";
            try
            {
                MorphologyRegistry.UseSnapshot(JsonUtility.ToJson(snapshot));
                var camera=Camera.main;
                var position=camera.transform.position;
                var rotation=camera.transform.rotation;
                try
                {
                    Vector3 point=child.transform.position;
                    Vector3 tangent=Vector3.Cross(hit.normal,Vector3.forward).normalized;
                    if(tangent.sqrMagnitude<.5f)tangent=Vector3.Cross(hit.normal,Vector3.right).normalized;
                    camera.transform.SetPositionAndRotation(point+hit.normal*4,Quaternion.LookRotation(-hit.normal,tangent));
                    view.Rebuild();
                    Check(filter.sharedMesh!=null&&filter.sharedMesh.vertexCount>0&&renderer.enabled,"缺少自定义模型时装配基础形状");
                    filter.sharedMesh=null;
                    view.Rebuild();
                    Check(filter.sharedMesh!=null,"重新装配可恢复丢失的网格引用");
                    Check(RenderedBodyPixels(camera,renderer)>16,"缺少部件资源时基础模型仍写入实际渲染画面");
                }
                finally {camera.transform.SetPositionAndRotation(position,rotation);}
            }
            finally {MorphologyRegistry.UseSnapshot(original);view.Rebuild();}

            session.SaveNow(false);
            var legacy=WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id));
            legacy.id=Guid.NewGuid().ToString("N");
            var settings=builder.landforms;
            try
            {
                builder.landforms=new LandformSettings{version=6};
                legacy.terrainParameters=JsonUtility.ToJson(builder);
            }
            finally {builder.landforms=settings;}
            WorldSaveStore.Write(legacy);
            string source=WorldSaveStore.FileFor(legacy.id);
            var bytes=File.ReadAllBytes(source);
            bool upgradeRequired=false;
            try{session.Open(legacy);}catch(InvalidOperationException){upgradeRequired=true;}
            Check(upgradeRequired&&session.Current.id!=legacy.id,"旧地貌必须先从存档详情升级");
            var upgrade=WorldTerrainUpgrade.Run(source,session.Current.id);
            while(!upgrade.IsCompleted)yield return null;
            var upgraded=upgrade.GetAwaiter().GetResult().world;
            var saved=WorldSaveStore.Read(WorldSaveStore.FileFor(upgraded.id));
            Check(upgraded.id!=legacy.id&&saved.entities.Count==legacy.entities.Count&&!saved.running&&File.ReadAllBytes(source).SequenceEqual(bytes),
                "离线升级发布可读的新版副本并保留原存档");
            session.Open(saved);
            while(session.Busy)yield return null;
            Check(session.Current?.id==saved.id&&EntityRegistry.All.Count==legacy.entities.Count&&WorldRuntimeGate.Ready,
                "从磁盘载入新版副本，恢复原实体和第七版地貌");
        }

        private static int RenderedBodyPixels(Camera camera,MeshRenderer renderer)
        {
            const int size=256;
            const int sample=96;
            var target=new RenderTexture(size,size,24,RenderTextureFormat.ARGB32);
            var pixels=new Texture2D(sample,sample,TextureFormat.RGB24,false);
            var active=RenderTexture.active;
            bool visible=renderer.enabled;
            try
            {
                Color32[] CaptureBody(bool enabled)
                {
                    renderer.enabled=enabled;
                    RenderPipeline.SubmitRenderRequest(camera,new RenderPipeline.StandardRequest{destination=target});
                    RenderTexture.active=target;
                    pixels.ReadPixels(new Rect((size-sample)/2,(size-sample)/2,sample,sample),0,0,false);
                    return pixels.GetPixels32();
                }
                var withBody=CaptureBody(true);
                var withoutBody=CaptureBody(false);
                int changed=0;
                for(int i=0;i<withBody.Length;i++)
                {
                    var a=withBody[i];
                    var b=withoutBody[i];
                    if(Math.Abs(a.r-b.r)+Math.Abs(a.g-b.g)+Math.Abs(a.b-b.b)>12)changed++;
                }
                return changed;
            }
            finally
            {
                renderer.enabled=visible;
                RenderTexture.active=active;
                Object.Destroy(target);
                Object.Destroy(pixels);
            }
        }
        private static IEnumerator Run()
        {
            yield return null;yield return null;
            // ★ 适配：本夹具验证精确实体数；隔离自然种源，不能因新增默认生态使旧断言随机失败。
            _naturalSeedEnabled=NaturalPopulationPace.Current.enabled;NaturalPopulationPace.Current.enabled=false;
            if(System.Environment.GetCommandLineArgs().Contains("-darwinMenuPlacementOnly"))
            {yield return VerifyMenuPlacement();yield break;}
            Check(typeof(WorldSessionManager).Assembly.GetName().Name=="DarwinPark.Gameplay"&&typeof(LanSession).Assembly==typeof(WorldSessionManager).Assembly,"世界和网络会话实际编译在独立玩法程序集");
            Check(!typeof(DedicatedServerBootstrap).Assembly.GetReferencedAssemblies().Any(a=>a.Name=="DarwinPark.UI"),"权威服务端无UI程序集依赖");
            Check(GameplayPresentation.PrepareControls!=null&&LanRuntimeServices.CreateClient!=null,"客户端表现和副本适配器实际安装");
            var world=Object.FindFirstObjectByType<WorldSessionManager>();var builder=Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();var climate=PlanetClimateMap.Instance;var clock=ServiceLocator.Get<SimulationClock>();
            builder.subdivisions=16;climate.mapResolution=64;typeof(WorldSessionManager).GetField("_initialTerrain",Private).SetValue(world,JsonUtility.ToJson(builder));world.Create("世界设置隔离回归",742031,.5f,20,44);while(world.Busy)yield return null;clock.Pause();
            var root=ServiceLocator.Get<UIRoot>();var control=Object.FindFirstObjectByType<SimulationControlPanel>();var page=typeof(SimulationControlPanel).GetMethod("SwitchPage",Private);
            var stats=root.MainCanvas.transform.Find("BottomPanel/ContentArea/Page1/MapEntityStatistics").GetComponent<MapEntityStatisticsUI>();
            Check(stats.gameObject.activeInHierarchy,"第一页显示实体统计");yield return Capture("page1");page.Invoke(control,new object[]{1});Check(!stats.gameObject.activeInHierarchy,"第二页不重复显示统计");page.Invoke(control,new object[]{0});yield return null;yield return null;
            Check(stats.gameObject.activeInHierarchy&&stats.GetComponent<MapEntityActions>()!=null,"实体统计和动作只放在第一页");Check(stats.transform.Find("WorldSettings/ThemeIcon").GetComponent<Image>().sprite!=null,"统计右上角齿轮实际加载图标");
            Vector3 home=EcologyQueries.Surface(builder.transform.position+Vector3.up*400);var a=Spawn(home);var b=Spawn(home+Vector3.right*3);var c=Spawn(home+Vector3.forward*3);yield return null;stats.RefreshNow();Check(stats.Total==3,"全地图实体统计与现有存活实体一致");
            var copied=Genome.Copy(a.Genes.Genome);var originalGene=a.Genes.Genome.Genes[0];var copiedGene=copied.Genes[0];
            Check(copiedGene.InstanceId!=originalGene.InstanceId&&copiedGene.DefinitionId==originalGene.DefinitionId&&!ReferenceEquals(copiedGene.MissingStateIds,originalGene.MissingStateIds),"统一基因复制保持定义并隔离实例身份和列表");
            float originalValue=originalGene.Value;copiedGene.Value=originalValue+1;Check(originalGene.Value==originalValue,"修改复制基因不能污染实体或模板");
            stats.transform.Find("WorldSettings").GetComponent<Button>().onClick.Invoke();var settings=WorldGameSettingsPanel.Instance;Check(settings!=null&&settings.Visible&&GameInputGate.Blocked,"齿轮打开本存档设置并拦截背景输入");
            var overlay=root.MainCanvas.transform.Find("WorldGameSettingsOverlay/Panel");overlay.Find("EntityLimit").GetComponent<InputField>().text="3";overlay.Find("Apply").GetComponent<Button>().onClick.Invoke();
            Check(EntityPopulationLimit.Maximum==3&&WorldSaveStore.Read(WorldSaveStore.FileFor(world.Current.id)).gameSettings.entityLimit==3,"实体上限实际写盘读取，属于当前存档");yield return Capture("world-settings");settings.Close();
            Check(Spawn(home+Vector3.right*8)==null&&EntityRegistry.All.Count==3,"工厂在创建前拒绝超额实体");Check(!LanEditActions.Spawn(a.Genes.Genome,home),"手动放置同样受上限约束");
            Check(!RandomPlanetSpawner.Ensure(clock.gameObject).StartBatch(a.Genes.Genome,10,true),"随机生成在满额时有界停止");
            var reproduction=(ReproductionGeneLogic)a.Genes.GetLogic(a.Genes.Genome.Genes.Single(g=>g.DefinitionId=="gene_reproduction"));var nutrients=a.GetComponent<EntityStats>();nutrients.Feed(100);nutrients.TryGet("storedNutrient",out float reserve);reproduction.OnUpdate(.1f);nutrients.TryGet("storedNutrient",out float after);
            Check(!a.Genes.IsGestating&&reserve==after,"达到上限不启动新孕育、不扣储粮");a.Genes.IsGestating=true;a.Genes.Recalculate();reproduction.RestoreState(new ReproductionSaveState{gestation=0});reproduction.OnUpdate(.1f);Check(a.Genes.IsGestating&&EntityRegistry.All.Count==3,"完成孕育在满额时保留并等待空位");
            Object.DestroyImmediate(c.gameObject);reproduction.OnUpdate(.1f);Check(!a.Genes.IsGestating&&EntityRegistry.All.Count==3,"空位释放后真实出生且不突破上限");
            Check(WorldEntityActions.SetLimit(1,false)&&EntityRegistry.All.Count==3,"降低上限保留已有实体");
            using(EntityPopulationLimit.RestoreScope()){Check(Spawn(home+Vector3.right*9)!=null,"读档豁免完整恢复超过上限的已有实体");}Check(!EntityPopulationLimit.CanSpawn,"读档作用域结束立即恢复上限");
            EntityFavoritesManager.Instance.ToggleFavorite(a);world.SaveNow(false);var overCap=WorldSaveStore.Read(WorldSaveStore.FileFor(world.Current.id));world.Open(overCap);while(world.Busy)yield return null;Check(EntityRegistry.All.Count==4&&EntityPopulationLimit.Maximum==1&&!clock.IsRunning,"实际读档完整恢复超上限的四个实体并保持暂停");
            Check(EntityRegistry.All.Count(e=>EntityFavoritesManager.Instance.IsFavorite(e))==1,"迁移玩法后收藏通过客户端适配器恢复");
            var favoriteQuery=GameplayPresentation.IsFavorite;var cameraCapture=GameplayPresentation.CaptureCamera;
            try{GameplayPresentation.IsFavorite=null;GameplayPresentation.CaptureCamera=null;world.SaveNow(false);Check(WorldSaveStore.Read(WorldSaveStore.FileFor(world.Current.id)).entities.Count(e=>e.favorite)==1,"缺少表现适配时仍保留存档收藏数据");}
            finally{GameplayPresentation.IsFavorite=favoriteQuery;GameplayPresentation.CaptureCamera=cameraCapture;}
            // ★ 适配：读档会重建 HUD 子节点，测试也必须重新取得实际控件，不能使用上个世界已销毁的统计组件。
            stats=root.MainCanvas.transform.Find("BottomPanel/ContentArea/Page1/MapEntityStatistics").GetComponent<MapEntityStatisticsUI>();
            WorldAuthority.CanEdit=false;yield return null;page.Invoke(control,new object[]{1});yield return null;Check(!root.MainCanvas.transform.Find("BottomPanel/ContentArea/Page2/EntitySpawnPanel").gameObject.activeSelf,"成员第二页隐藏创造控件");page.Invoke(control,new object[]{0});yield return null;
            Check(stats.gameObject.activeInHierarchy&&!root.MainCanvas.transform.Find("BottomPanel/ContentArea/Page2/EntitySpawnPanel").gameObject.activeSelf,"普通成员能看第一页统计但看不到创造功能");Check(!stats.transform.Find("WorldSettings").gameObject.activeSelf&&!stats.transform.Find("ClearAllEntities").gameObject.activeSelf,"普通成员隐藏设置和清除按钮");
            Check(!WorldEntityActions.ClearAll()&&!WorldEntityActions.SetLimit(0,false),"直接调用管理入口也拒绝无权限操作");WorldAuthority.CanEdit=true;yield return null;
            Check(WorldEntityActions.SetLimit(0,false)&&EntityPopulationLimit.CanSpawn,"0可明确设置为不限");
            // 使用真实已有对象验证原地更新，不允许通过重新Open存档重建实体蒙混过关。
            var identities=EntityRegistry.All.ToDictionary(EcologyIdentity.Of,e=>e);var camera=Camera.main;Vector3 cameraPosition=camera.transform.position;Quaternion cameraRotation=camera.transform.rotation;float time=clock.GameTime;string worldId=world.Current.id;
            var terrainData=builder.Data;var update=WorldParameterUpdate.Ensure();float priorTemperature=ClimateDataHub.BaseTemperature;
            Check(update.Request("btn_param_temp",(priorTemperature+1).ToString(System.Globalization.CultureInfo.InvariantCulture),out _),"温度修改进入统一后台更新入口");Check(update.Busy&&WorldRuntimeGate.Loading&&GameInputGate.Blocked&&!root.MainCanvas.enabled&&!clock.IsRunning,"更新期间进度界面接管输入并暂停模拟");
            yield return Capture("parameter-loading");yield return WaitForUpdate(update);
            Check(ReferenceEquals(builder.Data,terrainData)&&Mathf.Abs(ClimateDataHub.BaseTemperature-priorTemperature-1)<.001f,"只改温度不重建地形");
            Check(world.Current.id==worldId&&clock.GameTime==time&&identities.All(p=>EcologyIdentity.Find(p.Key)==p.Value),"原世界身份、实体对象与游戏时间完整保留");
            Check(Vector3.Distance(camera.transform.position,cameraPosition)<.001f&&Quaternion.Angle(camera.transform.rotation,cameraRotation)<.01f,"参数加载后返回原镜头位置");
            Check(!WorldRuntimeGate.Loading&&!GameInputGate.Blocked&&root.MainCanvas.enabled&&!clock.IsRunning,"原本暂停的世界仍保持暂停，界面与输入恢复");
            clock.Play();yield return null;Check(update.Request("btn_param_hum","45",out _),"运行中也可修改湿度");yield return WaitForUpdate(update);Check(clock.IsRunning&&!GameInputGate.Blocked,"更新后恢复原本运行状态");clock.Pause();
            Check(update.Request("btn_param_seed","2147483647",out _),"最大32位整数种子不经float丢失精度");yield return WaitForUpdate(update);Check(builder.seed==int.MaxValue&&!ReferenceEquals(terrainData,builder.Data)&&identities.All(p=>EcologyIdentity.Find(p.Key)==p.Value),"种子重建地形且保留原实体对象");
            Check(update.Request("btn_param_terrain","60",out _),"地形参数正确映射为陆地比例");yield return WaitForUpdate(update);Check(Mathf.Abs(builder.continentRatio-.6f)<.0001f,"地形参数不会误改成湿度");
            Check(!update.Request("btn_param_seed","2147483648",out _)&&!update.Busy,"无效种子不启动加载、不污染世界");
            world.SaveNow(false);var saved=WorldSaveStore.Read(WorldSaveStore.FileFor(world.Current.id));Check(saved.seed==int.MaxValue&&saved.gameSettings.entityLimit==0,"参数与存档设置同次持久化");
            stats.SelectGene("gene_growth");stats.RefreshNow();Check(stats.Total>0,"清理前有真实实体供按钮清除");yield return Capture("page2-actions");stats.transform.Find("ClearAllEntities").GetComponent<Button>().onClick.Invoke();yield return null;stats.RefreshNow();
            Check(EntityRegistry.All.Count==0&&stats.Total==0,"一键清除全部实体并即时更新统计");Check(WorldSaveStore.Read(WorldSaveStore.FileFor(world.Current.id)).entities.Count==0,"清除结果已保存，不会读档复活");
            var old=JsonUtility.FromJson<WorldSaveData>(JsonUtility.ToJson(saved));old.gameSettings=null;WorldSaveStore.Validate(old);Check(old.gameSettings.version==1&&old.gameSettings.entityLimit==3000,"旧档缺少设置时补齐资源默认值");
        }
    }
}
