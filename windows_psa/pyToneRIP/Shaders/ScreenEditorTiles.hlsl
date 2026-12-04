#define D2D_INPUT_COUNT 3
#define D2D_REQUIRES_SCENE_POSITION
#include "d2d1effecthelpers.hlsli"
// Positions are relative to a tile origin, keeping float32 precision even far
// from the page centre. Source1: packed codes; Source2: slots; Source3: palette.
float2 ViewLeft,NativeSize,OutputSize;
uint3 ColorAt(int2 p)
{
    uint2 position=(uint2)p,tile=position>>7,local=position&127;
    float4 entry=D2DSampleInputAtPosition(1,(float2)tile+.5);
    uint slot=(uint)round(entry.r*255)+((uint)round(entry.g*255)<<8);
    int2 atlas=int2((slot&31)*128,(slot>>5)*128)+local;
    uint code=(uint)round(D2DSampleInputAtPosition(0,(float2)atlas+.5).a*255);
    return (uint3)round(D2DSampleInputAtPosition(2,float2(code&15,code>>4)+.5).rgb*255);
}
D2D_PS_ENTRY(main)
{
    int2 pixel=(int2)floor(D2DGetScenePosition().xy);
    float2 step=NativeSize/OutputSize;
    float2 lo=ViewLeft+pixel*step,hi=ViewLeft+(pixel+1)*step;
    float3 sum=0;
    [loop]for(int y=(int)floor(lo.y);y<(int)ceil(hi.y);y++)
    {
        float wy=min(hi.y,y+1)-max(lo.y,y);
        [loop]for(int x=(int)floor(lo.x);x<(int)ceil(hi.x);x++)
        {
            float wx=min(hi.x,x+1)-max(lo.x,x);
            sum+=ColorAt(int2(x,y))*(wx*wy);
        }
    }
    return float4(round(sum/(step.x*step.y))/255,1);
}
