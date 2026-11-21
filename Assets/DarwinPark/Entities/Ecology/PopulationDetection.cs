using System;
using System.IO;

namespace DarwinPark.Entities.Ecology
{
    [Serializable]
    public sealed class PopulationDetectionSample
    {
        public int population,startPopulation;
        public long births,deaths;
        public double gameTime,elapsed;
        public float growthPercent;
    }

    // ★ 新增：只有活体跨过检测线才结算一轮，历史与未结算事件一起随档恢复。
    [Serializable]
    public sealed class PopulationDetection
    {
        public float thresholdPercent;
        public bool hasBaseline,hasPrevious;
        public PopulationDetectionSample current,previous;
        public long pendingBirths,pendingDeaths;
        public float[] breedingScales;
        public float[] cardScales,sourceScales;

        public static PopulationDetection Create()=>new()
        {
            thresholdPercent=PopulationMaintenanceSettings.Current.detectionThresholdPercent,
            breedingScales=new[]{1f,1f,1f}
        };

        public static bool Present(PopulationDetection value)=>value!=null&&
            (value.thresholdPercent!=0||value.hasBaseline||value.hasPrevious||value.pendingBirths!=0||value.pendingDeaths!=0);

        public void Validate()
        {
            if(!ValidThreshold(thresholdPercent)||pendingBirths<0||pendingDeaths<0||
                hasBaseline&&!ValidSample(current)||hasPrevious&&(!hasBaseline||!ValidSample(previous)||previous.gameTime>current.gameTime))
                throw new InvalidDataException("生态检测阈值或历史快照无效");
            if(breedingScales==null||breedingScales.Length!=3||InvalidScales(breedingScales)||
                cardScales!=null&&(cardScales.Length>36||cardScales.Length%3!=0||InvalidScales(cardScales))||
                sourceScales!=null&&(sourceScales.Length>288||InvalidScales(sourceScales)))
                throw new InvalidDataException("生态繁殖调节系数无效");
        }

        private static bool InvalidScales(float[] scales)=>Array.Exists(scales,scale=>!float.IsFinite(scale)||scale<0||scale>1);

        public static bool ValidThreshold(float value)=>float.IsFinite(value)&&value>0&&value<=100;

        private static bool ValidSample(PopulationDetectionSample sample)=>sample!=null&&sample.population>=0&&sample.startPopulation>=0&&
            sample.births>=0&&sample.deaths>=0&&double.IsFinite(sample.gameTime)&&sample.gameTime>=0&&
            double.IsFinite(sample.elapsed)&&sample.elapsed>=0&&float.IsFinite(sample.growthPercent);

        public bool Observe(int alive,double gameTime)
        {
            if(!hasBaseline)
            {
                current=new PopulationDetectionSample{population=alive,startPopulation=alive,gameTime=gameTime};
                hasBaseline=true;pendingBirths=pendingDeaths=0;return true;
            }
            if(alive==current.population)return false;
            int required=Math.Max(1,(int)Math.Ceiling(current.population*(double)thresholdPercent/100));
            if(Math.Abs(alive-current.population)<required)return false;
            previous=current;hasPrevious=true;
            current=new PopulationDetectionSample
            {
                population=alive,startPopulation=previous.population,gameTime=gameTime,
                elapsed=Math.Max(0,gameTime-previous.gameTime),births=pendingBirths,deaths=pendingDeaths,
                growthPercent=previous.population==0?0:(alive-previous.population)*100f/previous.population
            };
            pendingBirths=pendingDeaths=0;return true;
        }

        // ★ 适配：比较出生和死亡的单位时间速率，避免长窗口只因事件积得多就被判为增长。
        // 减员或死亡加快时减轻超额抑制。手动增删作为总量变化单独进入趋势。
        public float Pressure()
        {
            if(!hasPrevious)return 1;
            float net=Rate(current,current.births-current.deaths);
            float birthsChange=Rate(current,current.births)-Rate(previous,previous.births);
            float deathsChange=Rate(current,current.deaths)-Rate(previous,previous.deaths);
            float growthChange=current.elapsed>0&&previous.elapsed>0
                ?(float)(current.growthPercent/Math.Max(1,current.elapsed)-previous.growthPercent/Math.Max(1,previous.elapsed))*60:0;
            float signal=net+.5f*(birthsChange-deathsChange)+.25f*growthChange+current.growthPercent*.05f;
            float pressure=.65f+.35f*signal/(1+Math.Abs(signal));
            return current.growthPercent<0&&net<=0?Math.Min(.65f,pressure):pressure;
        }

        private static float Rate(PopulationDetectionSample sample,long events)
            =>sample.elapsed>0?(float)(events*6000d/Math.Max(1,sample.startPopulation)/Math.Max(1,sample.elapsed)):0;
    }
}
