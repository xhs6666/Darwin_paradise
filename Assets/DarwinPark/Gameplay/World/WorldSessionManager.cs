using System;
using System.Collections;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Environment;
using DarwinPark.Genetics;
using DarwinPark.Planet;
using UnityEngine;
namespace DarwinPark.UI
{
    // ★ 适配：世界生命周期归属玩法层；表现通过可选适配器接入，读档统一使用事件生成捕获，避免逐实体扫描旧列表。
    public sealed class WorldSessionManager : MonoBehaviour
    {
        public float autoSaveInterval=120;
        public float defaultLand=.5f,defaultTemperature=20,defaultHumidity=44;
        // ★ 新增：创建选项范围由 Inspector 配置，菜单不另设一套内容阈值。
        public Vector2 landRange=new Vector2(.2f,.8f),temperatureRange=new Vector2(-30,50),humidityRange=new Vector2(0,100);
        public WorldSaveData Current {get;private set;}
        public float Progress {get;private set;}
        public string Status {get;private set;}="";
        public bool Busy {get;private set;}
        public string SaveStatus {get;private set;}="";
        public event Action Loaded;
        public event Action<string> Failed;
        private PlanetTerrainMeshBuilder _builder;
        private string _initialTerrain,_initialEnvironment;
        private float _autoSave;
        private Task _automaticWrite;
        private string _automaticSaveDetails;
        private readonly HashSet<string> _favoriteIds=new HashSet<string>();
        private void Start()=>EnsureInitialized();
        private void EnsureInitialized()
        {
            if(_builder!=null)return;
            _builder=FindFirstObjectByType<PlanetTerrainMeshBuilder>();
            if(_builder==null)throw new InvalidOperationException("缺少星球地形组件");
            _initialTerrain=JsonUtility.ToJson(_builder);
            _initialEnvironment=JsonUtility.ToJson(ServiceLocator.Get<EnvironmentSystem>());
            defaultLand=_builder.continentRatio;var environment=ServiceLocator.Get<EnvironmentSystem>();defaultTemperature=environment.BaseTemperature;defaultHumidity=environment.BaseHumidity;
        }
        public void Create(string name,int seed,float land,float temperature,float humidity,string atmosphere=null,WorldGameMode gameMode=WorldGameMode.Free)
        {
            if(Busy)return;
            if(!string.IsNullOrWhiteSpace(atmosphere))AtmospherePalette.Parse(atmosphere);
            EnsureInitialized();
            var definitions=GeneTreeStorage.ReadCatalog();var tree=GeneTreeStorage.Load();
            GeneTreeStorage.Validate(tree,definitions);
            var material=_builder.TerrainMaterial;JsonUtility.FromJsonOverwrite(_initialTerrain,_builder);_builder.TerrainMaterial=material;
            _builder.seed=seed;_builder.continentRatio=land;
            _builder.landforms??=new LandformSettings();
            _builder.landforms.enabled=true;_builder.landforms.version=LandformSettings.CurrentVersion;
            var environment=ServiceLocator.Get<EnvironmentSystem>();JsonUtility.FromJsonOverwrite(_initialEnvironment,environment);environment.BaseTemperature=temperature;environment.BaseHumidity=humidity;
            var data=new WorldSaveData{contentEpoch=LanRelease.Current.contentEpoch,morphology=MorphologyRegistry.CaptureDefaults(),id=Guid.NewGuid().ToString("N"),name=string.IsNullOrWhiteSpace(name)?WorldSaveStore.DefaultName(seed):name.Trim(),seed=seed,createdUtc=DateTime.UtcNow.ToString("O"),
                terrainParameters=JsonUtility.ToJson(_builder),environmentParameters=JsonUtility.ToJson(environment),planetRotation=Quaternion.identity,sunAngle=45,
                definitions=definitions.Select(d=>new SavedGeneDefinition{id=d.Key,json=d.Value}).ToList(),tree=tree,entityStateRegistry=EntityStateRegistry.ReadConfiguredJson(),ecologyBalanceSettings=DarwinPark.Entities.Ecology.EcologyBalanceSettings.ReadConfiguredJson()};
            // ★ 适配：新世界保存自己使用的蚁群参数，不受之后 mods 修改影响。
            data.colony=new DarwinPark.Entities.Ecology.ColonyWorldState{settings=DarwinPark.Entities.Ecology.AntColonySettings.ReadConfiguredJson(),ecologyDefaults=DarwinPark.Entities.Ecology.EcologyDefaults.ReadConfiguredJson()};
            // ★ 适配：只给新世界启用默认生态；生存模式强制启用默认生态维持比例规则。
            bool survival=gameMode==WorldGameMode.Survival;
            data.maintenance=DarwinPark.Entities.Ecology.EcologyDefaults.CreateRules(data.colony.ecologyDefaults,force:survival);
            if(survival)
            {
                data.maintenance.ecology=EcologyRatioProfile.Default();
                data.maintenance.ecology.enabled=true;
            }
            data.gameSettings=WorldGameSettings.Normalize(null);
            data.gameSettings.gameMode=gameMode;
            data.atmospherePalette=atmosphere;
            Begin(data,true);
        }
        public void Open(WorldSaveData data)
        {
            if(Busy)return;
            EnsureInitialized();WorldSaveStore.Validate(data);
            // ★ 适配：旧地貌只允许从详情页离线迁移，开世界前完成版本检查；游戏模式严格沿用存档绑定值。
            if(LandformSaveCompatibility.ReadVersion(data.terrainParameters)<LandformSettings.CurrentVersion)
                throw new InvalidOperationException("请先在存档详情页升级地貌");
            Begin(data,false);
        }
        private void Begin(WorldSaveData data,bool isNew)
        {
            FinishAutomaticWrite(true);
            WorldSaveStore.Validate(data);
            Busy=true;WorldRuntimeGate.Ready=false;WorldRuntimeGate.Loading=true;Progress=0;Status="准备世界";ServiceLocator.Get<SimulationClock>().Pause();
            WeatherDisasters.Restore(null,0);
            CatastrophicDisasters.Clear();
            DarwinPark.Entities.Ecology.DisasterEventSystem.Clear();
            WorldAuthority.SetSurvivalCheat(false);
            DarwinPark.Entities.Ecology.PlayerLineageTracker.Clear();
            // ★ 新增：只记录世界边界与保存结果，不逐帧打印地形进度或实体数值。
            Debug.Log("[世界] 开始加载 id="+data.id+"，seed="+data.seed+"，新建="+isNew+"，联机副本="+WorldAuthority.IsReplica+"，实体="+data.entities.Count);
            StartCoroutine(SafeLoad(Load(data,isNew)));
        }
        private IEnumerator SafeLoad(IEnumerator operation)
        {
            while(true)
            {
                bool next;object current=null;
                try{next=operation.MoveNext();if(next)current=operation.Current;}
                catch(Exception ex){Busy=false;Current=null;WorldRuntimeGate.Loading=false;WorldRuntimeGate.Ready=false;Status="加载失败："+ex.Message;Debug.LogException(ex);Failed?.Invoke(Status);yield break;}
                if(!next)yield break;yield return current;
            }
        }
        private IEnumerator Load(WorldSaveData data,bool isNew)
        {
            yield return null;yield return null;
            GameplayPresentation.BeforeWorldChange?.Invoke();
            // ★ 适配：先释放旧运输关系，再按新世界配置装载独立资源。
            _favoriteIds.Clear();DarwinPark.Entities.Ecology.ColonyWorldState.Prepare(data.colony);
            foreach(var entity in EntityRegistry.All.ToArray()){entity.gameObject.SetActive(false);Destroy(entity.gameObject);}yield return null;
            // ★ 适配：注册表先于基因标签加载，存档中自定义状态无需依赖当前 mods。
            MorphologyRegistry.UseSnapshot(data.morphology);
            EntityStateRegistry.UseSnapshot(data.entityStateRegistry);
            AtmospherePalette.UseWorld(data.atmospherePalette);
            DarwinPark.Entities.Ecology.EcologyBalanceSettings.UseSnapshot(data.ecologyBalanceSettings);
            GeneRuntimeProfile.Catalog=data.definitions.ToDictionary(d=>d.id,d=>d.json);GeneRuntimeProfile.Tree=data.tree;
            // ★ 适配：兼容格式的存档只补游泳定义和分支。不会向旧实体自动添加游泳能力。
            GeneCatalogExpansion.Expand(GeneRuntimeProfile.Catalog,GeneRuntimeProfile.Tree,"gene_swimming");
            GeneCatalogExpansion.Expand(GeneRuntimeProfile.Catalog,GeneRuntimeProfile.Tree,SexTraits.GeneId);

            GeneDatabase.Reload();GeneDatabase.EnsureLoaded();
            // ★ 适配：新旧世界的维持来源与任务分开恢复，不能把上一个世界的自动生成带到当前存档。
            PopulationMaintenance.Restore(data.maintenance);PopulationMaintenance.UseEcologyModel();RandomPlanetSpawner.Ensure(ServiceLocator.Get<SimulationClock>().gameObject).ResetWorld();
            var material=_builder.TerrainMaterial;JsonUtility.FromJsonOverwrite(data.terrainParameters,_builder);LandformSaveCompatibility.Restore(_builder,data.terrainParameters);_builder.TerrainMaterial=material;
            var environment=ServiceLocator.Get<EnvironmentSystem>();JsonUtility.FromJsonOverwrite(data.environmentParameters,environment);
            ClimateDataHub.BaseTemperature=environment.BaseTemperature;ClimateDataHub.BaseHumidity=environment.BaseHumidity;
            var config=_builder.CaptureConfiguration();float sea=_builder.seaLevelRatio,land=_builder.continentRatio;
            var climate=PlanetClimateMap.Instance;var climateConfig=JsonUtility.FromJson<PlanetClimateConfig>(JsonUtility.ToJson(PlanetClimateSystem.Instance.config));
            float temp=environment.BaseTemperature-climateConfig.baseTemperatureReference,hum=environment.BaseHumidity-climateConfig.baseHumidityReference;
            Progress=.12f;Status="生成山脉、月降水与全球水系";var terrainTask=Task.Run(()=>PlanetTerrainGenerator.Generate(config,sea,land,climateConfig,temp,hum));
            while(!terrainTask.IsCompleted)yield return null;if(terrainTask.IsFaulted)throw terrainTask.Exception;
            Progress=.52f;Status="装配地表、碰撞与天气";yield return null;
            _builder.ApplyGeneratedData(terrainTask.Result);_builder.transform.rotation=data.planetRotation;yield return null;
            var terrain=_builder.Data;int resolution=climate.mapResolution;int seed=_builder.seed;
            Progress=.66f;Status="计算温度、湿度与全球气候";var climateTask=Task.Run(()=>new PlanetClimateModel(terrain,climateConfig,seed).Generate(resolution,temp,hum));
            while(!climateTask.IsCompleted)yield return null;if(climateTask.IsFaulted)throw climateTask.Exception;
            Progress=.85f;Status="上传气候与恢复资源";yield return null;climate.ApplyGeneratedClimate(climateTask.Result);
            var ore=PlanetOreSystem.Instance;if(data.ore!=null){ore.RestoreAmounts(data.ore,data.oreResolution);ore.RegenTimer=data.oreTimer;}else ore.ResetWorld();
            FindFirstObjectByType<SunSystem>().OrbitAngle=data.sunAngle;
            Progress=.9f;Status="恢复实体、基因与生命周期";yield return null;
            // ★ 适配：先恢复上限与游戏模式，但已有实体恢复不受上限裁剪；生存模式自动启用比例维持。
            EntityPopulationLimit.UseSnapshot(data.gameSettings);
            if(WorldAuthority.IsSurvival)PopulationMaintenance.EnsureSurvivalEcologyEnabled();
            // ★ 新增：大种群读档生成实体前并发预热分片基因表达缓存，消除主线程集中冷求值卡顿。
            var opt=SimulationOptimization.Current;
            if(opt.multicoreGeneEvaluation&&opt.expressionCache&&data.entities.Count>=opt.geneParallelBatchThreshold)
            {
                GeneDatabase.EnsureLoaded();
                SexTraits.Warmup();
                var savedEntities=data.entities;
                Parallel.For(0,savedEntities.Count,i=>
                {
                    var s=savedEntities[i];
                    if(s?.genome!=null&&s.genome.Genes.Count>0)
                        GeneValueResolver.Resolve(s.genome,s.gestating,0f);
                });
            }
            var restored=new Dictionary<string,DarwinEntity>();
            for(int i=0;i<data.entities.Count;i++)
            {
                var saved=data.entities[i];
                if(DarwinEntity.Spawner==null)throw new InvalidOperationException("实体生成器尚未就绪");
                DarwinEntity spawned;using(EntityPopulationLimit.RestoreScope()){spawned=EntitySpawnCapture.Create(saved.genome,saved.position,saved.name);if(spawned==null)throw new InvalidOperationException("实体生成失败");saved.Restore(spawned);GameplayPresentation.RestoreBody?.Invoke(spawned,saved.BodyComposition);}
                if(saved.ecology!=null)restored[saved.ecology.id]=spawned;
                if(saved.favorite){_favoriteIds.Add(EcologyIdentity.Of(spawned));GameplayPresentation.RestoreFavorite?.Invoke(spawned);}
                if(i%16==0){Progress=.9f+.06f*(i+1)/Mathf.Max(1,data.entities.Count);yield return null;}
            }
            // ★ 适配：宿主可能排在寄生体之后，必须全体建立后进行第二遍引用恢复。
            foreach(var saved in data.entities)if(saved.ecology!=null&&restored.TryGetValue(saved.ecology.id,out var entity))saved.ecology.Resolve(entity,restored);
            DarwinPark.Entities.Ecology.ColonyWorldState.Restore(data.colony);
            // ★ 适配：实体身份恢复后再恢复待变异名单，不能读档时重新抽样。
            DarwinPark.Entities.Simulation.MutationRoundController.Ensure(ServiceLocator.Get<SimulationClock>().gameObject);
            DarwinPark.Entities.Simulation.MutationRoundController.Restore(data.mutationRounds);
            // ★ 适配：恢复资源后再恢复清理名单，不重抽或丢失计时。
            DarwinPark.Entities.Simulation.CorpseCleanupController.Ensure(ServiceLocator.Get<SimulationClock>().gameObject);
            DarwinPark.Entities.Simulation.CorpseCleanupController.Restore(data.corpseCleanup);
            DarwinPark.Entities.Ecology.GlobalGeneOriginArchive.Restore(data.geneOriginArchive);
            DarwinPark.Entities.Ecology.GlobalGeneTrendHistory.Clear();
            WeatherDisasters.Restore(data.weatherDisasters,data.gameTime);
            CatastrophicDisasters.Restore(data.catastrophicDisasters,data.gameTime);
            // ★ 适配：新建世界载入默认灾害规则预设，同时切档重置生存作弊状态；生存模式确保 6 条默认灾害与世界规则生效。
            WorldAuthority.SetSurvivalCheat(false);
            DarwinPark.Entities.Ecology.DisasterEventSystem.Restore(data.disasterEvents, isNew);
            if(WorldAuthority.IsSurvival)DarwinPark.Entities.Ecology.DisasterEventSystem.EnsureSurvivalDefaults();
            DarwinPark.Entities.Ecology.PlayerLineageTracker.Restore(data.playerLineage);
            // ★ 适配：旧长孕育必须与新的生长表达同时迁移，否则读档后可能在生产前衰老死亡。

            GameplayPresentation.RestoreCamera?.Invoke(data,isNew,_builder);
            ServiceLocator.Get<SimulationClock>().RestoreState(data.gameTime,data.timeScale);
            // ★ 修复（防Bug回归）：基因快照就绪后绑定当前世界模板，再重建 HUD，避免跨档列表与旧定义混用。
            EntityTemplateManager.UseWorld(data.id);
            // ★ 适配：旧控件可见不代表回调仍有效，加载结束前重新建立本世界交互。
            GameplayPresentation.PrepareControls?.Invoke();
            Current=data;Progress=.98f;Status="完成画面与界面准备";yield return null;yield return null;
            // ★ 修复（防Bug回归）：首次落盘仍处于加载暂停期，不能把这个临时暂停覆盖新世界的运行意图，导致专服开服后永远停在时间零。
            if(isNew)SaveNow(data.running);Progress=1;Status="加载完成";yield return null;
            Busy=false;WorldRuntimeGate.Loading=false;WorldRuntimeGate.Ready=true;
            // ★ 适配：读档实体全部就绪后建立检测基线，先于首轮模拟和自然投放。
            PopulationMaintenance.PollDetection(data.gameTime);
            _autoSave=0;Debug.Log("[世界] 加载完成 id="+data.id+"，模式="+WorldAuthority.GameMode+"，实体="+EntityRegistry.All.Count);Loaded?.Invoke();
            if(isNew||(WorldAuthority.IsSurvival&&EntityRegistry.All.Count==0))NaturalWorldSeeder.Begin(this);
            else if(WorldAuthority.IsSurvival)NaturalWorldSeeder.NotifySurvivalReady();
        }
        // ★ 新增：返回主界面先完成保存；失败直接抛回菜单，禁止先清场再丢失玩家进度。
        public void ReturnToMenu(bool running)
        {
            // ★ 修复（防Bug回归）：连接中断时连正在加载的副本也必须取消，不能在断线后继续加载成一个可自动保存的本地世界。
            if(WorldAuthority.IsReplica){StopAllCoroutines();Busy=false;}
            if(Busy||Current==null&&!WorldAuthority.IsReplica)throw new InvalidOperationException("当前世界尚未就绪");
            SaveNow(running);
            ServiceLocator.Get<SimulationClock>().Pause();
            WorldRuntimeGate.Ready=false;WorldRuntimeGate.Loading=false;GameInputGate.Blocked=true;
            GameplayPresentation.ClearWorld?.Invoke();_favoriteIds.Clear();
            WeatherDisasters.Restore(null,0);
            CatastrophicDisasters.Clear();
            DarwinPark.Entities.Ecology.DisasterEventSystem.Clear();
            WorldAuthority.SetSurvivalCheat(false);
            DarwinPark.Entities.Ecology.PlayerLineageTracker.Clear();
            foreach(var entity in EntityRegistry.All.ToArray()){entity.gameObject.SetActive(false);Destroy(entity.gameObject);}
            GeneRuntimeProfile.Clear();GeneDatabase.Reload();
            // ★ 适配：返回菜单清理资源和范围线，下一世界不能继承旧种群的物件。
            DarwinPark.Entities.Ecology.ColonyWorldState.Clear();
            DarwinPark.Entities.Ecology.EcologyBalanceSettings.Clear();
            AtmospherePalette.UseWorld(null);
            Debug.Log("[世界] 返回主界面 id="+Current?.id+"，联机副本="+WorldAuthority.IsReplica);
            EntityPopulationLimit.Clear();
            DarwinPark.Entities.Simulation.MutationRoundController.Restore(null);
            DarwinPark.Entities.Simulation.CorpseCleanupController.Restore(null);
            DarwinPark.Entities.Ecology.GlobalGeneOriginArchive.Clear();
            DarwinPark.Entities.Ecology.GlobalGeneTrendHistory.Clear();
            PopulationMaintenance.Restore(null);FindFirstObjectByType<RandomPlanetSpawner>()?.ResetWorld();
            Current=null;_autoSave=0;Progress=0;Status="";SaveStatus="";
            EntityTemplateManager.UseWorld(null);
        }
        public void SaveNow(bool? running=null)
        {
            // ★ 新增：自动存档峰值可定位到保存链路，内部档案子范围扣除后归属自身。
            using var measured=PerformanceTimings.Measure(PerformanceTimings.Area.WorldSave);
            // ★ 适配：成员副本不写世界文件，防止自动保存/退出将远端世界误写成本地权威存档。
            if(WorldAuthority.IsReplica){SaveStatus="联机世界由管理员保存";return;}
            if(Current==null)throw new InvalidOperationException("没有可保存的世界");
            // ★ 修复（防Bug回归）：显式保存必须实际落盘；先收尾较旧的后台快照，避免它覆盖更新的存档。
            FinishAutomaticWrite(true);
            CaptureSave(running);
            WorldSaveStore.Write(Current);
            ReportSaved(SaveDetails());
        }

        private void CaptureSave(bool? running)
        {
            var clock=ServiceLocator.Get<SimulationClock>();var environment=ServiceLocator.Get<EnvironmentSystem>();
            Current.seed=_builder.seed;Current.terrainParameters=JsonUtility.ToJson(_builder);Current.environmentParameters=JsonUtility.ToJson(environment);
            Current.gameTime=clock.GameTime;Current.timeScale=clock.ConfiguredTimeScale;
            if(running.HasValue)Current.running=running.Value;else if(!GameInputGate.Blocked)Current.running=clock.IsRunning;
            GameplayPresentation.CaptureCamera?.Invoke(Current);
            Current.planetRotation=_builder.transform.rotation;Current.sunAngle=FindFirstObjectByType<SunSystem>().OrbitAngle;
            Current.entities=EntityRegistry.All.Where(e=>e!=null&&e.isActiveAndEnabled).Select(e=>{var state=EntitySaveState.Capture(e);state.BodyComposition=GameplayPresentation.CaptureBody?.Invoke(e)??CaptureBody(e);state.favorite=GameplayPresentation.IsFavorite?.Invoke(e)??_favoriteIds.Contains(EcologyIdentity.Of(e));return state;}).ToList();
            Current.ore=PlanetOreSystem.Instance.CaptureAmounts();Current.oreResolution=PlanetOreSystem.Instance.mapResolution;Current.oreTimer=PlanetOreSystem.Instance.RegenTimer;
            // 使用当前表达配置快照，保证工具应用到世界后也能持久化。
            var catalog=GeneRuntimeProfile.Catalog??GeneTreeStorage.ReadCatalog();Current.definitions=catalog.Select(d=>new SavedGeneDefinition{id=d.Key,json=d.Value}).ToList();Current.tree=GeneTreeStorage.Active;Current.morphology=MorphologyRegistry.Capture();
            // ★ 适配：规则与基因快照同次写盘，旧世界不会被后续工具阈值修改静默改变。
            Current.entityStateRegistry=EntityStateRegistry.CurrentJson;
            Current.ecologyBalanceSettings=DarwinPark.Entities.Ecology.EcologyBalanceSettings.CurrentJson;
            Current.colony=DarwinPark.Entities.Ecology.ColonyWorldState.Capture();
            Current.gameSettings=EntityPopulationLimit.Capture();
            // ★ 适配：显式操作与存档可能在同一帧，检测数据与实体快照对齐。
            PopulationMaintenance.PollDetection(clock.GameTime);
            Current.maintenance=PopulationMaintenance.Capture();
            Current.mutationRounds=DarwinPark.Entities.Simulation.MutationRoundController.Capture();
            Current.corpseCleanup=DarwinPark.Entities.Simulation.CorpseCleanupController.Capture();
            Current.geneOriginArchive=DarwinPark.Entities.Ecology.GlobalGeneOriginArchive.Capture();
            Current.weatherDisasters=WeatherDisasters.Capture();
            Current.catastrophicDisasters=CatastrophicDisasters.Capture();
            Current.disasterEvents=DarwinPark.Entities.Ecology.DisasterEventSystem.Capture();
            Current.playerLineage=DarwinPark.Entities.Ecology.PlayerLineageTracker.Capture();
        }

        private string SaveDetails()
            => " id="+Current.id+"，实体="+Current.entities.Count+"，模拟时间="+Current.gameTime+"，文件="+WorldSaveStore.FileFor(Current.id);

        private void ReportSaved(string details)
        {
            SaveStatus="已保存 "+DateTime.Now.ToString("HH:mm:ss");
            Debug.Log("[存档] 保存成功"+details);
        }

        private bool FinishAutomaticWrite(bool wait)
        {
            var write=_automaticWrite;
            if(write==null)return true;
            if(!wait&&!write.IsCompleted)return false;
            _automaticWrite=null;
            try{write.GetAwaiter().GetResult();ReportSaved(_automaticSaveDetails);}
            catch(Exception ex){ReportAutomaticFailure(ex);}
            return true;
        }

        private void ReportAutomaticFailure(Exception error)
        {
            SaveStatus="自动保存失败："+error.Message;
            Debug.LogException(error);
        }
        private static readonly MorphologyExpression.Resolver SaveBodyResolver=new();
        private static SavedBodyComposition CaptureBody(DarwinEntity entity)=>entity.Genes.Evaluation==null?null:SaveBodyResolver.Capture(entity.Genes.Genome,entity.Genes.Evaluation);

        // ★ 修复（防Bug回归）：离线录制的临时相机/星球相位不能被自动存档写入世界。
        private void Update()
        {
            bool idle=FinishAutomaticWrite(false);
            if(Busy||WorldRuntimeGate.Loading||WorldRuntimeGate.Recording||!WorldRuntimeGate.Ready||
                Current==null||WorldAuthority.IsReplica)return;
            DarwinPark.Entities.Ecology.DisasterEventSystem.Tick();
            _autoSave+=Time.unscaledDeltaTime;
            if(!idle||_autoSave<autoSaveInterval)return;
            _autoSave=0;
            using var measured=PerformanceTimings.Measure(PerformanceTimings.Area.WorldSave);
            try
            {
                CaptureSave(null);
                var write=WorldSaveStore.PrepareAutomaticWrite(Current);
                _automaticSaveDetails=SaveDetails();
                _automaticWrite=Task.Run(write);
            }
            catch(Exception ex){ReportAutomaticFailure(ex);}
        }
        private void OnApplicationQuit()
        {
            FinishAutomaticWrite(true);
            if(Current!=null&&!Busy)try{SaveNow();}catch(Exception ex){Debug.LogException(ex);}
        }
    }
}
