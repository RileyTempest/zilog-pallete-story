Shader "Custom/zilog/DripTrack1D"
{
    Properties
    {
        _BgColor ("Background Color", Color) = (0.04, 0.04, 0.05, 1)
        _TrackColor ("Track Line Color", Color) = (0.12, 0.12, 0.14, 1)
        _DropColor ("Drop Color", Color) = (0.95, 0.25, 0.25, 1)
        _TrackWidth ("Track Width", Range(0.002, 0.05)) = 0.01
        _PixelHeight ("Drop Pixel Height", Range(0.005, 0.05)) = 0.015
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 100

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float2 uv : TEXCOORD0;
                float4 vertex : SV_POSITION;
            };

            fixed4 _BgColor;
            fixed4 _TrackColor;
            fixed4 _DropColor;
            float _TrackWidth;
            float _PixelHeight;

            // x = y-pos (0..1), y = life ratio (0..1), z = active (0 or 1)
            float4 _Drops[32];
            int _DropCount;

            v2f vert (appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                // Isolate the 1D vertical track in the center
                float distFromCenter = abs(i.uv.x - 0.5);
                if (distFromCenter > _TrackWidth)
                    return _BgColor;

                fixed4 col = _TrackColor;

                // Check each active drop along the 1D line
                for (int d = 0; d < 32; d++)
                {
                    if (d >= _DropCount) break;
                    float4 drop = _Drops[d];
                    if (drop.z > 0.5)
                    {
                        float dy = abs(i.uv.y - drop.x);
                        if (dy < _PixelHeight)
                        {
                            // Fade slightly as TTL runs out
                            col = lerp(_TrackColor, _DropColor, saturate(drop.y * 1.5));
                        }
                    }
                }

                return col;
            }
            ENDCG
        }
    }
}