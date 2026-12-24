Shader "ClimbTogether/DitherMask"
{
    Properties
    {
        _Drop ("Dropped share", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "Queue" = "Transparent+900" "IgnoreProjector" = "True" }
        Pass
        {
            ColorMask 0
            ZWrite On
            ZTest Always
            Cull Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float _Drop;

            static const float Bayer[64] =
            {
                 0, 32,  8, 40,  2, 34, 10, 42,
                48, 16, 56, 24, 50, 18, 58, 26,
                12, 44,  4, 36, 14, 46,  6, 38,
                60, 28, 52, 20, 62, 30, 54, 22,
                 3, 35, 11, 43,  1, 33,  9, 41,
                51, 19, 59, 27, 49, 17, 57, 25,
                15, 47,  7, 39, 13, 45,  5, 37,
                63, 31, 55, 23, 61, 29, 53, 21
            };

            float4 vert(float4 vertex : POSITION) : SV_POSITION
            {
                return float4(vertex.xy, UNITY_NEAR_CLIP_VALUE, 1);
            }

            fixed4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                uint2 p = (uint2)pos.xy & 7;
                clip(_Drop - (Bayer[p.y * 8 + p.x] + 0.5) / 64);
                return 0;
            }
            ENDCG
        }
    }
}
