using System.Linq;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Genetics;
using DarwinPark.Planet;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using UnityEngine;

namespace DarwinPark.UI
{
    // ★ 新增：清理和世界设置只由权威端执行，UI隐藏之外仍保留服务端权限校验。
    public static class WorldEntityActions
    {
        public static bool SetLimit(int limit,bool running)
        {
            var world=Object.FindFirstObjectByType<WorldSessionManager>();
            if(WorldAuthority.IsReplica||!WorldAuthority.CanEdit||!WorldRuntimeGate.Ready||WorldRuntimeGate.Loading||limit<0||world?.Current==null)return false;
            var previous=EntityPopulationLimit.Capture();
            try
            {
                var next=EntityPopulationLimit.Capture();next.entityLimit=limit;
                EntityPopulationLimit.UseSnapshot(next);world.Current.gameSettings=EntityPopulationLimit.Capture();world.SaveNow(running);return true;
            }
            catch{EntityPopulationLimit.UseSnapshot(previous);world.Current.gameSettings=previous;throw;}
        }
        public static bool ClearAll()
        {
            if(WorldAuthority.IsReplica||!WorldAuthority.CanSandboxEdit||!WorldRuntimeGate.Ready||WorldRuntimeGate.Loading)return false;
            foreach(var job in Object.FindObjectsByType<RandomPlanetSpawner>(FindObjectsSortMode.None))job.Cancel();
            PopulationMaintenance.SuspendAll();
            GameplayPresentation.ClearWorld?.Invoke();var entities=EntityRegistry.All.ToArray();
            // ★ 修复（防Bug回归）：先释放运输关系再注销全体，避免清理工匠时将已清理的活体重新激活。
            foreach(var entity in entities){entity.GetComponent<EntityManualControl>()?.Release();var member=entity.GetComponent<AntColonyMember>();if(member!=null)AntColonyWorker.Release(member);}
            foreach(var entity in entities)if(entity!=null){entity.gameObject.SetActive(false);Object.Destroy(entity.gameObject);}
            EntityRegistry.Clear();
            var world=Object.FindFirstObjectByType<WorldSessionManager>();if(world?.Current!=null)world.SaveNow(ServiceLocator.Get<SimulationClock>().IsRunning);
            Debug.Log("[实体清理] 已清除全部实体："+entities.Length);return true;
        }
        // ★ 适配：批量落点和权限属于玩法服务，不由界面工具承担权威计算。
        public static int SpawnBatch(Genome genome,Vector3 point,Vector3 outward,float height,int count,float spacing)
        {
            if(WorldAuthority.IsReplica||!WorldAuthority.CanSandboxEdit||DarwinEntity.Spawner==null||
                !float.IsFinite(height)||!float.IsFinite(spacing)||!ValidPlacementGenome(genome))return 0;
            var builder=Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();
            if(builder==null)return 0;
            var ground=builder.GetComponent<MeshCollider>();if(ground==null)return 0;
            var a=Vector3.Cross(outward,Mathf.Abs(outward.y)>.95f?Vector3.right:Vector3.up).normalized;
            var b=Vector3.Cross(outward,a);int spawned=0;
            float outer=ground.bounds.extents.magnitude+Mathf.Max(height,Physics.defaultContactOffset);
            var sleepers=new List<(Rigidbody body,EntityGeneController genes,Collider collider,RaycastHit hit)>();
            for(int i=0;i<count&&EntityPopulationLimit.CanSpawn;i++)
            {
                float radius=spacing*Mathf.Sqrt(i), angle=i*2.39996323f;
                var dir=(point-builder.transform.position+a*(Mathf.Cos(angle)*radius)+b*(Mathf.Sin(angle)*radius)).normalized;
                if(!ground.Raycast(new Ray(builder.transform.position+dir*outer,-dir),out var hit,outer))continue;
                var entity=EntitySpawnCapture.Create(Genome.Copy(genome),hit.point);
                if(entity==null)continue;
                spawned++;
                var body=entity.GetComponent<Rigidbody>();
                var collider=entity.GetComponent<Collider>();
                SnapToSurface(entity.transform,body,collider,hit);
                if(body!=null&&!body.isKinematic&&collider!=null&&entity.Genes.GetAttribute("moveSpeed")<=0&&
                    !builder.IsSubmergedLocal(builder.transform.InverseTransformPoint(body.position)))
                    sleepers.Add((body,entity.Genes,collider,hit));
            }
            // ★ 适配：同批只同步一次碰撞体，沿用已验证地面才能休眠的原规则。
            if(sleepers.Count>0)Physics.SyncTransforms();
            foreach(var item in sleepers)StationaryBodyRest.TryRest(item.body,item.genes,item.collider,item.hit,builder.transform);
            return spawned;
        }

        public static bool ValidPlacementGenome(Genome genome)
        {
            if(genome==null)return true;
            if(genome.Genes==null||genome.Genes.Count>LanSettings.Current.maximumGenomeGenes)return false;
            try{MorphologyRegistry.ValidateGenome(genome);}catch(System.Exception){return false;}
            return genome.Genes.All(g=>g!=null&&g.MissingStateIds!=null&&float.IsFinite(g.CopyStrength)&&g.CopyStrength>=0&&
                float.IsFinite(g.Value)&&g.Value>=0&&g.Value<=100&&!string.IsNullOrEmpty(g.DefinitionId)&&GeneDatabase.Get(g.DefinitionId)!=null);
        }

        // ★ 修复（防Bug回归）：手动投放直接按碰撞体支撑高度贴地，避免从预览偏移高度落下后滚动。
        public static void SnapToSurface(Transform target,Rigidbody body,Collider collider,RaycastHit hit)
        {
            Vector3 normal=hit.normal;
            Quaternion rotation=Quaternion.FromToRotation(target.up,normal)*target.rotation;
            target.rotation=rotation;
            float support=SurfaceSupport(target,collider,normal);
            var point=hit.point+normal*(support+Physics.defaultContactOffset*.5f);
            target.SetPositionAndRotation(point,rotation);
            if(body==null)return;
            body.position=point;
            body.rotation=rotation;
            if(!body.isKinematic){body.linearVelocity=Vector3.zero;body.angularVelocity=Vector3.zero;}
        }

        private static float SurfaceSupport(Transform target,Collider collider,Vector3 normal)
        {
            if(collider==null)return 0;
            var pose=collider.transform;
            if(collider is SphereCollider sphere)
            {
                var scale=pose.lossyScale;
                float radius=sphere.radius*Mathf.Max(Mathf.Abs(scale.x),Mathf.Abs(scale.y),Mathf.Abs(scale.z));
                return radius-Vector3.Dot(pose.TransformPoint(sphere.center)-target.position,normal);
            }
            if(collider is BoxCollider box)
            {
                var half=box.size*.5f;
                return Mathf.Abs(Vector3.Dot(pose.TransformVector(Vector3.right*half.x),normal))+
                    Mathf.Abs(Vector3.Dot(pose.TransformVector(Vector3.up*half.y),normal))+
                    Mathf.Abs(Vector3.Dot(pose.TransformVector(Vector3.forward*half.z),normal))-
                    Vector3.Dot(pose.TransformPoint(box.center)-target.position,normal);
            }
            var bounds=collider.bounds;
            return Vector3.Dot(bounds.extents,new Vector3(Mathf.Abs(normal.x),Mathf.Abs(normal.y),Mathf.Abs(normal.z)))-
                Vector3.Dot(bounds.center-target.position,normal);
        }
    }
}
