using System.Collections.Generic;
using DarwinPark.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：轨道镜头的成员色环共享网格与材质。每个空间块只提交可见实例，近景仍使用原线条。
    internal sealed class ColonyMarkerBatches : MonoBehaviour
    {
        private const int Capacity=256;
        private static readonly int ColorId=Shader.PropertyToID("_MarkerColor");
        private static ColonyMarkerBatches _instance;
        private readonly HashSet<ColonyMemberMarker> _markers=new();
        private readonly Dictionary<(Vector3Int,int),List<(Matrix4x4,Color,Bounds)>> _visible=new();
        private readonly Stack<List<(Matrix4x4,Color,Bounds)>> _pool=new();
        private readonly Matrix4x4[] _matrices=new Matrix4x4[Capacity];
        private readonly Vector4[] _colors=new Vector4[Capacity];
        private readonly Plane[] _planes=new Plane[6];
        private MaterialPropertyBlock _properties;
        private Mesh _mesh;
        private Material _material;
        private bool _failed;
        public static int LastInstances {get;private set;}
        public static int LastBatches {get;private set;}

        internal static void Register(ColonyMemberMarker marker)
        {
            if(_instance==null)_instance=new GameObject(nameof(ColonyMarkerBatches)).AddComponent<ColonyMarkerBatches>();
            _instance._markers.Add(marker);
        }

        internal static void Remove(ColonyMemberMarker marker)
        {
            if(_instance!=null)_instance._markers.Remove(marker);
            if(marker.Ring!=null&&marker.Ring.forceRenderingOff)marker.Ring.forceRenderingOff=false;
        }

        private void Awake()
        {
            // ★ 适配：资源材质声明实例化，保证 Windows 发布构建保留所需变体。
            _material=Resources.Load<Material>("RuntimeMaterials/colony_marker");
            if(_material==null||!_material.shader.isSupported||!_material.enableInstancing){_material=null;return;}
            _properties=new MaterialPropertyBlock();
            _mesh=BuildRing();
        }

        private void OnEnable()=>RenderPipelineManager.beginCameraRendering+=Draw;
        private void OnDisable(){RenderPipelineManager.beginCameraRendering-=Draw;Restore();}
        private void OnDestroy(){if(_mesh!=null)Destroy(_mesh);if(_instance==this)_instance=null;}

        private void Restore()
        {
            foreach(var marker in _markers)if(marker!=null&&marker.Ring!=null&&marker.Ring.forceRenderingOff)marker.Ring.forceRenderingOff=false;
        }

        private void Draw(ScriptableRenderContext context,Camera camera)
        {
            LastInstances=LastBatches=0;
            var settings=SimulationOptimization.Current;
            if(_failed||_material==null||!SystemInfo.supportsInstancing||!settings.colonyMarkerBatches||
                WorldRuntimeGate.Loading||camera.cameraType!=CameraType.Game||!camera.CompareTag("MainCamera"))
            {Restore();return;}

            GeometryUtility.CalculateFrustumPlanes(camera,_planes);
            var cameraTransform=camera.transform;
            Vector3 eye=cameraTransform.position,forward=cameraTransform.forward;
            bool orthographic=camera.orthographic;
            float factor=camera.pixelHeight*(orthographic?1/camera.orthographicSize:Mathf.Abs(camera.projectionMatrix.m11));
            float pixels=settings.farBodyScreenPixels,cellSize=settings.corpseRenderCellSize;
            foreach(var marker in _markers)
            {
                if(marker==null||marker.Ring==null||!marker.Ring.enabled)continue;
                var ring=marker.Ring;
                var bounds=ring.bounds;
                float radius=bounds.extents.magnitude;
                float depth=Vector3.Dot(bounds.center-eye,forward)-radius;
                int layer=ring.gameObject.layer;
                bool batch=depth>camera.nearClipPlane&&radius*factor/(orthographic?1:depth)<=pixels&&(camera.cullingMask&(1<<layer))!=0;
                if(ring.forceRenderingOff!=batch)ring.forceRenderingOff=batch;
                if(!batch||!GeometryUtility.TestPlanesAABB(_planes,bounds))continue;
                // ★ 适配：实例化线宽在世界空间展开，提交包围盒包含该额外范围。
                bounds.Expand(.12f);
                var cell=Vector3Int.FloorToInt(bounds.center/cellSize);
                var key=(cell,layer);
                if(!_visible.TryGetValue(key,out var group))
                {
                    group=_pool.Count>0?_pool.Pop():new List<(Matrix4x4,Color,Bounds)>();
                    _visible.Add(key,group);
                }
                group.Add((ring.localToWorldMatrix,marker.Color,bounds));
            }
            try
            {
                foreach(var pair in _visible)Submit(camera,pair.Key.Item2,pair.Value);
            }
            catch(System.InvalidOperationException error)
            {_failed=true;Restore();Debug.LogWarning("[种群标记] 恢复原线条绘制 "+error.Message);}
            finally
            {
                foreach(var group in _visible.Values){group.Clear();_pool.Push(group);}
                _visible.Clear();
            }
        }

        private void Submit(Camera camera,int layer,List<(Matrix4x4 matrix,Color color,Bounds bounds)> group)
        {
            for(int start=0;start<group.Count;start+=Capacity)
            {
                int count=Mathf.Min(Capacity,group.Count-start);
                Bounds bounds=group[start].bounds;
                for(int index=0;index<count;index++)
                {
                    var part=group[start+index];
                    _matrices[index]=part.matrix;
                    _colors[index]=part.color;
                    bounds.Encapsulate(part.bounds);
                }
                _properties.SetVectorArray(ColorId,_colors);
                var parameters=new RenderParams(_material){camera=camera,layer=layer,worldBounds=bounds,matProps=_properties,
                    shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false,lightProbeUsage=LightProbeUsage.Off};
                Graphics.RenderMeshInstanced(parameters,_mesh,0,_matrices,count);
                LastInstances+=count;LastBatches++;
            }
        }

        private static Mesh BuildRing()
        {
            const int segments=24;
            var positions=new Vector3[segments*2];var tangents=new Vector3[positions.Length];
            var sides=new Vector2[positions.Length];var indices=new int[segments*6];
            for(int segment=0;segment<segments;segment++)
            {
                float angle=segment*Mathf.PI*2/segments;
                float x=Mathf.Cos(angle),z=Mathf.Sin(angle);
                int vertex=segment*2,next=(vertex+2)%positions.Length,triangle=segment*6;
                positions[vertex]=positions[vertex+1]=new Vector3(.65f*x,.05f,.65f*z);
                tangents[vertex]=tangents[vertex+1]=new Vector3(-z,0,x);
                sides[vertex]=Vector2.left;sides[vertex+1]=Vector2.right;
                indices[triangle]=vertex;indices[triangle+1]=vertex+1;indices[triangle+2]=next;
                indices[triangle+3]=next;indices[triangle+4]=vertex+1;indices[triangle+5]=next+1;
            }
            return new Mesh{name="Colony member ring",vertices=positions,normals=tangents,uv=sides,triangles=indices};
        }
    }
}
