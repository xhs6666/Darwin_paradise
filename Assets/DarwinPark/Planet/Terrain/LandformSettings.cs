using System;
using UnityEngine;
namespace DarwinPark.Planet
{
    // ★ 新增：新世界地貌配置随地形参数存档；旧档缺此节点时保留原地形。
    [Serializable]public sealed class LandformSettings
    {
        public const int CurrentVersion=10;
        public bool enabled=true;public int version=CurrentVersion,longitudeCells=256,latitudeCells=128;
        // ★ 新增：第二版宽盆地遮罩；旧档version=1仍走原计算，只有显式升级才改变地形。
        public float basinThreshold=.52f,basinTransition=.16f;
        public int lakeMeshSubdivisions=3;
        public float plateauStrength=.9f,plateauFrequency=2.3f,plateauHeight=.25f,plateauThreshold=.45f,plateauTransition=.12f,basinStrength=.06f;
        public float riverCatchment=38,riverHalfWidth=1.6f,riverBedDepth=2.8f,riverSurfaceInset=.45f,lakeMinimumDepth=1.5f,bankWidth=3.4f;
        public float moistureDistance=18,moistureBonus=12;public Color waterColor=new(.08f,.44f,.58f,1);
        // ★ 新增：第三版按汇水量加宽河道，并在内陆缓坡雕刻可蓄水盆地；全部参数随世界存档。
        // ★ 新增：第四版加深实际河床，独立倍率保留旧版种子结果；旧世界须通过现有地貌更新流程应用。
        public float riverDepthMultiplier=3;
        // ★ 升级（水生生态水深）：加深海盆、湖盆与河床，支撑完整水生生态系统（浅海礁棚 -> 深海盆地、深湖与宽深河道）。
        public float oceanDepthMultiplier=3.0f,oceanShelfStart=.82f,lakeDepthMultiplier=3.5f;
        public float riverWidthExponent=.38f,riverMaximumWidth=5.2f,channelSmoothing=.32f;
        public int riverCurveSegments=4;public float riverCurveStrength=.24f;
        public int basinCount=14,basinCandidates=1024;
        public float basinRadius=18,basinLakeDepth=9,basinMaximumRelief=6,basinSeparation=3;
        public float basinAspectRatio=.65f,basinIrregularity=.16f;
        // ★ 新增：月降水、水量收支和独立山脊的生成参数随档保存。
        public float annualRainfallScale=2600,annualRainfallMinimum=15,rainfallCurve=2.6f;
        public float annualEvaporation=1050,seasonalRainSwing=.65f,seasonalTemperatureSwing=24,infiltration=.23f;
        // ★ 适配：用较低的参考径流保留有实际来水的小支流，干旱格仍须具有有效径流才能成河。
        public float riverRunoffReference=95,desertAridity=.20f,steppeAridity=.50f;
        public int isolatedMountainCount=16,mountainCandidateCount=640;
        public float mountainMinimumLength=.045f,mountainMaximumLength=.115f,mountainCrossSection=.025f;
        public float mountainMinimumSpacing=.095f,mountainRelief=.20f,mountainBend=.35f;
        // ★ 升级（真实河道与水深）：加宽并加深连续河道与岸肩，避免窄河被地形网格截断且为水生生物提供可游动水深。
        public float riverHeadwaterFactor=.23f,riverWidthFactor=.95f,riverChannelDepth=4.5f;
        public float riverBankShoulder=2.8f,riverCoastalDepth=1.4f;
        public float riverSourceExtensionFactor=.38f;
        public int minimumRiverNetworkSegments=3;
        public float continentFrequency=2.7f,reliefFrequency=9.1f,detailFrequency=31f;
        public float continentAmplitude=.48f,reliefAmplitude=.15f,detailAmplitude=.043f;
        public int baseConvolutionPasses=2;
        public float baseConvolutionStrength=.78f,drainageConvolutionStrength=.65f;
        public float riverNoiseFrequency=24f,riverWidthVariation=.24f;
        // ★ 新增：板块数量、碰撞带半宽、抬升和裂谷强度由地貌配置随种子保存。
        public int tectonicPlateCount=9;
        public float plateBoundaryDegrees=6f,plateUplift=.48f,plateRiftDepth=.13f;
        public float plateBoundaryNoiseFrequency=11f,plateBoundaryBend=.55f;
    }
}
