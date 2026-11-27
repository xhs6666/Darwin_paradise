using UnityEngine;

namespace DarwinPark.Planet
{
    // ★ 新增：建图时计算逐月气候，再压成径流、干旱度和柯本类型以供共享采样。
    public sealed class MonthlyPlanetClimate
    {
        private readonly int _size;
        private readonly float[] _runoff, _aridity, _rain, _lakeLoss, _annualTemperature, _temperatureSwing, _rainSwing;
        private readonly string[] _classes;
        public LandformSettings Settings { get; }

        internal MonthlyPlanetClimate(PlanetClimateResult baseline, LandformSettings settings)
        {
            Settings=settings;
            _size=baseline.Resolution;
            int count=_size*_size;
            _runoff=new float[count];_aridity=new float[count];_rain=new float[count];_classes=new string[count];
            _lakeLoss=new float[count];_annualTemperature=new float[count];_temperatureSwing=new float[count];_rainSwing=new float[count];
            var temperature=new float[12];
            var rain=new float[12];
            var evaporation=new float[12];
            for(int i=0;i<count;i++)
            {
                if(baseline.Ocean[i])continue;
                float latitude=((i/_size+.5f)/_size-.5f)*Mathf.PI;
                float u=(i%_size+.5f)/_size,v=(i/_size+.5f)/_size;
                float seasonalHeat=settings.seasonalTemperatureSwing*Mathf.Sin(latitude)*
                    Mathf.Lerp(.45f,1,baseline.Continentality[i]);
                float annualRain=settings.annualRainfallMinimum+settings.annualRainfallScale*
                    Mathf.Pow(baseline.Precipitation[i]*.01f,settings.rainfallCurve);
                float summerRain=baseline.Circulation?.Monsoon(u,v,1)??0;
                float swing=Mathf.Clamp(settings.seasonalRainSwing*(summerRain*.08f+
                    Mathf.Sin(latitude)*Mathf.Lerp(.6f,-.8f,baseline.CoastProximity[i])),-.9f,.9f);
                float demand=0;
                for(int month=0;month<12;month++)
                {
                    // 一月最接近北半球冬季，七月最接近夏季。
                    float summer=-Mathf.Cos(month*Mathf.PI/6);
                    temperature[month]=baseline.Temperature[i]+seasonalHeat*summer;
                    rain[month]=annualRain/12*(1+swing*summer);
                    evaporation[month]=settings.annualEvaporation/12*
                        Mathf.Clamp((temperature[month]+12)/38,.05f,1.8f);
                    demand+=evaporation[month];
                }
                float snow=0, runoff=0;
                // 首年预热跨年积雪。常年冰雪区保留积雪，不把它当作液态河源。
                for(int step=0;step<24;step++)
                {
                    int month=step%12;
                    if(temperature[month]<=0){snow+=rain[month];continue;}
                    float melt=Mathf.Min(snow,temperature[month]*10);
                    snow-=melt;
                    if(step>=12)runoff+=Mathf.Max(0,(rain[month]+melt)*(1-settings.infiltration)-evaporation[month]);
                }
                _rain[i]=annualRain;
                _annualTemperature[i]=baseline.Temperature[i];_temperatureSwing[i]=seasonalHeat;_rainSwing[i]=swing;
                _runoff[i]=runoff;
                _lakeLoss[i]=Mathf.Max(0,demand-annualRain);
                _aridity[i]=annualRain/Mathf.Max(.01f,demand);
                _classes[i]=Classify(temperature,rain);
            }
        }

        private int Index(float u,float v)=>Mathf.Clamp((int)(v*_size),0,_size-1)*_size+
            Mathf.Clamp((int)(Mathf.Repeat(u,1)*_size),0,_size-1);
        public float AnnualRunoff(float u,float v)=>_runoff[Index(u,v)];
        internal float LakeLoss(float u,float v)=>_lakeLoss[Index(u,v)];
        public float Aridity(float u,float v)=>_aridity[Index(u,v)];

        internal bool TryInterpolateLandAridity(float u,float v,out float aridity)
        {
            float x=Mathf.Repeat(u,1)*_size-.5f,y=v*_size-.5f;
            int left=Mathf.FloorToInt(x),bottom=Mathf.FloorToInt(y);
            float tx=x-left,ty=y-bottom,weight=0;
            aridity=0;
            // ★ 修复：跨经线插值，海洋格不参与陆地干旱度混合。
            for(int dy=0;dy<2;dy++)
            for(int dx=0;dx<2;dx++)
            {
                int row=Mathf.Clamp(bottom+dy,0,_size-1),column=(left+dx+_size)%_size;
                int index=row*_size+column;
                if(_classes[index]==null)continue;
                float contribution=(dx==0?1-tx:tx)*(dy==0?1-ty:ty);
                aridity+=_aridity[index]*contribution;
                weight+=contribution;
            }
            if(weight<=0)return false;
            aridity/=weight;
            return true;
        }
        public float AnnualRainfall(float u,float v)=>_rain[Index(u,v)];
        public string Koppen(float u,float v)=>_classes[Index(u,v)];
        public bool TryMonth(float u,float v,int month,out float temperature,out float rainfall)
        {
            int i=Index(u,v);
            temperature=rainfall=0;
            if(_classes[i]==null||month<1||month>12)return false;
            float summer=-Mathf.Cos((month-1)*Mathf.PI/6);
            temperature=_annualTemperature[i]+_temperatureSwing[i]*summer;
            rainfall=_rain[i]/12*(1+_rainSwing[i]*summer);
            return true;
        }
        internal int Resolution=>_size;
        internal Color32[] KoppenColors()
        {
            var colors=new Color32[_classes.Length];
            for(int i=0;i<colors.Length;i++)
            {
                string code=_classes[i];
                if(code==null){colors[i]=new Color32(25,64,103,255);continue;}
                float hue=code[0] switch{'A'=>.36f,'B'=>.10f,'C'=>.24f,'D'=>.60f,_=>.76f};
                float saturation=code[0]=='E'?.20f:.64f+(code[1]%3)*.09f;
                int subtype=code.Length==3?code[2]:code[1];
                colors[i]=Color.HSVToRGB(hue+(code[1]%3)*.026f,saturation,.64f+subtype%4*.10f);
            }
            return colors;
        }

        internal ClimateType Biome(PlanetClimateConfig config,float temperature,float humidity,float u,float v)
        {
            int index=Index(u,v);
            var type=config.Classify(temperature,humidity,false);
            if(_classes[index]==null||type==ClimateType.PolarIce)return type;
            if(_aridity[index]<Settings.desertAridity)return temperature<config.desertTemp?ClimateType.ColdDesert:ClimateType.Desert;
            if(_aridity[index]<Settings.steppeAridity)return ClimateType.Steppe;
            // ★ 适配：土壤水分充足的地区不再仅凭偏低的空气湿度成为沙漠。
            return config.Classify(temperature,Mathf.Max(humidity,config.earth?.steppeHumidity??config.desertHumidity+1),false);
        }

        // ★ 新增：采用 Beck 等 2023 表 1 的 0°C C/D 分界和季节降水条件。
        public static string Classify(float[] temperature,float[] rain)
        {
            float cold=float.PositiveInfinity, hot=float.NegativeInfinity, mean=0, annual=0;
            float aprilTemp=0, octoberTemp=0;
            int warm=0;
            for(int m=0;m<12;m++)
            {
                float t=temperature[m];
                cold=Mathf.Min(cold,t);hot=Mathf.Max(hot,t);mean+=t;annual+=rain[m];
                if(t>10)warm++;
                if(m>=3&&m<9)aprilTemp+=t;else octoberTemp+=t;
            }
            mean/=12;
            bool aprilSummer=aprilTemp>=octoberTemp;
            float summerRain=0, summerDry=float.PositiveInfinity, winterDry=float.PositiveInfinity;
            float summerWet=0,winterWet=0;
            for(int m=0;m<12;m++)
            {
                float p=rain[m];
                if((m>=3&&m<9)==aprilSummer){summerRain+=p;summerDry=Mathf.Min(summerDry,p);summerWet=Mathf.Max(summerWet,p);}
                else{winterDry=Mathf.Min(winterDry,p);winterWet=Mathf.Max(winterWet,p);}
            }
            float dryLimit=2*mean+(summerRain>.7f*annual?28:summerRain<.3f*annual?0:14);
            if(annual<10*dryLimit)return annual<5*dryLimit?(mean>=18?"BWh":"BWk"):(mean>=18?"BSh":"BSk");
            if(cold>=18)
            {
                float dry=Mathf.Min(summerDry,winterDry);
                return dry>=60?"Af":dry>=100-annual/25?"Am":"Aw";
            }
            if(hot<=10)return hot>0?"ET":"EF";
            bool continental=cold<=0;
            bool drySummer=summerDry<40&&summerDry<winterWet/3;
            bool dryWinter=winterDry<summerWet/10;
            string season=drySummer&&(!dryWinter||summerRain<annual*.5f)?"s":dryWinter?"w":"f";
            string heat=hot>=22?"a":warm>=4?"b":continental&&cold< -38?"d":"c";
            return (continental?"D":"C")+season+heat;
        }
    }
}
