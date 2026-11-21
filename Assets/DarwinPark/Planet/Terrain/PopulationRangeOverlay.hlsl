// ★ 新增：同群各圆先求并集，再填色或绘制并集外沿；内侧重叠边界不会成为线条，也不叠加透明度。
TEXTURE2D(_PopulationData);
float _PopulationCount;
float4 _PopulationStyle; // x显示模式(0关/1填色/2边界)，y不透明度，z边界角宽

// ★ 适配：填色和边界均用同群并集。亮背景用暗描边，暗背景用浅描边，保留种群识别色。
void ResolvePopulationGroup(float distance,float3 tint,float opacity,float daylightContrast,
    inout float4 fill,inout float4 rim,inout float casing)
{
    if(opacity<=0)return;
    float width=_PopulationStyle.z;
    float aa=max(fwidth(distance),.00001);
    bool filled=_PopulationStyle.x<1.5;
    if(filled)
    {
        float alpha=opacity*(1-smoothstep(-aa,aa,distance));
        if(alpha>fill.a)fill=float4(tint*lerp(1,.68,daylightContrast),alpha);
    }
    float fade=1-opacity;
    float borderOpacity=1-fade*fade*fade;
    float inner=borderOpacity*(1-smoothstep(width*.58,width*.58+aa,abs(distance)));
    float outer=borderOpacity*(1-smoothstep(width*1.2,width*1.2+aa,abs(distance)));
    if(inner>rim.a)rim=float4(tint,inner);
    casing=max(casing,outer);
}

float3 ApplyPopulationRange(float3 color,float3 positionOS)
{
    if(_PopulationStyle.x<.5||_PopulationCount<.5)return color;
    float3 direction=normalize(positionOS);
    float distance=10,group=-1,opacity=0;float3 tint=0;
    float luminance=dot(max(color,0),float3(.2126,.7152,.0722));
    float daylightContrast=smoothstep(.12,.42,luminance);
    float4 fill=0,rim=0;
    float casing=0;
    [loop] for(int i=0;i<(int)_PopulationCount;i++)
    {
        float4 circle=LOAD_TEXTURE2D(_PopulationData,int2(0,i));
        float4 data=LOAD_TEXTURE2D(_PopulationData,int2(1,i));
        if(data.w!=group&&group>=0)
        {
            ResolvePopulationGroup(distance,tint,opacity,daylightContrast,fill,rim,casing);
            distance=10;
        }
        group=data.w;tint=data.rgb;opacity=LOAD_TEXTURE2D(_PopulationData,int2(2,i)).r;
        // 圆边界等价于dot=cos(radius)；只在边界附近换算线宽，不需要每像素acos。
        distance=min(distance,(circle.w-dot(direction,circle.xyz))/max(sqrt(saturate(1-circle.w*circle.w)),.0001));
    }
    ResolvePopulationGroup(distance,tint,opacity,daylightContrast,fill,rim,casing);
    color=lerp(color,fill.rgb,fill.a);
    float3 contrastColor=lerp(float3(.82,.85,.90),float3(.015,.022,.035),daylightContrast);
    color=lerp(color,contrastColor,casing*((1-rim.a)*.86));
    return lerp(color,rim.rgb,rim.a);
}
