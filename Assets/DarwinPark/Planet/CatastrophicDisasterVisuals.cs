using System.Collections.Generic;
using DarwinPark.Core;
using UnityEngine;

namespace DarwinPark.Planet
{
    /// <summary>
    /// ★ 新增：在星球表面渲染陨石撞击（火球/冲击波/陨石坑余烬）、火山喷发（熔岩口/火山灰柱）与局部温度异常范围提示。
    /// 轻量级 LineRenderer + 基础体，不产生每帧 GC。
    /// </summary>
    public sealed class CatastrophicDisasterVisuals : MonoBehaviour
    {
        private sealed class VisualNode
        {
            public GameObject Root;
            public LineRenderer Ring;
            public Transform Core;
            public Transform Plume;
            public Material CoreMat;
            public Material PlumeMat;
            public Material RingMat;
            public ParticleSystem Particles;
            public Material ParticleMat;
            public CatastrophicDisasterKind Kind;
        }

        private readonly Dictionary<string, VisualNode> _nodes = new();
        private readonly List<string> _staleIds = new();
        private PlanetTerrainMeshBuilder _planet;
        private Shader _lineShader;
        private Shader _litShader;

        private void Awake()
        {
            _planet = GetComponent<PlanetTerrainMeshBuilder>();
        }

        private void OnDestroy()
        {
            foreach (var kv in _nodes) DestroyNode(kv.Value);
            _nodes.Clear();
        }

        private void LateUpdate()
        {
            if (!RenderDecouplingRuntime.WillRenderFrame) return;
            if (_planet == null) _planet = GetComponent<PlanetTerrainMeshBuilder>();
            if (_planet == null || _planet.Data == null) return;

            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : 0f;
            var active = CatastrophicDisasters.Current;

            // 清理已过期节点
            _staleIds.Clear();
            foreach (var id in _nodes.Keys)
            {
                bool alive = false;
                for (int i = 0; i < active.Count; i++)
                {
                    if (active[i].id == id && active[i].endsAt > now) { alive = true; break; }
                }
                if (!alive) _staleIds.Add(id);
            }
            for (int i = 0; i < _staleIds.Count; i++)
            {
                if (_nodes.TryGetValue(_staleIds[i], out var node))
                {
                    DestroyNode(node);
                    _nodes.Remove(_staleIds[i]);
                }
            }

            // 创建并动画更新活跃灾变
            for (int i = 0; i < active.Count; i++)
            {
                var d = active[i];
                if (d.endsAt <= now || d.isGlobal) continue;
                if (!_nodes.TryGetValue(d.id, out var node))
                {
                    node = CreateNode(d);
                    if (node != null) _nodes[d.id] = node;
                }
                if (node != null) UpdateNode(node, d, now);
            }
        }

        private VisualNode CreateNode(CatastrophicDisaster d)
        {
            _lineShader ??= Resources.Load<Shader>("PlanetFlowOverlay") ?? Shader.Find("Sprites/Default");
            _litShader ??= Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
            if (_lineShader == null || _litShader == null) return null;

            var root = new GameObject("DisasterVfx_" + d.id);
            root.transform.SetParent(transform, false);
            root.layer = gameObject.layer;

            var ringGo = new GameObject("Ring", typeof(LineRenderer));
            ringGo.transform.SetParent(root.transform, false);
            ringGo.layer = gameObject.layer;
            var lr = ringGo.GetComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.loop = true;
            var ringMat = new Material(_lineShader);
            lr.sharedMaterial = ringMat;
            Color ringColor = d.kind switch
            {
                CatastrophicDisasterKind.Meteor => new Color(1f, 0.42f, 0.12f, 0.9f),
                CatastrophicDisasterKind.Volcano => new Color(1f, 0.25f, 0.08f, 0.9f),
                CatastrophicDisasterKind.Heatwave => new Color(1f, 0.65f, 0.18f, 0.75f),
                CatastrophicDisasterKind.AcidRain => new Color(0.58f, 0.92f, 0.18f, 0.85f),
                CatastrophicDisasterKind.Drought => new Color(0.92f, 0.56f, 0.16f, 0.80f),
                _ => new Color(0.35f, 0.82f, 1f, 0.75f)
            };
            lr.startColor = lr.endColor = ringColor;
            lr.widthMultiplier = 1.1f;

            var node = new VisualNode
            {
                Root = root,
                Ring = lr,
                RingMat = ringMat,
                Kind = d.kind
            };

            if (d.kind == CatastrophicDisasterKind.Meteor || d.kind == CatastrophicDisasterKind.Volcano)
            {
                var coreGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                coreGo.name = "Core";
                coreGo.transform.SetParent(root.transform, false);
                coreGo.layer = gameObject.layer;
                var col = coreGo.GetComponent<Collider>();
                if (col != null) Destroy(col);
                var coreMat = new Material(_litShader);
                coreMat.color = d.kind == CatastrophicDisasterKind.Meteor
                    ? new Color(1f, 0.55f, 0.12f, 1f)
                    : new Color(1f, 0.28f, 0.05f, 1f);
                coreGo.GetComponent<MeshRenderer>().sharedMaterial = coreMat;
                node.Core = coreGo.transform;
                node.CoreMat = coreMat;

                var plumeGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                plumeGo.name = "Plume";
                plumeGo.transform.SetParent(root.transform, false);
                plumeGo.layer = gameObject.layer;
                var pCol = plumeGo.GetComponent<Collider>();
                if (pCol != null) Destroy(pCol);
                var plumeMat = new Material(_litShader);
                plumeMat.color = d.kind == CatastrophicDisasterKind.Meteor
                    ? new Color(0.28f, 0.24f, 0.22f, 0.85f)
                    : new Color(0.22f, 0.18f, 0.16f, 0.9f);
                plumeGo.GetComponent<MeshRenderer>().sharedMaterial = plumeMat;
                node.Plume = plumeGo.transform;
                node.PlumeMat = plumeMat;
            }
            else if (d.kind == CatastrophicDisasterKind.AcidRain || d.kind == CatastrophicDisasterKind.Drought)
            {
                // ★ 新增（阶段 2.6）：酸雨/干旱专属气候染色云盖 + 专属降酸/扬尘粒子特效。
                bool isAcid = d.kind == CatastrophicDisasterKind.AcidRain;
                var canopyGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                canopyGo.name = isAcid ? "AcidCloudCanopy" : "DroughtHeatHaze";
                canopyGo.transform.SetParent(root.transform, false);
                canopyGo.layer = gameObject.layer;
                var cCol = canopyGo.GetComponent<Collider>();
                if (cCol != null) Destroy(cCol);
                var cMat = new Material(_litShader);
                cMat.color = isAcid
                    ? new Color(0.46f, 0.78f, 0.18f, 0.42f)
                    : new Color(0.88f, 0.54f, 0.18f, 0.30f);
                canopyGo.GetComponent<MeshRenderer>().sharedMaterial = cMat;
                node.Core = canopyGo.transform;
                node.CoreMat = cMat;

                var psGo = new GameObject(isAcid ? "AcidRainParticles" : "DroughtDustParticles");
                psGo.transform.SetParent(root.transform, false);
                psGo.layer = gameObject.layer;
                var ps = psGo.AddComponent<ParticleSystem>();
                var main = ps.main;
                main.loop = true;
                main.simulationSpace = ParticleSystemSimulationSpace.Local;
                main.maxParticles = 96;
                main.startLifetime = isAcid ? 1.2f : 2.6f;
                main.startSpeed = isAcid ? 18f : 3.2f;
                main.startSize = isAcid ? 0.35f : 0.85f;
                main.startColor = isAcid
                    ? new Color(0.68f, 0.98f, 0.24f, 0.85f)
                    : new Color(0.92f, 0.66f, 0.30f, 0.58f);

                var emission = ps.emission;
                emission.rateOverTime = isAcid ? 48f : 26f;

                var shape = ps.shape;
                shape.shapeType = ParticleSystemShapeType.Circle;
                shape.radius = Mathf.Clamp(_planet.radius * Mathf.Sin(Mathf.Clamp(d.radiusRadians, 0.03f, 0.6f)), 6f, 32f);
                // 酸雨从高空向下滴落（-Y），干旱扬尘从地表缓慢升腾（+Y）
                shape.rotation = isAcid ? new Vector3(90f, 0f, 0f) : new Vector3(-90f, 0f, 0f);

                var psRend = psGo.GetComponent<ParticleSystemRenderer>();
                var psMat = new Material(_lineShader);
                psMat.color = main.startColor.color;
                psRend.sharedMaterial = psMat;
                psRend.renderMode = isAcid ? ParticleSystemRenderMode.Stretch : ParticleSystemRenderMode.Billboard;
                if (isAcid) psRend.lengthScale = 3.2f;

                node.Particles = ps;
                node.ParticleMat = psMat;
            }

            RebuildRing(node, d.centerDirection, d.radiusRadians);
            return node;
        }

        private void RebuildRing(VisualNode node, Vector3 dir, float radiusRad)
        {
            const int segs = 48;
            node.Ring.positionCount = segs;
            var data = _planet.Data;
            var east = Vector3.Cross(Mathf.Abs(dir.y) > 0.98f ? Vector3.right : Vector3.up, dir).normalized;
            var north = Vector3.Cross(dir, east);
            float sinR = Mathf.Sin(Mathf.Clamp(radiusRad, 0.01f, Mathf.PI * 0.45f));
            for (int i = 0; i < segs; i++)
            {
                float theta = 2f * Mathf.PI * i / segs;
                var offset = (east * Mathf.Cos(theta) + north * Mathf.Sin(theta)) * sinR;
                var pointDir = (dir * Mathf.Sqrt(Mathf.Max(0.0001f, 1f - offset.sqrMagnitude)) + offset).normalized;
                float surface = Mathf.Max(PlanetCoordinate.SurfaceRadius(data, pointDir), PlanetCoordinate.WaterSurfaceRadius(data, pointDir));
                node.Ring.SetPosition(i, pointDir * (surface + 1.2f));
            }
        }

        private void UpdateNode(VisualNode node, CatastrophicDisaster d, float now)
        {
            var data = _planet.Data;
            Vector3 dir = d.centerDirection;
            float surface = Mathf.Max(PlanetCoordinate.SurfaceRadius(data, dir), PlanetCoordinate.WaterSurfaceRadius(data, dir));
            float p = d.Progress(now);
            float pulse = 0.85f + 0.15f * Mathf.Sin(Time.unscaledTime * 5f);

            if (node.Kind == CatastrophicDisasterKind.Meteor && node.Core != null && node.Plume != null)
            {
                // 前 8% 时间陨石高速坠落并爆发火球，之后转为陨石坑余烬与上升烟柱
                if (p < 0.08f)
                {
                    float fallT = 1f - (p / 0.08f);
                    float altitude = fallT * 65f;
                    node.Core.localPosition = dir * (surface + altitude);
                    float s = Mathf.Lerp(4.5f, 2.0f, fallT);
                    node.Core.localScale = Vector3.one * s;
                    node.Plume.gameObject.SetActive(false);
                }
                else
                {
                    node.Core.localPosition = dir * (surface + 0.4f);
                    float glowScale = Mathf.Lerp(5.5f, 1.8f, p) * pulse;
                    node.Core.localScale = new Vector3(glowScale, glowScale * 0.5f, glowScale);
                    node.Core.localRotation = Quaternion.FromToRotation(Vector3.up, dir);

                    node.Plume.gameObject.SetActive(true);
                    float plumeH = Mathf.Lerp(12f, 24f, Mathf.Min(1f, p * 2f));
                    node.Plume.localPosition = dir * (surface + plumeH * 0.5f);
                    node.Plume.localRotation = Quaternion.FromToRotation(Vector3.up, dir);
                    node.Plume.localScale = new Vector3(3.2f * pulse, plumeH * 0.5f, 3.2f * pulse);
                }
            }
            else if (node.Kind == CatastrophicDisasterKind.Volcano && node.Core != null && node.Plume != null)
            {
                node.Core.localPosition = dir * (surface + 0.5f);
                node.Core.localRotation = Quaternion.FromToRotation(Vector3.up, dir);
                float mouth = 4.2f * pulse;
                node.Core.localScale = new Vector3(mouth, 1.8f, mouth);

                node.Plume.gameObject.SetActive(true);
                float plumeH = 18f + 4f * Mathf.Sin(Time.unscaledTime * 3.2f);
                node.Plume.localPosition = dir * (surface + plumeH * 0.5f);
                node.Plume.localRotation = Quaternion.FromToRotation(Vector3.up, dir);
                node.Plume.localScale = new Vector3(2.8f + 0.6f * pulse, plumeH * 0.5f, 2.8f + 0.6f * pulse);
            }
            else if ((node.Kind == CatastrophicDisasterKind.AcidRain || node.Kind == CatastrophicDisasterKind.Drought) && node.Core != null)
            {
                bool isAcid = node.Kind == CatastrophicDisasterKind.AcidRain;
                float span = Mathf.Clamp(_planet.radius * Mathf.Sin(Mathf.Clamp(d.radiusRadians, 0.03f, 0.6f)), 6f, 32f);
                float alt = isAcid ? 18f : 4.5f;
                node.Core.localPosition = dir * (surface + alt);
                node.Core.localRotation = Quaternion.FromToRotation(Vector3.up, dir);
                node.Core.localScale = new Vector3(span * 1.4f * pulse, isAcid ? 3.2f : 1.6f, span * 1.4f * pulse);

                if (node.Particles != null)
                {
                    var pTr = node.Particles.transform;
                    pTr.localPosition = dir * (surface + (isAcid ? 19f : 1.2f));
                    pTr.localRotation = Quaternion.FromToRotation(Vector3.up, dir);
                }
            }
        }

        private static void DestroyNode(VisualNode node)
        {
            if (node == null) return;
            if (node.Root != null) Destroy(node.Root);
            if (node.CoreMat != null) Destroy(node.CoreMat);
            if (node.PlumeMat != null) Destroy(node.PlumeMat);
            if (node.RingMat != null) Destroy(node.RingMat);
            if (node.ParticleMat != null) Destroy(node.ParticleMat);
        }
    }
}
