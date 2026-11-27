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
            if(!IsControlled||dt<=0||WorldAuthority.IsReplica)return;
            _genes.AttackCooldown=Mathf.Max(0,_genes.AttackCooldown-dt);
            if(_genes.AttackCooldown>0||(!_attackQueued&&!AttackHeld))return;
            if(!ConsumeAttack()&&!AttackHeld)return;
            if(!CanMove||!_aimRay.HasValue)return;

            var actor=GetComponent<DarwinEntity>();
            if(actor==null||!Ecology.AntColonyCombat.AllowsOffense(actor))return;
            var tuning=GameplayTuning.Current;
            float damage=_genes.GetAttribute("attack");
            if(damage<=0)damage=tuning.manualUnarmedDamage;
            else if(GeneCapabilities.Diet(_genes)=="herbivore")damage=Mathf.Min(damage,_combatSettings.grazeDamage);
            if(damage<=0)return;

            float reach=_combatSettings.attackReach+tuning.manualAttackReachBonus;
            var target=EntityAttackAim.Pick(gameObject,_aimRay.Value,aimRayDistance,tuning.manualAimPadding,_genes,actor,_collider,reach);
            if(target==null||Ecology.EntityCombat.Ensure(target.gameObject).Receive(actor,damage)<=0)return;
            _genes.AttackCooldown=_combatSettings.attackInterval;
            if(!Ecology.EcologyQueries.Alive(target))Ecology.AntColonyCombat.SettleSoldierAttack(_genes,target,true);
        }
        public bool CanMove => _genes != null && !Ecology.EcologyMotion.Immobilized(_genes) &&
            GeneCapabilities.Active(_genes, BiologySettings.Current.locomotionGene) is { } action &&
            _genes.GetLogic(action.Gene) is LocomotionGeneLogic &&
            (_hazard?.IsSubmerged==true ? SwimmingSpeed : _genes.GetAttribute("moveSpeed"))>0;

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
            // ★ 修复（防Bug回归）：陆地行动基因不提供游泳能力，入水后保留下沉而停止切向推进。
            bool underwater=_gravity?.Grounding.ReadForAnchor(_planet).underwater??(_hazard?.IsSubmerged==true);
            Vector3 direction = CanMove ? Vector3.ProjectOnPlane(MoveDirection,up).normalized * MoveDirection.magnitude : Vector3.zero;
            // ★ 适配：保留经过接地验证的跳跃上升速度，其余向外冲量仍被防飞天约束清除。
            if (_jump == null) _jump = GetComponent<EntityJumpMotor>();
            if(underwater) _jump?.Cancel();
            float radial = Vector3.Dot(_body.linearVelocity,up);
            // ✦ 修复（Bug回归）：手动输入也经过同一海岸守卫，不能绕过 AI 的陆地限制。
            // ★ 修复（防Bug回归）：水中手动推进读取游泳能力，避免潜水时沿用陆地速度。
            float swimSpeed = SwimmingSpeed;
            Vector3 tangent = direction * ((underwater ? swimSpeed : _genes.GetAttribute("moveSpeed")) * scale);
            if (swimSpeed <= 0)
            {
                tangent = DarwinPark.Planet.LandRoutePlan.SafeVelocity(_planet.GetComponent<DarwinPark.Planet.PlanetTerrainMeshBuilder>(), _body.position, tangent, _collider != null ? _collider.bounds.extents.magnitude : 0);
            }
            float vertical=underwater&&swimSpeed>0?radial:
                _jump != null ? _jump.RadialVelocity(up,radial) : Mathf.Min(0,radial);
            _body.linearVelocity = tangent + up*vertical;
        }
        private void OnDisable() => Release();
    }
}
