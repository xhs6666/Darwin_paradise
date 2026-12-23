using System;
using UnityEngine;

namespace DarwinPark.Entities.Logic
{
    /// <summary>★ 新增：捕猎/漫游阈值独立配置，避免 AI 内容参数散落逻辑代码。</summary>
    [Serializable]
    public sealed class LocomotionSettings
    {
        public float hungerThreshold = 8, attackReach = .5f, attackInterval = 1, contactSenseRadius = 2f;
        // ★ 适配：正常近距离猎食的收益须覆盖代谢与移动消耗。
        public float grazeDamage = 20, biteNutrition = .65f, killNutrition = 12;
        public float wanderInterval = 6, wanderDistance = 20, wanderSpeedRatio = .4f, steering = 12;
        public float turnDegreesPerSecond=180;
        public float moveSpeedScale=0.62f,maximumMoveSpeed=6f,maximumJumpSpeed=5.5f,minimumMovementSize=.25f,jumpSizeExponent=.5f;
        public float stationaryFriction=1,movingFriction=0,frictionMotionThreshold=.01f;
        private static LocomotionSettings _cached;
        public static LocomotionSettings Load()
        {
            if (_cached != null) return _cached;
            var json = Resources.Load<TextAsset>("Entities/locomotion_settings");
            if (json == null) { Debug.LogError("缺少 Entities/locomotion_settings，行动行为使用默认配置"); return _cached = new LocomotionSettings(); }
            return _cached = JsonUtility.FromJson<LocomotionSettings>(json.text);
        }
    }
}
