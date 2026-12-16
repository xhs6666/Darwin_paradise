using System;
using System.IO;
using UnityEngine;

namespace DarwinPark.Core
{
    // ★ 新增：优化节奏独立配置；只改变查询与物理采样频率，不改变营养/寿命累计时间。
    [Serializable] public sealed class SimulationOptimization
    {
        public int version=1,workerQueueLimit=12,expressionCacheLimit=256,maximumResourceCells=4096,geneParallelBatchThreshold=16;
        // ★ 新增：仅云/大气代理使用低模；可通过外部配置回退旧网格作对照，世界重载时应用。
        // ★ 新增：自动补充只分摊搜索工作，不降低目标数量；局部失败后允许改搜全局陆地。
        public float spawnFrameBudgetMilliseconds=2;public int localPlacementFailureLimit=8;
        public bool weatherProxyMeshes=true;public int weatherProxySubdivisions=16;
        // ★ 新增：独立尸体批次开关与实例上限，随外部配置热加载；保留旧显示回退。
        public bool corpseBatchRendering=true;public int corpseBatchSize=256;
        // ★ 新增：绘制空间格独立于食物索引，较大格减少小批次提交而不降低资源搜索精度。
        public float corpseRenderCellSize=128;
        public bool taskQueue=true,expressionCache=true,localCompetition=true,singletonKernel=true,resourceInstancing=true,multicoreGeneEvaluation=true;
        // ★ 新增：千实体物理并行预解、中距离同网格合批渲染、浅水脱困与环境气候抽样节流。
        public bool parallelGravityProbe=true,midBodyBatches=true,shoreEscapeGuard=true;
        public float environmentSampleSeconds=.25f;
        public float foodSearchMoveTolerance=.1f;
        public float groundProbeMoveTolerance=.1f,groundProbeVerticalSpeed=.1f;
        // ★ 新增：接地直接查询可独立回退；角度和速度阈值仅跳过近乎相同的物理写入。
        public bool directGroundQueries=true;public float groundNormalAngleDegrees=.15f,groundVelocityEpsilon=.0001f;
        // ★ 新增：每物理步可独立关闭星球数据共享，用于同一发布版内对照直接取样。
        public bool sharePlanetPhysicsFrame=true;
        // ★ 新增：物理施力仍按步推进，只把失效的地面样本送入同一步刷新队列。
        public bool queuedGroundUpdates=true;
        // ★ 新增：只有完整身体扫掠可证安全时跳过重复岸线采样，关闭后走逐段精确路径。
        public bool certifiedLandMotion=true;
        // ★ 新增：活跃执行与批内组件缓存可分别热关闭，便于同场景因果对照。
        public bool activeExecutionPlan=true,activeComponentReuse=true;
        public bool staggerRoutineDecisions=true,shoreSampleReuse=true,farBodyBatches=true;
        // ★ 适配：色环实例化独立回退，便于同一相机验证提交量与近景表现。
        public bool colonyMarkerBatches=true;
        // ★ 新增：普通中枢改用游戏时间错峰，岸线保守水位上界可独立关闭用于对照。
        public bool gameTimeDecisionStagger=true,shoreWaterUpperBounds=true;
        public int decisionFrameBuckets=3;
        public float farBodyScreenPixels=24,shorePriorityDistance=2;
        public float entitySkyDensityMultiplier=8;
        public float decisionSeconds=.25f,mateSearchSeconds=.5f,groundProbeSeconds=.2f,resourceCellSize=32,visualRefreshSeconds=.25f,lightDistance=80;
        private static SimulationOptimization _current;private static long _stamp;private static float _poll;
        public static string FilePath=>Path.Combine(GamePaths.Root,"config","simulation_optimization.json");
        public static SimulationOptimization Current {get{if(_current==null)Reload();return _current;}}
        public static SimulationOptimization Parse(string text)
        {
            string json=CommentedJson.Strip(text);
            var value=JsonUtility.FromJson<SimulationOptimization>(json);
            // ★ 适配：已有外部配置可能缺少新字段，采用新默认值并尊重显式关闭。
            if(value!=null&&!json.Contains("\"queuedGroundUpdates\""))value.queuedGroundUpdates=true;
            if(value!=null&&!json.Contains("\"multicoreGeneEvaluation\""))value.multicoreGeneEvaluation=true;
            if(value!=null&&!json.Contains("\"geneParallelBatchThreshold\""))value.geneParallelBatchThreshold=16;
            if(value!=null&&!json.Contains("\"parallelGravityProbe\""))value.parallelGravityProbe=true;
            if(value!=null&&!json.Contains("\"midBodyBatches\""))value.midBodyBatches=true;
            if(value!=null&&!json.Contains("\"shoreEscapeGuard\""))value.shoreEscapeGuard=true;
            if(value!=null&&!json.Contains("\"environmentSampleSeconds\""))value.environmentSampleSeconds=.25f;
            if(value!=null&&(value.weatherProxySubdivisions<4||value.weatherProxySubdivisions>128))throw new InvalidDataException("天气代理细分必须为4～128");
            if(value!=null&&(value.groundNormalAngleDegrees>1||value.groundVelocityEpsilon>.01f))throw new InvalidDataException("接地写入阈值超出有效范围");
            if(value!=null&&(value.entitySkyDensityMultiplier<1||value.entitySkyDensityMultiplier>32))throw new InvalidDataException("实体视角天空散射倍率必须为1～32");
            if(value==null||value.version!=1||value.localPlacementFailureLimit<1||value.localPlacementFailureLimit>1024||value.workerQueueLimit<1||value.workerQueueLimit>128||value.expressionCacheLimit<1||value.expressionCacheLimit>4096||value.maximumResourceCells<1||value.maximumResourceCells>1000000||value.corpseBatchSize<1||value.corpseBatchSize>511||value.geneParallelBatchThreshold<1||value.geneParallelBatchThreshold>256)throw new InvalidDataException("计算优化配置版本或数量无效");
            if(value.decisionFrameBuckets<1||value.decisionFrameBuckets>8||value.farBodyScreenPixels>128)
                throw new InvalidDataException("错峰批数或远景像素阈值无效");
            foreach(var field in typeof(SimulationOptimization).GetFields())if(field.FieldType==typeof(float)){float n=(float)field.GetValue(value);if(!float.IsFinite(n)||n<=0)throw new InvalidDataException("计算优化参数必须为正有限数："+field.Name);}
            return value;
        }
        public static void Reload()
        {
            var asset=Resources.Load<TextAsset>("simulation_optimization");if(asset==null)throw new InvalidDataException("缺少 simulation_optimization");
            var fallback=Parse(asset.text);
            try{if(!File.Exists(FilePath)){Directory.CreateDirectory(Path.GetDirectoryName(FilePath));File.WriteAllText(FilePath,asset.text,new System.Text.UTF8Encoding(false));}_current=Parse(File.ReadAllText(FilePath));_stamp=File.GetLastWriteTimeUtc(FilePath).Ticks;}
            catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException||ex is ArgumentException){if(_current==null)_current=fallback;Debug.LogWarning("[计算优化] 保留有效配置："+ex.Message);}
        }
        // ★ 新增：全局菜单已有的单一轮询入口调用，不能让每名实体访问磁盘。
        public static void Poll()
        {
            if(Time.unscaledTime<_poll)return;_poll=Time.unscaledTime+2;
            if(_current==null){Reload();return;}
            try{long stamp=File.GetLastWriteTimeUtc(FilePath).Ticks;if(stamp!=_stamp){_stamp=stamp;Reload();}}catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException){Debug.LogWarning("[计算优化] 检查配置失败："+ex.Message);}
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]private static void Reset(){_current=null;_stamp=0;_poll=0;}
    }
}
