#ifndef DARWIN_PLANET_DAY_NIGHT
#define DARWIN_PLANET_DAY_NIGHT
// ★ 修复（防Bug回归）：沿球面位置分昼夜，不能用地形法线或固定环境光让背阳半球继续发亮。
// x夜间保底亮度、y晨昏半宽、z总开关、w数据图层；单个天气组件只在配置/图层变化时上传。
float4 _PlanetDayNight;
float4 _PlanetCameraFill;
float PlanetDayAmount(float elevation)
{
    float width=max(.001,_PlanetDayNight.y);
    return smoothstep(-width,width,elevation);
}
float PlanetNightFactor(float3 localPosition,float3 lightDirectionWS)
{
    if(_PlanetDayNight.z<.5)return 1;
    float3 lightLocal=TransformWorldToObjectDir(lightDirectionWS);
    return lerp(_PlanetDayNight.x,1,PlanetDayAmount(dot(normalize(localPosition),lightLocal)));
}
// ★ 新增：远景在相同太阳方向上扩大晨昏渐变；近景和实体沿用原有昼夜光照。
float PlanetSurfaceNightFactor(float3 localPosition,float3 lightDirectionWS,float3 positionWS)
{
    if(_PlanetDayNight.z<.5)return 1;
    float orbit=smoothstep(110,460,distance(GetCameraPositionWS(),positionWS));
    float width=max(.001,_PlanetDayNight.y)*lerp(1,4,orbit);
    float elevation=dot(normalize(localPosition),TransformWorldToObjectDir(lightDirectionWS));
    float night=lerp(_PlanetDayNight.x,1,smoothstep(-width,width,elevation));
    [branch] if(_PlanetCameraFill.x<=0)return night;
    // ★ 修复：只补亮镜头前方的锥形投光区域，其余夜面保留自然夜色。
    float3 view=GetWorldSpaceNormalizeViewDir(positionWS);
    float beam=smoothstep(_PlanetCameraFill.y,_PlanetCameraFill.z,dot(GetViewForwardDir(),-view));
    float3 radialWS=TransformObjectToWorldDir(normalize(localPosition));
    float facing=saturate(dot(radialWS,view));
    return night+(1-night)*_PlanetCameraFill.x*beam*facing;
}
#endif
