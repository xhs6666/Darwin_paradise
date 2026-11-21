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
using UnityEngine.UI;
using Object=UnityEngine.Object;

namespace DarwinPark.EditorTools
{
    // ★ 新增：真实场景验证两列来源、自动补充/繁殖调节、磁盘/联机以及同群身体从王后上方向侧面疏散。
    [InitializeOnLoad] public static class PopulationMaintenanceRegression
    {
        private const string Key="DarwinPark.PopulationMaintenanceReview";private static bool _started;
        private static readonly List<string> Passed=new();private static readonly BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        private static string Folder=>Path.GetFullPath("Artifacts/PopulationMaintenanceReview");
        static PopulationMaintenanceRegression(){EditorApplication.update+=()=>{if(!_started&&Application.isPlaying&&SessionState.GetBool(Key,false)&&LanSession.Instance!=null){_started=true;LanSession.Instance.StartCoroutine(Guard());}};}
        public static void RunBatch(){Application.runInBackground=true;SessionState.SetBool(Key,true);EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");EditorApplication.EnterPlaymode();}
        public static void RunEcologyBatch(){SessionState.SetBool(Key+".Ecology",true);RunBatch();}
        public static void RunCombinationBatch(){SessionState.SetBool(Key+".Combination",true);RunBatch();}
        public static void RunRandomSurvivalBatch(){SessionState.SetBool(Key+".RandomSurvival",true);RunBatch();}
        public static void RunGestationTimingBatch(){SessionState.SetBool(Key+".GestationTiming",true);RunBatch();}
        public static void RunPopulationOverlayContrastBatch()
        {
            string result;
            int exit=0;
            try{result=VerifyPopulationOverlayContrast();}
            catch(Exception exception){result=exception.ToString();Debug.LogException(exception);exit=1;}
            Directory.CreateDirectory(Folder);File.WriteAllText(Path.Combine(Folder,"overlay-contrast.txt"),result);
            Debug.Log(result);EditorApplication.Exit(exit);
        }

        // ★ 新增：用真实 GPU 编译并执行生产叠加函数，验证亮底、暗底和零透明度的边缘像素。
        private static string VerifyPopulationOverlayContrast()
        {
            if(SystemInfo.graphicsDeviceType==UnityEngine.Rendering.GraphicsDeviceType.Null)
                throw new InvalidOperationException("轮廓对比验证需要图形设备");
            const string template=@"Shader ""Hidden/DarwinPark/PopulationOverlayContrastCheck"" {
                Properties {
                    _PopulationData (""Data"", 2D) = ""black"" {}
                    _PopulationCount (""Count"", Float) = 1
                    _PopulationStyle (""Style"", Vector) = (1,.22,.008,0)
                    _Background (""Background"", Vector) = (.8,.8,.8,1)
                }
                SubShader { Pass { ZTest Always Cull Off ZWrite Off
                CGPROGRAM
                #pragma target 4.5
                #pragma vertex vert_img
                #pragma fragment frag
                #include ""UnityCG.cginc""
                #define TEXTURE2D(name) Texture2D<float4> name
                #define LOAD_TEXTURE2D(name,p) name.Load(int3(p,0))
                /* OVERLAY */
                float4 _Background;
                float4 frag(v2f_img i) : SV_Target {
                    return float4(ApplyPopulationRange(_Background.rgb,float3(i.uv.x-.5,0,1)),1);
                }
                ENDCG
                } } }";
            string source=File.ReadAllText("Assets/DarwinPark/Planet/Terrain/PopulationRangeOverlay.hlsl");
            var shader=ShaderUtil.CreateShaderAsset(template.Replace("/* OVERLAY */",source));
            var material=new Material(shader);
            var data=new Texture2D(3,1,TextureFormat.RGBAFloat,false,true);
            var output=new Texture2D(512,4,TextureFormat.RGBA32,false,true);
            var frame=RenderTexture.GetTemporary(512,4,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
            var previous=RenderTexture.active;
            try
            {
                material.SetTexture("_PopulationData",data);
                float[] Read(float background,float opacity)
                {
                    data.SetPixels(new[]{new Color(0,0,1,Mathf.Cos(.3f)),new Color(.15f,.69f,.57f,0),new Color(opacity,0,0,0)});
                    data.Apply();
                    material.SetVector("_Background",new Vector4(background,background,background,1));
                    Graphics.Blit(Texture2D.whiteTexture,frame,material);RenderTexture.active=frame;
                    output.ReadPixels(new Rect(0,0,512,4),0,0);output.Apply();
                    return Enumerable.Range(0,512).Select(index=>output.GetPixel(index,2).grayscale).ToArray();
                }
                var day=Read(.8f,.22f);var night=Read(.06f,.22f);var off=Read(.8f,0);
                float darkEdge=day.Skip(396).Take(42).Min(),lightEdge=night.Skip(396).Take(42).Max();
                if(ShaderUtil.ShaderHasError(shader)||Mathf.Abs(day[487]-.8f)>.02f||darkEdge>.65f||
                    Mathf.Abs(night[487]-.06f)>.02f||lightEdge<.22f||off.Any(value=>Mathf.Abs(value-.8f)>.02f))
                    throw new InvalidOperationException($"轮廓像素未通过：{day[487]:F3} → {darkEdge:F3}，{night[487]:F3} → {lightEdge:F3}");
                return $"PASS {SystemInfo.graphicsDeviceType}：亮底 {day[487]:F3} → 深轮廓 {darkEdge:F3}，暗底 {night[487]:F3} → 浅轮廓 {lightEdge:F3}，0% 不透明度保持底色。";
            }
            finally
            {
                RenderTexture.active=previous;RenderTexture.ReleaseTemporary(frame);
                Object.DestroyImmediate(output);Object.DestroyImmediate(data);Object.DestroyImmediate(material);Object.DestroyImmediate(shader);
            }
        }
        private static void Check(bool value,string text){if(!value)throw new InvalidOperationException(text);Passed.Add(text);File.WriteAllText(Path.Combine(Folder,"progress.txt"),string.Join("\n",Passed));}
        private static IEnumerator Guard()
        {
            Directory.CreateDirectory(Folder);string error=null;var stack=new Stack<IEnumerator>();stack.Push(Run());
            while(stack.Count>0){bool more=false;object current=null;try{more=stack.Peek().MoveNext();if(more)current=stack.Peek().Current;}catch(Exception ex){error=ex.ToString();Debug.LogException(ex);break;}if(!more){stack.Pop();continue;}if(current is IEnumerator nested)stack.Push(nested);else yield return current;}
            File.WriteAllText(Path.Combine(Folder,"result.txt"),(error==null?"PASS":"FAIL")+"\n"+error+"\n"+string.Join("\n",Passed));SessionState.SetBool(Key,false);Debug.Log("[PopulationMaintenance] "+(error==null?"PASS":"FAIL")+" "+Passed.Count);EditorApplication.Exit(error==null?0:1);
        }
        private static void Clear(){foreach(var entity in EntityRegistry.All.ToArray())Object.DestroyImmediate(entity.gameObject);ColonyResource.ClearWorld();}
        private static DarwinEntity Spawn(Vector3 point,params (string id,float value)[] definitions)
        {
            var genome=new Genome();foreach(var d in definitions)genome.Add(GeneInstance.Create(d.id,d.value,GeneDatabase.Get(d.id).Tier));DarwinEntity result=null;void Added(DarwinEntity e)=>result=e;EntityRegistry.OnRegistered+=Added;try{DarwinEntity.Spawner(genome,point,"维持验证实体");}finally{EntityRegistry.OnRegistered-=Added;}
            result.Genes.mutationChance=0;result.Genes.RestoreStageState(AgeState.Adult,3,2);result.GetComponent<EntityLifeCycle>().RestoreProgress(LifeCycleSettings.Load().adultProgress);result.Genes.Recalculate();
            foreach(var component in result.GetComponents<MonoBehaviour>())if(component is EntityGeneController||component is DarwinPark.Entities.Vitals.EntityVitals||component is DarwinPark.Entities.Vitals.EntityEnvironmentHazard||component is PlanetGravity||component is EntitySurfaceAnchor||component is PopulationBehavior||component is TerritoryBehavior||component.GetType().Name=="EntityAIController")component.enabled=false;
            result.GetComponent<Rigidbody>().isKinematic=true;var stats=result.GetComponent<EntityStats>();stats.Modify("storedNutrient",100,false);return result;
        }
        private static ReproductionGeneLogic Logic(DarwinEntity e)=>e.Genes.Genome.Genes.Select(e.Genes.GetLogic).OfType<ReproductionGeneLogic>().First();
        // ★ 适配：切页后等待布局与动态字体字形准备完毕，再截取真实稳定画面。
        private static IEnumerator Capture(string name){yield return new WaitForSecondsRealtime(.5f);yield return null;yield return new WaitForEndOfFrame();ScreenCapture.CaptureScreenshot(Path.Combine(Folder,name+".png"));yield return null;}
        private static IEnumerator Wait(Func<bool> done,string reason){double start=EditorApplication.timeSinceStartup;while(!done()){if(EditorApplication.timeSinceStartup-start>20)throw new TimeoutException(reason);yield return null;}}
        private static IEnumerator Run()
        {
            yield return null;var session=Object.FindFirstObjectByType<WorldSessionManager>();var builder=Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();var clock=ServiceLocator.Get<SimulationClock>();builder.subdivisions=24;typeof(WorldSessionManager).GetField("_initialTerrain",Private).SetValue(session,JsonUtility.ToJson(builder));PlanetClimateMap.Instance.mapResolution=64;PlanetOreSystem.Instance.mapResolution=32;
            if(SessionState.GetBool(Key+".GestationTiming",false))
            {
                SessionState.SetBool(Key+".GestationTiming",false);
                yield return VerifyGestationTiming(session,builder,clock);yield break;
            }
            if(SessionState.GetBool(Key+".RandomSurvival",false))
            {
                SessionState.SetBool(Key+".RandomSurvival",false);
                yield return VerifyRandomSurvival(session,builder,clock);yield break;
            }
            if(SessionState.GetBool(Key+".Ecology",false))
            {
                SessionState.SetBool(Key+".Ecology",false);
                yield return VerifyEcology(session,clock);yield break;
            }
            if(SessionState.GetBool(Key+".Combination",false))
            {
                SessionState.SetBool(Key+".Combination",false);
                yield return VerifyCombinations(session,clock);yield break;
            }
            session.Create("队形与维持比例验证",20261105,.5f,20,44);yield return Wait(()=>!session.Busy,"生成世界");clock.Pause();Clear();PopulationMaintenance.Restore(null);EntityPopulationLimit.UseSnapshot(new WorldGameSettings{entityLimit=0});
            Vector3 home=EcologyQueries.Surface(builder.transform.position+Vector3.up*(builder.radius+builder.heightScale));for(int i=0;i<192;i++){float y=1-2*(i+.5f)/192,angle=i*2.399963f;var d=new Vector3(Mathf.Sqrt(1-y*y)*Mathf.Cos(angle),y,Mathf.Sqrt(1-y*y)*Mathf.Sin(angle));var p=EcologyQueries.Surface(builder.transform.position+d*(builder.radius+builder.heightScale));if((p-builder.transform.position).magnitude>builder.WaterRadius+3){home=p;break;}}
            var control=Object.FindFirstObjectByType<SimulationControlPanel>();typeof(SimulationControlPanel).GetMethod("SwitchPage",Private).Invoke(control,new object[]{1});yield return null;yield return null;var panel=Object.FindFirstObjectByType<RandomSpawnPanel>();panel.transform.Find("Source").GetComponent<Button>().onClick.Invoke();var work=RandomSpawnWorkbench.Instance;
            Check(work.Visible&&GameInputGate.Blocked&&!clock.IsRunning,"选择实体实际打开两列来源窗口并暂停单人模拟");yield return VerifySourceUI(work);work.SetGene("gene_growth",true,true);work.SetGene("gene_locomotion",false,true);Check(work.Draft.method==RandomSpawnMethod.Genes,"基因条件自动选择独立随机方式");yield return Capture("two-column-source");
            var source=work.Draft;var signatures=new HashSet<string>();for(int i=0;i<80;i++){var genome=source.CreateGenome();CheckSource(genome,source);signatures.Add(string.Join("|",genome.Genes.Select(g=>g.DefinitionId+g.Value)));}Check(signatures.Count>20,"必有必无以外的基因和数值逐个随机，而非整批复制");
            work.SelectTemplate(null);Check(work.Draft.method==RandomSpawnMethod.Template&&work.Draft.CreateGenome().Genes.Count==RandomSpawnRecipe.DefaultGenome().Genes.Count,"模板方式与基因随机方式互斥，不附加随机基因");work.ApplySelection();Check(!work.Visible&&!GameInputGate.Blocked,"应用来源后恢复输入");
            var spawner=RandomPlanetSpawner.Ensure(clock.gameObject);Check(spawner.StartRecipe(source,8,true),"实际启动条件随机生成");yield return Wait(()=>!spawner.IsBusy,"条件随机生成");Check(EntityRegistry.All.Count==8&&EntityRegistry.All.All(e=>source.Matches(e.Genes.Genome)),"真实批次满足必有必无条件");yield return null;Check(EntityRegistry.All.All(e=>source.Matches(e.Genes.Genome)),"出生初始化不破坏明确生成条件");
            Clear();
            var tuning=PopulationMaintenanceSettings.Current;int oldMin=tuning.minimumAdditionalGenes,oldMax=tuning.maximumAdditionalGenes;tuning.minimumAdditionalGenes=tuning.maximumAdditionalGenes=0;
            try
            {
                source=new RandomSpawnRecipe{method=RandomSpawnMethod.Genes,name="有生长无行动",included=new(){"gene_growth"},excluded=new(){"gene_locomotion"}};
                for(int i=0;i<10;i++)Spawn(home+Vector3.right*i*3,("gene_nutrition",20));var rule=new PopulationMaintenanceRule{id=Guid.NewGuid().ToString("N"),source=source,ratio=.3f};Check(PopulationMaintenance.Set(rule)&&PopulationMaintenance.Needed(rule)==5,"30%目标按新增后分母计算：10个不匹配实体应补5个");
                // ★ 适配：先验证关闭/开启都不补员，再显式手动投放测试来源和上限。
                yield return PopulationRatioRuleChecks.Verify(rule,spawner,clock,Check);
                int before=EntityRegistry.All.Count;yield return new WaitForSecondsRealtime(.2f);Check(EntityRegistry.All.Count==before,"暂停时不自动补充实体");Check(spawner.StartRecipe(source,5,true),"比例缺口可由显式手动生成填充");yield return Wait(()=>!spawner.IsBusy,"手动生成到目标比例");Check(EntityRegistry.All.Count==15&&PopulationMaintenance.Count(rule)==5,"手动请求生成指定数量，不恢复自动补员");
                Object.DestroyImmediate(EntityRegistry.All.First(e=>source.Matches(e.Genes.Genome)).gameObject);Check(spawner.StartRecipe(source,1,true),"死亡后可显式手动投放");yield return Wait(()=>!spawner.IsBusy,"手动补足");Check(EntityRegistry.All.Count==15,"手动补足后重新计算比例");
                Object.DestroyImmediate(EntityRegistry.All.First(e=>source.Matches(e.Genes.Genome)).gameObject);EntityPopulationLimit.UseSnapshot(new WorldGameSettings{entityLimit=14});float resume=clock.GameTime;clock.Play();yield return Wait(()=>clock.GameTime>resume+1.2f,"数量上限检查");clock.Pause();Check(EntityRegistry.All.Count==14&&PopulationMaintenance.Count(rule)==4,"比例不足不会绕过世界实体上限生成");EntityPopulationLimit.UseSnapshot(new WorldGameSettings{entityLimit=0});Check(spawner.StartRecipe(source,1,true),"释放上限后手动生成可用");yield return Wait(()=>!spawner.IsBusy,"释放数量上限后手动生成");Check(EntityRegistry.All.Count==15,"数量空位恢复后仅完成显式手动请求");
                WorldAuthority.IsReplica=true;Check(!PopulationMaintenance.Set(new PopulationMaintenanceRule{id=Guid.NewGuid().ToString("N"),source=source}),"联机副本不能本地修改维持规则");WorldAuthority.IsReplica=false;WorldAuthority.CanEdit=false;Check(!spawner.StartRecipe(source,2,true)&&!PopulationMaintenance.Remove(rule.id),"普通成员不能绕过生成或维持规则编辑权限");WorldAuthority.CanEdit=true;
                session.SaveNow(false);var disk=WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id));Check(disk.maintenance.rules.Single().ratio==.3f&&disk.maintenance.rules.Single().source.excluded.Contains("gene_locomotion"),"维持来源、条件和比例实际写盘读取");var frame=LanWorldSnapshot.Frame(1);Check(frame.maintenance.rules.Single().source.method==RandomSpawnMethod.Genes,"联机快照携带维持规则");
                var invalid=JsonUtility.FromJson<WorldSaveData>(JsonUtility.ToJson(disk));invalid.maintenance.rules[0].ratio=1.01f;bool rejected=false;try{WorldSaveStore.Validate(invalid);}catch(InvalidDataException){rejected=true;}Check(rejected,"超过100%的比例在清场前拒绝");invalid=JsonUtility.FromJson<WorldSaveData>(JsonUtility.ToJson(disk));invalid.maintenance.rules[0].source.included.Add("missing-gene");rejected=false;try{WorldSaveStore.Validate(invalid);}catch(InvalidDataException){rejected=true;}Check(rejected,"未知基因维持规则在清场前拒绝");
                session.Open(disk);yield return Wait(()=>!session.Busy,"维持规则重载");clock.Pause();Check(PopulationMaintenance.Rules.Count==1&&PopulationMaintenance.Count(PopulationMaintenance.Rules[0])==5,"真实重载恢复规则和目标计数");
                panel=Object.FindFirstObjectByType<RandomSpawnPanel>();panel.transform.parent.Find("EcologyMaintenance/Maintain").GetComponent<Button>().onClick.Invoke();yield return Capture("maintenance-rules");RandomSpawnWorkbench.Instance.Close();Clear();
                // 旧来源规则专项显式恢复旧模式，实际世界已由生态分区接管。
                PopulationMaintenance.Restore(new PopulationMaintenanceState{rules=disk.maintenance.rules});
                var parent=Spawn(home,("gene_growth",50),("gene_reproduction",20));var logic=Logic(parent);float reserve=parent.GetComponent<EntityStats>().CaptureValues().Single(v=>v.id=="storedNutrient").value;logic.OnUpdate(.1f);Check(!parent.Genes.IsGestating&&logic.CaptureState().maintenanceWait>0&&parent.GetComponent<EntityStats>().CaptureValues().Single(v=>v.id=="storedNutrient").value==reserve,"超量时延迟新孕育，不扣储粮或删除亲本");
                session.SaveNow(false);Check(WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id)).entities.Single().reproduction.Single().maintenanceWait>0,"降低繁殖的等待进度成对保存");logic.OnUpdate(tuning.extraBreedingDelaySeconds*4);Check(parent.Genes.IsGestating,"超量降低繁殖频率而非永久禁止繁殖");rule=PopulationMaintenance.Rules.Single();var zero=JsonUtility.FromJson<PopulationMaintenanceRule>(JsonUtility.ToJson(rule));zero.ratio=0;PopulationMaintenance.Set(zero);before=EntityRegistry.All.Count;logic.OnUpdate(logic.CaptureState().gestation+1);Check(EntityRegistry.All.Count==before+1,"维持比例不取消已经开始的孕育");Clear();
                // ★ 修复（防Bug回归）：此断言隔离创业缺工匠豁免，专门验证成熟王后的超量等待。
                bool support=EcologyDefaults.Current.enableFoundingSupport;EcologyDefaults.Current.enableFoundingSupport=false;try{
                zero.ratio=.3f;PopulationMaintenance.Set(zero);var royal=Spawn(home,("gene_growth",50),("gene_population",20),("gene_reproduction",20));var queen=AntColonyMember.Ensure(royal.GetComponent<PopulationBehavior>());queen.Assign(AntRole.Queen,Guid.NewGuid().ToString("N"));AntColonyReproduction.Advance(queen,.1f);Check(!royal.Genes.IsGestating&&queen.State.maintenanceWait>0,"王后同样应用维持比例的繁殖间隔");AntColonyReproduction.Advance(queen,tuning.extraBreedingDelaySeconds*4);Check(royal.Genes.IsGestating,"王后超量时降低频率但仍可正常开始孕育");
                }finally{EcologyDefaults.Current.enableFoundingSupport=support;}
                var legacy=JsonUtility.FromJson<WorldSaveData>(JsonUtility.ToJson(disk));legacy.maintenance=null;session.Open(legacy);yield return Wait(()=>!session.Busy,"旧档无维持字段重载");clock.Pause();Check(PopulationMaintenance.Rules.Count==0,"旧档缺维持字段不继承上个世界的自动生成规则");
                Clear();for(int i=0;i<10;i++)Spawn(home+Vector3.right*i*3,("gene_nutrition",20));var partitionA=new PopulationMaintenanceRule{id=Guid.NewGuid().ToString("N"),source=source,ratio=.333f};var partitionB=new PopulationMaintenanceRule{id=Guid.NewGuid().ToString("N"),source=new RandomSpawnRecipe{method=RandomSpawnMethod.Genes,name="无生长有营养",included=new(){"gene_nutrition"},excluded=new(){"gene_growth"}},ratio=.667f};Check(PopulationMaintenance.Set(partitionA)&&PopulationMaintenance.Set(partitionB),"可同时保存互斥的33.3%和66.7%维持规则");Check(spawner.StartRecipe(source,5,true),"手动创建分区样本");yield return Wait(()=>!spawner.IsBusy,"互斥比例分区样本");clock.Play();int stable=EntityRegistry.All.Count;float stableTime=clock.GameTime;yield return Wait(()=>clock.GameTime>stableTime+3,"分区稳定检查");clock.Pause();Check(EntityRegistry.All.Count==stable,"互斥完整比例按一个实体精度稳定，不因分母变化交替无限补充");var impossible=JsonUtility.FromJson<PopulationMaintenanceRule>(JsonUtility.ToJson(partitionB));impossible.ratio=.8f;Check(!PopulationMaintenance.Set(impossible)&&PopulationMaintenance.Rules.Single(r=>r.id==partitionB.id).ratio==.667f,"互斥比例总和超过100%被拒绝并保留原规则");PopulationMaintenance.Restore(null);
            }
            finally{tuning.minimumAdditionalGenes=oldMin;tuning.maximumAdditionalGenes=oldMax;WorldAuthority.CanEdit=true;WorldAuthority.IsReplica=false;}
            yield return VerifyFormation(home,clock);clock.Pause();PopulationMaintenance.Set(new PopulationMaintenanceRule{id=Guid.NewGuid().ToString("N"),source=new RandomSpawnRecipe{method=RandomSpawnMethod.Genes,name="清理验证",included=new(){"gene_growth"}}});Check(WorldEntityActions.ClearAll()&&PopulationMaintenance.Rules.Count==1&&PopulationMaintenance.Rules.All(r=>!r.enabled),"清除全部实体会停用维持规则，不会立即重新生成");
        }

        private static IEnumerator VerifyGestationTiming(WorldSessionManager session,PlanetTerrainMeshBuilder builder,SimulationClock clock)
        {
            session.Create("基因孕育时长验证",20261120,.5f,20,44);
            yield return Wait(()=>!session.Busy,"新建孕育测试世界");
            clock.Pause();session.GetComponent<NaturalWorldSeeder>()?.StopAllCoroutines();Clear();
            GameplayTuning.Current.populationRatioControlEnabled=false;
            var timing=GestationTimingSettings.Current;
            Check(timing.baseDays==50&&timing.groups.SelectMany(group=>group.genes).All(id=>GeneDatabase.Get(id)!=null),
                "默认基准为 50 游戏天，配置的基因 ID 全部已注册");
            var basic=new Genome();
            Add(basic,"gene_reproduction",20);
            var nourished=Genome.Copy(basic);Add(nourished,"gene_nutrition",80);
            var mobile=Genome.Copy(nourished);Add(mobile,"gene_locomotion",50);
            var complex=Genome.Copy(mobile);Add(complex,"gene_nervous_system",50);Add(complex,"gene_population",20);
            float Days(Genome genome)=>timing.DaysFor(GeneValueResolver.Resolve(genome));
            float neutralDays=Days(basic),nutritionDays=Days(nourished),movementDays=Days(mobile),complexDays=Days(complex);
            Check(neutralDays==50&&nutritionDays<neutralDays&&movementDays>neutralDays&&complexDays>movementDays,
                $"相同其余基因时，无修饰 {neutralDays:F1} 天，营养 {nutritionDays:F1} 天，行动 {movementDays:F1} 天，复杂 {complexDays:F1} 天");
            var photo=Genome.Copy(nourished);Add(photo,"gene_photosynthesis",50);
            var mineral=Genome.Copy(nourished);Add(mineral,"gene_mineral_autotrophy",50);
            var dual=Genome.Copy(photo);Add(dual,"gene_mineral_autotrophy",50);
            Check(Days(photo)<nutritionDays&&Days(mineral)<nutritionDays&&Mathf.Approximately(Days(dual),Mathf.Min(Days(photo),Days(mineral))),
                $"阳光自养 {Days(photo):F1} 天，矿石自养 {Days(mineral):F1} 天，同组自养只计算一次");
            var stateOnly=new GenomeEvaluation();
            stateOnly.Genes.Add(new GeneEvaluation{Definition=GeneDatabase.Get("gene_nutrition"),EffectiveStrength=80});
            float withoutState=timing.DaysFor(stateOnly);
            foreach(string state in new[]{"photo","chemo"})
            {
                stateOnly.Genes[0].State=new GeneStateDefinition{StateId=state};
                Check(timing.DaysFor(stateOnly)<withoutState,"仅启用旧自养状态也会缩短孕育 "+state);
            }
            var copy=Genome.Copy(mobile);Add(copy,"gene_locomotion",25);
            Check(Mathf.Approximately(Days(copy),movementDays),"同组复制只按最强有效表达结算");
            mobile.Genes.Single(gene=>gene.DefinitionId=="gene_locomotion").Enabled=false;
            Check(Mathf.Approximately(Days(mobile),nutritionDays),"失效的行动基因不延长孕育");
            var high=Genome.Copy(nourished);high.Genes.Single(gene=>gene.DefinitionId=="gene_nutrition").Value=100;
            Check(Days(high)<nutritionDays,"有效营养强度升高会继续缩短孕育");

            var overrideText=JsonUtility.ToJson(timing);
            var replacement=GestationTimingSettings.Parse(overrideText);
            replacement.baseDays=65;
            replacement.groups.Single(group=>group.id=="nutrition").daysAtHighStrength=-30;
            replacement=GestationTimingSettings.Parse(JsonUtility.ToJson(replacement));
            Check(replacement.DaysFor(GeneValueResolver.Resolve(basic))==65&&
                replacement.DaysFor(GeneValueResolver.Resolve(nourished))<65,"更改配置即可改写基准和基因曲线");
            replacement.groups[1].genes[0]=replacement.groups[0].genes[0];
            bool rejected=false;
            try{GestationTimingSettings.Parse(JsonUtility.ToJson(replacement));}catch(InvalidDataException){rejected=true;}
            Check(rejected,"重复基因归组拒绝加载");

            Vector3 home=EcologyQueries.Surface(builder.transform.position+Vector3.up*(builder.radius+builder.heightScale));
            var parent=Spawn(home,("gene_growth",50),("gene_reproduction",20),("gene_nutrition",50),("gene_storage",80));
            var parentLogic=Logic(parent);
            var balance=EcologyBalanceSettings.Current;
            parent.GetComponent<EntityStats>().TryGet(balance.sizeAttribute,out float size);
            float expected=EcologyReproductionTiming.GestationSeconds(parent.Genes,Mathf.Max(balance.minimumReproductionSize,size));
            parentLogic.OnUpdate(.1f);
            Check(parent.Genes.IsGestating&&Mathf.Approximately(parentLogic.CaptureState().gestation,expected),"普通实体开始新孕育时读取配置时长");
            float before=parentLogic.CaptureState().gestation;
            parentLogic.OnUpdate(1);
            Check(Mathf.Approximately(parentLogic.CaptureState().gestation,before-1),"已有孕育只扣除流逝时间");
            var queen=Spawn(home+Vector3.right*3,("gene_growth",50),("gene_reproduction",20),("gene_nutrition",50),
                ("gene_storage",80),("gene_nervous_system",50),("gene_locomotion",50),("gene_population",20));
            var member=AntColonyMember.Ensure(queen.GetComponent<PopulationBehavior>());
            member.Assign(AntRole.Queen,Guid.NewGuid().ToString("N"));
            queen.GetComponent<EntityStats>().TryGet(balance.sizeAttribute,out size);
            float queenExpected=EcologyReproductionTiming.GestationSeconds(queen.Genes,Mathf.Max(balance.minimumReproductionSize,size));
            AntColonyReproduction.Advance(member,.1f);
            Check(queen.Genes.IsGestating&&Mathf.Approximately(member.State.reproductionTimer,queenExpected)&&queenExpected>expected,
                $"王后走相同规则，样本普通 {expected/LifeCycleSettings.Load().secondsPerDay:F1} 天，王后 {queenExpected/LifeCycleSettings.Load().secondsPerDay:F1} 天");
            session.SaveNow(false);
            var disk=WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id));
            session.Open(disk);yield return Wait(()=>!session.Busy,"重载孕育中实体");clock.Pause();
            var restored=EntityRegistry.All.Single(entity=>entity.GetComponent<PopulationBehavior>()==null);
            Check(restored.Genes.IsGestating&&Mathf.Approximately(Logic(restored).CaptureState().gestation,before-1),
                "读档保留正在孕育的剩余时间");

            static void Add(Genome genome,string id,float value)=>genome.Add(GeneInstance.Create(id,value,GeneDatabase.Get(id).Tier));
        }

        private static IEnumerator VerifyRandomSurvival(WorldSessionManager session,PlanetTerrainMeshBuilder builder,SimulationClock clock)
        {
            session.Create("成年随机投放与减员验证",1830372420,.294f,20,44);
            yield return Wait(()=>!session.Busy,"地图初始化");clock.Pause();
            // ★ 适配：自动种源逐帧投放，先停止独立种源协程，避免混入手动投放统计。
            session.GetComponent<NaturalWorldSeeder>()?.StopAllCoroutines();
            Clear();
            UnityEngine.Random.InitState(1830372420);
            GameplayTuning.Current.mutationRoundsEnabled=false;
            var spawner=RandomPlanetSpawner.Ensure(clock.gameObject);
            Check(spawner.StartBatch(RandomSpawnRecipe.DefaultGenome(),48,false),"全地表默认模板批次开始");
            yield return Wait(()=>!spawner.IsBusy,"全地表模板投放");
            var reference=EntityRegistry.All.ToArray();
            int dryCount=reference.Count(entity=>!PlanetCoordinate.At(builder,entity.transform.position).IsWater);
            Check(reference.Length==48&&dryCount==48,$"全地表下的陆生默认模板全部落在真实干地（{dryCount}/{reference.Length}）");
            Check(reference.All(entity=>entity.Genes.CurrentAge==AgeState.Adult&&entity.Genes.StageMutationChecks==2&&
                Mathf.Approximately(entity.GetComponent<EntityLifeCycle>().Progress,LifeCycleSettings.Load().adultProgress)),
                "模板投放从成年阈值开始并跳过出生、成年变异抽取");
            Clear();

            var random=new RandomSpawnRecipe{method=RandomSpawnMethod.Genes,name="成年验证",included=new(){"gene_growth"}};
            Check(spawner.StartRecipe(random,8,true),"基因条件批次开始");
            yield return Wait(()=>!spawner.IsBusy,"条件生成");
            Check(EntityRegistry.All.Count==8&&EntityRegistry.All.All(entity=>entity.Genes.CurrentAge==AgeState.Adult&&random.Matches(entity.Genes.Genome)),
                "条件随机保留条件并从成年开始");
            Clear();

            var fish=EcologyDefaults.Current.templates.Single(item=>item.id=="aquatic_swimmer").Recipe();
            var card=new EcologyCombination{id=Guid.NewGuid().ToString("N"),name="水生验证",ratio=EcologyRatioProfile.Create(0,100,0)};
            card.sources.Add(new EcologyCombinationSource{id=Guid.NewGuid().ToString("N"),role=EcologyRole.Consumer,Recipe=fish});
            var aquatic=new RandomSpawnRecipe{method=RandomSpawnMethod.Ecology,name=card.name,ecology=card.ratio,combination=card};
            Check(spawner.StartRecipe(aquatic,6,false),"生态模式保留可呼吸的水下模板");
            yield return Wait(()=>!spawner.IsBusy,"水下投放");
            Check(EntityRegistry.All.Count==6&&EntityRegistry.All.All(entity=>entity.Genes.CurrentAge==AgeState.Adult&&
                entity.Genes.GetAttribute("waterBreathing")>0&&PlanetCoordinate.At(builder,entity.transform.position).Immersion>0),
                "水生生态来源在水下成年投放");
            Clear();

            var mixed=new RandomSpawnRecipe{method=RandomSpawnMethod.Ecology,name="混合陆地验证",ecology=EcologyRatioProfile.Default()};
            Check(spawner.StartRecipe(mixed,150,true),"陆地混合生态批次开始");
            yield return Wait(()=>!spawner.IsBusy,"混合投放完成");
            var cohort=EntityRegistry.All.ToHashSet();
            Check(cohort.Count==150&&cohort.All(entity=>entity.Genes.CurrentAge==AgeState.Adult&&
                !PlanetCoordinate.At(builder,entity.transform.position).IsWater),"150 个陆地生态投放均为成年且落点为干地");
            DarwinEntity underwater=null;
            for(int attempt=0;attempt<1024&&underwater==null;attempt++)
            {
                var coordinate=PlanetCoordinate.AtLocal(builder.Data,UnityEngine.Random.onUnitSphere*builder.radius);
                if(coordinate.WaterDepth<5)continue;
                underwater=EntitySpawnCapture.Create(RandomSpawnRecipe.DefaultGenome(),
                    builder.transform.TransformPoint(coordinate.Direction*(coordinate.GroundRadius+.7f)),"旧全地表水下对照");
            }
            Check(underwater!=null&&underwater.Genes.GetAttribute("waterBreathing")<=0,"旧无水下过滤路径的水下对照就绪");
            var losses=new Dictionary<EntityLossCause,int>();
            EntityLossCause? underwaterLoss=null;
            void Observe(DarwinEntity entity,EntityLossCause cause)
            {
                if(entity==underwater)underwaterLoss=cause;
                if(!cohort.Contains(entity))return;
                losses.TryGetValue(cause,out int count);losses[cause]=count+1;
            }
            EntityDeathSettlement.LossObserved+=Observe;
            float start=clock.GameTime;
            try
            {
                clock.SetTimeScale(8);clock.Play();
                double deadline=EditorApplication.timeSinceStartup+75;
                while(clock.GameTime-start<100&&EditorApplication.timeSinceStartup<deadline)yield return null;
            }
            finally{clock.Pause();EntityDeathSettlement.LossObserved-=Observe;}
            float elapsed=clock.GameTime-start;
            int survivors=EntityRegistry.All.Count(cohort.Contains);
            int otherLiving=EntityRegistry.All.Count-survivors;
            int starving=EntityRegistry.All.Count(entity=>cohort.Contains(entity)&&entity.GetComponent<EntityStats>().TryGet("nutrient",out var food)&&food<=0);
            string summary=$"混合陆地成年批次：{elapsed:F1} 模拟秒，150 → {survivors}；其他存活 {otherLiving}；饱食归零 {starving}；移除 "+string.Join("，",losses.OrderBy(item=>item.Key).Select(item=>$"{item.Key}={item.Value}"));
            File.WriteAllText(Path.Combine(Folder,"survival.txt"),summary+"\n水下对照："+underwaterLoss);
            Check(elapsed>=100&&150-survivors==losses.Values.Sum(),summary);
            Check(underwaterLoss is EntityLossCause.Drowning or EntityLossCause.DrowningAndTemperature,"旧路径的无水下呼吸模板在水下对照中溺亡");
            Check(Shader.Find("DarwinPark/URP_PlanetSurface") is Shader terrain&&!ShaderUtil.ShaderHasError(terrain)&&
                Shader.Find("DarwinPark/PlanetOcean") is Shader ocean&&!ShaderUtil.ShaderHasError(ocean),"地表与水面的种群图层 shader 无编译错误");

        }
        // ★ 新增：验证真实卡片、多来源和房主对整套及单来源的两种维持选择。
        private static IEnumerator VerifyCombinations(WorldSessionManager session,SimulationClock clock)
        {
            NaturalPopulationPace.Current.enabled=false;
            session.Create("生态组合卡片验证",20261105,.5f,20,44);
            yield return Wait(()=>!session.Busy,"建立生态卡片世界");clock.Pause();Clear();
            string presetName="生态卡片测试条件"+Guid.NewGuid().ToString("N").Substring(0,6);
            RandomSpawnPresetStore.Save(new RandomSpawnRecipe{method=RandomSpawnMethod.Genes,name=presetName,
                included=new(){"gene_growth"},excluded=new(){"gene_aquatic_respiration"}});
            var control=Object.FindFirstObjectByType<SimulationControlPanel>();
            typeof(SimulationControlPanel).GetMethod("SwitchPage",Private).Invoke(control,new object[]{1});yield return null;yield return null;
            var panel=Object.FindFirstObjectByType<RandomSpawnPanel>();var work=RandomSpawnWorkbench.Ensure();work.Open(panel);
            Transform Window()=>ServiceLocator.Get<UIRoot>().MainCanvas.GetComponentsInChildren<RectTransform>().Single(rect=>rect.name=="RandomSpawnWorkbench");
            Button ButtonNamed(string name)=>Window().GetComponentsInChildren<Button>().Single(b=>b.name==name);
            InputField FieldNamed(string name)=>Window().GetComponentsInChildren<InputField>().Single(f=>f.name==name);
            Dropdown ListNamed(string name)=>Window().GetComponentsInChildren<Dropdown>().Single(d=>d.name==name);
            void Select(string name,string prefix)
            {
                var list=ListNamed(name);int index=list.options.FindIndex(option=>option.text.StartsWith(prefix,StringComparison.Ordinal));
                if(index<0)throw new InvalidOperationException("找不到来源 "+prefix);
                list.value=index;
            }
            ButtonNamed("EcologyTab").onClick.Invoke();ButtonNamed("CreateCombination").onClick.Invoke();
            var arrow=ListNamed("AddSourceProducer").transform.Find("Arrow").GetComponent<Image>();
            Check(arrow.enabled&&arrow.sprite==UIIconRegistry.Get("ui_icon_next")&&arrow.sprite!=null,"生态来源下拉箭头使用主题图标");
            FieldNamed("CombinationName").text="混合生态投放";
            FieldNamed("EcologyRatioProducer").text="50";FieldNamed("EcologyRatioConsumer").text="30";FieldNamed("EcologyRatioDecomposer").text="20";
            Select("AddSourceProducer","默认生产者");Select("AddSourceProducer","初始移动先驱");
            Select("AddSourceConsumer","基因条件 · "+presetName);Select("AddSourceDecomposer","移动清道夫");
            ButtonNamed("SaveCombination").onClick.Invoke();
            var savedId=PopulationMaintenance.Combinations().cards.Single().id;
            Canvas.ForceUpdateCanvases();
            Vector2 CardSize()=>Window().GetComponentsInChildren<RectTransform>().Single(rect=>rect.name=="CombinationCard").rect.size;
            var generationCardSize=CardSize();
            var maintenanceCard=(RectTransform)panel.transform.parent.Find("EcologyMaintenance");
            var maintain=maintenanceCard.Find("Maintain").GetComponent<Button>();
            var generate=(RectTransform)panel.transform;
            var archive=Object.FindFirstObjectByType<MapPopulationListUI>().Card;
            Check(maintenanceCard.GetSiblingIndex()==generate.GetSiblingIndex()+1&&maintenanceCard.offsetMin.x>generate.offsetMax.x&&
                maintenanceCard.rect.size==generate.rect.size&&archive.anchoredPosition.x>=maintenanceCard.offsetMax.x&&
                !Window().GetComponentsInChildren<Button>().Any(button=>button.name=="RulesTab"),
                "生态维持为随机生成右侧的同级同尺寸卡片，排在种群档案前");
            work.Close();maintain.onClick.Invoke();
            Check(ButtonNamed("EditMaintenanceCombination"+savedId)!=null&&PopulationMaintenance.Combinations().targets.Count==0,
                "第二页保存的组合自动出现在第三页，维持勾选独立保存");
            ButtonNamed("EditMaintenanceCombination"+savedId).onClick.Invoke();
            Canvas.ForceUpdateCanvases();
            Check(generationCardSize==CardSize()&&FieldNamed("EcologyRatioProducer").text=="50"&&
                ListNamed("AddSourceConsumer").options.Any(option=>option.text.Contains(presetName)),
                "维持卡片与生成卡片尺寸一致，并复用比例、模板和基因条件编辑器");
            FieldNamed("CombinationName").text="共享生态投放";
            FieldNamed("EcologyRatioProducer").text="51";FieldNamed("EcologyRatioConsumer").text="29";
            var moving=PopulationMaintenance.SavedCombination(savedId).sources.First(source=>source.Recipe.name.StartsWith("初始移动先驱",StringComparison.Ordinal));
            ButtonNamed("RemoveSource"+moving.id).onClick.Invoke();
            Select("AddSourceProducer","初始移动先驱");
            var producerSource=PopulationMaintenance.SavedCombination(savedId).sources.First(source=>source.role==EcologyRole.Producer);
            FieldNamed("EcologyRatioProducer").text="30";FieldNamed("EcologyRatioConsumer").text="50";
            FieldNamed("SourcePercent"+producerSource.id).text="50";
            Check(Window().GetComponentsInChildren<Text>().Single(text=>text.name=="EffectiveSourcePercent"+producerSource.id).text=="组合 15%",
                "来源填 50% 且生态位为 30% 时，界面显示实际组合比例 15%");
            FieldNamed("EcologyRatioProducer").text="51";FieldNamed("EcologyRatioConsumer").text="29";
            FieldNamed("SourcePercent"+producerSource.id).text="40";
            ButtonNamed("SaveCombination").onClick.Invoke();
            work.Close();panel.transform.Find("Source").GetComponent<Button>().onClick.Invoke();
            ButtonNamed("EcologyTab").onClick.Invoke();Select("CombinationList","共享生态投放");
            Check(FieldNamed("CombinationName").text=="共享生态投放"&&FieldNamed("EcologyRatioProducer").text=="51"&&
                FieldNamed("SourcePercent"+producerSource.id).text=="40"&&
                PopulationMaintenance.SavedCombination(savedId).sources.All(source=>source.id!=moving.id),
                "第三页保存名称、比例和来源后第二页读取同一张卡片");
            ButtonNamed("UseCombination").onClick.Invoke();
            var card=PopulationMaintenance.Combinations().cards.Single();
            Check(!work.Visible&&card.sources.Count==4&&card.sources.Count(source=>source.role==EcologyRole.Producer)==2,"真实卡片保留同生态位多个模板和已存基因条件");
            panel.transform.Find("Quantity").GetComponent<InputField>().text="10";
            panel.Generate();var spawner=RandomPlanetSpawner.Ensure(clock.gameObject);
            yield return Wait(()=>!spawner.IsBusy,"组合生成完成");
            var sources=card.sources.ToDictionary(source=>source.id);
            Check(EntityRegistry.All.Count==10&&EntityRegistry.All.Count(e=>sources[e.Genes.EcologySourceId].role==EcologyRole.Producer)==5&&
                EntityRegistry.All.Count(e=>sources[e.Genes.EcologySourceId].role==EcologyRole.Consumer)==3,"按卡片分配生态位并记录真实生成来源");
            Check(EntityRegistry.All.Count(e=>e.Genes.EcologySourceId==producerSource.id)==2,"40% 的来源取得 5 个生产者名额中的 2 个");
            work.Open(panel,true);ButtonNamed("EnableCombination"+card.id).onClick.Invoke();ButtonNamed("SaveCombinationMaintenance").onClick.Invoke();
            Check(PopulationMaintenance.Combinations().targets.Single().combinationId==card.id&&PopulationMaintenance.CombinationCounts(card.id).total==10,"可选择整套组合并统一统计");
            GameplayTuning.Current.populationRatioControlEnabled=true;
            var weighted=PopulationMaintenance.Combinations();
            weighted.cards.Single().sources.First(source=>source.id==producerSource.id).percent=0;
            Check(PopulationMaintenance.SetCombinations(weighted)&&EntityRegistry.All.Where(e=>e.Genes.EcologySourceId==producerSource.id)
                .All(e=>PopulationMaintenance.BreedingScale(e.Genes)==0),"整组维持按来源实际目标抑制超额模板");
            weighted.cards.Single().sources.First(source=>source.id==producerSource.id).percent=40;
            Check(PopulationMaintenance.SetCombinations(weighted),"恢复来源比例");
            work.Open(panel,true);
            ButtonNamed("EditMaintenanceCombination"+card.id).onClick.Invoke();
            FieldNamed("CombinationName").text="已启用的共享生态";
            ButtonNamed("SaveCombination").onClick.Invoke();
            Check(panel.Recipe.name=="已启用的共享生态"&&PopulationMaintenance.Combinations().targets.Single().combinationId==card.id,
                "修改已启用卡片会更新当前生成来源并保留维持选择");
            var single=card.sources.Single(s=>s.Recipe.method==RandomSpawnMethod.Genes);
            Select("MaintainedSource"+card.id,"消费者 · "+presetName);FieldNamed("SourceTargetPercent"+card.id).text="10";
            ButtonNamed("SaveCombinationMaintenance").onClick.Invoke();work.Close();
            GameplayTuning.Current.populationRatioControlEnabled=true;
            Check(PopulationMaintenance.CombinationCounts(card.id).source==3&&EntityRegistry.All.Where(e=>e.Genes.EcologySourceId==single.id).All(e=>PopulationMaintenance.BreedingScale(e.Genes)<1)&&
                EntityRegistry.All.Where(e=>e.Genes.EcologySourceId!=single.id).All(e=>PopulationMaintenance.BreedingScale(e.Genes)==1),"单来源维持只降低目标来源的新孕育频率");
            var choices=maintenanceCard.Find("MaintenanceChoices").GetComponent<Dropdown>();
            yield return Wait(()=>choices.options.Count==2,"控制栏组合列表刷新");
            choices.value=1;
            var toggle=maintenanceCard.Find("ToggleMaintenanceCard").GetComponent<Button>();
            toggle.onClick.Invoke();
            Check(PopulationMaintenance.Combinations().targets.Single().disabled,"控制栏快捷停用所选组合");
            toggle.onClick.Invoke();
            Check(!PopulationMaintenance.Combinations().targets.Single().disabled&&PopulationMaintenance.Combinations().targets.Single().sourceId==single.id,
                "控制栏再次启用时保留已有的单来源设置");
            var legacy=PopulationMaintenance.Capture();
            Array.Copy(legacy.detection.cardScales,legacy.detection.breedingScales,3);legacy.detection.cardScales=null;
            legacy.combinations.targets.Clear();legacy.combinations.combinationId=card.id;
            legacy.combinations.sourceId=single.id;legacy.combinations.sourcePercent=10;
            PopulationMaintenance.Restore(legacy);
            Check(PopulationMaintenance.Combinations().targets.Single().sourceId==single.id&&
                PopulationMaintenance.DetectionSnapshot().cardScales[1]==legacy.detection.breedingScales[1],
                "旧单卡选择和该来源的调节系数迁移到多卡片格式");
            var second=card.Copy();second.id=Guid.NewGuid().ToString("N");second.name="重叠测试卡片";
            foreach(var source in second.sources)source.id=Guid.NewGuid().ToString("N");
            var configs=PopulationMaintenance.Combinations();configs.cards.Add(second);
            Check(PopulationMaintenance.SetCombinations(configs),"保存第二张组合卡");
            work.Open(panel,true);ButtonNamed("EnableCombination"+second.id).onClick.Invoke();
            Select("MaintainedSource"+second.id,"消费者 · "+presetName);FieldNamed("SourceTargetPercent"+second.id).text="0";
            ButtonNamed("SaveCombinationMaintenance").onClick.Invoke();work.Close();
            Check(PopulationMaintenance.Combinations().targets.Count==2&&PopulationMaintenance.CombinationCounts(second.id).source==3&&
                EntityRegistry.All.Where(e=>e.Genes.EcologySourceId==single.id).All(e=>PopulationMaintenance.BreedingScale(e.Genes)==0),
                "同时启用两张卡并逐卡使用独立分母，重叠实体取最严格的系数");
            var saved=WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id));
            Check(saved.maintenance.combinations.targets[0].sourceId==single.id&&saved.maintenance.combinations.targets.Count==2&&
                LanWorldSnapshot.Frame(1).maintenance.combinations.targets.Count==2,"两张卡的维持选择实际写入存档及联机快照");
            session.Open(saved);yield return Wait(()=>!session.Busy,"重载卡片");clock.Pause();
            Check(PopulationMaintenance.CombinationCounts(card.id).source==3&&PopulationMaintenance.CombinationCounts(card.id).total==10&&
                PopulationMaintenance.CombinationCounts(second.id).source==3,"重载恢复两张卡片的统计与个体来源编号");
            panel=Object.FindFirstObjectByType<RandomSpawnPanel>();work.Open(panel,true);
            ButtonNamed("EnableCombination"+second.id).onClick.Invoke();ButtonNamed("SaveCombinationMaintenance").onClick.Invoke();
            Check(PopulationMaintenance.Combinations().targets.Count(item=>!item.disabled)==1,"可单独取消维持卡片");
            FieldNamed("DetectionThreshold").text="0";ButtonNamed("SaveDetectionThreshold").onClick.Invoke();
            Check(PopulationMaintenance.DetectionThreshold>0,"检测阈值拒绝零");
            FieldNamed("DetectionThreshold").text="20";ButtonNamed("SaveDetectionThreshold").onClick.Invoke();work.Close();
            Check(PopulationMaintenance.DetectionThreshold==20,"维持页可保存世界检测阈值");

            // ★ 新增：固定检测起点，沿真实出生和死亡入口制造可核对的检测窗口。
            var state=PopulationMaintenance.Capture();
            state.detection=PopulationDetection.Create();state.detection.thresholdPercent=20;
            PopulationMaintenance.Restore(state);
            float start=clock.GameTime;
            PopulationMaintenance.PollDetection(start);
            var parent=EntityRegistry.All.First(e=>sources[e.Genes.EcologySourceId].role==EcologyRole.Producer);
            bool Birth()=>EcologyReproduction.Spawn(parent.Genes,Genome.Copy(parent.Genes.Genome),parent.transform.position);
            Check(Birth(),"成功出生走真实新生登记");
            PopulationMaintenance.PollDetection(start+30);
            var below=PopulationMaintenance.DetectionSnapshot();
            Check(below.current.population==10&&below.pendingBirths==1&&!below.hasPrevious,"总量变化 10% 时保留出生记录并等待 20% 阈值");
            Check(Birth(),"第二个后代注册成功");
            PopulationMaintenance.PollDetection(start+60);
            var rise=PopulationMaintenance.DetectionSnapshot();
            Check(rise.current.population==12&&rise.current.births==2&&rise.current.deaths==0&&rise.current.growthPercent==20,"增长 20% 触发并保存实际出生及增长率");
            var casualties=EntityRegistry.All.Where(e=>e!=parent&&e.Genes.EcologySourceId!=single.id).Take(3).ToArray();
            foreach(var victim in casualties)EntityDeathSettlement.Die(victim);
            EntityDeathSettlement.Die(casualties[0]);
            PopulationMaintenance.PollDetection(start+120);
            var fall=PopulationMaintenance.DetectionSnapshot();
            Check(fall.current.population==9&&fall.current.deaths==3&&fall.current.growthPercent==-25&&fall.previous.births==2&&
                fall.cardScales[(int)EcologyRole.Consumer]>rise.cardScales[(int)EcologyRole.Consumer],
                "死亡只结算一次，下降达到阈值后保存对照并放宽繁殖限制");
            Check(Birth(),"下一轮出生留待下个阈值");
            clock.RestoreState(start+120,1);
            session.SaveNow(false);
            var recorded=WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id));
            Check(recorded.maintenance.detection.current.deaths==3&&recorded.maintenance.detection.previous.births==2&&
                recorded.maintenance.detection.pendingBirths==1&&LanWorldSnapshot.Frame(1).maintenance.detection.thresholdPercent==20,
                "检测历史、未结算出生和配置实际落盘并同步给客户端");
            session.Open(recorded);yield return Wait(()=>!session.Busy,"重载生态检测历史");clock.Pause();
            var restored=PopulationMaintenance.DetectionSnapshot();
            Check(restored.current.population==9&&restored.pendingBirths==1&&restored.cardScales.SequenceEqual(fall.cardScales),
                "读档恢复检测基线、未结算事件与繁殖系数，未过阈值时继续等待");
        }
        // ★ 新增：走实际 Canvas、生成协程、房主命令与存档，覆盖整数配额和按有效表达统计。
        private static IEnumerator VerifyEcology(WorldSessionManager session,SimulationClock clock)
        {
            NaturalPopulationPace.Current.enabled=false;GameplayTuning.Current.mutationRoundsEnabled=false;
            session.Create("生态生成与维持验证",20261105,.5f,20,44);
            yield return Wait(()=>!session.Busy,"生成生态验证世界");clock.Pause();Clear();
            EntityPopulationLimit.UseSnapshot(new WorldGameSettings{entityLimit=11});
            var control=Object.FindFirstObjectByType<SimulationControlPanel>();
            typeof(SimulationControlPanel).GetMethod("SwitchPage",Private).Invoke(control,new object[]{1});yield return null;yield return null;
            var panel=Object.FindFirstObjectByType<RandomSpawnPanel>();
            panel.transform.Find("Source").GetComponent<Button>().onClick.Invoke();
            var work=RandomSpawnWorkbench.Instance;
            Transform Window()=>ServiceLocator.Get<UIRoot>().MainCanvas.transform.Find("RandomSpawnWorkbenchBlocker/RandomSpawnWorkbench");
            Button Named(string name)=>Window().GetComponentsInChildren<Button>().Single(b=>b.name==name);
            void Set(EcologyRole role,int ratio)=>Window().GetComponentsInChildren<InputField>().Single(f=>f.name=="EcologyRatio"+role).text=ratio.ToString();
            Named("EcologyTab").onClick.Invoke();
            Named("UseDefaultEcology").onClick.Invoke();
            Set(EcologyRole.Producer,55);Set(EcologyRole.Consumer,27);Set(EcologyRole.Decomposer,19);Named("UseCombination").onClick.Invoke();
            Check(work.Visible&&panel.Recipe.method!=RandomSpawnMethod.Ecology,"合计超过 100% 时不会应用生成比例");
            Set(EcologyRole.Decomposer,18);Named("UseCombination").onClick.Invoke();
            Check(!work.Visible&&panel.Recipe.method==RandomSpawnMethod.Ecology,"生态比例通过真实控件应用到底栏生成来源");
            Check(EcologyRatioProfile.Create(100,0,0).Allocate(11).SequenceEqual(new[]{11,0,0}),"零比例类别不会取得舍入名额");
            Check(EcologyRatioProfile.Create(33.3f,33.3f,33.4f).Allocate(10).SequenceEqual(new[]{3,3,4}),"小数比例按最大余数分配整数名额");
            var waterPlan=new EcologySpawnPlan(EcologyRatioProfile.Create(0,100,0),1,false,GeneDatabase.All.Select(d=>d.Id).ToHashSet());
            Check(waterPlan.TryCreate(0,true,out var swimmer,out _)&&GeneValueResolver.Resolve(swimmer).Attributes.TryGetValue("waterBreathing",out float breath)&&breath>0,
                "全部地表的水下名额只领取有水下呼吸能力的来源");
            panel.transform.Find("Quantity").GetComponent<InputField>().text="11";
            panel.transform.Find("Generate").GetComponent<Button>().onClick.Invoke();
            var spawner=RandomPlanetSpawner.Ensure(clock.gameObject);
            yield return Wait(()=>!spawner.IsBusy,"按生态生成11个活体");
            Check(spawner.Spawned==11&&EntityRegistry.All.Count==11,"真实陆地完成整批生成并遵守上限");
            Check(PopulationMaintenance.EcologyCount(EcologyRole.Producer)==6&&PopulationMaintenance.EcologyCount(EcologyRole.Consumer)==3&&
                PopulationMaintenance.EcologyCount(EcologyRole.Decomposer)==2,"实际表达的生产者、消费者和分解者名额为 6、3、2");
            Check(!spawner.StartRecipe(panel.Recipe,1,true),"满额时拒绝额外生态投放");
            work.Open(panel,true);
            Named("LegacyEcology").onClick.Invoke();
            Check(Window().GetComponentsInChildren<Text>().Any(t=>t.name=="ActualProducer"&&t.text.Contains("6 / 11"))&&
                !Window().GetComponentsInChildren<Button>().Any(b=>b.name=="EditSource"),"维持页实时显示生态计数，无模板规则入口");
            Set(EcologyRole.Producer,10);Set(EcologyRole.Consumer,35);Set(EcologyRole.Decomposer,55);Named("ApplyEcology").onClick.Invoke();work.Close();
            var producer=EntityRegistry.All.First(e=>EcologyRoles.Classify(e.Genes)==EcologyRole.Producer);
            var consumer=EntityRegistry.All.First(e=>EcologyRoles.Classify(e.Genes)==EcologyRole.Consumer);
            var photosynthesis=producer.Genes.Genome.Genes.Single(g=>g.DefinitionId==BiologySettings.Current.photoGene);
            PopulationMaintenance.Refresh();photosynthesis.Enabled=false;producer.Genes.Recalculate();
            Check(PopulationMaintenance.EcologyCount(EcologyRole.Producer)==5&&PopulationMaintenance.EcologyCount(EcologyRole.Unclassified)==1,"表达关闭同一帧移出生产者总数");
            photosynthesis.Enabled=true;producer.Genes.Recalculate();
            Check(PopulationMaintenance.EcologyCount(EcologyRole.Producer)==6,"恢复表达后立即恢复生态计数");
            GameplayTuning.Current.populationRatioControlEnabled=false;
            Check(PopulationMaintenance.BreedingScale(producer.Genes)==1,"主开关关闭时保存的生态目标不影响繁殖");
            GameplayTuning.Current.populationRatioControlEnabled=true;
            Check(PopulationMaintenance.BreedingScale(producer.Genes)<1&&PopulationMaintenance.BreedingScale(consumer.Genes)==1,"开启后仅减缓超额生态角色的繁殖");
            WorldAuthority.IsReplica=true;
            try{Check(!PopulationMaintenance.SetEcology(EcologyRatioProfile.Default()),"联机副本不能在本机改写房主比例");}
            finally{WorldAuthority.IsReplica=false;}
            var saved=WorldSaveStore.Read(WorldSaveStore.FileFor(session.Current.id));
            Check(saved.maintenance.ecology.producer==10&&saved.maintenance.ecology.consumer==35&&saved.maintenance.ecology.decomposer==55&&
                LanWorldSnapshot.Frame(1).maintenance.ecology.decomposer==55,"新维持配置实际落盘并随联机快照下发");
            session.Open(saved);yield return Wait(()=>!session.Busy,"重载生态比例");clock.Pause();
            Check(PopulationMaintenance.EcologyProfile.consumer==35&&PopulationMaintenance.EcologyTotal==11,"重载恢复生态比例和活体计数");
            saved.maintenance=EcologyDefaults.CreateRules(force:true);
            saved.maintenance.rules.Single(r=>r.category==PopulationRuleCategory.Producers).ratio=.65f;
            session.Open(saved);yield return Wait(()=>!session.Busy,"迁移旧版生态规则");clock.Pause();
            var migrated=PopulationMaintenance.EcologyProfile;
            Check(Mathf.Approximately(migrated.producer,65)&&Mathf.Approximately(migrated.consumer,25)&&migrated.decomposer==10,"旧两类生态配置迁移为三个角色并保留生产者目标");
            Check(EntityRegistry.All.Count==11&&WorldEntityActions.ClearAll()&&!PopulationMaintenance.EcologyProfile.enabled,"清空后停用生态维持并保留真实清空结果");
        }
        // ★ 新增：通过真实Canvas输入控件、按钮和JSON文件验证焦点/筛选/互斥/自动列出，而不是仅调用字符串筛选函数。
        private static IEnumerator VerifySourceUI(RandomSpawnWorkbench work)
        {
            Transform root=ServiceLocator.Get<UIRoot>().MainCanvas.transform.Find("RandomSpawnWorkbenchBlocker/RandomSpawnWorkbench");
            InputField Search()=>root.GetComponentsInChildren<InputField>().Single(f=>f.name=="GeneSearch");
            Button Named(string name)=>root.GetComponentsInChildren<Button>().Single(b=>b.name==name);
            var search=Search();search.Select();search.ActivateInputField();yield return null;
            foreach(char character in "生长")search.ProcessEvent(new Event{type=EventType.KeyDown,character=character});
            Check(search.text=="生长"&&search.isFocused,"原生搜索框连续输入中文并保持焦点");yield return null;
            Check(root.GetComponentsInChildren<Text>().Where(t=>t.name=="GeneLabel").All(t=>t.text.Contains("生长")),"搜索输入即时过滤真实基因行");
            search.ProcessEvent(Event.KeyboardEvent("backspace"));Check(search.text=="生","搜索退格可正常编辑而不丢失输入");
            search.text="GENE_GROWTH";yield return null;Check(root.GetComponentsInChildren<Text>().Count(t=>t.name=="GeneLabel")==1,"基因编号搜索不区分大小写");search.text="";yield return null;
            Named("Include_gene_growth").onClick.Invoke();Named("Exclude_gene_growth").onClick.Invoke();
            Check(work.Draft.excluded.Contains("gene_growth")&&!work.Draft.included.Contains("gene_growth"),"主题有无按钮真实点击互斥");
            Named("Include_gene_growth").onClick.Invoke();Named("Exclude_gene_locomotion").onClick.Invoke();
            Check(Named("Include_gene_growth").image.sprite==UIVisualTheme.SurfaceSprite("selected"),"选中按钮使用游戏统一主题表面");
            var name=root.GetComponentsInChildren<InputField>().Single(f=>f.name=="ConditionName");string conditionName="生长条件自测"+Guid.NewGuid().ToString("N").Substring(0,6);string externalName=conditionName+"外改";name.text=conditionName;Named("SaveCondition").onClick.Invoke();yield return null;
            var saved=RandomSpawnPresetStore.Load().Single(p=>p.source.name==conditionName);string path=Path.Combine(RandomSpawnPresetStore.DirectoryPath,saved.id+".json");
            Check(File.Exists(path)&&File.ReadAllText(path).Contains("gene_growth")&&saved.source.excluded.Contains("gene_locomotion"),"保存条件按钮实际生成独立可读JSON并成对加载");
            var bytes=File.ReadAllBytes(path);Check(!(bytes.Length>2&&bytes[0]==239&&bytes[1]==187&&bytes[2]==191),"条件JSON为无BOM的UTF-8");
            var edited=JsonUtility.FromJson<RandomSpawnPresetStore.Preset>(File.ReadAllText(path));edited.source.name=externalName;File.WriteAllText(path,JsonUtility.ToJson(edited,true));
            work.Close();var owner=Object.FindFirstObjectByType<RandomSpawnPanel>();work.Open(owner,true);yield return null;root=ServiceLocator.Get<UIRoot>().MainCanvas.transform.Find("RandomSpawnWorkbenchBlocker/RandomSpawnWorkbench");
            Check(Named("CreateMaintenanceDefault")!=null&&!root.GetComponentsInChildren<Button>().Any(b=>b.name=="EditSource"),
                "没有组合时维持页提供默认卡片入口");
            work.Close();work.Open(owner);yield return null;root=ServiceLocator.Get<UIRoot>().MainCanvas.transform.Find("RandomSpawnWorkbenchBlocker/RandomSpawnWorkbench");
            var dropdown=root.GetComponentsInChildren<Dropdown>().Single(d=>d.name=="SavedConditions");int index=dropdown.options.FindIndex(o=>o.text==externalName);dropdown.value=index;yield return null;
            Check(work.Draft.included.Contains("gene_growth")&&work.Draft.excluded.Contains("gene_locomotion"),"已存条件在生成来源中可选且恢复控制基因");
        }
        private static void CheckSource(Genome genome,RandomSpawnRecipe source)
        {if(!source.Matches(genome)||genome.Genes.Count==0)throw new InvalidOperationException("受约束随机基因组违反生成条件");}
        private static IEnumerator VerifyFormation(Vector3 home,SimulationClock clock)
        {
            Clear();string group=Guid.NewGuid().ToString("N");var queen=Spawn(home,("gene_growth",50),("gene_population",20));var q=AntColonyMember.Ensure(queen.GetComponent<PopulationBehavior>());q.Assign(AntRole.Queen,group);var workers=new List<AntColonyMember>();
            for(int i=0;i<8;i++){var e=Spawn(home+EcologyQueries.Up(home)*(i+1)*.8f,("gene_growth",50),("gene_population",20),("gene_locomotion",50));var m=AntColonyMember.Ensure(e.GetComponent<PopulationBehavior>());m.Assign(AntRole.Worker,group);workers.Add(m);}
            // ★ 适配：复查优化前后的真实投放判定及可选组件即时性。
            ProducerPlacementChecks.Verify(q,Check);
            yield return SpawnBudgetChecks.Verify(Check);
            var destinations=workers.Select(m=>{m.Destination(out var p,out _,out _);return p;}).ToArray();Check(destinations.All(p=>EcologyQueries.Distance(p,home)>1)&&destinations.Distinct().Count()==8,"休息工匠获得不同地表站位，不以王后身体为终点");
            var initial=workers.Select(m=>m.transform.position).ToArray();foreach(var m in workers){var desired=ColonyFormation.Avoid(m.Genes,Vector3.zero,5);Check(Mathf.Abs(Vector3.Dot(desired,EcologyQueries.Up(m.transform.position)))<.001f&&desired.sqrMagnitude>0,"同轴堆叠成员产生切向避让而非向上吸附");}
            yield return null;var mode=Physics.simulationMode;Physics.simulationMode=SimulationMode.Script;clock.Play();
            try
            {
                foreach(var e in EntityRegistry.All){e.GetComponent<Rigidbody>().isKinematic=false;e.GetComponent<PlanetGravity>().enabled=true;}yield return null;
                for(int step=0;step<300;step++)
                {
                    foreach(var m in workers){EntityNeighborhood.ObservePosition(m.Genes);m.Advance(.02f);var gene=m.Genes.Genome.Genes.First(g=>m.Genes.GetLogic(g) is LocomotionGeneLogic&&GeneBehaviorAuthority.IsPrimary<LocomotionGeneLogic>(m.Genes,g));m.Genes.GetLogic(gene).OnUpdate(.02f);}
                    foreach(var e in EntityRegistry.All)e.GetComponent<PlanetGravity>().AdvancePhysicsStep();Physics.SyncTransforms();Physics.Simulate(.02f);if(step%5==0)yield return null;
                }
                Check(workers.Count(m=>EcologyQueries.Distance(m.transform.position,queen.transform.position)>1.2f)>=6,"真实刚体模拟后大多数堆叠成员走离王后头顶");
            }
            finally{Physics.simulationMode=mode;clock.Pause();}
            Check(ColonyFormation.TryBirthPosition(q,out var birth)&&EntityRegistry.All.All(e=>EcologyQueries.Distance(e.transform.position,birth)>=2),"新生位置避开现有成员身体占位");Camera.main.GetComponent<OrbitCamera>().FocusOn(queen.transform.position);yield return new WaitForSecondsRealtime(1.2f);File.WriteAllText(Path.Combine(Folder,"formation-positions.txt"),string.Join("\n",workers.Select(m=>m.Id+" distance="+EcologyQueries.Distance(m.transform.position,queen.transform.position)+" position="+m.transform.position)));yield return Capture("colony-spread");
        }
    }
}
