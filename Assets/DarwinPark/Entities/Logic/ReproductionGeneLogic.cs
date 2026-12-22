using DarwinPark.Entities.Simulation; // ★ 适配：同步模拟批内复用组件，不缓存实时状态数值。
using UnityEngine;
using System.Collections.Generic;
using System.Linq;
using DarwinPark.Genetics;
using DarwinPark.Entities.Stats;

namespace DarwinPark.Entities.Logic
{
    public class ReproductionGeneLogic : IGeneLogic
    {
        private EntityGeneController _controller;
        private GeneInstance _gene;

        private float _gestationTimer = 0f;
        private float _cooldownTimer = 0f;
        private float _mateWaitTimer;
        private float _deliveryRetry;
        private bool _parthenogenetic;
        private float _maintenanceWait;
        // ★ Phase I 优化：按 LogicRevision 缓存主繁殖基因与受孕资格，并对缺粮/满额非孕育实体启用 0.5s 休眠退避，削减 ~85% 空转开销。
        private int _cachedLogicRev = -1;
        private bool _isPrimaryCached;
        private bool _canGestateCached;
        private float _idleCheckTimer;
        // ★ 适配：固定本胎总数和剩余数量，满额/空间不足时保留，不重复生产已出生子代。
        private MultipleBirthState _litter;

        private LifeCycleSettings _settings;

        private Genome _partnerGenome = null;
        private readonly Ecology.MateCoordinates _mateCoordinates=new();


        public void Initialize(EntityGeneController controller, GeneInstance gene)
        {
            _controller = controller;
            _gene = gene;
            _settings=LifeCycleSettings.Load();
        }

        // ★ 适配：孕育计时、产后冷却与配偶基因组一起保存，不能读档后立即生产或丢失后代遗传。
        public ReproductionSaveState CaptureState()=>new ReproductionSaveState{gene=_gene.InstanceId,gestation=_gestationTimer,cooldown=_cooldownTimer,partner=_partnerGenome,mateWait=_mateWaitTimer,maintenanceWait=_maintenanceWait,parthenogenetic=_parthenogenetic,litter=MultipleBirthPolicy.Copy(_litter)};
        // ★ 修复（防Bug回归）：Unity内联序列化可能把null配偶恢复为空Genome，不能因此把单亲孕育误判为有性。
        public void RestoreState(ReproductionSaveState state){MultipleBirthPolicy.Validate(state.litter);_litter=MultipleBirthPolicy.Copy(state.litter);_gestationTimer=state.gestation;_cooldownTimer=state.cooldown;_deliveryRetry=0;_idleCheckTimer=0;_cachedLogicRev=-1;_partnerGenome=state.partner?.Genes?.Count>0?state.partner:null;_mateWaitTimer=state.mateWait;_maintenanceWait=state.maintenanceWait;_parthenogenetic=state.parthenogenetic;}
        public void OnUpdate(float dt)
        {
            // ★ 适配：按需区分重算、签名与实际行为成本。
            using var performance=DarwinPark.Core.PerformanceTimings.Measure(DarwinPark.Core.PerformanceTimings.Area.Reproduction);
            if(dt<=0||DarwinPark.Core.WorldAuthority.IsReplica)return;
            // ★ Phase I 优化：仅在基因组重算（LogicRevision 变化）时刷新一次主繁殖基因与性别受孕资格，副繁殖基因 O(1) 立即返回。
            int rev = _controller.LogicRevision;
            if (_cachedLogicRev != rev)
            {
                _cachedLogicRev = rev;
                _isPrimaryCached = GeneBehaviorAuthority.IsPrimary<ReproductionGeneLogic>(_controller, _gene);
                _canGestateCached = SexTraits.CanGestate(_controller.Genome, _controller.Evaluation);
            }
            if (!_isPrimaryCached) { _mateWaitTimer = 0; return; }
            if (_cooldownTimer > 0) { _mateWaitTimer = 0; _cooldownTimer -= dt; return; }
            if (!_controller.IsGestating)
            {
                if (_controller.Plant?.Dormant == true) { _mateWaitTimer = 0; return; }
                if (_controller.CurrentAge != AgeState.Adult)
                {
                    _maintenanceWait = 0;
                    _mateWaitTimer = 0;
                    Ecology.EcologyDiagnostics.Blocked(Ecology.EcologyDiagnostics.ReproductionBlock.Age);
                    return;
                }
                if (!_canGestateCached) { _mateWaitTimer = 0; _maintenanceWait = 0; return; }
                if (_idleCheckTimer > 0f)
                {
                    _idleCheckTimer -= dt;
                    if (_maintenanceWait > 0f) _maintenanceWait = Mathf.Max(0f, _maintenanceWait - dt);
                    return;
                }
            }
            _mateCoordinates.Advance(dt);
            // ★ 适配：蚁群王后走独立孕育流程，其余分工不得运行普通繁殖逻辑。
            if(Ecology.AntColonyReproduction.BlocksOrdinary(_controller)){_mateWaitTimer=0;_idleCheckTimer=0.5f;return;}
            // ★ 新增：控制寄生直接阻断宿主繁殖状态，宿主停止受孕与继续孕育。
            if(Ecology.EntityDiseaseHost.Read(_controller)?.BlocksReproduction==true){_mateWaitTimer=0;_maintenanceWait=0;_idleCheckTimer=0.5f;return;}
            var stats = ActiveSimulationBatch.Read<EntityStats>(_controller);
            if (stats == null) return;

            if (_controller.IsGestating)
            {
                _mateWaitTimer=0;
                // ★ 适配：满额或配额保护拦截时拉长待产重试退避（3s），消除 3000 满载时千株植物每帧轮询造成的 GC 飙升。
                if(_gestationTimer<=0)
                {
                    if(_deliveryRetry>0){_deliveryRetry-=dt;return;}
                    if(!Ecology.ColonyContinuityPriority.CanSpawn(_controller)){_deliveryRetry=3.0f;return;}
                }
                // ★ 修复（防Bug回归）：只扣仍在孕育的时间，待产阶段即使缺可用宿主或落点也不会重复扣粮。
                bool isMicrobe = MicroorganismGeneLogic.IsMicroorganism(_controller);
                float gestating = Mathf.Min(dt, Mathf.Max(0, _gestationTimer));
                if (gestating > 0)
                {
                    _gestationTimer = Mathf.Max(0, _gestationTimer - dt);
                    if (!isMicrobe)
                    {
                        var pace = Ecology.NaturalPopulationPace.Current;
                        float rate = Ecology.EcologyBalanceSettings.Current.gestationFoodPerSecond;
                        // ★ 适配：自然孕育最长跨多个季节，把旧的单胎营养预算分摊到自然孕育期，避免额外支出随年限成倍增加。
                        if (pace.enabled) rate = Mathf.Min(rate, _settings.gestationNutrientDrain / (Ecology.GestationTimingSettings.Current.maximumDays * _settings.secondsPerDay));
                        stats.Modify("nutrient", -rate * gestating * DarwinPark.Core.GameplayTuning.Current.baseMetabolismMultiplier);
                    }
                }

                if (_gestationTimer <= 0f)
                {
                    // ★ 修复（防Bug回归）：缺可用地面或寄生宿主时错峰重试，不在每个小步重复搜索。
                    _deliveryRetry -= dt - gestating;
                    if (_deliveryRetry > 0) return;
                    if(!MultipleBirthPolicy.Deliver(ref _litter,SpawnOffspring,isMicrobe?null:()=>stats.Modify("nutrient",-Ecology.EcologyBalanceSettings.Current.birthFoodCost)))
                    {
                        _deliveryRetry = DarwinPark.Core.SimulationOptimization.Current.decisionSeconds;
                        return;
                    }
                    _deliveryRetry = 0;
                    _controller.IsGestating = false;
                    _controller.Recalculate();
                    _cooldownTimer = Ecology.EcologyReproductionTiming.CooldownSeconds(_controller);
                    _litter=null;
                    _partnerGenome = null;
                    _parthenogenetic=false;
                }
                return;
            }

            // ★ 适配：休眠延后开启新一轮繁殖，既有孕育和产后冷却仍按原规则交付。
            if(_controller.Plant?.Dormant==true){_mateWaitTimer=0;return;}

            // 检查成年
            // ★ 核心修改：直接判断实体自带状态
            if (_controller.CurrentAge != AgeState.Adult)
            {
                _maintenanceWait=0;
                _mateWaitTimer=0;
                // ★ 适配：条件不足合并诊断，避免幼体数量和模拟倍率放大逐实体日志。
                Ecology.EcologyDiagnostics.Blocked(Ecology.EcologyDiagnostics.ReproductionBlock.Age);
                return;
            }
            if(!SexTraits.CanGestate(_controller.Genome,_controller.Evaluation))
            {_mateWaitTimer=0;_maintenanceWait=0;return;}

            // ★ 核心修改：根据体型计算所需营养和时间
            float size = 1f;
            // ★ 适配：实际扣款与提前储粮采用同一体型下限，微型实体不会准备不足的繁殖预算。
            if (stats.TryGet("size", out var s)) size = Mathf.Max(Ecology.EcologyBalanceSettings.Current.minimumReproductionSize, s);
            float requiredNutrient = MultipleBirthPolicy.RequiredReserve(_controller, _settings.nutrientCost, size);
            // ★ 适配：超过维持目标只延长新孕育的间隔；玩家操控实体不受人口维持限流阻断。
            bool isControlled=ActiveSimulationBatch.Read<EntityManualControl>(_controller)?.IsControlled==true;
            bool maintenanceReady=isControlled||PopulationMaintenance.BreedingReady(_controller,ref _maintenanceWait,dt);

            // ★ 适配：繁殖按同一份表达状态行动，不在每个模拟子步重复定位状态。
            var repState = _controller.GetEvaluation(_gene)?.State;
            // ★ 新增：无实体微生物分裂繁殖固定无性，不需要自身储粮，直接消耗所附着宿主的储备粮 (storedNutrient)。
            bool forceAsexual=MicroorganismGeneLogic.IsMicroorganism(_controller);
            if (forceAsexual)
            {
                if (!Ecology.ColonyContinuityPriority.CanSpawn(_controller)) return;
                if (!maintenanceReady) return;
                if (!TryConsumeHostReserveForMicrobe(requiredNutrient, out _))
                {
                    Ecology.EcologyDiagnostics.Blocked(Ecology.EcologyDiagnostics.ReproductionBlock.Reserve);
                    return;
                }
                StartGestation(stats, null, size, false);
                return;
            }
            bool sexual=repState?.StateId=="sexual";
            // ★ 新增：玩家操控实体允许自动将富余当前营养转入繁殖储备，避免饱腹却无法触发繁殖。
            if(isControlled)TryTopUpStoredFromNutrient(stats,requiredNutrient);
            // ★ 适配：有性繁殖能耗合理分摊（母方 0.70x + 父方 0.30x = 1.0x），解决原先双方各扣 1.0x（总 2.0x）导致动物极难攒够双份储粮的问题。
            float selfRequired=sexual?requiredNutrient*0.70f:requiredNutrient;
            float partnerRequired=requiredNutrient*0.30f;
            // ★ 修复（防Bug回归）：只有孤雌分支需要在缺粮时继续观察配偶；普通繁殖保留先查储备，避免成百实体无效物理扫描。
            if(!ParthenogenesisCondition.Enabled(_controller)&&(!stats.TryGet("storedNutrient",out float available)||available<selfRequired))
            {Ecology.EcologyDiagnostics.Blocked(Ecology.EcologyDiagnostics.ReproductionBlock.Reserve);if(!isControlled)_idleCheckTimer=0.5f;return;}
            var mate=sexual?FindMate(partnerRequired):null;
            // ★ 新增：成年无配偶等待独立于储粮积累；超时只免除配偶要求，不能绕过营养预算和数量上限。
            bool parthenogenetic=ParthenogenesisCondition.Advance(_controller,ref _mateWaitTimer,!sexual||mate!=null,dt);
            if(sexual&&mate==null&&!parthenogenetic){Ecology.EcologyDiagnostics.Blocked(Ecology.EcologyDiagnostics.ReproductionBlock.Mate);return;}
            if(!Ecology.ColonyContinuityPriority.CanSpawn(_controller)){if(!isControlled)_idleCheckTimer=1.0f;return;}

            float finalSelfCost=(sexual&&!parthenogenetic)?selfRequired:requiredNutrient;
            // ★ 检查条件：必须是储存营养 (storedNutrient) 足够
            if (!stats.TryGet("storedNutrient", out var stored) || stored < finalSelfCost)
            {
                // ★ 适配：条件不足合并诊断，避免幼体数量和模拟倍率放大逐实体日志。
                Ecology.EcologyDiagnostics.Blocked(Ecology.EcologyDiagnostics.ReproductionBlock.Reserve);
                return;
            }
            if(!maintenanceReady)return;

            if (forceAsexual || (repState != null && (repState.StateId == "asexual"||parthenogenetic)))
            {
                // ★ 修复（防Bug回归）：无性孕育同样消耗储存营养，不能零成本无限生产。
                stats.Modify("storedNutrient",-requiredNutrient);
                StartGestation(stats, null, size,parthenogenetic);
            }
            else if (repState != null && repState.StateId == "sexual")
            {
                if (mate != null)
                {
                    var mateStats = mate.GetComponent<EntityStats>();
                    if (mateStats != null && mateStats.TryGet("storedNutrient", out var mateStored) && mateStored >= partnerRequired)
                    {
                        // 双方按 0.70x / 0.30x 分摊储存营养
                        stats.Modify("storedNutrient", -selfRequired);
                        mateStats.Modify("storedNutrient", -partnerRequired);

                        var mateGeneCtrl = mate.GetComponent<EntityGeneController>();
                        StartGestation(stats, mateGeneCtrl.Genome, size);
                    }
                }
            }
        }

        private bool TryConsumeHostReserveForMicrobe(float requiredNutrient, out string failReason)
        {
            failReason = "微生物需先附着宿主才可消耗宿主储备粮分裂繁殖";
            var parasite = DarwinPark.Core.OptionalComponent.Read<Ecology.HostParasitismBehavior>(_controller);
            var host = parasite?.Host;
            if (host == null || !Ecology.EcologyQueries.Alive(host)) return false;

            var hostStats = host.GetComponent<EntityStats>();
            float protectedStored = parasite.ActiveDisease != null ? parasite.ActiveDisease.hostProtectedStoredNutrient : 0f;
            if (hostStats == null || !hostStats.TryGet("storedNutrient", out float hostStored) || hostStored - protectedStored < requiredNutrient)
            {
                failReason = $"宿主储备粮不足（可用 {Mathf.Max(0f, (hostStats != null && hostStats.TryGet("storedNutrient", out float hs) ? hs : 0f) - protectedStored):F1} / 需要 {requiredNutrient:F1}）";
                return false;
            }

            hostStats.Modify("storedNutrient", -requiredNutrient, false);
            failReason = "";
            return true;
        }

        private static void TryTopUpStoredFromNutrient(EntityStats stats, float requiredNutrient)
        {
            if (stats == null) return;
            stats.TryGet("storedNutrient", out float stored);
            if (stored >= requiredNutrient) return;
            if (!stats.TryGet("nutrient", out float nutrient)) return;
            float surplus = Mathf.Max(0f, nutrient - 15f);
            float need = requiredNutrient - stored;
            float transfer = Mathf.Min(surplus, need);
            if (transfer > 0.01f)
            {
                stats.Modify("nutrient", -transfer, false);
                stats.Modify("storedNutrient", transfer, false);
            }
        }

        /// <summary>
        /// ★ 新增：玩家操控实体按 R 键主动尝试繁殖（支持无性、孤雌、有性雌性及有性雄性主动向附近雌性求偶受孕）。
        /// </summary>
        public static bool TryManualReproduce(EntityGeneController genes, out string feedback)
        {
            feedback = "当前实体不具备繁殖能力";
            if (genes == null || DarwinPark.Core.WorldAuthority.IsReplica) return false;
            var logic = GeneBehaviorAuthority.Primary<ReproductionGeneLogic>(genes);
            if (logic == null) return false;
            return logic.TryManualReproduceInternal(out feedback);
        }

        private bool TryManualReproduceInternal(out string feedback)
        {
            feedback = "无法繁殖";
            var stats = _controller.GetComponent<EntityStats>();
            if (stats == null) return false;
            if (Ecology.EntityDiseaseHost.Read(_controller)?.BlocksReproduction == true) { feedback = "寄生状态阻断了繁殖"; return false; }
            if (Ecology.AntColonyReproduction.BlocksOrdinary(_controller)) { feedback = "当前蚁群分工不可普通繁殖"; return false; }
            if (_cooldownTimer > 0) { feedback = $"产后休养中，还需 {(_cooldownTimer / _settings.secondsPerDay):F0} 天"; return false; }
            if (_controller.IsGestating) { feedback = $"正在孕育中，剩余 {(_gestationTimer / _settings.secondsPerDay):F0} 天"; return false; }
            if (_controller.CurrentAge != AgeState.Adult) { feedback = "需达到成年阶段才可繁殖"; return false; }
            if (!EntityPopulationLimit.CanSpawn) { feedback = "世界实体总数已达上限"; return false; }

            float size = 1f;
            if (stats.TryGet("size", out var s)) size = Mathf.Max(Ecology.EcologyBalanceSettings.Current.minimumReproductionSize, s);
            float requiredNutrient = MultipleBirthPolicy.RequiredReserve(_controller, _settings.nutrientCost, size);

            var repState = _controller.GetEvaluation(_gene)?.State;
            bool forceAsexual = MicroorganismGeneLogic.IsMicroorganism(_controller);
            if (forceAsexual)
            {
                if (!TryConsumeHostReserveForMicrobe(requiredNutrient, out feedback)) return false;
                StartGestation(stats, null, size, false);
                feedback = "已消耗宿主储备粮开始微生物分裂繁殖！";
                return true;
            }

            TryTopUpStoredFromNutrient(stats, requiredNutrient);
            if (!stats.TryGet("storedNutrient", out float stored) || stored < requiredNutrient)
            {
                feedback = $"营养储备不足（当前 {stored:F0} / 需要 {requiredNutrient:F0}）";
                return false;
            }

            bool sexual = repState?.StateId == "sexual";

            if (!sexual || ParthenogenesisCondition.Enabled(_controller))
            {
                stats.Modify("storedNutrient", -requiredNutrient, false);
                StartGestation(stats, null, size, !forceAsexual && sexual);
                feedback = "已开始无性/孤雌孕育！";
                return true;
            }

            // 有性繁殖：若自身为雄性（不可孕育），主动寻找附近成年雌性并使其受孕
            if (!SexTraits.CanGestate(_controller.Genome, _controller.Evaluation))
            {
                float radius = Mathf.Max(12f, _settings.mateSearchRadius * 1.5f);
                var selfEntity = _controller.GetComponent<DarwinEntity>();
                DarwinEntity bestFemale = null;
                float bestDistSq = radius * radius;
                foreach (var candidate in EntityRegistry.All)
                {
                    if (candidate == null || candidate == selfEntity || !Ecology.EcologyQueries.Alive(candidate)) continue;
                    var cg = candidate.Genes;
                    if (cg == null || cg.CurrentAge != AgeState.Adult || cg.IsGestating) continue;
                    if (!SexTraits.CanGestate(cg.Genome, cg.Evaluation)) continue;
                    var fLogic = GeneBehaviorAuthority.Primary<ReproductionGeneLogic>(cg);
                    if (fLogic == null || fLogic._cooldownTimer > 0) continue;
                    float dSq = (candidate.transform.position - _controller.transform.position).sqrMagnitude;
                    if (dSq < bestDistSq) { bestDistSq = dSq; bestFemale = candidate; }
                }
                if (bestFemale == null) { feedback = "附近未找到可受孕的成年雌性配偶"; return false; }

                var fStats = bestFemale.GetComponent<EntityStats>();
                var fLogicTarget = GeneBehaviorAuthority.Primary<ReproductionGeneLogic>(bestFemale.Genes);
                if (fStats == null || fLogicTarget == null) { feedback = "配偶状态异常"; return false; }

                stats.Modify("storedNutrient", -requiredNutrient, false);
                if (selfEntity != null && selfEntity.HasTrait("survival_lineage"))
                    bestFemale.EnableTrait("survival_lineage");
                float fSize = fStats.TryGet("size", out var fs) ? Mathf.Max(Ecology.EcologyBalanceSettings.Current.minimumReproductionSize, fs) : 1f;
                fLogicTarget.StartGestation(fStats, _controller.Genome, fSize, false);
                feedback = $"已与「{bestFemale.DisplayName}」交配，配偶开始孕育！";
                return true;
            }

            // 自身可孕育的有性个体：寻找附近成年配偶
            var mate = _mateCoordinates.Find(_controller, Mathf.Max(12f, _settings.mateSearchRadius * 1.5f), 0f);
            if (mate == null) { feedback = "附近未找到合适配偶"; return false; }
            var mateGene = mate.GetComponent<EntityGeneController>();
            if (mateGene == null) { feedback = "附近配偶基因无效"; return false; }

            stats.Modify("storedNutrient", -requiredNutrient, false);
            StartGestation(stats, mateGene.Genome, size, false);
            feedback = $"已与「{mate.DisplayName}」完成配对，开始孕育！";
            return true;
        }

        private void StartGestation(EntityStats stats, Genome partnerGenome, float size,bool parthenogenetic=false)
        {
            _litter=MultipleBirthPolicy.Begin(_controller);
            _partnerGenome = partnerGenome;
            _parthenogenetic=parthenogenetic;_mateWaitTimer=0;
            _maintenanceWait=0;
            _deliveryRetry=0;

            // ★ 适配：卵生类实体取消母体孕育状态，直接产下携带防御与营养属性的独立卵实体并进入产后冷却。
            bool isOviparous = Ecology.EcologyQueries.Active(_controller, Ecology.EcologySettings.Load().oviparousGene) != null;
            if (isOviparous)
            {
                _controller.IsGestating = false;
                _gestationTimer = 0f;
                if (MultipleBirthPolicy.Deliver(ref _litter, SpawnOffspring, () => stats.Modify("nutrient", -Ecology.EcologyBalanceSettings.Current.birthFoodCost)))
                {
                    _cooldownTimer = Ecology.EcologyReproductionTiming.CooldownSeconds(_controller);
                    _litter = null;
                    _partnerGenome = null;
                    _parthenogenetic = false;
                }
                else
                {
                    _controller.IsGestating = true; // 仅当空间暂满时等待重试产卵
                }
                _controller.Recalculate();
                return;
            }

            _controller.IsGestating = true;
            _gestationTimer=CalculateGestationTime(size);

            if (EntityRegistry.All.Count <= 120)
            {
                string mode = parthenogenetic?"孤雌生殖":partnerGenome == null ? "无性繁殖" : "有性繁殖";
                Debug.Log($"[繁殖] {_controller.gameObject.name} 开始{mode}！预计需要 {(_gestationTimer / _settings.secondsPerDay):F0} 天。");
            }
            _controller.Recalculate();
        }

        // ★ 修复（防Bug回归）：体型/生长影响仍保留，但总孕育时长必须处于配置的15～360个游戏日。
        public float CalculateGestationTime(float size)
        {
            // ★ 修复（防Bug回归）：原计时读取遗传原值，基因抑制对繁殖周期没有效果。
            return Ecology.EcologyReproductionTiming.GestationSeconds(_controller,size);
        }

        private DarwinEntity FindMate(float requiredNutrient)
        {
            // ★ 适配：配偶改用全局坐标，不依赖物理碰撞体和每小步OverlapSphere分配。
            return _mateCoordinates.Find(_controller,_settings.mateSearchRadius,requiredNutrient);
        }

        private bool SpawnOffspring()
        {
            bool hasAction=_controller.Evaluation.Genes.Exists(g=>g.IsActive && _controller.GetLogic(g.Gene) is LocomotionGeneLogic);
            // ★ 修复（防Bug回归）：地表定位会命中水底，无法水下呼吸的亲本应等待可用陆地点；无实体微生物按宿主周围直接散播。
            bool isMicrobe=MicroorganismGeneLogic.IsMicroorganism(_controller);
            bool isSessilePlant=_controller.Capabilities.IsSessilePlant;
            Vector3 spawnPos;
            bool placed=isMicrobe
                ? OffspringPlacement.TryGetMicroorganismPosition(_controller.transform.position,out spawnPos)
                : isSessilePlant
                    ? (Ecology.PlantSeedDispersal.TrySampleSeedLandingPosition(_controller,out spawnPos)
                       || OffspringPlacement.TryGetPosition(_controller.transform.position,true,out spawnPos,SpawnHabitatRegistry.Resolve(_controller.Evaluation)))
                    : OffspringPlacement.TryGetPosition(_controller.transform.position,_partnerGenome==null && !hasAction,out spawnPos,SpawnHabitatRegistry.Resolve(_controller.Evaluation));
            if(DarwinEntity.Spawner==null || !placed)return false;
            // ★ 修复（防Bug回归）：陆生固着植物幼苗兜底落点同样校验岸线安全缓冲，杜绝海岸新芽出生即溺亡。
            if(isSessilePlant&&_controller.Capabilities.WaterBreathing<=0f)
            {
                var planet=Ecology.EcologyQueries.Planet;
                if(planet!=null&&planet.Data?.Navigation!=null)
                {
                    // ★ 修复（v14 沿岸植物高频溺亡根因）：提升陆生固着植物幼苗水位安全高度（+1.2m）与岸线缓冲（2.2m）。
                    if(planet.IsSubmerged(spawnPos)||(spawnPos-planet.transform.position).magnitude<=planet.LocalWaterRadius(spawnPos)+1.2f)return false;
                    Vector3 localDir=planet.transform.InverseTransformPoint(spawnPos).normalized;
                    if(!Ecology.EntityWaterNavigation.HasSafeShoreBuffer(planet.Data.Navigation,localDir,2.2f))return false;
                }
            }
            // ★ 新增：遗传形体、离散模式和部位参数随基因一起复制，不能出生时退回默认身体。
            var childGenome=Genome.Copy(_controller.Genome);
            for(int i=0;i<childGenome.Genes.Count;i++)
            {
                var copy=childGenome.Genes[i];var original=_controller.Genome.Genes[i];copy.OriginInstanceId=original.InstanceId;
                var partnerGene=_partnerGenome?.Genes.Find(g=>g.DefinitionId==original.DefinitionId);
                if(partnerGene!=null){copy.Value=(original.Value+partnerGene.Value)*.5f;}
            }

            if (DarwinEntity.Spawner != null)
            {
                // ★ 适配：卵生后代的孵化状态独立于母体孕育，不会把卵直接当作已出生幼体。
                if(!Ecology.EcologyReproduction.Spawn(_controller,childGenome,spawnPos,_partnerGenome!=null))return false;
            }
            if (EntityRegistry.All.Count <= 120)
                Debug.Log($"[繁殖] {_controller.gameObject.name} 孕育完成，产下了后代！");

            // ★ 修复（防Bug回归）：生产不属于生命阶段切换，不再偷偷改写亲本生长基因。
            return true;
        }

        public string GetTooltipInfo()
        {
            if (_cooldownTimer > 0) return $"产后休养中: {(_cooldownTimer / _settings.secondsPerDay):F0} 天";
            if (_controller.IsGestating)
            {
                string mode = _parthenogenetic?"孤雌孕育":_partnerGenome == null ? "无性孕育" : "有性孕育";
                return $"<color=#FF6B6B>{mode}中（待出生 {_litter?.remaining??1} / {_litter?.planned??1}）: {(_gestationTimer / _settings.secondsPerDay):F0} 天</color>";
            }
            if(ParthenogenesisCondition.Enabled(_controller)&&_controller.CurrentAge==AgeState.Adult)return $"等待合适配偶: {_mateWaitTimer/_settings.secondsPerDay:F1} / {ParthenogenesisCondition.WaitSeconds/_settings.secondsPerDay:F1} 天（超时尝试孤雌孕育，需储粮）";
            return "状态: 待机（需成年且储存营养充足）";
        }
    }
    // ★ 新增：普通实体与王后使用同一连续等待规则，副本/暂停不推进，找到配偶或离开成年阶段清零。
    public static class ParthenogenesisCondition
    {
        public static float WaitSeconds=>DarwinPark.Core.GameplayTuning.Current.parthenogenesisWaitDays*LifeCycleSettings.Load().secondsPerDay;
        public static bool Enabled(EntityGeneController genes)=>Ecology.EcologyQueries.Active(genes,ParthenogenesisEvolutionUpgrade.GeneId)!=null;
        public static bool Advance(EntityGeneController genes,ref float elapsed,bool hasMate,float dt)
        {
            if(genes.CurrentAge!=AgeState.Adult||genes.IsGestating||!Enabled(genes)||hasMate){elapsed=0;return false;}
            if(dt<=0||DarwinPark.Core.WorldAuthority.IsReplica)return false;
            elapsed=Mathf.Min(WaitSeconds,elapsed+dt);return elapsed>=WaitSeconds;
        }
    }
}
