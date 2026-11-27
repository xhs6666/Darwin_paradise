using UnityEngine;

namespace DarwinPark.Planet
{
    public class PlanetVisuals : MonoBehaviour
    {
        public float starRadius = 2500f;
        public int starCount = 1800;
        // ★ 修复（防Bug回归）：原来 8 米的白色方块星星遮挡画面，改为可调的小型静态星点。
        public float starSize = 2.1f;
        private GameObject _starfield;
        private Material _starMaterial;

        void Start()
        {
            // ★ 适配：海面、大气和体积云由场景上的 PlanetWeatherVisuals 独立管理。
            SetupStars();
        }

        private void SetupStars()
        {
            if (GameObject.Find("Starfield") != null) return;

            _starfield = new GameObject("Starfield");
            var ps = _starfield.AddComponent<ParticleSystem>();

            var main = ps.main;
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(.56f,.66f,.78f,.47f), Color.white);
            main.startSize = new ParticleSystem.MinMaxCurve(starSize*.65f,starSize*1.55f);
            main.startLifetime = float.MaxValue;
            main.loop = false;
            main.startSpeed = 0f;
            main.maxParticles = starCount;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.playOnAwake = false;

            var emission = ps.emission;
            emission.rateOverTime = 0;
            emission.SetBursts(new ParticleSystem.Burst[] { new ParticleSystem.Burst(0, (short)starCount) });

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = starRadius;
            shape.radiusThickness = 0f;

            var renderer = ps.GetComponent<ParticleSystemRenderer>();
            var shader = Resources.Load<Shader>("PlanetStars");
            if (shader == null || !shader.isSupported)
            {
                Debug.LogError("[星空] 缺少可用的粒子着色器。", this);
                Destroy(_starfield);
                return;
            }
            _starMaterial = new Material(shader);
            renderer.sharedMaterial = _starMaterial;

            _starfield.transform.position = transform.position;
            ps.Play();
        }

        private void OnDestroy()
        {
            if (_starfield != null) Destroy(_starfield);
            if (_starMaterial != null) Destroy(_starMaterial);
        }
    }
}
