using System;
using System.Collections.Generic;
using UnityEngine;
namespace DarwinPark.Planet
{
    [Serializable]public sealed class LandNavigationSettings
    {
        public int longitudeCells=256,latitudeCells=128,expansionsPerFrame=512,routeCacheCount=512;
        // ★ 修复（防Bug回归）：提高默认岸线余量（0.2m -> 0.55m），避免陆生导航路径紧贴水线被碰撞挤落水溺亡。
        public float shoreClearance=.55f,maximumSlopeDegrees=50,segmentStep=1.5f,pathMilliseconds=1.5f,repathSeconds=.6f,failureRetrySeconds=2,waypointArrival=1.5f;
        public float routeDeviationTolerance=.25f;
    }
    // ★ 新增：地形装载时一次建立陆地连通图；路径查询只用数组，不反复查询场景和碰撞体。
    public sealed class LandNavigationGraph
    {
        public readonly LandNavigationSettings Settings;public readonly PlanetTerrainData Terrain;public readonly int Width,Height;public readonly Vector3[] Points,Directions;public readonly bool[] Walkable;public readonly int[] Regions;private readonly byte[] _edges;
        // ★ 新增：预计算海岸有符号距离场（正值=内陆安全距离米数，负值=距岸水域距离）与最近可通行陆地格索引，将近岸缓冲与落水脱困查询降为 O(1)。
        public readonly float[] ShoreDistance;
        public readonly int[] NearestDryCell;
        // ★ Phase II 优化：预烘焙内陆梯度场（每格指向最高 ShoreDistance 邻格的局部切向单位向量），供寻路与 AI 转向 O(1) 主动避水。
        public readonly Vector3[] ShoreInlandGradient;
        public readonly float CellSpacingMeters;
        private struct ShoreSample
        {
            public Vector3 direction;
            public float ground,water;
            public bool hasGround,hasWater;
        }
        private ShoreSample[] _shoreSamples;
        private readonly LandMotionCorridors _motionCorridors;
        private readonly float _motionClearance;
        public static long CorridorChecks { get; private set; }
        public static long CorridorAccepted { get; private set; }
        private readonly float _surfaceRadius,_segmentStep,_slopeLimit,_highestWaterRadius;
        public static readonly int[] DX={-1,0,1,-1,1,-1,0,1},DY={-1,-1,-1,0,0,1,1,1};
        public LandNavigationGraph(PlanetTerrainData data,LandNavigationSettings settings,bool generatedMesh=false)
        {
            _surfaceRadius=data.Radius+data.SeaLevel*data.HeightScale;
            _highestWaterRadius=data.HeightScale>0
                ? data.Radius+(data.Hydrology?.MaximumWaterLevel??data.SeaLevel)*data.HeightScale+.001f
                : float.PositiveInfinity;
            _segmentStep=Mathf.Max(.2f,data.Hydrology!=null?Mathf.Min(settings.segmentStep,data.Hydrology.Settings.riverHalfWidth):settings.segmentStep);
            _slopeLimit=Mathf.Tan(settings.maximumSlopeDegrees*Mathf.Deg2Rad);
            Terrain=data;Settings=settings;Width=Mathf.Clamp(settings.longitudeCells,32,512);Height=Mathf.Clamp(settings.latitudeCells,16,256);int n=Width*Height;Points=new Vector3[n];Directions=new Vector3[n];Walkable=new bool[n];Regions=new int[n];_edges=new byte[n];
            for(int i=0;i<n;i++){var dir=PlanetTerrainSampler.DirectionFromUV((i%Width+.5f)/Width,(i/Width+.5f)/Height);Directions[i]=dir;float surface=PlanetCoordinate.SurfaceRadius(data,dir);Points[i]=dir*surface;Walkable[i]=HasDryClearance(dir,surface);}
            for(int i=0;i<n;i++)if(Walkable[i])for(int edge=0;edge<8;edge++){int next=Neighbour(i,edge);if(next<0||!Walkable[next])continue;if(Segment(Directions[i],Directions[next]))_edges[i]|=(byte)(1<<edge);}
            int region=0;var queue=new Queue<int>();for(int i=0;i<n;i++)if(Walkable[i]&&Regions[i]==0){Regions[i]=++region;queue.Enqueue(i);while(queue.Count>0){int node=queue.Dequeue();for(int e=0;e<8;e++)if(Linked(node,e)){int next=Neighbour(node,e);if(Regions[next]==0){Regions[next]=region;queue.Enqueue(next);}}}}
            // ★ 新增：建图时一次多源 BFS 预计算海岸距离场与最近干地索引，避免运行时螺旋搜索与四向岸线探测。
            CellSpacingMeters=Mathf.Max(0.5f,2f*Mathf.PI*_surfaceRadius/Mathf.Max(1,Width));
            ShoreDistance=new float[n];
            NearestDryCell=new int[n];
            ShoreInlandGradient=new Vector3[n];
            BuildShoreField(n,queue);
            BuildInlandGradient(n);
            _shoreSamples=new ShoreSample[8192];
            _motionClearance=settings.shoreClearance;
            if(generatedMesh)_motionCorridors=new LandMotionCorridors(data,_surfaceRadius,_slopeLimit,_motionClearance);
        }

        // ★ 新增：多源 BFS 计算海岸距离场（内陆正值、水域负值）及每个水域格的最近可通行干地格。
        private void BuildShoreField(int n,Queue<int> queue)
        {
            const int MaxWaterDryRings=12;
            var waterSteps=new int[n];
            var visited=new bool[n];
            bool hasWater=false;
            for(int i=0;i<n;i++)
            {
                ShoreDistance[i]=Walkable[i]?9999f:-9999f;
                NearestDryCell[i]=Walkable[i]?i:-1;
                if(!Walkable[i])hasWater=true;
            }
            if(!hasWater)return;

            // 1) 找出所有紧邻水域的海岸干地格作为多源 BFS 起点（不能把内陆陡坡断边标为 0，否则内陆全变海岸导致 ShoreDistance 失效）
            queue.Clear();
            for(int i=0;i<n;i++)
            {
                if(!Walkable[i])continue;
                bool coastal=false;
                for(int e=0;e<8;e++)
                {
                    int nb=Neighbour(i,e);
                    if(nb>=0&&!Walkable[nb]){coastal=true;break;}
                }
                if(coastal)
                {
                    ShoreDistance[i]=0f;
                    visited[i]=true;
                    queue.Enqueue(i);
                }
            }

            // 2) 向内陆传播正距离（使用真实球面点距，极区同样保守准确）
            var dryQueue=new Queue<int>(queue);
            while(dryQueue.Count>0)
            {
                int node=dryQueue.Dequeue();
                float baseDist=ShoreDistance[node];
                for(int e=0;e<8;e++)
                {
                    int next=Neighbour(node,e);
                    if(next<0||!Walkable[next]||visited[next])continue;
                    visited[next]=true;
                    ShoreDistance[next]=baseDist+Vector3.Distance(Points[node],Points[next]);
                    dryQueue.Enqueue(next);
                }
            }

            // 3) 向水域传播最近干地索引与负海岸距离（最多 12 圈，覆盖原 6 圈脱困搜索的两倍范围）
            while(queue.Count>0)
            {
                int node=queue.Dequeue();
                int step=waterSteps[node];
                if(step>=MaxWaterDryRings)continue;
                int srcDry=NearestDryCell[node];
                float baseDist=ShoreDistance[node];
                for(int e=0;e<8;e++)
                {
                    int next=Neighbour(node,e);
                    if(next<0||Walkable[next]||NearestDryCell[next]>=0)continue;
                    NearestDryCell[next]=srcDry;
                    waterSteps[next]=step+1;
                    ShoreDistance[next]=baseDist-Vector3.Distance(Points[node],Points[next]);
                    queue.Enqueue(next);
                }
            }
        }

        // ★ Phase II 优化：基于 ShoreDistance 预烘焙内陆梯度向量，AI 近岸时单次点乘即可平滑转向内陆，避免撞岸触发 ShoreGuard。
        private void BuildInlandGradient(int n)
        {
            for (int i = 0; i < n; i++)
            {
                Vector3 up = Directions[i];
                Vector3 p0 = Points[i];
                float bestGain = 0f;
                Vector3 grad = Vector3.zero;
                float d0 = ShoreDistance[i];
                for (int e = 0; e < 8; e++)
                {
                    int nb = Neighbour(i, e);
                    if (nb < 0) continue;
                    float diff = ShoreDistance[nb] - d0;
                    if (diff <= 0f) continue;
                    Vector3 delta = Points[nb] - p0;
                    delta -= up * Vector3.Dot(delta, up);
                    float sqr = delta.sqrMagnitude;
                    if (sqr < 1e-8f) continue;
                    grad += (delta / Mathf.Sqrt(sqr)) * diff;
                    if (diff > bestGain) bestGain = diff;
                }
                if (bestGain > 0f && grad.sqrMagnitude > 1e-8f)
                    ShoreInlandGradient[i] = grad.normalized;
                else if (!Walkable[i] && NearestDryCell[i] >= 0)
                {
                    Vector3 toDry = Points[NearestDryCell[i]] - p0;
                    toDry -= up * Vector3.Dot(toDry, up);
                    ShoreInlandGradient[i] = toDry.sqrMagnitude > 1e-8f ? toDry.normalized : Vector3.zero;
                }
            }
        }

        // ★ Phase II 优化：O(1) 查询局部点到海岸的距离及指向内陆的切向单位向量。
        public bool TryGetInlandGradient(Vector3 localDir, out float shoreDist, out Vector3 localInlandDir)
        {
            shoreDist = 0f;
            localInlandDir = Vector3.zero;
            if (ShoreDistance == null || ShoreInlandGradient == null || ShoreDistance.Length == 0) return false;
            int cell = Cell(localDir);
            if ((uint)cell >= (uint)ShoreDistance.Length) return false;
            shoreDist = ShoreDistance[cell];
            localInlandDir = ShoreInlandGradient[cell];
            return localInlandDir.sqrMagnitude > 0.25f;
        }

        // ★ Phase I 优化：O(1) 查询局部点到最近海岸/河流/悬崖的保守安全距离（米），用于 SafeVelocityLocal 快速放行内陆移动。
        public float QueryInteriorSafeMargin(Vector3 localPos)
        {
            if (ShoreDistance == null || ShoreDistance.Length == 0) return 0f;
            int cell = Cell(localPos.normalized);
            return (uint)cell < (uint)ShoreDistance.Length ? ShoreDistance[cell] : 0f;
        }

        public bool ContainsDryMotionSweep(Vector3 start,Vector3 end,float bodyRadius)
        {
            CorridorChecks++;
            if(_motionCorridors==null||Settings.shoreClearance!=_motionClearance||
                !_motionCorridors.ContainsSweep(start,end,bodyRadius))return false;
            CorridorAccepted++;
            return true;
        }

        public bool TryDryMotionRadius(Vector3 center,out float radius,out float waterUpper)
        {
            if(_motionCorridors!=null&&Settings.shoreClearance==_motionClearance&&
                _motionCorridors.TrySafeRadius(center,out radius,out waterUpper))return true;
            radius=0;waterUpper=0;
            return false;
        }

        // ★ 适配：只按精确方向缓存实测地形和水位；格子碰撞覆盖，不拿相邻点的水位替代细河。
        private ref ShoreSample Slot(Vector3 direction)
        {
            uint hash=(uint)direction.GetHashCode();
            hash^=hash>>16;hash*=0x7feb352d;hash^=hash>>15;
            ref var slot=ref _shoreSamples[hash&(uint)(_shoreSamples.Length-1)];
            if(!slot.direction.Equals(direction))slot=new ShoreSample{direction=direction};
            return ref slot;
        }

        public float WaterRadius(Vector3 direction)
        {
            if(_shoreSamples==null||Terrain.Hydrology==null||!DarwinPark.Core.SimulationOptimization.Current.shoreSampleReuse)
                return PlanetCoordinate.WaterSurfaceRadius(Terrain,direction);
            ref var slot=ref Slot(direction);
            if(!slot.hasWater)
            {
                slot.water=PlanetCoordinate.WaterSurfaceRadius(Terrain,direction);
                slot.hasWater=true;
            }
            return slot.water;
        }

        private bool DrySample(Vector3 direction,bool cache,out float ground)
        {
            if(!cache)
            {
                ground=PlanetCoordinate.SurfaceRadius(Terrain,direction);
                return HasDryClearance(direction,ground);
            }
            ref var slot=ref Slot(direction);
            if(!slot.hasGround)
            {
                slot.ground=PlanetCoordinate.SurfaceRadius(Terrain,direction);
                slot.hasGround=true;
            }
            ground=slot.ground;
            // ★ 适配：整段仍采样坡度和身体两侧；单个地表样本高过所有水面时无需求出具体水位。
            if (ground-_highestWaterRadius>Settings.shoreClearance) return true;
            if(!slot.hasWater)
            {
                if(Terrain.Hydrology!=null&&DarwinPark.Core.SimulationOptimization.Current.shoreWaterUpperBounds)
                {
                    if(!Terrain.Hydrology.WaterForShore(direction,Terrain.Radius,Terrain.HeightScale,
                        ground,Settings.shoreClearance,out slot.water)) return true;
                }
                else slot.water=Terrain.Hydrology==null?_surfaceRadius:PlanetCoordinate.WaterSurfaceRadius(Terrain,direction);
                slot.hasWater=true;
            }
            return ground-slot.water>Settings.shoreClearance;
        }
        // ★ 适配：真实生成数据用三角形高度；仅无网格的工具/测试数据回退到高度图。
        public float SurfaceHeight(Vector3 direction)=>(PlanetCoordinate.SurfaceRadius(Terrain,direction)-Terrain.Radius)/Mathf.Max(.001f,Terrain.HeightScale);
        public bool Dry(Vector3 direction)
            => DrySample(direction,UseShoreCache,out _);
        private bool UseShoreCache=>_shoreSamples!=null&&DarwinPark.Core.SimulationOptimization.Current.shoreSampleReuse;
        // ★ 适配：真实水位和地形半径只采样一次；即使岸线余量设置为零也不能走入浅水。
        private bool HasDryClearance(Vector3 direction,float ground)
            => ground - _highestWaterRadius > Settings.shoreClearance ||
                ground - WaterRadius(direction) > Settings.shoreClearance;
        public bool Segment(Vector3 a,Vector3 b)
        {
            // ★ 修复（防Bug回归）：物理步的微小夹角用 acos(dot) 会舍入为零，错误放大坡度并清掉启动速度；半角弦长保留短距离精度。
            a=a.normalized;b=b.normalized;
            float distance=2*Mathf.Atan2((a-b).magnitude,(a+b).magnitude)*_surfaceRadius;
            int steps=Mathf.Max(1,Mathf.CeilToInt(distance/_segmentStep));float previous=0;
            float riseLimit = _slopeLimit * Mathf.Max(.001f, distance / steps);
            bool cache=UseShoreCache;
            for (int i = 0; i <= steps; i++)
            {
                var direction = i == 0 ? a : i == steps ? b : Vector3.Slerp(a,b,i/(float)steps);
                if (!DrySample(direction,cache,out float ground) || i > 0 && Mathf.Abs(ground-previous)>riseLimit) return false;
                previous = ground;
            }
            return true;
        }
        public int Cell(Vector3 direction){var uv=PlanetTerrainSampler.DirectionToUV(direction);return Mathf.Min(Height-1,(int)(uv.y*Height))*Width+Mathf.Min(Width-1,(int)(uv.x*Width));}
        public int Closest(Vector3 direction)
        {if(!Dry(direction))return -1;int cell=Cell(direction);if(Walkable[cell]&&Segment(direction,Directions[cell]))return cell;int best=-1;float distance=float.PositiveInfinity;int x=cell%Width,y=cell/Width;for(int dy=-2;dy<=2;dy++)for(int dx=-2;dx<=2;dx++){if(y+dy<0||y+dy>=Height)continue;int i=(y+dy)*Width+(x+dx+Width)%Width;if(!Walkable[i])continue;float d=(Directions[i]-direction).sqrMagnitude;if(d<distance&&Segment(direction,Directions[i])){best=i;distance=d;}}return best;}
        public bool Connected(Vector3 a,Vector3 b){int start=Closest(a),goal=Closest(b);return start>=0&&goal>=0&&Regions[start]==Regions[goal];}
        public bool Linked(int cell,int edge)=>(_edges[cell]&(1<<edge))!=0;
        public int Neighbour(int cell,int edge){int y=cell/Width+DY[edge];return y<0||y>=Height?-1:y*Width+(cell%Width+DX[edge]+Width)%Width;}
    }
}
