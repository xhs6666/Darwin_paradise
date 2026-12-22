using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities.Stats
{
    public class EntityStats : MonoBehaviour
    {
        // ★ 新增：实际属性/容量变化使补给决策立即失效，不逐次重新读取多份字典。
        public event System.Action<Renderer, Color> RenderTintChanged;
        public long ValueRevision {get;private set;}
        // ★ 架构优化（2000 实体零字典化）：6 个内置高频核心属性改用固定数组存储，常规实体零 Dictionary 分配且 O(1) 无哈希直读；自定义扩展属性按需懒创建。
        private const int IdxHealth = 0, IdxNutrient = 1, IdxStoredNutrient = 2, IdxGrowth = 3, IdxAging = 4, IdxSize = 5, CoreStatCount = 6;
        private static readonly string[] CoreNames = { "health", "nutrient", "storedNutrient", "growth", "aging", "size" };
        private readonly float[] _coreValues = { 100f, 10f, 0f, 0f, 0f, 1.0f };
        private readonly float[] _coreMax = { 100f, 10f, 100f, 100f, 100f, 10.0f };
        // ★ 新增（Phase B 五维营养零 GC 存储）：x=生殖果糖(Fruit), y=动物蛋白(Protein), z=矿质钙磷(Mineral), w=植化免疫素(Phyto)，范围 0~100。
        private Vector4 _specialNutrients = new Vector4(55f, 55f, 55f, 55f);
        private byte _nutrientGateMask;

        public Vector4 SpecialNutrients => _specialNutrients;
        public byte NutrientGateMask => _nutrientGateMask;
        public bool HasNutrientDeficit(byte flag) => (_nutrientGateMask & flag) != 0;

        /// <summary>按被食部件的 4 维特殊营养产出配方补充特殊营养（零 GC）；高果糖时额外小幅反哺繁殖储备。</summary>
        public void FeedSpecial(Vector4 yieldProfile, float amount)
        {
            if (amount <= 0f) return;
            float scale = amount * 2.2f;
            _specialNutrients.x = Mathf.Clamp(_specialNutrients.x + yieldProfile.x * scale, 0f, 100f);
            _specialNutrients.y = Mathf.Clamp(_specialNutrients.y + yieldProfile.y * scale, 0f, 100f);
            _specialNutrients.z = Mathf.Clamp(_specialNutrients.z + yieldProfile.z * scale, 0f, 100f);
            _specialNutrients.w = Mathf.Clamp(_specialNutrients.w + yieldProfile.w * scale, 0f, 100f);
            RefreshNutrientGateMask();
        }

        internal void CommitSpecialNutrients(Vector4 updated, byte gateMask)
        {
            _specialNutrients = updated;
            _nutrientGateMask = gateMask;
        }

        public void DecaySpecialNutrients(float dt)
        {
            if (dt <= 0f) return;
            // 极温和衰减（每 100 秒约消耗 3.5 点，避免高频断粮焦虑，仅在长期单食时触发缺口与轮食）
            float d = 0.035f * dt;
            _specialNutrients.x = Mathf.Max(0f, _specialNutrients.x - d);
            _specialNutrients.y = Mathf.Max(0f, _specialNutrients.y - d);
            _specialNutrients.z = Mathf.Max(0f, _specialNutrients.z - d * 0.8f);
            _specialNutrients.w = Mathf.Max(0f, _specialNutrients.w - d * 0.9f);
            RefreshNutrientGateMask();
        }

        private void RefreshNutrientGateMask()
        {
            byte m = 0;
            if (_specialNutrients.x < 20f) m |= Genetics.NutrientGateFlags.LowFruit;
            if (_specialNutrients.y < 20f) m |= Genetics.NutrientGateFlags.LowProtein;
            if (_specialNutrients.z < 20f) m |= Genetics.NutrientGateFlags.LowMineral;
            if (_specialNutrients.w < 20f) m |= Genetics.NutrientGateFlags.LowPhyto;
            _nutrientGateMask = m;
        }
        private Dictionary<string, float> _extraStats;
        private Dictionary<string, float> _extraMaxStats;

        private static int CoreIndex(string id)
        {
            if (string.IsNullOrEmpty(id)) return -1;
            switch (id[0])
            {
                case 'h': return id == "health" ? IdxHealth : -1;
                case 'n': return id == "nutrient" ? IdxNutrient : -1;
                case 's': return id == "size" ? IdxSize : (id == "storedNutrient" ? IdxStoredNutrient : -1);
                case 'g': return id == "growth" ? IdxGrowth : -1;
                case 'a': return id == "aging" ? IdxAging : -1;
                default: return -1;
            }
        }

        // ★ 新增：用于控制受击闪烁的协程与颜色记录
        private Coroutine _flashCoroutine;
        private Dictionary<Renderer, Color[]> _rendererOriginalColors = new();
        private bool _isFlashing = false;
        private Ecology.PopulationBehavior _population;
        private bool _appliedSync,_appliedFlash;
        private Color _appliedColor;
        private MaterialPropertyBlock _colorBlock;
        private long _lastAppearanceDisplayRevision = -1;
        private string _lastAppearanceGroup;
        private bool _appearanceDirty = true;

        private void Awake()
        {
            // ★ 修复（防Bug回归）：属性块包含原生资源，必须在主线程Awake创建，不能放进组件字段初始化。
            _colorBlock=new MaterialPropertyBlock();
            _coreValues[IdxHealth] = 100f; _coreMax[IdxHealth] = 100f;
            _coreValues[IdxNutrient] = 10f; _coreMax[IdxNutrient] = 10f;
            _coreValues[IdxStoredNutrient] = 0f; _coreMax[IdxStoredNutrient] = 100f;
            _coreValues[IdxGrowth] = 0f; _coreMax[IdxGrowth] = 100f;
            _coreValues[IdxAging] = 0f; _coreMax[IdxAging] = 100f;
            _coreValues[IdxSize] = 1.0f; _coreMax[IdxSize] = 10.0f;
        }

        private void Start()
        {
            // ★ 记录实体原本的材质颜色
            var renderers = GetComponentsInChildren<Renderer>(true);
            foreach (var r in renderers)
            {
                // ★ 修复（防Bug回归）：成员环、收藏线及资源标记有自己的颜色，不属于实体身体。
                if(r is not MeshRenderer&&r is not SkinnedMeshRenderer)continue;
                // ★ 修复（防Bug回归）：记录颜色无需实例化材质；数百静止个体原来在Start就破坏了材质共享。
                var materials=r.sharedMaterials;
                if (materials.Length>0&&materials[0]!=null)
                {
                    // ★ 修复：挂接 EntityBodyView 的实体由顶点色与 _bodyColor 表达真实色彩，其 _BaseColor 乘法叠色基线必须为 Color.white，
                    // 避免在 EntityBodyView 替换材质前误捕获预制体默认灰材质导致植物受击/刷新后变灰，误导为已死亡。
                    bool hasBodyView = GetComponent("EntityBodyView") != null;
                    // 受击时才创建独立材质，静止且未受击的个体继续共享资源
                    Color[] colors = new Color[materials.Length];
                    for (int i = 0; i < materials.Length; i++)
                    {
                        if (hasBodyView)
                        {
                            colors[i] = Color.white;
                            continue;
                        }
                        r.GetPropertyBlock(_colorBlock,i);if(_colorBlock.isEmpty)r.GetPropertyBlock(_colorBlock);
                        // ★ 修复（防Bug回归）：部件着色器没有_Color；先查实际属性，避免每次出生报错并破坏部件固有颜色。
                        colors[i] = _colorBlock.HasColor("_BaseColor")?_colorBlock.GetColor("_BaseColor"):_colorBlock.HasColor("_Color")?_colorBlock.GetColor("_Color"):materials[i]!=null&&materials[i].HasProperty("_BaseColor")?materials[i].GetColor("_BaseColor"):materials[i]!=null&&materials[i].HasProperty("_Color")?materials[i].GetColor("_Color"):Color.white;
                    }
                    _rendererOriginalColors[r] = colors;
                }
            }
            _appearanceDirty=true;
            RefreshAppearance();
        }

        private void OnEnable() => Simulation.EntityCoreTickBatch.Register(this);

        // ★ 架构优化：移出逐实体 LateUpdate()，仅在种群着色版本或群组归属变动时由 EntityCoreTickBatch 统一触发。
        internal void RefreshAppearanceIfNeeded(long displayRevision)
        {
            if(_population==null)_population=DarwinPark.Core.OptionalComponent.Read<Ecology.PopulationBehavior>(this);
            string group=_population!=null?_population.GroupId:null;
            if(!_appearanceDirty&&!_isFlashing&&_lastAppearanceDisplayRevision==displayRevision&&string.Equals(_lastAppearanceGroup,group,System.StringComparison.Ordinal))return;
            RefreshAppearance();
        }
        private void RefreshAppearance()
        {
            if(_population==null)_population=DarwinPark.Core.OptionalComponent.Read<Ecology.PopulationBehavior>(this);
            _lastAppearanceDisplayRevision=Ecology.PopulationArchive.DisplayRevision;
            _lastAppearanceGroup=_population!=null?_population.GroupId:null;
            _appearanceDirty=false;
            bool sync=_population!=null&&_population.Active&&Ecology.PopulationArchive.Find(_population.GroupId)?.syncEntityColor==true;
            Color color=sync?Ecology.ColonyAppearance.ColorFor(_population.GroupId):Color.white;
            if(sync==_appliedSync&&_isFlashing==_appliedFlash&&(!sync||color==_appliedColor))return;
            _appliedSync=sync;_appliedFlash=_isFlashing;_appliedColor=color;
            foreach(var pair in _rendererOriginalColors)
            {
                if(pair.Key==null)continue;
                for(int i=0;i<pair.Value.Length;i++)
                {
                    Color body=_isFlashing?Color.red:sync?color:pair.Value[i];body.a=pair.Value[i].a;
                    // ★ 修复（防Bug回归）：逐实体/材质槽属性块保留其他属性，避免改写共享材质或每次受击实例化材质。
                    // ★ 修复（防Bug回归）：单材质部件使用同一个属性块，不能让材质槽副本遮盖后来更新的远景/身体颜色。
                    if(pair.Value.Length==1)pair.Key.GetPropertyBlock(_colorBlock);else pair.Key.GetPropertyBlock(_colorBlock,i);
                    var material=pair.Key.sharedMaterial;
                    bool hasBaseColor=material!=null&&material.HasProperty("_BaseColor");
                    if(hasBaseColor)_colorBlock.SetColor("_BaseColor",body);
                    if(material!=null&&material.HasProperty("_Color"))_colorBlock.SetColor("_Color",body);
                    if(pair.Value.Length==1)
                    {
                        pair.Key.SetPropertyBlock(_colorBlock);
                        if(hasBaseColor)RenderTintChanged?.Invoke(pair.Key,body);
                    }
                    else pair.Key.SetPropertyBlock(_colorBlock,i);
                }
            }
        }
        private void OnDisable()
        {
            Simulation.EntityCoreTickBatch.Unregister(this);
            if(_flashCoroutine!=null)StopCoroutine(_flashCoroutine);_flashCoroutine=null;_isFlashing=false;
            RestoreColor();
        }

        // ★ 适配：数值与上限成对持久化，恢复时不触发受击闪烁或进食副作用。
        public List<DarwinPark.Entities.StatSaveValue> CaptureValues()
        {
            var values = new List<DarwinPark.Entities.StatSaveValue>(CoreStatCount + (_extraStats?.Count ?? 0));
            for (int i = 0; i < CoreStatCount; i++)
                values.Add(new DarwinPark.Entities.StatSaveValue { id = CoreNames[i], value = _coreValues[i], max = _coreMax[i] });
            if (_extraStats != null)
            {
                foreach (var pair in _extraStats)
                    values.Add(new DarwinPark.Entities.StatSaveValue { id = pair.Key, value = pair.Value, max = _extraMaxStats != null && _extraMaxStats.TryGetValue(pair.Key, out var max) ? max : 100f });
            }
            return values;
        }
        public void RestoreValues(List<DarwinPark.Entities.StatSaveValue> values)
        {
            for (int i = 0; i < values.Count; i++)
            {
                var v = values[i];
                int idx = CoreIndex(v.id);
                if (idx >= 0) { _coreValues[idx] = v.value; _coreMax[idx] = v.max; }
                else
                {
                    _extraStats ??= new Dictionary<string, float>();
                    _extraMaxStats ??= new Dictionary<string, float>();
                    _extraStats[v.id] = v.value;
                    _extraMaxStats[v.id] = v.max;
                }
            }
            ValueRevision++;
            Ecology.EntityNeighborhood.Changed(GetComponent<EntityGeneController>());
        }
        public bool TryGet(string id, out float value)
        {
            int idx = CoreIndex(id);
            if (idx >= 0) { value = _coreValues[idx]; return true; }
            if (_extraStats != null && _extraStats.TryGetValue(id, out value)) return true;
            value = 0f; return false;
        }
        public bool TryGetMaximum(string id, out float value)
        {
            int idx = CoreIndex(id);
            if (idx >= 0) { value = _coreMax[idx]; return true; }
            if (_extraMaxStats != null && _extraMaxStats.TryGetValue(id, out value)) return true;
            value = 0f; return false;
        }
        // ★ 适配：稳定扣粮直接共享固定数组槽，零字典查找。
        internal bool TryAdvanceLinearMetabolism(float cost,bool multipleSteps)
        {
            float food = _coreValues[IdxNutrient];
            float health = _coreValues[IdxHealth];
            if(!(cost>=0)||!(health>0))return false;
            float after=food-cost;
            if(!(after>4)||health<100&&(multipleSteps||after>5)||!(food<=_coreMax[IdxNutrient]))return false;
            if(food!=after){_coreValues[IdxNutrient]=after;ValueRevision++;}
            return true;
        }
        // ★ 适配：营养转移只需当前空位，O(1) 数组直读。
        public float CapacityRemaining(string id)
        {
            int idx = CoreIndex(id);
            if (idx >= 0) return Mathf.Max(0f, _coreMax[idx] - _coreValues[idx]);
            return _extraStats != null && _extraMaxStats != null && _extraStats.TryGetValue(id, out float value) && _extraMaxStats.TryGetValue(id, out float maximum) ? Mathf.Max(0f, maximum - value) : 0f;
        }

        /// <summary>★ 新增：进食先补饱食度，溢出进入储存；猎食收益不因饱食度上限而丢失。</summary>
        public void Feed(float amount)
        {
            if (amount <= 0) return;
            float before = _coreValues[IdxNutrient];
            float maximum = _coreMax[IdxNutrient];
            float after = Mathf.Clamp(before + amount, 0f, maximum);
            _coreValues[IdxNutrient] = after;
            if (after != before) ValueRevision++;
            float overflow = Mathf.Max(0f, amount - (after - before));
            if (overflow > 0f) Modify("storedNutrient", overflow);
        }

        public void Modify(string id, float delta)
        {
            Modify(id, delta, true);
        }

        // ★ 适配：环境持续伤害每帧都会调用，关闭闪烁避免实体长期变红；
        // 捕食/饥饿等瞬时伤害仍走原来的闪烁路径。
        public void Modify(string id, float delta, bool playHitFlash)
        {
            int idx = CoreIndex(id);
            if (idx >= 0)
            {
                float before = _coreValues[idx];
                float max = _coreMax[idx];
                if (idx == IdxHealth && delta < 0f) Simulation.EntityWorkScheduler.Wake(GetComponent<EntityGeneController>());
                float after = Mathf.Clamp(before + delta, 0f, max);
                _coreValues[idx] = after;
                if (after != before) ValueRevision++;
                if (idx == IdxHealth && (before > 0f) != (after > 0f))
                {
                    Ecology.EntityNeighborhood.Changed(GetComponent<EntityGeneController>());
                    if (_population == null) _population = DarwinPark.Core.OptionalComponent.Read<Ecology.PopulationBehavior>(this);
                    _population?.RefreshGroupIndex();
                }
                if (playHitFlash && idx == IdxHealth && delta < 0f)
                    PlayHitFlash();
                return;
            }
            if (_extraStats != null && _extraStats.TryGetValue(id, out float extBefore))
            {
                float max = _extraMaxStats != null && _extraMaxStats.TryGetValue(id, out var maximum) ? maximum : 100f;
                float after = Mathf.Clamp(extBefore + delta, 0f, max);
                _extraStats[id] = after;
                if (after != extBefore) ValueRevision++;
            }
        }

        public void SetMax(string id, float max)
        {
            int idx = CoreIndex(id);
            if (idx >= 0)
            {
                if (_coreMax[idx] != max) { _coreMax[idx] = max; ValueRevision++; }
                return;
            }
            if (_extraMaxStats != null && _extraMaxStats.ContainsKey(id) && _extraMaxStats[id] != max)
            {
                _extraMaxStats[id] = max;
                ValueRevision++;
            }
        }

        /// <summary>
        /// 触发受击变红闪烁
        /// </summary>
        private void PlayHitFlash()
        {
            // ★ 修复（防Bug回归）：同帧死亡后剩余代谢可能仍扣血，停用实体不能启动闪烁协程并写错误堆栈。
            if(!isActiveAndEnabled||!gameObject.activeInHierarchy)return;
            if (_isFlashing)
            {
                // 如果正在闪烁，刷新持续时间
                if (_flashCoroutine != null) StopCoroutine(_flashCoroutine);
            }

            _flashCoroutine = StartCoroutine(FlashRoutine());
        }

        private IEnumerator FlashRoutine()
        {
            _isFlashing = true;
            _appearanceDirty = true;
            RefreshAppearance(); // 变红
            yield return new WaitForSeconds(0.15f); // 红0.15秒
            RestoreColor(); // 恢复
            _isFlashing = false;
            _flashCoroutine = null;
        }

        private void RestoreColor()
        {
            _isFlashing=false;_appearanceDirty=true;RefreshAppearance();
        }
    }
}
