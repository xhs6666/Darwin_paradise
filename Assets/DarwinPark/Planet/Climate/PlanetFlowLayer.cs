using System.Collections.Generic;
using DarwinPark.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace DarwinPark.Planet
{
    // ★ 新增：洋流和风带各用同一个合批网格呈现方向。只在图层开启时监测地貌、环流或季节变化。
    public sealed class PlanetFlowLayer : MonoBehaviour
    {
        private PlanetTerrainMeshBuilder _planet;
        private PlanetTerrainData _terrain;
        private ClimateCirculation _circulation;
        private Mesh _mesh;
        private Material _material;
        private MeshRenderer _renderer;
        private bool _wind;
        private int _season=int.MinValue;
        private readonly List<Vector3> _vertices=new();
        private readonly List<Color32> _colors=new();

        public void Show(bool wind)
        {
            if(_mesh==null&&!Initialize())return;
            if(_wind!=wind)_season=int.MinValue;
            _wind=wind;
            enabled=true;
            Refresh();
        }

        public void Hide()
        {
            enabled=false;
            if(_renderer!=null)_renderer.enabled=false;
        }

        private bool Initialize()
        {
            var shader=Resources.Load<Shader>("PlanetFlowOverlay");
            if(shader==null||!shader.isSupported)
            {
                Debug.LogError("[环流图层] 缺少可用的 PlanetFlowOverlay 着色器");
                return false;
            }
            _planet=GetComponent<PlanetTerrainMeshBuilder>();
            var arrows=new GameObject("ClimateFlowArrows",typeof(MeshFilter),typeof(MeshRenderer));
            arrows.layer=gameObject.layer;
            arrows.transform.SetParent(transform,false);
            _mesh=new Mesh{name="ClimateFlowArrows"};
            arrows.GetComponent<MeshFilter>().sharedMesh=_mesh;
            _material=new Material(shader);
            _renderer=arrows.GetComponent<MeshRenderer>();
            _renderer.sharedMaterial=_material;
            _renderer.shadowCastingMode=ShadowCastingMode.Off;
            _renderer.receiveShadows=false;
            return true;
        }

        private void LateUpdate()=>Refresh();
        private void Refresh()
        {
            if(_mesh==null)return;
            var data=_planet.Data;
            var circulation=PlanetClimateMap.Instance?.Circulation;
            var config=PlanetClimateSystem.Instance?.config;
            _renderer.enabled=data!=null&&config!=null&&(_wind||circulation!=null)&&WorldRuntimeGate.Ready;
            if(!_renderer.enabled)return;
            int season=_wind?Mathf.RoundToInt(ClimateDataHub.NorthernSummer*8):0;
            if(data==_terrain&&circulation==_circulation&&season==_season)return;
            _terrain=data;
            _circulation=circulation;
            _season=season;
            _vertices.Clear();
            _colors.Clear();
            float sea=data.Radius+data.SeaLevel*data.HeightScale;

            // ★ 适配：高纬度减小每圈箭头数量，防止在两极堆叠。沿真实陆地或海面的高度放置。
            const int bands=30;
            for(int row=0;row<bands;row++)
            {
                float latitude=((row+.5f)/bands-.5f)*Mathf.PI;
                int count=Mathf.Max(5,Mathf.RoundToInt(bands*2*Mathf.Cos(latitude)));
                for(int column=0;column<count;column++)
                {
                    var uv=new Vector2((column+.5f)/count,(row+.5f)/bands);
                    var direction=PlanetTerrainSampler.DirectionFromUV(uv.x,uv.y);
                    bool ocean=PlanetCoordinate.SurfaceRadius(data,direction)<sea;
                    if(!_wind&&!ocean)continue;
                    Vector3 flow=_wind
                        ?config.earth?.enabled==true&&circulation!=null?circulation.Wind(direction,uv,config,season/8f):EarthClimateRules.Wind(direction,config)
                        :circulation.SurfaceCurrent(uv);
                    flow=Vector3.ProjectOnPlane(flow,direction);
                    if(flow.sqrMagnitude<.015f)continue;
                    float length=.037f*Mathf.Clamp(flow.magnitude,.45f,1.22f);
                    flow.Normalize();
                    var side=Vector3.Cross(direction,flow);
                    Color32 tint=_wind?new Color32(244,220,152,233):new Color32(130,230,251,240);
                    AddArrow(direction,flow,side,length,sea,tint);
                }
            }
            _mesh.Clear();
            _mesh.SetVertices(_vertices);
            _mesh.SetColors(_colors);
            var indices=new int[_vertices.Count];
            for(int i=0;i<indices.Length;i++)indices[i]=i;
            _mesh.SetIndices(indices,MeshTopology.Triangles,0);
        }

        private void AddArrow(Vector3 origin,Vector3 along,Vector3 side,float length,float sea,Color32 color)
        {
            Vector3 Point(float x,float y)
            {
                var direction=(origin+length*(along*x+side*y)).normalized;
                float height=Mathf.Max(sea,PlanetCoordinate.SurfaceRadius(_terrain,direction));
                return direction*(height+sea*.0025f);
            }
            void Triangle(Vector3 a,Vector3 b,Vector3 c)
            {
                _vertices.Add(a);_vertices.Add(b);_vertices.Add(c);
                _colors.Add(color);_colors.Add(color);_colors.Add(color);
            }
            var a=Point(-.5f,-.065f);var b=Point(-.5f,.065f);
            var c=Point(.09f,.065f);var d=Point(.09f,-.065f);
            Triangle(a,b,c);Triangle(a,c,d);
            Triangle(Point(.06f,-.24f),Point(.06f,.24f),Point(.54f,0));
        }

        private void OnDestroy()
        {
            if(_mesh!=null)Destroy(_mesh);
            if(_material!=null)Destroy(_material);
        }
    }
}
