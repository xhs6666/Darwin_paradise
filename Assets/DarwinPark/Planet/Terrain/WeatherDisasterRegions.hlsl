#ifndef DARWIN_WEATHER_DISASTERS
#define DARWIN_WEATHER_DISASTERS
int _DisasterRegionCount;
float4 _DisasterRegions[4];
float4 _DisasterPoints[32];
float4 _DisasterCenters[4];

float2 ProjectDisasterPoint(float3 direction,float3 center,float3 east,float3 north)
{
    return float2(dot(direction,east),dot(direction,north))/dot(direction,center);
}

int RegionWeather(float3 direction,out float strength,float polygonFeather)
{
    strength=0;
    // ★ 适配：按逆序匹配，使重叠区域和温湿度采样遵循相同的最近投放规则。
    [loop] for(int i=_DisasterRegionCount-1;i>=0;i--)
    {
        float4 region=_DisasterRegions[i];
        int start=i*8;
        float3 center=_DisasterPoints[start].xyz;
        float alignment=dot(center,direction);
        float inner=lerp(region.y,1,.22);
        if(region.x>2.5)
        {
            center=_DisasterCenters[i].xyz;
            if(dot(center,direction)<region.y)continue;
            float3 east=normalize(cross(abs(center.y)>.98?float3(1,0,0):float3(0,1,0),center));
            float3 north=cross(center,east);
            float2 samplePoint=ProjectDisasterPoint(direction,center,east,north);
            float2 previous=ProjectDisasterPoint(_DisasterPoints[start+(int)region.w-1].xyz,center,east,north);
            bool inside=false;
            float distanceToEdge=1;
            [loop] for(int j=0;j<(int)region.w;j++)
            {
                float2 next=ProjectDisasterPoint(_DisasterPoints[start+j].xyz,center,east,north);
                if((next.y>samplePoint.y)!=(previous.y>samplePoint.y))
                    if(samplePoint.x<(previous.x-next.x)*(samplePoint.y-next.y)/(previous.y-next.y)+next.x)inside=!inside;
                float2 delta=next-previous;
                float t=saturate(dot(samplePoint-previous,delta)/max(.00000001,dot(delta,delta)));
                distanceToEdge=min(distanceToEdge,length(samplePoint-previous-t*delta));
                previous=next;
            }
            if(!inside)continue;
            strength=smoothstep(0,polygonFeather,distanceToEdge);
            return (int)region.z;
        }
        else if(region.x>.5 && region.x<1.5)
        {
            float3 east=normalize(cross(abs(center.y)>.98?float3(1,0,0):float3(0,1,0),center));
            float2 local=float2(dot(direction,east),2*dot(direction,cross(center,east)));
            float edge=1-region.y*region.y;
            if(alignment<=0||dot(local,local)>edge)continue;
            strength=1-smoothstep(edge*.74,edge,dot(local,local));
        }
        else if(region.x>1.5)
        {
            alignment=-1;
            [loop] for(int j=1;j<(int)region.w;j++)
            {
                float3 endpoint=_DisasterPoints[start+j].xyz;
                float3 delta=endpoint-center;
                float t=saturate(dot(direction-center,delta)/max(.000001,dot(delta,delta)));
                alignment=max(alignment,dot(normalize(center+t*delta),direction));
                center=endpoint;
            }
            if(alignment<region.y)continue;
        }
        else if(alignment<region.y)continue;
        if(region.x<.5||region.x>1.5)strength=smoothstep(region.y,inner,alignment);
        return (int)region.z;
    }
    return -1;
}

int RegionWeather(float3 direction,out float strength)
{
    return RegionWeather(direction,strength,.003);
}
#endif