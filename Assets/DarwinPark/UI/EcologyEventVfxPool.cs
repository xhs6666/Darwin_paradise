using DarwinPark.Core;
using DarwinPark.Entities.CoreSim;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增（阶段 C · C1 零 GC 生态事件微粒池）：
    /// 消费 SimVisualEventQueue 并严格按相机距离 &lt; 55m 裁切，使用预分配 ParticleSystem.Emit(EmitParams)
    /// 实现进食/采果暖金碎屑、植物萌芽星光、基因突变光环微粒，全程零 Instantiate/Destroy、零 GC。
    /// </summary>
    public sealed class EcologyEventVfxPool : MonoBehaviour
    {
        private const float MaxDistanceSq = 55f * 55f;
        private const int MaxEventsPerFrame = 28;

        private static EcologyEventVfxPool _instance;

        private ParticleSystem _eatSystem;
        private ParticleSystem _sproutSystem;
        private ParticleSystem _mutationSystem;
        private Material _particleMat;
        private Camera _cachedCam;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureRuntimeInstance()
        {
            if (_instance != null) return;
            var go = new GameObject(nameof(EcologyEventVfxPool));
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<EcologyEventVfxPool>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            _instance = null;
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
            BuildParticleSystems();
        }

        private void BuildParticleSystems()
        {
            var shader = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                ?? Shader.Find("Particles/Standard Unlit")
                ?? Shader.Find("Sprites/Default");
            if (shader != null)
            {
                _particleMat = new Material(shader) { name = "EcologyEventVfx_Shared" };
                _particleMat.SetColor("_BaseColor", Color.white);
            }

            _eatSystem = CreateSystem("Vfx_EatCrumbs", 160, 0.55f, 0.14f, 1.2f);
            _sproutSystem = CreateSystem("Vfx_SproutStars", 160, 0.90f, 0.16f, -0.35f);
            _mutationSystem = CreateSystem("Vfx_MutationGlow", 160, 1.15f, 0.22f, -0.25f);
        }

        private ParticleSystem CreateSystem(string goName, int maxParticles, float lifetime, float size, float gravity)
        {
            var child = new GameObject(goName);
            child.transform.SetParent(transform, false);
            var ps = child.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = maxParticles;
            main.startLifetime = lifetime;
            main.startSize = size;
            main.startSpeed = 0f;
            main.gravityModifier = gravity;

            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;

            var sizeOverLifetime = ps.sizeOverLifetime;
            sizeOverLifetime.enabled = true;
            var curve = new AnimationCurve(
                new Keyframe(0f, 0.2f),
                new Keyframe(0.22f, 1.0f),
                new Keyframe(1f, 0f));
            sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, curve);

            var renderer = ps.GetComponent<ParticleSystemRenderer>();
            if (renderer != null && _particleMat != null)
            {
                renderer.sharedMaterial = _particleMat;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }
            return ps;
        }

        private void LateUpdate()
        {
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) return;
            if (_cachedCam == null || !_cachedCam.isActiveAndEnabled) _cachedCam = Camera.main;
            if (_cachedCam == null) return;

            Vector3 camPos = _cachedCam.transform.position;
            int processed = 0;
            while (processed < MaxEventsPerFrame && SimVisualEventQueue.TryDequeue(out var ev))
            {
                processed++;
                if ((ev.Position - camPos).sqrMagnitude > MaxDistanceSq) continue;
                EmitForEvent(in ev);
            }
        }

        private void EmitForEvent(in SimVisualEvent ev)
        {
            Vector3 up = ev.Normal;
            Vector3 t1 = Vector3.Cross(up, Mathf.Abs(up.y) > 0.9f ? Vector3.right : Vector3.up).normalized;
            Vector3 t2 = Vector3.Cross(up, t1);

            switch (ev.Kind)
            {
                case SimVisualEventKind.Eat:
                case SimVisualEventKind.FruitPick:
                case SimVisualEventKind.Hit:
                    if (_eatSystem == null) return;
                    int eatCount = ev.Kind == SimVisualEventKind.FruitPick ? 8 : 5;
                    Color32 col = ev.Kind == SimVisualEventKind.FruitPick
                        ? new Color32(250, 170, 56, 255)
                        : ev.Color;
                    for (int i = 0; i < eatCount; i++)
                    {
                        float a = i * (Mathf.PI * 2f / eatCount) + Time.unscaledTime;
                        Vector3 radial = t1 * Mathf.Cos(a) + t2 * Mathf.Sin(a);
                        var p = new ParticleSystem.EmitParams
                        {
                            position = ev.Position + up * 0.22f + radial * 0.14f,
                            velocity = (up * 1.85f + radial * 1.15f) * ev.Scale,
                            startColor = col,
                            startSize = 0.11f * ev.Scale,
                            startLifetime = 0.48f
                        };
                        _eatSystem.Emit(p, 1);
                    }
                    break;

                case SimVisualEventKind.Sprout:
                    if (_sproutSystem == null) return;
                    for (int i = 0; i < 6; i++)
                    {
                        float a = i * (Mathf.PI * 2f / 6f);
                        Vector3 radial = t1 * Mathf.Cos(a) + t2 * Mathf.Sin(a);
                        var p = new ParticleSystem.EmitParams
                        {
                            position = ev.Position + up * 0.12f + radial * 0.25f,
                            velocity = up * (1.2f + (i % 3) * 0.35f) + radial * 0.35f,
                            startColor = (i & 1) == 0 ? new Color32(132, 245, 118, 255) : new Color32(246, 255, 224, 255),
                            startSize = 0.14f * ev.Scale,
                            startLifetime = 0.85f
                        };
                        _sproutSystem.Emit(p, 1);
                    }
                    break;

                case SimVisualEventKind.Mutation:
                    if (_mutationSystem == null) return;
                    for (int i = 0; i < 12; i++)
                    {
                        float a = i * (Mathf.PI * 2f / 12f);
                        Vector3 radial = t1 * Mathf.Cos(a) + t2 * Mathf.Sin(a);
                        var p = new ParticleSystem.EmitParams
                        {
                            position = ev.Position + up * 0.30f + radial * 0.35f,
                            velocity = radial * 1.45f + up * 1.15f,
                            startColor = (i & 1) == 0 ? new Color32(82, 238, 218, 255) : new Color32(255, 224, 112, 255),
                            startSize = 0.18f * ev.Scale,
                            startLifetime = 1.05f
                        };
                        _mutationSystem.Emit(p, 1);
                    }
                    break;
            }
        }

        private void OnDestroy()
        {
            if (_particleMat != null)
            {
                Destroy(_particleMat);
                _particleMat = null;
            }
            if (_instance == this) _instance = null;
        }
    }
}
