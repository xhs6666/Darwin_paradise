using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using UnityEngine;
using UnityEngine.Rendering;
namespace DarwinPark.UI
{
    // ★ 新增：所有部件合并成一个Renderer，无部件脚本/碰撞体；专服不安装该表现适配器。
    public sealed class EntityBodyView : MonoBehaviour
    {
        private EntityGeneController _genes;private MeshFilter _filter;private MeshRenderer _renderer;private Mesh _mesh;private bool _far;private Color _bodyColor;
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int BodyColor = Shader.PropertyToID("_BodyColor");
        private static readonly int FarBody = Shader.PropertyToID("_FarBody");
        private static readonly MorphologyExpression.Resolver Expression = new();
        private readonly MorphologyExpression.Cache _expressionCache = new();
        private SavedBodyComposition _savedComposition;

        internal SavedBodyComposition CaptureComposition() =>
            _genes?.Evaluation == null ? null : Expression.Capture(_genes.Genome,_genes.Evaluation,_expressionCache);

        internal void RestoreComposition(SavedBodyComposition composition) => _savedComposition = composition;
        private static PartCatalog _simplifiedCatalog;
        private static Mesh _simplifiedModel;
        private static readonly Dictionary<Mesh, (Vector3[] vertices, Vector3[] normals, int[] triangles)> ModelGeometry = new();
        private EntityStats _stats;
        private Transform _bodyTransform;
        private Color _tint = Color.white;
        private Color _hitFlashColor = Color.red;
        private float _hitFlashUntil;
        private bool _wasHitFlashing;
        private static readonly List<EntityBodyView> ActiveHitFlashes = new(32);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RegisterCombatVisualHooks()
        {
            ActiveHitFlashes.Clear();
            DarwinPark.Entities.Ecology.HitPartResolver.PartsProvider = e =>
                e != null && e.TryGetComponent<EntityBodyView>(out var view) ? view.Parts : null;
            DarwinPark.Entities.Ecology.EntityCombat.OnHitResolved -= HandleGlobalHitFlash;
            DarwinPark.Entities.Ecology.EntityCombat.OnHitResolved += HandleGlobalHitFlash;
        }

        private static void HandleGlobalHitFlash(
            DarwinEntity attacker,
            DarwinEntity victim,
            DarwinPark.Entities.Ecology.HitPartResult part,
            float actualDamage)
        {
            if (victim == null || !victim.TryGetComponent<EntityBodyView>(out var view)) return;
            Color flash = part.Zone switch
            {
                DarwinPark.Entities.Ecology.HitZone.Head => new Color(1f, 0.52f, 0.08f, 1f),
                DarwinPark.Entities.Ecology.HitZone.Armor => new Color(0.55f, 0.82f, 1f, 1f),
                DarwinPark.Entities.Ecology.HitZone.FoliageOrFruit => new Color(0.55f, 1f, 0.35f, 1f),
                _ => new Color(1f, 0.16f, 0.12f, 1f)
            };
            view.TriggerHitFlash(flash, part.IsCritical ? 0.28f : 0.22f);
        }

        public void TriggerHitFlash(Color color, float duration = 0.22f)
        {
            _hitFlashColor = color;
            _hitFlashUntil = Time.unscaledTime + duration;
            if (!_wasHitFlashing)
            {
                _wasHitFlashing = true;
                ActiveHitFlashes.Add(this);
            }
            _appearanceDirty = true;
            if (_renderer != null && !_renderer.forceRenderingOff)
            {
                _block ??= new MaterialPropertyBlock();
                _block.SetColor(BaseColor, _hitFlashColor);
                _block.SetColor(BodyColor, _bodyColor);
                _block.SetFloat(FarBody, _far ? 1f : 0f);
                _renderer.SetPropertyBlock(_block);
            }
            // ★ 阶段 C（C1 零 GC 生态微粒）：受击/啃食时写入轻量化视觉事件，由近景微粒池消费
            Entities.CoreSim.SimVisualEventQueue.Enqueue(
                transform.position,
                transform.up,
                Entities.CoreSim.SimVisualEventKind.Eat,
                _hitFlashColor,
                1f);
        }

        /// <summary>零逐实体 Update 开销：仅在有受击闪红个体时集中恢复到期闪烁。</summary>
        internal static void TickHitFlashes()
        {
            if (ActiveHitFlashes.Count == 0) return;
            float now = Time.unscaledTime;
            for (int i = ActiveHitFlashes.Count - 1; i >= 0; i--)
            {
                var v = ActiveHitFlashes[i];
                if (v == null || !v._wasHitFlashing || now >= v._hitFlashUntil)
                {
                    if (v != null)
                    {
                        v._wasHitFlashing = false;
                        if (v._renderer != null && !v._renderer.forceRenderingOff)
                        {
                            v._block ??= new MaterialPropertyBlock();
                            v._block.SetColor(BaseColor, v._tint);
                            v._block.SetColor(BodyColor, v._bodyColor);
                            v._block.SetFloat(FarBody, v._far ? 1f : 0f);
                            v._renderer.SetPropertyBlock(v._block);
                        }
                    }
                    int last = ActiveHitFlashes.Count - 1;
                    ActiveHitFlashes[i] = ActiveHitFlashes[last];
                    ActiveHitFlashes.RemoveAt(last);
                }
            }
        }
        private bool _hasTint;
        private MaterialPropertyBlock _block;private int _signature;private bool _hasSignature,_appearanceDirty;
        private sealed class MeshEntry {public Mesh mesh;public int users;public List<ExpressedPart> parts;public object catalog;}
        private static readonly List<Vector3> BuildVertices = new(512);
        private static readonly List<Vector2> BuildUv2 = new(512);
        private static readonly List<Vector3> BuildNormals = new(512);
        private static readonly List<Color> BuildColors = new(512);
        private static readonly List<int> BuildIndices = new(1024);
        private static readonly Dictionary<int,List<MeshEntry>> Meshes=new();private MeshEntry _entry;
        public static long MeshBuilds {get;private set;}public static long MeshReuses {get;private set;}
        private static readonly Dictionary<string,Mesh> Models=new();private static readonly HashSet<Mesh> OwnedModels=new();private static readonly HashSet<string> MissingModels=new();private static Material _material;
        public int PartCount {get;private set;}public IReadOnlyList<ExpressedPart> Parts {get;private set;}
        public static void Attach(DarwinEntity entity){if(entity.GetComponent<EntityBodyView>()==null)entity.gameObject.AddComponent<EntityBodyView>();}
        private void Awake()
        {
            _block = new MaterialPropertyBlock();
            _bodyTransform = transform;
            _genes = GetComponent<EntityGeneController>();
            _stats = GetComponent<EntityStats>();
            _filter = GetComponent<MeshFilter>() ?? gameObject.AddComponent<MeshFilter>();
            _renderer = GetComponent<MeshRenderer>() ?? gameObject.AddComponent<MeshRenderer>();
            _genes.OnEvaluationChanged += Dirty;
            if (_stats != null) _stats.RenderTintChanged += TintChanged;
        }
        private void OnEnable()=>BodyVisualScheduler.Register(this);
        private void Dirty(GenomeEvaluation evaluation)
        {
            using var performance = PerformanceTimings.Measure(PerformanceTimings.Area.BodyDirty);
            if (isActiveAndEnabled) BodyVisualScheduler.Enqueue(this);
        }

        private void TintChanged(Renderer renderer, Color tint)
        {
            if (renderer != _renderer) return;
            _hasTint = true;
            _tint = tint;
        }

        internal static Mesh SimplifiedModel(PartCatalog catalog)
        {
            if (_simplifiedCatalog != catalog || _simplifiedModel == null)
            {
                _simplifiedModel = Model(MorphologyRegistry.Part(catalog.simplifiedPartId));
                _simplifiedCatalog = catalog;
            }
            return _simplifiedModel;
        }
        private static Mesh Model(PartDefinition part)
        {
            if(!string.IsNullOrEmpty(part.modelResource))
            {
                string modelKey="model:"+part.modelResource;
                if(Models.TryGetValue(modelKey,out var existing)&&existing!=null)return existing;
                if(!MissingModels.Contains(part.modelResource))
                {
                    var model=Resources.Load<Mesh>(part.modelResource);
                    if(CanCombineModel(model)){Models[modelKey]=model;return model;}
                    // ★ 修复（防Bug回归）：一个模型资源异常时按基础形状装配，保留其余部件。
                    MissingModels.Add(part.modelResource);
                    Debug.LogWarning("[实体部件] 模型无法合并，使用基础形状："+part.modelResource);
                }
            }

            string primitive = OrganicPartMeshLibrary.IsOrganicPrimitive(part.primitive)
                || part.primitive=="cube"||part.primitive=="capsule"||part.primitive=="leaf_blade"||part.primitive=="herb_stem"||part.primitive=="tree_trunk"||part.primitive=="canopy_cone"||part.primitive=="canopy_cluster"
                ? part.primitive : "sphere";
            string key="primitive:"+primitive;
            if(Models.TryGetValue(key,out var mesh)&&mesh!=null)return mesh;
            if(OrganicPartMeshLibrary.TryBuild(primitive,out mesh)){OwnedModels.Add(mesh);Models[key]=mesh;return mesh;}
            if(primitive=="leaf_blade"){mesh=BuildLeafBladeMesh();OwnedModels.Add(mesh);Models[key]=mesh;return mesh;}
            if(primitive=="herb_stem"){mesh=BuildHerbStemMesh();OwnedModels.Add(mesh);Models[key]=mesh;return mesh;}
            if(primitive=="tree_trunk"){mesh=BuildTreeTrunkMesh();OwnedModels.Add(mesh);Models[key]=mesh;return mesh;}
            if(primitive=="canopy_cone"){mesh=BuildCanopyConeMesh();OwnedModels.Add(mesh);Models[key]=mesh;return mesh;}
            if(primitive=="canopy_cluster"){mesh=BuildCanopyClusterMesh();OwnedModels.Add(mesh);Models[key]=mesh;return mesh;}
            // 共享低模椭球，形状通过装配矩阵变换；不为每个实体生成新的基础模型。
            const int sides=8,rings=6;
            var vertices=new List<Vector3>();
            var triangles=new List<int>();
            for(int y=0;y<=rings;y++)
            {
                float latitude=Mathf.PI*y/rings;
                for(int x=0;x<=sides;x++)
                {
                    float angle=2*Mathf.PI*x/sides;
                    var point=new Vector3(Mathf.Sin(latitude)*Mathf.Cos(angle),Mathf.Cos(latitude),Mathf.Sin(latitude)*Mathf.Sin(angle))*.5f;
                    if(primitive=="capsule")point.y+=Mathf.Sign(point.y)*.2f;
                    else if(primitive=="cube")point*=.5f/Mathf.Max(Mathf.Abs(point.x),Mathf.Abs(point.y),Mathf.Abs(point.z));
                    vertices.Add(point);
                }
            }
            for(int y=0;y<rings;y++)for(int x=0;x<sides;x++)
            {
                int a=y*(sides+1)+x,b=a+sides+1;
                triangles.AddRange(new[]{a,a+1,b,a+1,b+1,b});
            }
            mesh=new Mesh{name="BodyPart-"+key};
            mesh.SetVertices(vertices);mesh.SetTriangles(triangles,0);
            mesh.RecalculateNormals();mesh.RecalculateBounds();
            OwnedModels.Add(mesh);Models[key]=mesh;
            return mesh;
        }

        // ★ 新增：草本植物弧形叶刃共享程序化低模（双面可见，自带中脉 V 形折面增强受光立体感）。
        private static Mesh BuildLeafBladeMesh()
        {
            const int segs = 5;
            var verts = new List<Vector3>((segs + 1) * 3 * 2);
            var tris = new List<int>(segs * 12 * 2);
            // 正面顶点（每段：左缘、中脉、右缘）
            for (int i = 0; i <= segs; i++)
            {
                float t = i / (float)segs;
                float z = t;
                float archY = Mathf.Sin(t * Mathf.PI * 0.78f) * 0.36f - t * t * 0.14f;
                float halfW = Mathf.Sin(Mathf.Pow(t, 0.72f) * Mathf.PI) * 0.48f;
                if (i == 0) halfW = 0.12f;
                else if (i == segs) halfW = 0.004f;
                float ribLift = halfW * 0.22f;
                verts.Add(new Vector3(-halfW, archY + ribLift, z));
                verts.Add(new Vector3(0f, archY, z));
                verts.Add(new Vector3(halfW, archY + ribLift, z));
            }
            int frontCount = verts.Count;
            // 背面顶点（微偏移避免重叠，确保俯仰各视角均不穿帮）
            for (int i = 0; i < frontCount; i++)
                verts.Add(verts[i] + new Vector3(0f, -0.012f, 0f));

            for (int i = 0; i < segs; i++)
            {
                int r0 = i * 3;
                int r1 = (i + 1) * 3;
                // 正面左半与右半
                tris.Add(r0); tris.Add(r1); tris.Add(r1 + 1);
                tris.Add(r0); tris.Add(r1 + 1); tris.Add(r0 + 1);
                tris.Add(r0 + 1); tris.Add(r1 + 1); tris.Add(r1 + 2);
                tris.Add(r0 + 1); tris.Add(r1 + 2); tris.Add(r0 + 2);
                // 背面反绕序
                int b0 = frontCount + r0;
                int b1 = frontCount + r1;
                tris.Add(b0); tris.Add(b1 + 1); tris.Add(b1);
                tris.Add(b0); tris.Add(b0 + 1); tris.Add(b1 + 1);
                tris.Add(b0 + 1); tris.Add(b1 + 2); tris.Add(b1 + 1);
                tris.Add(b0 + 1); tris.Add(b0 + 2); tris.Add(b1 + 2);
            }
            var mesh = new Mesh { name = "BodyPart-primitive:leaf_blade" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // ★ 新增：草本植物锥形草茎共享程序化低模（基部略粗、顶部收细）。
        private static Mesh BuildHerbStemMesh()
        {
            const int sides = 6;
            const int rings = 3;
            var verts = new List<Vector3>();
            var tris = new List<int>();
            for (int r = 0; r <= rings; r++)
            {
                float t = r / (float)rings;
                float y = Mathf.Lerp(-0.5f, 0.5f, t);
                float rad = Mathf.Lerp(0.55f, 0.24f, t);
                for (int s = 0; s <= sides; s++)
                {
                    float ang = 2f * Mathf.PI * s / sides;
                    verts.Add(new Vector3(Mathf.Cos(ang) * rad, y, Mathf.Sin(ang) * rad));
                }
            }
            for (int r = 0; r < rings; r++)
            {
                for (int s = 0; s < sides; s++)
                {
                    int a = r * (sides + 1) + s;
                    int b = a + sides + 1;
                    tris.Add(a); tris.Add(b); tris.Add(a + 1);
                    tris.Add(a + 1); tris.Add(b); tris.Add(b + 1);
                }
            }
            // 封顶
            int topCenter = verts.Count;
            verts.Add(new Vector3(0f, 0.52f, 0f));
            int topRingStart = rings * (sides + 1);
            for (int s = 0; s < sides; s++)
            {
                tris.Add(topCenter);
                tris.Add(topRingStart + s + 1);
                tris.Add(topRingStart + s);
            }
            var mesh = new Mesh { name = "BodyPart-primitive:herb_stem" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // ★ 新增：木本主干共享程序化低模（基部根颈外扩，向上渐收，带微自然曲率）。
        private static Mesh BuildTreeTrunkMesh()
        {
            const int sides = 7;
            const int rings = 4;
            var verts = new List<Vector3>();
            var tris = new List<int>();
            for (int r = 0; r <= rings; r++)
            {
                float t = r / (float)rings;
                float y = Mathf.Lerp(-0.5f, 0.5f, t);
                float rad = r == 0 ? 0.68f : Mathf.Lerp(0.48f, 0.24f, t);
                float bendX = Mathf.Sin(t * Mathf.PI * 0.8f) * 0.04f;
                for (int s = 0; s <= sides; s++)
                {
                    float ang = 2f * Mathf.PI * s / sides;
                    verts.Add(new Vector3(Mathf.Cos(ang) * rad + bendX, y, Mathf.Sin(ang) * rad));
                }
            }
            for (int r = 0; r < rings; r++)
            {
                for (int s = 0; s < sides; s++)
                {
                    int a = r * (sides + 1) + s;
                    int b = a + sides + 1;
                    tris.Add(a); tris.Add(b); tris.Add(a + 1);
                    tris.Add(a + 1); tris.Add(b); tris.Add(b + 1);
                }
            }
            int topCenter = verts.Count;
            verts.Add(new Vector3(0f, 0.52f, 0f));
            int topRing = rings * (sides + 1);
            for (int s = 0; s < sides; s++)
            {
                tris.Add(topCenter);
                tris.Add(topRing + s + 1);
                tris.Add(topRing + s);
            }
            var mesh = new Mesh { name = "BodyPart-primitive:tree_trunk" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // ★ 新增：针叶乔木圆锥树冠共享程序化低模（底缘微呈锯齿层次）。
        private static Mesh BuildCanopyConeMesh()
        {
            const int sides = 8;
            var verts = new List<Vector3>();
            var tris = new List<int>();
            verts.Add(new Vector3(0f, 0.55f, 0f)); // 顶峰 0
            verts.Add(new Vector3(0f, -0.35f, 0f)); // 底心 1
            for (int s = 0; s <= sides; s++)
            {
                float ang = 2f * Mathf.PI * s / sides;
                float r = (s % 2 == 0) ? 0.56f : 0.48f;
                verts.Add(new Vector3(Mathf.Cos(ang) * r, -0.45f, Mathf.Sin(ang) * r));
            }
            for (int s = 0; s < sides; s++)
            {
                int v0 = 2 + s;
                int v1 = 2 + s + 1;
                tris.Add(0); tris.Add(v1); tris.Add(v0);
                tris.Add(1); tris.Add(v0); tris.Add(v1);
            }
            var mesh = new Mesh { name = "BodyPart-primitive:canopy_cone" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // ★ 新增：阔叶/灌木多面体有机树冠团共享程序化低模（带柔和起伏，避免纯光滑球体）。
        private static Mesh BuildCanopyClusterMesh()
        {
            const int sides = 8, rings = 5;
            var verts = new List<Vector3>();
            var tris = new List<int>();
            for (int y = 0; y <= rings; y++)
            {
                float lat = Mathf.PI * y / rings;
                for (int x = 0; x <= sides; x++)
                {
                    float ang = 2f * Mathf.PI * x / sides;
                    float bump = 1f + 0.14f * Mathf.Sin(ang * 3f + y * 1.4f) * Mathf.Sin(lat);
                    var p = new Vector3(Mathf.Sin(lat) * Mathf.Cos(ang), Mathf.Cos(lat) * 0.86f, Mathf.Sin(lat) * Mathf.Sin(ang)) * (0.5f * bump);
                    verts.Add(p);
                }
            }
            for (int y = 0; y < rings; y++)
            for (int x = 0; x < sides; x++)
            {
                int a = y * (sides + 1) + x, b = a + sides + 1;
                tris.Add(a); tris.Add(a + 1); tris.Add(b);
                tris.Add(a + 1); tris.Add(b + 1); tris.Add(b);
            }
            var mesh = new Mesh { name = "BodyPart-primitive:canopy_cluster" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static bool CanCombineModel(Mesh mesh)
        {
            if(mesh==null||!mesh.isReadable||mesh.vertexCount==0||mesh.subMeshCount==0)return false;
            bool hasTriangle=false;
            for(int i=0;i<mesh.subMeshCount;i++)
            {
                if(mesh.GetTopology(i)!=MeshTopology.Triangles)return false;
                hasTriangle|=mesh.GetIndexCount(i)>=3;
            }
            return hasTriangle;
        }

        // ★ 修复（防Bug回归）：没有法线的导入网格仍可完整显示，法线只为该资源生成一次。
        private static Vector3[] ReadNormals(Mesh mesh,Vector3[] vertices,int[] triangles)
        {
            var normals=mesh.normals;
            if(normals.Length==vertices.Length)return normals;
            normals=new Vector3[vertices.Length];
            for(int i=0;i<triangles.Length;i+=3)
            {
                int a=triangles[i],b=triangles[i+1],c=triangles[i+2];
                var normal=Vector3.Cross(vertices[b]-vertices[a],vertices[c]-vertices[a]);
                normals[a]+=normal;normals[b]+=normal;normals[c]+=normal;
            }
            return normals;
        }
        public void Rebuild()
        {
            var camera = Camera.main;
            Rebuild(camera != null ? camera.transform.position : _bodyTransform.position, MorphologyRegistry.Settings);
        }

        internal void Rebuild(Vector3 cameraPosition, PartCatalog catalog)
        {
            using var performance = PerformanceTimings.Measure(PerformanceTimings.Area.BodyRebuild);
            if (_genes?.Evaluation == null) return;
            // ★ 新增：无实体微生物不构建或展示三维形体网格。
            if (IsIncorporeal)
            {
                ReleaseMesh();
                _mesh = null;
                if (_filter != null) _filter.sharedMesh = null;
                if (_renderer != null) _renderer.enabled = false;
                Parts = Array.Empty<ExpressedPart>();
                PartCount = 0;
                return;
            }
            if (_renderer != null && !_renderer.enabled) _renderer.enabled = true;
            var parts = Expression.Resolve(_genes.Genome, _genes.Evaluation, _expressionCache, _savedComposition);
            _savedComposition = null;
            // ★ 新增（Phase A/C）：用真实物理部件几何同步烘焙 64B OrganProfile，热循环 O(1) 读取。
            _genes.SyncOrganProfile(parts);
            // ★ 适配：重入队时恢复被清空的网格引用，避免在每台相机的常规远景提交中增加组件读取。
            if(_mesh!=null&&_filter.sharedMesh==null)_appearanceDirty=true;
            if (_mesh!=null&&ReferenceEquals(parts,Parts))
            {
                SetDetail(cameraPosition, catalog);
                return;
            }
            // ★ 修复（防Bug回归）：环境重算不代表形体变化；高人口下固着植物采用强量化共享网格以最大化 GPU Instancing 合批。
            bool coarsePlant = _genes.Capabilities.IsSessilePlant && BodyVisualScheduler.ActiveViewCount > 1000;
            int signature = Signature(parts, coarsePlant);
            if (_hasSignature && signature == _signature && Matches(_entry, parts, catalog, coarsePlant))
            {
                Parts = parts;
                SetDetail(cameraPosition, catalog);
                return;
            }
            // ★ 修复（防Bug回归）：相同部件表达共用合并网格，编辑个体改用新条目，不复制或改写其他实体的模型。
            // ★ 修复：确保 _bodyColor 始终取到有效色彩（植物若 body 偏暗则优先取叶片/树冠绿），防止远景或刷新时发灰误导为死亡。
            bool foundBodyColor = false;
            foreach(var part in parts)
            {
                if(part.slotId=="body"){_bodyColor=part.color;foundBodyColor=true;}
                else if(_genes.Capabilities.IsSessilePlant&&(part.slotId=="leaf_left"||part.slotId=="tree_canopy_1")){_bodyColor=part.color;foundBodyColor=true;break;}
            }
            if(!foundBodyColor)_bodyColor=_genes.Capabilities.IsSessilePlant?new Color(0.32f,0.72f,0.25f,1f):Color.white;
            MeshEntry entry=null;if(Meshes.TryGetValue(signature,out var choices))foreach(var choice in choices)if(Matches(choice,parts,catalog,coarsePlant)){entry=choice;MeshReuses++;break;}
            if(entry==null)
            {
            using var build = PerformanceTimings.Measure(PerformanceTimings.Area.BodyMeshBuild);
            BuildVertices.Clear(); BuildNormals.Clear(); BuildColors.Clear(); BuildIndices.Clear(); BuildUv2.Clear();
            var vertices=BuildVertices;var normals=BuildNormals;var colors=BuildColors;var indices=BuildIndices;var uv2s=BuildUv2;
            foreach(var part in parts)
            {
                var definition=MorphologyRegistry.Part(part.partId);
                if(definition.hidden)continue;
                var model=Model(definition);if (!ModelGeometry.TryGetValue(model, out var geometry))
                {
                    var sourceVertices=model.vertices;
                    var sourceTriangles=model.triangles;
                    geometry=(sourceVertices,ReadNormals(model,sourceVertices,sourceTriangles),sourceTriangles);
                    ModelGeometry.Add(model, geometry);
                }
                // ★ 新增（Phase C GPU 实时器官形变）：按部件物理角色写入 UV2(tag, weight)，0 Mesh 重建实现储囊鼓胀/孕囊膨大/叶冠与果实状态表现。
                float organTag = part.partId switch
                {
                    "storage_basic" or "cheek_pouch" => 1f,
                    "uterus_internal" => 2f,
                    "leaf_basic" or "canopy_cone_basic" or "canopy_cluster_basic"
                        or "herb_grass_clump" or "herb_wildflower_tuft" or "shrub_leafy_mound"
                        or "woody_canopy_cluster" or "woody_pine_tier" => 3f,
                    "fruit_berry_pendant" => 4f,
                    _ => (part.slotId != null && part.slotId.StartsWith("tree_fruit_")) ? 4f : 0f
                };
                var uvTag = new Vector2(organTag, organTag > 0f ? 1f : 0f);
                var points=geometry.vertices;var sourceNormals=geometry.normals;int first=vertices.Count;var matrix=Matrix4x4.TRS(part.position,part.rotation,part.scale);var normalMatrix=matrix.inverse.transpose;
                for(int i=0;i<points.Length;i++){vertices.Add(matrix.MultiplyPoint3x4(points[i]));normals.Add(normalMatrix.MultiplyVector(sourceNormals[i]).normalized);colors.Add(part.color);uv2s.Add(uvTag);}
                foreach(int index in geometry.triangles)indices.Add(first+index);
            }
            var mesh=new Mesh{name="OrganismBody",indexFormat=IndexFormat.UInt32};mesh.SetVertices(vertices);mesh.SetNormals(normals);mesh.SetColors(colors);mesh.SetUVs(1,uv2s);mesh.SetTriangles(indices,0);mesh.RecalculateBounds();MeshBuilds++;entry=new MeshEntry{mesh=mesh,parts=parts,catalog=catalog};if(!Meshes.TryGetValue(signature,out choices))Meshes[signature]=choices=new();choices.Add(entry);
            }
            ReleaseMesh();_entry=entry;entry.users++;_mesh=entry.mesh;_hasSignature=true;_signature=signature;_filter.sharedMesh=_mesh;
            if(_material==null){_material=Resources.Load<Material>("Morphology/body");if(_material==null)throw new InvalidOperationException("缺少Morphology/body材质");}_material.enableInstancing=true;_renderer.sharedMaterial=_material;_renderer.shadowCastingMode=ShadowCastingMode.Off;_renderer.receiveShadows=false;_far=false;_appearanceDirty=true;
            Parts = parts;
            PartCount = parts.Count;
            SetDetail(cameraPosition, catalog);
        }
        // ★ 优化：高人口密度下动态收紧远景简化距离（>900 实体 0.78×，>1200 实体 0.62×，>1800 实体 0.48×），让更多远景个体提前进入单网格 Instancing 批次。
        internal static float EffectiveFarDistance(PartCatalog catalog)
        {
            float dist = catalog.farDistance;
            int active = BodyVisualScheduler.ActiveViewCount;
            if (active > 1800) return dist * 0.48f;
            if (active > 1200) return dist * 0.62f;
            if (active > 900) return dist * 0.78f;
            return dist;
        }

        internal void SetDetail(Vector3 cameraPosition, PartCatalog catalog)
        {
            if (_mesh == null) return;
            float farDist = EffectiveFarDistance(catalog);
            bool far = (cameraPosition - _bodyTransform.position).sqrMagnitude > farDist * farDist;
            if (far == _far && !_appearanceDirty) return;
            _appearanceDirty = false;
            if (far != _far || _filter.sharedMesh == null)
            {
                _filter.sharedMesh = far ? SimplifiedModel(catalog) : _mesh;
                _far = far;
            }
            _renderer.GetPropertyBlock(_block);
            if (!_hasTint)
            {
                // ★ 修复：默认乘法叠色强制为纯白（Color.white），不继承预制体残留的默认灰色 _BaseColor。
                _tint = Color.white;
                _hasTint = true;
            }
            _block.SetColor(BaseColor, _tint);
            _block.SetFloat(FarBody, far ? 1 : 0);
            _block.SetColor(BodyColor, _bodyColor);
            _renderer.SetPropertyBlock(_block);
        }

        internal MeshRenderer BodyRenderer => _renderer;
        internal Mesh CurrentRenderMesh => _filter != null ? _filter.sharedMesh : null;
        // ★ 性能优化（阶段 3.1）：静止/休眠实体缓存 Bounds + localToWorldMatrix + layer，避免 2000 株植物每帧重复触发 Unity 原生 C++ 矩阵查询。
        private bool _renderCacheValid;
        private Bounds _cachedBounds;
        private Matrix4x4 _cachedMatrix;
        private int _cachedLayer;
        private Mesh _cachedBoundsMesh;
        // ★ Phase IV 优化：缓存实体/属性引用、Transform 与 4Hz 器官动态状态，消除 FarBodyBatchRenderer 每帧千次 GetComponent 与字典查表。
        private DarwinEntity _cachedOwnerEntity;
        private DarwinPark.Entities.Stats.EntityStats _cachedOwnerStats;
        private Transform _cachedRendererTransform;
        private Vector4 _cachedOrganState = new(0.5f, 0f, 1f, 0.5f);
        private float _nextOrganStateTime = -1f;
        private bool _isStaticSessilePlant;
        private Vector3 _cachedCullExtents;

        /// <summary>
        /// ★ P4 深度优化（两阶段视锥裁剪前置轻量采集）：
        /// 仅采集位置与缓存包围半径，不再对视锥外/星球背面的 1400+ 实体逐帧调用 renderer.bounds 与 localToWorldMatrix。
        /// </summary>
        internal void ReadCullVolume(MeshRenderer renderer, out Vector3 center, out Vector3 extents, out int layer)
        {
            var curMesh = CurrentRenderMesh;
            if (_renderCacheValid && _isStaticSessilePlant && ReferenceEquals(_cachedBoundsMesh, curMesh))
            {
                center = _cachedBounds.center;
                extents = _cachedBounds.extents;
                layer = _cachedLayer;
                return;
            }
            if (_cachedRendererTransform == null) _cachedRendererTransform = renderer.transform;
            var tr = _cachedRendererTransform;
            if (!_renderCacheValid || !ReferenceEquals(_cachedBoundsMesh, curMesh))
            {
                _cachedBounds = renderer.bounds;
                _cachedMatrix = tr.localToWorldMatrix;
                _cachedLayer = renderer.gameObject.layer;
                _cachedBoundsMesh = curMesh;
                float r = _cachedBounds.extents.magnitude;
                _cachedCullExtents = new Vector3(r, r, r);
                _renderCacheValid = true;
                _isStaticSessilePlant = _genes != null && _genes.Capabilities.IsSessilePlant;
                tr.hasChanged = false;
                center = _cachedBounds.center;
                extents = _cachedCullExtents;
                layer = _cachedLayer;
                return;
            }
            center = tr.position;
            extents = _cachedCullExtents;
            layer = _cachedLayer;
        }

        /// <summary>★ P4 深度优化：仅对通过 Burst 视锥与地平线裁剪的少量可见实体按需读取渲染矩阵。</summary>
        internal Matrix4x4 ReadRenderMatrix(MeshRenderer renderer)
        {
            if (_renderCacheValid && _isStaticSessilePlant) return _cachedMatrix;
            if (_cachedRendererTransform == null) _cachedRendererTransform = renderer.transform;
            var tr = _cachedRendererTransform;
            if (tr.hasChanged)
            {
                _cachedMatrix = tr.localToWorldMatrix;
                tr.hasChanged = false;
            }
            return _cachedMatrix;
        }

        internal void ReadRenderTransform(MeshRenderer renderer, out Bounds bounds, out Matrix4x4 matrix, out int layer)
        {
            var curMesh = CurrentRenderMesh;
            if (_renderCacheValid && _isStaticSessilePlant && ReferenceEquals(_cachedBoundsMesh, curMesh))
            {
                bounds = _cachedBounds;
                matrix = _cachedMatrix;
                layer = _cachedLayer;
                return;
            }
            if (_cachedRendererTransform == null) _cachedRendererTransform = renderer.transform;
            var tr = _cachedRendererTransform;
            if (!_renderCacheValid || tr.hasChanged || !ReferenceEquals(_cachedBoundsMesh, curMesh))
            {
                _cachedBounds = renderer.bounds;
                _cachedMatrix = renderer.localToWorldMatrix;
                _cachedLayer = renderer.gameObject.layer;
                _cachedBoundsMesh = curMesh;
                _renderCacheValid = true;
                _isStaticSessilePlant = _genes != null && _genes.Capabilities.IsSessilePlant;
                tr.hasChanged = false;
            }
            bounds = _cachedBounds;
            matrix = _cachedMatrix;
            layer = _cachedLayer;
        }
        internal bool IsFarDetail => _far;
        internal static Material BodyMaterial => _material;
        internal Color InstanceTint => (_wasHitFlashing && Time.unscaledTime < _hitFlashUntil) ? _hitFlashColor : _tint;
        internal Color InstanceBodyColor => _bodyColor;
        // ★ 优化（Phase IV 4Hz 错峰缓存）：消除每帧千次 GetComponent<DarwinEntity>() 与 4 次字符串字典查表。
        internal Vector4 InstanceOrganState
        {
            get
            {
                float now = Time.unscaledTime;
                if (_nextOrganStateTime >= 0f && now < _nextOrganStateTime)
                    return _cachedOrganState;
                // 错峰刷新间隔 0.25s（4Hz），肉眼无感知但 CPU 开销直降 93%
                _nextOrganStateTime = now + 0.25f + (GetInstanceID() & 15) * 0.01f;
                if (_genes == null)
                {
                    _cachedOrganState = new Vector4(0.5f, 0f, 1f, 0.5f);
                    return _cachedOrganState;
                }
                if (_cachedOwnerEntity == null) _cachedOwnerEntity = _genes.GetComponent<DarwinEntity>();
                if (_cachedOwnerStats == null)
                    _cachedOwnerStats = _cachedOwnerEntity != null
                        ? _cachedOwnerEntity.CachedStats
                        : _genes.GetComponent<DarwinPark.Entities.Stats.EntityStats>();
                float storageFill = 0.5f, foliageFill = 1f;
                if (_cachedOwnerStats != null)
                {
                    if (_cachedOwnerStats.TryGet("storedNutrient", out float st) && _cachedOwnerStats.TryGetMaximum("storedNutrient", out float stMax) && stMax > 0.01f)
                        storageFill = Mathf.Clamp01(st / stMax);
                    if (_cachedOwnerStats.TryGet("nutrient", out float nt) && _cachedOwnerStats.TryGetMaximum("nutrient", out float ntMax) && ntMax > 0.01f)
                        foliageFill = Mathf.Clamp01(nt / ntMax);
                }
                float gestationFill = _genes.IsGestating ? 1f : 0f;
                float fruitRipeness = _genes.OrganProfile.HasCapability(OrganCapabilities.FleshyFruit) ? foliageFill : 0f;
                _cachedOrganState = new Vector4(storageFill, gestationFill, foliageFill, fruitRipeness);
                return _cachedOrganState;
            }
        }
        private bool IsIncorporeal
        {
            get
            {
                if (_genes?.Evaluation == null) return false;
                string microId = DiseaseEntityStateRegistry.Current.microorganismGeneId;
                var genes = _genes.Evaluation.Genes;
                for (int i = 0; i < genes.Count; i++)
                    if (genes[i].IsActive && genes[i].Definition?.Id == microId) return true;
                return false;
            }
        }

        internal bool HasMesh => _mesh != null && !IsIncorporeal;

        private static int Signature(IReadOnlyList<ExpressedPart> parts, bool coarsePlant = false)
        {
            float shapeQuant = coarsePlant ? 3f : 6f;
            float colorQuant = coarsePlant ? 4f : 8f;
            int signature = coarsePlant ? 31 : 17;
            foreach (var part in parts)
            {
                unchecked
                {
                    signature = signature * 31 + part.slotId.GetHashCode();
                    signature = signature * 31 + part.partId.GetHashCode();
                }
                var s = part.scale;
                var p = part.position;
                var c = part.color;
                var r = part.rotation;
                signature = Combine(Combine(Combine(signature, s.x, shapeQuant), s.y, shapeQuant), s.z, shapeQuant);
                signature = Combine(Combine(Combine(signature, p.x, shapeQuant), p.y, shapeQuant), p.z, shapeQuant);
                signature = Combine(Combine(Combine(signature, c.r, colorQuant), c.g, colorQuant), c.b, colorQuant);
                signature = Combine(Combine(Combine(Combine(signature, r.x, shapeQuant), r.y, shapeQuant), r.z, shapeQuant), r.w, shapeQuant);
            }
            return signature;
        }

        // ★ 优化（2000+ 实体固着植物强量化共享网格）：高人口下植物采用更粗量化步长（形体 1/3、颜色 1/4），将千余株草木坍缩进极少共享网格以最大化 GPU Instancing 合批。
        private static int Combine(int signature, float value, float quant) => unchecked(signature * 31 + Mathf.RoundToInt(value * quant));
        private static bool Same(float a,float b,float quant=6f)=>Mathf.RoundToInt(a*quant)==Mathf.RoundToInt(b*quant);
        private static bool Same(Vector3 a,Vector3 b,float quant=6f)=>Same(a.x,b.x,quant)&&Same(a.y,b.y,quant)&&Same(a.z,b.z,quant);
        private static bool Same(Quaternion a,Quaternion b,float quant=6f)=>Same(a.x,b.x,quant)&&Same(a.y,b.y,quant)&&Same(a.z,b.z,quant)&&Same(a.w,b.w,quant);
        private static bool Same(Color a,Color b,float quant=8f)=>Same(a.r,b.r,quant)&&Same(a.g,b.g,quant)&&Same(a.b,b.b,quant);
        private static bool Matches(MeshEntry entry,IReadOnlyList<ExpressedPart> parts, PartCatalog catalog, bool coarsePlant = false)
        {
            if(entry==null||entry.mesh==null||entry.catalog!=catalog||entry.parts.Count!=parts.Count)return false;
            float sq = coarsePlant ? 3f : 6f;
            float cq = coarsePlant ? 4f : 8f;
            for(int i=0;i<parts.Count;i++){var a=entry.parts[i];var b=parts[i];if(a.partId!=b.partId||a.slotId!=b.slotId||!Same(a.scale,b.scale,sq)||!Same(a.position,b.position,sq)||!Same(a.rotation,b.rotation,sq)||!Same(a.color,b.color,cq))return false;}return true;
        }
        private void ReleaseMesh()
        {
            if(_entry==null)return;if(--_entry.users==0){if(Meshes.TryGetValue(_signature,out var choices)){choices.Remove(_entry);if(choices.Count==0)Meshes.Remove(_signature);}if(_entry.mesh!=null)Destroy(_entry.mesh);}_entry=null;
        }
        private void OnDisable()=>BodyVisualScheduler.Unregister(this);
        private void OnDestroy(){if(_genes!=null)_genes.OnEvaluationChanged-=Dirty;if(_stats!=null)_stats.RenderTintChanged-=TintChanged;ReleaseMesh();}
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]private static void Reset(){foreach(var choices in Meshes.Values)foreach(var entry in choices)if(entry.mesh!=null){if(Application.isPlaying)Destroy(entry.mesh);else DestroyImmediate(entry.mesh);}Meshes.Clear();MeshBuilds=MeshReuses=0;foreach(var mesh in OwnedModels)if(mesh!=null){if(Application.isPlaying)Destroy(mesh);else DestroyImmediate(mesh);}OwnedModels.Clear();Models.Clear();MissingModels.Clear();ModelGeometry.Clear();_material=null;_simplifiedCatalog=null;_simplifiedModel=null;}
    }
    // ★ 新增：全局有预算的外观更新队列，重算事件不直接阻塞模拟，远近切换不重建完整网格。
    public sealed class BodyVisualScheduler : MonoBehaviour
    {
        private static BodyVisualScheduler _instance;private static readonly List<EntityBodyView> Views=new();private static readonly Queue<EntityBodyView> Dirty=new();private static readonly HashSet<EntityBodyView> Queued=new();private int _cursor;
        private FarBodyBatchRenderer _batches;
        private bool _batchFailure;
        private void Awake()=>_batches=new FarBodyBatchRenderer();
        private GeneInspectorUI _inspector;
        private float _nextInspectorLookup;
        public static int ActiveViewCount => Views.Count;
        public static int FarInstances=>_instance!=null?(_instance._batches?.LastInstances??0):0;
        public static int FarBatches=>_instance!=null?(_instance._batches?.LastBatches??0):0;
        private void OnEnable()
        {
            RenderPipelineManager.beginCameraRendering+=Draw;
        }
        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering-=Draw;
            _batches?.Restore();
        }
        private void Draw(ScriptableRenderContext context,Camera camera)
        {
            if(!RenderDecouplingRuntime.WillRenderFrame)return;
            if(_inspector==null&&Time.unscaledTime>=_nextInspectorLookup)
            {
                _nextInspectorLookup=Time.unscaledTime+2;
                _inspector=FindFirstObjectByType<GeneInspectorUI>();
            }
            var selected=_inspector!=null?_inspector.CurrentEntity:null;
            if(_batchFailure)return;
            try{_batches?.Draw(camera,Views,selected!=null?selected.GetComponent<EntityBodyView>():null);}
            catch(Exception error){_batchFailure=true;_batches?.Restore();Debug.LogException(error,this);}
        }
        internal static void Release(Renderer renderer){if(renderer is MeshRenderer mesh)_instance?._batches?.Release(mesh);}

        public static void Register(EntityBodyView view){if(!Views.Contains(view))Views.Add(view);if(_instance==null)_instance=new GameObject("BodyVisualScheduler").AddComponent<BodyVisualScheduler>();Enqueue(view);}
        public static void Unregister(EntityBodyView view)
        {
            Release(view.BodyRenderer);
            Views.Remove(view);
            Queued.Remove(view);
            if (Views.Count != 0) return;
            Dirty.Clear();
            if (_instance != null) _instance._cursor = 0;
        }
        public static void Enqueue(EntityBodyView view){if(Queued.Add(view))Dirty.Enqueue(view);}
        private void LateUpdate()
        {
            using var performance = PerformanceTimings.Measure(PerformanceTimings.Area.BodyQueue);
            if (WorldRuntimeGate.Loading || Views.Count == 0 || !RenderDecouplingRuntime.WillRenderFrame) return;
            bool needsLodPass = _batchFailure || !FarBodyBatchRenderer.Enabled;
            if (Dirty.Count == 0 && !needsLodPass) return;

            var catalog = MorphologyRegistry.Settings;
            double end = Time.realtimeSinceStartupAsDouble + catalog.refreshMilliseconds / 1000;
            var camera = Camera.main;
            Vector3 point = camera != null ? camera.transform.position : Vector3.zero;
            long buildsBeforeFrame = EntityBodyView.MeshBuilds;
            // ★ 优化：高人口密度下动态收紧单帧新建网格预算（>1200 实体限 2 个，>1600 实体限 1 个），平滑 2000+ 实体帧耗时与 GC。
            int maxNewMeshesPerFrame = Views.Count > 1600 ? 1 : (Views.Count > 1200 ? 2 : 3);
            while (Dirty.Count > 0 && Time.realtimeSinceStartupAsDouble < end)
            {
                if (EntityBodyView.MeshBuilds - buildsBeforeFrame >= maxNewMeshesPerFrame) break;
                var view = Dirty.Dequeue();
                if (view == null || !Queued.Remove(view) || !view.isActiveAndEnabled) continue;
                try { view.Rebuild(camera != null ? point : view.transform.position, catalog); }
                catch (Exception error) { Debug.LogError("[实体部件] " + error.Message, view); }
            }

            if (!needsLodPass) return;
            int count = Views.Count;
            while (count-- > 0 && Time.realtimeSinceStartupAsDouble < end)
            {
                if (_cursor >= Views.Count) _cursor = 0;
                var view = Views[_cursor++];
                if (view != null) view.SetDetail(point, catalog);
            }
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]private static void Reset(){Views.Clear();Dirty.Clear();Queued.Clear();_instance=null;}
    }
}
