using DarwinPark.Core;
using DarwinPark.Entities.Logic;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities
{
    /// <summary>★ 新增：玩家行动输入的独立物理适配；AI 让出移动，仍保留重力和地表安全约束。</summary>
    [RequireComponent(typeof(EntityGeneController), typeof(Rigidbody))]
    [DefaultExecutionOrder(50)]
    public sealed class EntityManualControl : MonoBehaviour
    {
        public bool IsControlled { get; private set; }
        public bool AttackHeld { get; private set; }
        public Vector3 MoveDirection { get; private set; }
        private Rigidbody _body;
        private EntityGeneController _genes;
        private Transform _planet;
        private EntityJumpMotor _jump;
        private PlanetGravity _gravity;
        private Collider _collider;
        private DarwinPark.Entities.Vitals.EntityEnvironmentHazard _hazard;
        private Ray? _aimRay;
        private bool _attackQueued;
        private LocomotionSettings _combatSettings;
        public float aimRayDistance=200f;
        // ★ 适配：判定框扩大由可编辑游戏配置统一控制，避免旧场景组件残留小半径。
        public float aimRadius=>GameplayTuning.Current.manualAimPadding;
        public void QueueAttack(){if(CanMove && IsControlled)_attackQueued=true;}
        public bool ConsumeAttack(){bool pending=_attackQueued;_attackQueued=false;return pending;}
        public void ClearAttack(){_attackQueued=false;AttackHeld=false;}
        public void SetAim(Ray ray){_aimRay=ray;}
        public DarwinEntity GetAttackTarget()=>_aimRay.HasValue?EntityAttackAim.Pick(gameObject,_aimRay.Value,aimRayDistance,aimRadius):null;

        // ★ 修复（防Bug回归）：活动中枢可能被抑制，控制者仍可依照有效行动能力进行近战。
        internal void AdvanceAttack(float dt)
        {
            if(!IsControlled||WorldAuthority.IsReplica)return;
            // ★ 修复：玩家手动攻击冷却改用真实时间（unscaledDeltaTime），避免时间减速/高负载下冷却长达数秒导致攻击与提示间隔过大。
            float realDt=Mathf.Max(Time.unscaledDeltaTime,dt);
            _genes.AttackCooldown=Mathf.Max(0,_genes.AttackCooldown-realDt);
            if(_genes.AttackCooldown>0||(!_attackQueued&&!AttackHeld))return;
            bool freshClick=ConsumeAttack();
            if(!freshClick&&!AttackHeld)return;
            if(!CanMove||!_aimRay.HasValue)return;

            var actor=GetComponent<DarwinEntity>();
            if(actor==null||!Ecology.AntColonyCombat.AllowsOffense(actor))return;
            var tuning=GameplayTuning.Current;
            float damage=_genes.GetAttribute("attack");
            if(damage<=0)damage=tuning.manualUnarmedDamage;
            else if(GeneCapabilities.Diet(_genes)=="herbivore")damage=Mathf.Min(damage,_combatSettings.grazeDamage);
            if(damage<=0)return;

            // ★ 修复：第一人称视角下原 0.85m 表面间隙过短（贴脸才判定命中），按体型自适应扩展至自然近战距离（>=2.2m）。
            float ownSize=actor.CachedStats!=null&&actor.CachedStats.TryGet("size",out float sz)?sz:1f;
            float reach=Mathf.Max(_combatSettings.attackReach+tuning.manualAttackReachBonus,Mathf.Max(2.2f,1.4f+ownSize*0.9f));
            var target=EntityAttackAim.Pick(gameObject,_aimRay.Value,aimRayDistance,tuning.manualAimPadding,_genes,actor,_collider,reach);
            if(target==null)
            {
                // ★ 新增：玩家单次点击未命中时给出明确原因反馈（同群禁止 / 距离过远），消除静默无响应感。
                if(freshClick)
                {
                    var aimed=EntityAttackAim.Pick(gameObject,_aimRay.Value,14f,tuning.manualAimPadding);
                    if(aimed!=null)
                    {
                        if(!Ecology.AntColonyCombat.CanAttack(actor,aimed))
                            Ecology.EntityCombat.EmitPlayerFeedback("⚠ 同群成员受保护，无法直接攻击",true);
                        else
                            Ecology.EntityCombat.EmitPlayerFeedback("↗ 目标超出近战距离，请再靠近一点",false);
                    }
                }
                return;
            }
            // ★ 新增：精确采样射线命中点以支持分部位伤害（头部要害 / 护甲 / 肢体 / 储囊 / 果实）。
            Vector3? hitPoint=null;
            var targetCol=target.CachedCollider;
            if(targetCol!=null&&targetCol.Raycast(_aimRay.Value,out var rayHit,aimRayDistance+reach))
                hitPoint=rayHit.point;
            else
                hitPoint=_aimRay.Value.GetPoint(Vector3.Distance(_aimRay.Value.origin,target.transform.position));
            // ★ 修复：玩家手动近战冷却上限 0.45s，确保连击与草木采食反馈干脆即时；即使满饱食触发草木无损保护也正常进入短冷却并展示受击反馈。
            float dealt=Ecology.EntityCombat.Ensure(target.gameObject).Receive(actor,damage,hitPoint);
            _genes.AttackCooldown=Mathf.Min(_combatSettings.attackInterval,0.45f);
            if(dealt>0&&!Ecology.EcologyQueries.Alive(target))Ecology.AntColonyCombat.SettleSoldierAttack(_genes,target,true);
        }
        public bool CanMove => _genes != null && !Ecology.EcologyMotion.Immobilized(_genes) &&
            GeneCapabilities.Active(_genes, BiologySettings.Current.locomotionGene) is { } action &&
            _genes.GetLogic(action.Gene) is LocomotionGeneLogic &&
            (SwimmingSpeed > 0 || _genes.GetAttribute("moveSpeed") > 0);

        internal float SwimmingSpeed
        {
            get
            {
                if(!IsControlled||_genes?.Evaluation==null)return 0;
                float speed=_genes.GetAttribute("swimSpeed");
                if(speed>0)return EntityMovementLimits.Speed(speed);
                if(GeneCapabilities.Active(_genes,BiologySettings.Current.locomotionGene)?.State?.StateId!="swimming")return 0;
                return _genes.Evaluation.Attributes.TryGetValue("moveSpeed",out float groundSpeed)
                    ? EntityMovementLimits.Speed(groundSpeed*.6f):0;
            }
        }
        private void Awake()
        {
            _body=GetComponent<Rigidbody>();_genes=GetComponent<EntityGeneController>();
            _gravity=GetComponent<PlanetGravity>();_collider=GetComponent<Collider>();
            _hazard=GetComponent<DarwinPark.Entities.Vitals.EntityEnvironmentHazard>();
        }
        public void BeginControl(Transform planet)
        {
            Simulation.ActiveSimulationBatch.Invalidate(_genes);
            _planet=planet;_jump=GetComponent<EntityJumpMotor>();IsControlled=true;
            _combatSettings=LocomotionSettings.Load();_genes.ManualControl=this;
            if(_gravity!=null)_gravity.ManualControl=this;
            SetInput(Vector3.zero,false);
        }
        public void SetInput(Vector3 direction, bool attack)
        {
            MoveDirection = Vector3.ClampMagnitude(direction, 1); AttackHeld = attack && CanMove;
        }
        public void Release()
        {
            SetInput(Vector3.zero, false);ClearAttack(); IsControlled = false; _aimRay=null;
            if(_genes!=null&&_genes.ManualControl==this)_genes.ManualControl=null;
            if(_gravity!=null&&_gravity.ManualControl==this)_gravity.ManualControl=null;
            _jump?.Cancel();
            if (_body != null && !_body.isKinematic && _planet != null)
            {
                Vector3 up = (transform.position - _planet.position).normalized;
                _body.linearVelocity = up * Mathf.Min(0, Vector3.Dot(_body.linearVelocity,up));
            }
        }
        private void FixedUpdate()
        {
            if (!IsControlled || _planet == null || _body == null || _body.isKinematic) return;
            // ★ 适配：行动使用时钟实际交付倍率，过载补算限速不造成物理时间分离。
            float scale = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.MotionTimeScale : 1;
            if (scale <= 0) return;
            Vector3 up = (transform.position - _planet.position).normalized;
            // ★ 修复：沿真实地形法线投影移动方向并保留浅水爬坡/跳跃能力，消除朝水面走撞空气墙及落水后爬不上岸卡死的问题。
            var sample = _gravity != null ? _gravity.Grounding.ReadForAnchor(_planet) : default;
            bool underwater = _gravity != null ? sample.underwater : (_hazard?.IsSubmerged == true);
            Vector3 movePlaneNormal = (sample.hasSurface && sample.altitude <= 1.8f && Vector3.Dot(sample.normal, up) > 0.35f) ? sample.normal : up;
            Vector3 direction = CanMove ? Vector3.ProjectOnPlane(MoveDirection, movePlaneNormal).normalized * MoveDirection.magnitude : Vector3.zero;
            if (_jump == null) _jump = GetComponent<EntityJumpMotor>();
            if (underwater && sample.immersion > 1.2f) _jump?.Cancel();
            float radial = Vector3.Dot(_body.linearVelocity, up);
            float swimSpeed = SwimmingSpeed;
            float groundSpeed = _genes.GetAttribute("moveSpeed");
            float moveRate = underwater ? (swimSpeed > 0 ? swimSpeed : groundSpeed * 0.55f) : groundSpeed;
            Vector3 moveVel = direction * (moveRate * scale);
            float slopeUp = Vector3.Dot(moveVel, up);
            float vertical = underwater && swimSpeed > 0 ? radial :
                (_jump != null ? _jump.RadialVelocity(up, radial) : Mathf.Min(0, radial));
            // 贴地爬坡（含水底斜坡上岸）时允许正向上坡分量，不被水平速度归零锁死
            if (slopeUp > 0f && sample.hasSurface && sample.altitude <= 1.8f)
                vertical = Mathf.Max(vertical, slopeUp);
            Vector3 tangent = Vector3.ProjectOnPlane(moveVel, up);
            _body.linearVelocity = tangent + up * vertical;
        }
        private void OnDisable() => Release();
    }
}
