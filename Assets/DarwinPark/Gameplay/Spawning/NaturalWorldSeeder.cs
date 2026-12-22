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
            string world=session.Current.id;var cfg=NaturalPopulationPace.Current;var planet=EcologyQueries.Planet;
            Vector3 center = planet.transform.position;
            // ★ 修复：全球斐波那契球面采样收集全部宜居陆地锚点，彻底解决初始植物全部堆在单一锚点、其余大陆荒芜的问题。
            var habitablePoints = new System.Collections.Generic.List<Vector3>(256);
            var fallbackDryPoints = new System.Collections.Generic.List<Vector3>(256);
            Vector3 home = Vector3.zero;
            bool found = false;
            const int sphereSamples = 768;
            for (int i = 0; i < sphereSamples; i++)
            {
                float y = 1f - 2f * (i + 0.5f) / sphereSamples;
                float angle = i * 2.39996323f;
                float rHoriz = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));
                var up = new Vector3(rHoriz * Mathf.Cos(angle), y, rHoriz * Mathf.Sin(angle));
                var point = EcologyQueries.Surface(center + up * (planet.radius + planet.heightScale));
                float waterRadius = planet.LocalWaterRadius(point);
                if ((point - center).magnitude > waterRadius + 1.5f)
                {
                    var climate = PlanetClimateSystem.Instance.GetClimateAt(point);
                    if (climate.Temperature > 6f && climate.Temperature < 36f)
                    {
                        habitablePoints.Add(point);
                        if (!found && climate.Temperature > 8f && climate.Temperature < 32f && (point - center).magnitude > waterRadius + 2f)
                        {
                            home = point;
                            found = true;
                        }
                    }
                    else
                    {
                        fallbackDryPoints.Add(point);
                    }
                }
                if (i % 48 == 47) yield return null;
            }
            if (habitablePoints.Count == 0 && fallbackDryPoints.Count > 0)
                habitablePoints.AddRange(fallbackDryPoints);
            if (!found && habitablePoints.Count > 0)
            {
                home = habitablePoints[habitablePoints.Count / 2];
                found = true;
            }
            if (!found) { Debug.LogWarning("[自然种源] 没有适宜陆地，保留空世界供手动投放"); if (WorldAuthority.IsSurvival) NotifySurvivalReady(); yield break; }

            bool survival = WorldAuthority.IsSurvival;
            bool clustered = cfg.clusteredInitialPlants;
            int targetCount = survival ? SurvivalInitialPopulation : cfg.initialPopulation;
            int producers = Mathf.RoundToInt(targetCount * EcologyDefaults.Current.producerRatio);
            int localHomePlants = clustered
                ? Mathf.Clamp(producers / 3, 3, 24)
                : Mathf.Clamp(producers / 5, 2, 16);
            int globalPlants = Mathf.Max(0, producers - localHomePlants);
            int totalAnimals = Mathf.Max(0, targetCount - producers);
            int localHomeAnimals = Mathf.Clamp(Mathf.CeilToInt(totalAnimals * 0.6f), 1, totalAnimals);

            // ★ 新增（恢复集群选项）：clusteredInitialPlants=true 时，在全球宜居陆地中均匀抽取若干集群中心，
            // 每个集群内成簇生成 5~7 株植物，兼顾全球大洲覆盖与局部可再生草木斑块（避免孤株被消费者迅速啃灭）。
            var clusterAnchors = new System.Collections.Generic.List<Vector3>(16);
            if (clustered && habitablePoints.Count > 0 && globalPlants > 0)
            {
                int clusterCount = Mathf.Clamp(Mathf.CeilToInt(globalPlants / 6f), 2, Mathf.Min(16, habitablePoints.Count));
                for (int c = 0; c < clusterCount; c++)
                {
                    int slot = Mathf.FloorToInt(((c + 0.5f) / clusterCount) * habitablePoints.Count) % habitablePoints.Count;
                    clusterAnchors.Add(habitablePoints[slot]);
                }
            }

            int made = 0;
            var templates = EcologyDefaults.Current.templates;
            for (int attempt = 0; made < targetCount && attempt < targetCount * 64; attempt++)
            {
                if (session.Current?.id != world || !WorldRuntimeGate.Ready) yield break;
                if (!EntityPopulationLimit.CanSpawn || DarwinEntity.Spawner == null) break;

                bool isPlant = made < producers;
                Vector3 anchor;
                float scatterMin, scatterMax;
                if (isPlant)
                {
                    if (made < localHomePlants)
                    {
                        // 起步区附近植物斑块，保障开局消费者食物来源
                        anchor = home;
                        scatterMin = clustered ? 4f : 5f;
                        scatterMax = clustered ? 20f : 26f;
                    }
                    else if (clustered && clusterAnchors.Count > 0)
                    {
                        // ★ 集群模式：围绕全球各大洲宜居集群中心成簇生成植物斑块
                        int globalIdx = made - localHomePlants;
                        anchor = clusterAnchors[globalIdx % clusterAnchors.Count];
                        scatterMin = 2.5f;
                        scatterMax = 12f;
                    }
                    else
                    {
                        // 均匀模式：按全球宜居陆地均匀步进铺开，覆盖各大洲
                        int globalIdx = made - localHomePlants;
                        int slot = habitablePoints.Count > 0
                            ? Mathf.FloorToInt(((globalIdx + 0.5f) / Mathf.Max(1, globalPlants)) * habitablePoints.Count) % habitablePoints.Count
                            : 0;
                        anchor = habitablePoints[slot];
                        scatterMin = 1.5f;
                        scatterMax = 9f;
                    }
                }
                else
                {
                    int animalIdx = made - producers;
                    if (animalIdx < localHomeAnimals || habitablePoints.Count < 4)
                    {
                        // 约 60% 动物集中在起步区附近，便于玩家求偶与建立初始种群
                        anchor = home;
                        scatterMin = 4f;
                        scatterMax = 24f;
                    }
                    else if (clustered && clusterAnchors.Count > 0)
                    {
                        // ★ 集群模式：远端动物同步落在植物集群附近，避免远离食物源空跑饿死
                        int remoteIdx = animalIdx - localHomeAnimals;
                        anchor = clusterAnchors[remoteIdx % clusterAnchors.Count];
                        scatterMin = 3f;
                        scatterMax = 14f;
                    }
                    else
                    {
                        int remoteIdx = animalIdx - localHomeAnimals;
                        int remoteCount = Mathf.Max(1, totalAnimals - localHomeAnimals);
                        int slot = Mathf.FloorToInt(((remoteIdx + 0.5f) / remoteCount) * habitablePoints.Count) % habitablePoints.Count;
                        anchor = habitablePoints[slot];
                        scatterMin = 2f;
                        scatterMax = 12f;
                    }
                }

                var direction = EcologyQueries.Up(anchor);
                var tangent = Vector3.ProjectOnPlane(Random.onUnitSphere, direction);
                if (tangent.sqrMagnitude < 1e-4f) tangent = Vector3.Cross(direction, Vector3.right);
                tangent.Normalize();
                var point = EcologyQueries.Surface(anchor + tangent * Random.Range(scatterMin, scatterMax));
                if ((point - center).magnitude <= planet.LocalWaterRadius(point) + 1f) continue;

                // ★ 适配：生存模式动物默认使用更底层的 survival_starter 原始模板（若自定义世界未包含则自动回退 mobileTemplate）。
                string id = isPlant ? cfg.producerTemplate : (survival ? "survival_starter" : cfg.mobileTemplate);
                var template = templates.FirstOrDefault(x => x.id == id);
                if (template == null && survival && !isPlant)
                {
                    var bundledStarter = Resources.Load<TextAsset>("Entities/ecology_defaults");
                    template = bundledStarter == null ? null : EcologyDefaults.Parse(bundledStarter.text).templates.FirstOrDefault(x => x.id == "survival_starter");
                    if (template == null) { id = cfg.mobileTemplate; template = templates.FirstOrDefault(x => x.id == id); }
                }
                if (template == null)
                {
                    var bundled = Resources.Load<TextAsset>("Entities/ecology_defaults");
                    template = bundled == null ? null : EcologyDefaults.Parse(bundled.text).templates.FirstOrDefault(x => x.id == id);
                    if (template == null) { Debug.LogWarning("[自然种源] 缺少初始模板：" + id); break; }
                    Debug.LogWarning("[自然种源] 世界模板缺少" + id + "，使用内置同名种源；不覆盖世界模板");
                }
                // ★ 修复（防Bug回归）：初始种源沿用模板基因，实体名由统一工厂生成；按自然生态分布赋予幼年/成年/老年初始年龄，避免开局全员幼年导致总览年龄结构单一全绿。
                var genome = template.Recipe().CreateGenome();
                var child = EntitySpawnCapture.Create(genome, point);
                if (child != null)
                {
                    AssignInitialAge(child, made);
                    child.AssignFounder(child.EnsureEntityHexId(), template.name, 0);
                    GlobalGeneOriginArchive.RecordFounder(child, template.name);
                    made++;
                }
                if (!survival || made % 4 == 0) yield return null;
            }
            if (session.Current?.id == world)
            {
                if (survival) PopulationMaintenance.EnsureSurvivalEcologyEnabled();
                session.SaveNow();
                Debug.Log("[自然种源] 已建立全球均匀分布初始种源 " + made + "（宜居锚点 " + habitablePoints.Count + "）；后续依靠自然繁殖");
                if (survival) NotifySurvivalReady();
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
