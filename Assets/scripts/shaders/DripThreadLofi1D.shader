Shader "Custom/zilog/DripThreadLofi1D"
{
    Properties
    {
        _BgColor     ("Background",   Color) = (0.04, 0.04, 0.05, 1)
        _TrackColor  ("Track",        Color) = (0.16, 0.16, 0.19, 1)
        _InkColor    ("Drop / Line",  Color) = (0.88, 0.86, 0.82, 1)
        _TrackWidth  ("Track Width",  Range(0.004, 0.06)) = 0.016
        _PixelSteps  ("Vertical Grid", Range(16, 128)) = 64
        _BlockHeight ("Drop Blocks",  Range(1, 6)) = 2

        [HideInInspector] _Pool     ("Pool Fill 0..1", Float) = 0
        [HideInInspector] _Aspect   ("Width / Height", Float) = 1
        [HideInInspector] _FieldTex ("Field (R=film, G=scab)", 2D) = "black" {}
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
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv     : TEXCOORD0;
            };

            struct v2f
            {
                float2 uv     : TEXCOORD0;
                float4 vertex : SV_POSITION;
            };

            fixed4 _BgColor;
            fixed4 _TrackColor;
            fixed4 _InkColor;
            float  _TrackWidth;
            float  _PixelSteps;
            float  _BlockHeight;

            float  _Pool;
            float  _Aspect;
            sampler2D _FieldTex;

            // x = y position (0..1), y = radius, z = freeze (hidden), w = state (hidden)
            float4 _Beads[96];
            int    _BeadCount;

            v2f vert (appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float qy = (floor(i.uv.y * _PixelSteps) + 0.5) / _PixelSteps;
                float distX = abs((i.uv.x - 0.5) * _Aspect);

                // Quantize width into coarse lofi bands without revealing internal state colors
                float stepW = max(0.002, _TrackWidth / 3.0);
                float bandX = floor(distX / stepW) * stepW;

                if (bandX > _TrackWidth)
                    return _BgColor;

                fixed3 col = _TrackColor.rgb;

                // Subtle lofi trail presence from field texture (no color coding)
                float2 fld = tex2D(_FieldTex, float2(qy, 0.5)).rg;
                float trailSignal = saturate((fld.x + fld.y) * 0.6);
                if (trailSignal > 0.15 && bandX <= _TrackWidth * 0.65)
                {
                    col = lerp(col, _InkColor.rgb * 0.45, 0.5);
                }

                // Lofi floor pool block
                float poolSteps = floor(_Pool * _PixelSteps * 0.25) / _PixelSteps;
                if (qy <= poolSteps && bandX <= _TrackWidth)
                {
                    col = _InkColor.rgb * 0.7;
                }

                // Stepped lofi beads along the single vertical track
                float cellH = 1.0 / _PixelSteps;
                float halfSpan = cellH * _BlockHeight * 0.5;

                [loop]
                for (int d = 0; d < _BeadCount; d++)
                {
                    float4 b = _Beads[d];
                    float rBlocks = max(1.0, ceil((b.y * 2.0) / cellH));
                    float span = halfSpan * min(rBlocks, 3.0);
                    if (abs(qy - b.x) <= span && bandX <= _TrackWidth)
                    {
                        col = _InkColor.rgb;
                        break;
                    }
                }

                return fixed4(col, 1.0);
            }
            ENDCG
        }
    }
}