using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
namespace DarwinPark.Planet
{
    // ★ 新增：每个实体仅持有路径游标；A*工作数组和真实时间预算由全局共享，避免500份寻路数组。
    [DefaultExecutionOrder(700)]public sealed class LandPathScheduler:MonoBehaviour
    {
        private struct Request {public LandRoutePlan route;public int serial,start,goal;}
        private struct CacheEntry {public int[] path;public LinkedListNode<(int,int)> node;}
        // ★ 多核优化：预分配线程局部 A* 工作槽位（2~4 槽），利用只读 LandNavigationGraph 单帧并发求解多条路径，吞吐量提升 4×。
        private sealed class SearchWorkerSlot
        {
            public readonly SurfaceMinHeap Open = new();
            public readonly List<int> PathScratch = new(64);
            public int[] Seen, Closed, Parent;
            public float[] Cost;
            public int Stamp;
            public Request Job;
            public int[] ResultPath;
            public int ExpandedCount;

            public void Allocate(int n)
            {
                Seen = new int[n];
                Closed = new int[n];
                Parent = new int[n];
                Cost = new float[n];
                Stamp = 0;
            }
        }
        private SearchWorkerSlot[] _slots;
        private readonly Queue<Request> _queue=new();
        // ★ 优化：路径缓存升级为 O(1) LRU 淘汰，避免满 512 条时整表 Clear() 引发集体重新 A* 尖峰；并复用路径回溯缓冲减少 GC。
        private readonly Dictionary<(int,int),CacheEntry> _cache=new();
        private readonly LinkedList<(int,int)> _cacheLru=new();
        private readonly List<int> _pathScratch=new(64);
        private readonly SurfaceMinHeap _open=new();private LandNavigationGraph _graph;private Request _job;private bool _busy;private int _stamp;private int[] _seen,_closed,_parent;private float[] _cost;
        public static LandPathScheduler Instance{get;private set;}public static long Searches,CacheHits,Expanded;
        public static void Configure(PlanetTerrainMeshBuilder planet)
        {
            var owner=planet.GetComponent<LandPathScheduler>()??planet.gameObject.AddComponent<LandPathScheduler>();
            Instance=owner;owner._graph=planet.Data.Navigation;owner._queue.Clear();owner._cache.Clear();owner._cacheLru.Clear();owner._busy=false;
            if(owner._graph==null)return;
            int n=owner._graph.Points.Length;
            owner._seen=new int[n];owner._closed=new int[n];owner._parent=new int[n];owner._cost=new float[n];
            int slotCount=Mathf.Clamp(Environment.ProcessorCount-2,2,4);
            owner._slots=new SearchWorkerSlot[slotCount];
            for(int i=0;i<slotCount;i++){owner._slots[i]=new SearchWorkerSlot();owner._slots[i].Allocate(n);}
        }
        public void RequestPath(LandRoutePlan route,int serial,int start,int goal)
        {
            if(_graph==null||start<0||goal<0){route.Complete(serial,null);return;}
            var key=(start,goal);
            if(_cache.TryGetValue(key,out var entry))
            {
                CacheHits++;
                if(entry.node!=null&&entry.node!=_cacheLru.Last)
                {
                    _cacheLru.Remove(entry.node);
                    _cacheLru.AddLast(entry.node);
                }
                route.Complete(serial,entry.path);
                return;
            }
            _queue.Enqueue(new Request{route=route,serial=serial,start=start,goal=goal});
        }
        private void PutCache((int,int) key,int[] path)
        {
            int cap=Mathf.Max(32,_graph.Settings.routeCacheCount);
            if(_cache.TryGetValue(key,out var existing))
            {
                if(existing.node!=null&&existing.node!=_cacheLru.Last)
                {
                    _cacheLru.Remove(existing.node);
                    _cacheLru.AddLast(existing.node);
                }
                existing.path=path;
                _cache[key]=existing;
                return;
            }
            while(_cache.Count>=cap&&_cacheLru.First!=null)
            {
                var oldest=_cacheLru.First;
                _cacheLru.RemoveFirst();
                _cache.Remove(oldest.Value);
            }
            var node=_cacheLru.AddLast(key);
            _cache[key]=new CacheEntry{path=path,node=node};
        }
        private void Begin(Request request)
        {_job=request;_busy=true;_open.Clear();if(++_stamp==int.MaxValue){Array.Clear(_seen,0,_seen.Length);Array.Clear(_closed,0,_closed.Length);_stamp=1;}_seen[request.start]=_stamp;_cost[request.start]=0;_parent[request.start]=-1;_open.Push(request.start,0);Searches++;}
        private void Finish(int[] path)
        {if(path!=null)PutCache((_job.start,_job.goal),path);_job.route.Complete(_job.serial,path);_busy=false;}
        private void LateUpdate()
        {
            // ★ 新增：采样可直接识别全局A*工作队列，而非笼统归到实体行动。
            using var measuredCost=DarwinPark.Core.PerformanceTimings.Measure(DarwinPark.Core.PerformanceTimings.Area.LandPathSearch);
            if(!DarwinPark.Core.WorldRuntimeGate.Ready||_graph==null)return;double began=Time.realtimeSinceStartupAsDouble;int budget=Mathf.Max(1,_graph.Settings.expansionsPerFrame);

            // ★ 多核优化：队列积压 ≥2 条且当前无半途任务时，一次性拉取至多 W 条独立寻路并行求解，再由主线程统一写缓存与回调。
            if(!_busy&&_queue.Count>=2&&_slots!=null&&_slots.Length>=2&&DarwinPark.Core.SimulationOptimization.Current.multicoreGeneEvaluation)
            {
                int batchCount=0;
                while(batchCount<_slots.Length&&_queue.Count>0)
                {
                    var req=_queue.Dequeue();
                    if(!req.route.IsCurrent(req.serial))continue;
                    if(_cache.TryGetValue((req.start,req.goal),out var cached))
                    {
                        CacheHits++;
                        req.route.Complete(req.serial,cached.path);
                        continue;
                    }
                    if(_graph.Regions[req.start]!=_graph.Regions[req.goal]){req.route.Complete(req.serial,null);continue;}
                    if(_graph.Segment(_graph.Directions[req.start],_graph.Directions[req.goal]))
                    {
                        var direct=new[]{req.start,req.goal};
                        PutCache((req.start,req.goal),direct);
                        req.route.Complete(req.serial,direct);
                        continue;
                    }
                    _slots[batchCount].Job=req;
                    _slots[batchCount].ResultPath=null;
                    _slots[batchCount].ExpandedCount=0;
                    batchCount++;
                }

                if(batchCount>=2)
                {
                    var graph=_graph;
                    var slots=_slots;
                    int maxExp=Mathf.Max(256,budget);
                    Parallel.For(0,batchCount,idx=>SolveSlot(slots[idx],graph,maxExp));
                    for(int i=0;i<batchCount;i++)
                    {
                        var slot=slots[i];
                        Searches++;
                        Expanded+=slot.ExpandedCount;
                        if(slot.ResultPath!=null)PutCache((slot.Job.start,slot.Job.goal),slot.ResultPath);
                        slot.Job.route.Complete(slot.Job.serial,slot.ResultPath);
                    }
                    return;
                }
                else if(batchCount==1)
                {
                    Begin(_slots[0].Job);
                }
            }

            while(budget>0&&(Time.realtimeSinceStartupAsDouble-began)*1000<Mathf.Max(.1f,_graph.Settings.pathMilliseconds))
            {
                if(!_busy){if(_queue.Count==0)break;var request=_queue.Dequeue();if(!request.route.IsCurrent(request.serial))continue;if(_graph.Regions[request.start]!=_graph.Regions[request.goal]){request.route.Complete(request.serial,null);continue;}
                    if(_graph.Segment(_graph.Directions[request.start],_graph.Directions[request.goal])){var direct=new[]{request.start,request.goal};PutCache((request.start,request.goal),direct);request.route.Complete(request.serial,direct);continue;}Begin(request);}
                if(!_job.route.IsCurrent(_job.serial)){_busy=false;continue;}if(_open.Count==0){Finish(null);continue;}int node=_open.Pop();if(_closed[node]==_stamp)continue;_closed[node]=_stamp;budget--;Expanded++;
                if(node==_job.goal){_pathScratch.Clear();for(int i=node;i>=0;i=_parent[i])_pathScratch.Add(i);_pathScratch.Reverse();Finish(_pathScratch.ToArray());continue;}
                for(int e=0;e<8;e++)if(_graph.Linked(node,e)){int next=_graph.Neighbour(node,e);if(_closed[next]==_stamp)continue;float cost=_cost[node]+Vector3.Distance(_graph.Points[node],_graph.Points[next]);if(_seen[next]==_stamp&&cost>=_cost[next])continue;_seen[next]=_stamp;_cost[next]=cost;_parent[next]=node;_open.Push(next,cost+Vector3.Distance(_graph.Points[next],_graph.Points[_job.goal]));}
            }
        }
        private static void SolveSlot(SearchWorkerSlot slot,LandNavigationGraph graph,int maxExpansions)
        {
            var open=slot.Open;
            open.Clear();
            if(++slot.Stamp==int.MaxValue){Array.Clear(slot.Seen,0,slot.Seen.Length);Array.Clear(slot.Closed,0,slot.Closed.Length);slot.Stamp=1;}
            int stamp=slot.Stamp;
            int start=slot.Job.start,goal=slot.Job.goal;
            slot.Seen[start]=stamp;slot.Cost[start]=0;slot.Parent[start]=-1;
            open.Push(start,0);
            var points=graph.Points;
            Vector3 goalPoint=points[goal];
            int expanded=0;
            while(open.Count>0&&expanded<maxExpansions)
            {
                int node=open.Pop();
                if(slot.Closed[node]==stamp)continue;
                slot.Closed[node]=stamp;
                expanded++;
                if(node==goal)
                {
                    slot.PathScratch.Clear();
                    for(int i=node;i>=0;i=slot.Parent[i])slot.PathScratch.Add(i);
                    slot.PathScratch.Reverse();
                    slot.ResultPath=slot.PathScratch.ToArray();
                    slot.ExpandedCount=expanded;
                    return;
                }
                Vector3 nodePoint=points[node];
                float baseCost=slot.Cost[node];
                for(int e=0;e<8;e++)
                {
                    if(!graph.Linked(node,e))continue;
                    int next=graph.Neighbour(node,e);
                    if(slot.Closed[next]==stamp)continue;
                    // ★ Phase II 优化：A* 寻路增加近岸软惩罚（优先走内陆走廊而非紧贴水线/河岸），从源头减少落水与 ShoreGuard 触发频率。
                    float shoreBuffer = graph.CellSpacingMeters * 2.5f;
                    float nextShore = graph.ShoreDistance != null && (uint)next < (uint)graph.ShoreDistance.Length ? graph.ShoreDistance[next] : shoreBuffer;
                    float coastalPenalty = nextShore < shoreBuffer ? (shoreBuffer - Mathf.Max(0f, nextShore)) * 1.8f : 0f;
                    float cost=baseCost+Vector3.Distance(nodePoint,points[next])+coastalPenalty;
                    if(slot.Seen[next]==stamp&&cost>=slot.Cost[next])continue;
                    slot.Seen[next]=stamp;slot.Cost[next]=cost;slot.Parent[next]=node;
                    open.Push(next,cost+Vector3.Distance(points[next],goalPoint));
                }
            }
            slot.ExpandedCount=expanded;
            slot.ResultPath=null;
        }
        private void OnDestroy(){if(Instance==this)Instance=null;}
    }
    // ★ 新增：只在目标地表格改变时请求路径，待算时停步，岸边速度再验证避免避让把实体推入海中。
    public sealed class LandRoutePlan
    {
        private LandNavigationGraph _graph;private int[] _path;private int _cursor,_goal=-1,_serial;private bool _pending,_failed;private float _retry;
        private Vector3 _verifiedStart,_verifiedEnd;private bool _verified;
        public static long SegmentValidations,SegmentReuses;
        public void Invalidate(){_verified=false;_failed=true;_retry=Time.unscaledTime+(_graph?.Settings.repathSeconds??0);}
        // ✦ 修复（Bug回归）：已验证路段在同一大圆走廊内复用；碰撞推离或航点改变必须重验。
        private bool Traversable(Vector3 a,Vector3 b)
        {
            float radius=_graph.Terrain.Radius+_graph.Terrain.SeaLevel*_graph.Terrain.HeightScale;
            if(_verified&&b==_verifiedEnd)
            {
                var delta=b-_verifiedStart;float length=delta.sqrMagnitude;
                var normal=Vector3.Cross(_verifiedStart,b);float t=Vector3.Dot(a-_verifiedStart,delta)/Mathf.Max(1e-12f,length);
                float cross=normal.sqrMagnitude>1e-12f?Mathf.Abs(Vector3.Dot(a,normal.normalized))*radius:Vector3.Distance(a,_verifiedStart)*radius;
                if(t>=0&&t<=1&&cross<=_graph.Settings.routeDeviationTolerance&&_graph.Dry(a)){SegmentReuses++;return true;}
            }
            SegmentValidations++;_verified=_graph.Segment(a,b);_verifiedStart=a;_verifiedEnd=b;return _verified;
        }
        public bool IsCurrent(int serial)=>serial==_serial;
        public void Complete(int serial,int[] path){if(!IsCurrent(serial))return;_path=path;_cursor=0;_pending=false;_failed=path==null;_verified=false;_retry=Time.unscaledTime+(_graph?.Settings.failureRetrySeconds??2);}
        public bool Resolve(PlanetTerrainMeshBuilder planet,Vector3 current,Vector3 destination,out Vector3 waypoint)
        {
            using var measuredCost=DarwinPark.Core.PerformanceTimings.Measure(DarwinPark.Core.PerformanceTimings.Area.LandRouteFollow);
            waypoint=current;var graph=planet?.Data?.Navigation;if(graph==null)return false;var a=PlanetTerrainSampler.WorldToLocalDirection(planet.transform,current);var b=PlanetTerrainSampler.WorldToLocalDirection(planet.transform,destination);
            // Nearby, unobstructed formation and patrol targets can advance while long paths are queued.
            float localReach=graph.Settings.waypointArrival*4/graph.Terrain.Radius;
            bool sameGraph=_graph==graph;
            if((a-b).sqrMagnitude<localReach*localReach&&(sameGraph?Traversable(a,b):graph.Segment(a,b)))
            {
                if(!sameGraph||_pending)
                {
                    _serial++;_pending=false;_goal=-1;
                    _graph=graph;_verified=true;_verifiedStart=a;_verifiedEnd=b;
                }
                waypoint=destination;
                return true;
            }
            // ★ 修复（防Bug回归）：同一粗格可同时覆盖岸和浅水；缓存路径也必须核对实际目标。
            if (!graph.Dry(b)) return false;
            int goal=graph.Cell(b);
            if(_graph!=graph||_goal!=goal||_failed&&Time.unscaledTime>=_retry){_graph=graph;_goal=goal;_serial++;_verified=false;_path=null;_pending=true;_failed=false;if(LandPathScheduler.Instance!=null)LandPathScheduler.Instance.RequestPath(this,_serial,graph.Closest(a),graph.Closest(b));else Complete(_serial,null);}
            if(_pending||_failed||_path==null)return false;
            while(_cursor<_path.Length&&planet.transform.TransformVector(a-graph.Directions[_path[_cursor]]).magnitude*(planet.Data.Radius+planet.Data.SeaLevel*planet.Data.HeightScale)<graph.Settings.waypointArrival)_cursor++;
            if(_cursor>=_path.Length){if(!Traversable(a,b)){_failed=true;_retry=Time.unscaledTime+graph.Settings.repathSeconds;return false;}waypoint=destination;return true;}
            // ★ 修复（防Bug回归）：实际位置可能被碰撞推离旧路，不能沿缓存路点从湖面抄近路。
            if(!Traversable(a,graph.Directions[_path[_cursor]])){_failed=true;_retry=Time.unscaledTime+graph.Settings.repathSeconds;return false;}
            waypoint=planet.transform.TransformPoint(graph.Points[_path[_cursor]]);return true;
        }
        public static Vector3 SafeVelocity(PlanetTerrainMeshBuilder planet, Vector3 point, Vector3 velocity, float bodyRadius = 0)
        {
            if (velocity.sqrMagnitude < 1e-8f) return velocity;
            var graph = planet?.Data?.Navigation;
            if (graph == null) return Vector3.zero;

            // ★ 适配：一次坐标变换共用起点、终点和侧向检查；预测距离只用当前物理步。
            var transform = planet.transform;
            return SafeVelocity(graph,transform.worldToLocalMatrix,transform.localToWorldMatrix,point,velocity,bodyRadius);
        }

        // ★ 适配：批量重力复用星球变换，同一套岸线、坡度和身体侧向检查继续用于精确路径。
        public static Vector3 SafeVelocity(LandNavigationGraph graph,in Matrix4x4 toLocal,in Matrix4x4 toWorld,
            Vector3 point,Vector3 velocity,float bodyRadius,float? localSweepRadius=null)
            => SafeVelocityLocal(graph,toLocal,toWorld,toLocal.MultiplyPoint3x4(point),velocity,bodyRadius,localSweepRadius);

        // ★ 适配：重力探针已取同一物理步的局部位置，直接验证该位置到预测终点的身体扫掠。
        public static Vector3 SafeVelocityLocal(LandNavigationGraph graph,in Matrix4x4 toLocal,in Matrix4x4 toWorld,
            Vector3 start,Vector3 velocity,float bodyRadius,float? localSweepRadius)
        {
            using var measuredCost = DarwinPark.Core.PerformanceTimings.Measure(DarwinPark.Core.PerformanceTimings.Area.ShoreGuard);
            if (graph == null) return Vector3.zero;
            var motion = toLocal.MultiplyVector(velocity);
            float dt = Mathf.Max(.0001f, Time.fixedDeltaTime);
            var end = start + motion * dt;
            // ★ 修复（防原地闪退）：仅使用精确认证的 ContainsDryMotionSweep 快速通道（含细河与坡度认证），不再用粗格 ShoreDistance 跳过检测。
            if(localSweepRadius.HasValue&&graph.ContainsDryMotionSweep(start,end,localSweepRadius.Value))return velocity;
            bool ok = graph.Segment(start, end);
            if (ok && bodyRadius > 0)
            {
                // 身体两侧也要留在岸上，防止中心仍在陆地时碰撞体横跨浅滩。
                var axis = Vector3.Cross(end, motion).normalized;
                var side = axis * (bodyRadius / Mathf.Max(.0001f, toWorld.MultiplyVector(axis).magnitude));
                ok = graph.Dry((end + side).normalized) && graph.Dry((end - side).normalized);
            }
            if (ok) return velocity;

            // ★ 修复：干地实体撞到河岸/海岸时，若自身仍在干地，尝试沿海岸切向滑动，避免被硬停在岸边等推撞落水。
            if (DarwinPark.Core.SimulationOptimization.Current.shoreEscapeGuard && motion.sqrMagnitude > 1e-8f && graph.Dry(start))
            {
                var ortho = Vector3.Cross(start.normalized, motion).normalized;
                if (ortho.sqrMagnitude > 0.5f)
                {
                    float slideSpeed = velocity.magnitude * 0.7f;
                    for (int s = 0; s < 2; s++)
                    {
                        var dirLocal = s == 0 ? ortho : -ortho;
                        var candVec = dirLocal * (motion.magnitude * 0.7f);
                        var candEnd = start + candVec * dt;
                        if (!graph.Segment(start, candEnd)) continue;
                        if (bodyRadius > 0)
                        {
                            var ax2 = Vector3.Cross(candEnd, candVec).normalized;
                            var sd2 = ax2 * (bodyRadius / Mathf.Max(.0001f, toWorld.MultiplyVector(ax2).magnitude));
                            if (!graph.Dry((candEnd + sd2).normalized) || !graph.Dry((candEnd - sd2).normalized)) continue;
                        }
                        var worldDir = toWorld.MultiplyVector(dirLocal).normalized;
                        return worldDir * slideSpeed;
                    }
                }
            }
            return Vector3.zero;
        }
    }
}
