Shader "Custom/zilog/DripThreadTransparent"
{
    Properties
    {
        //[Header(Base Background)]
        _MainTex     ("Background Image (Texture)", 2D) = "white" {}
        _BgTint      ("Background Tint", Color) = (1, 1, 1, 1)

        //[Header(Transparent Drips - Crimson Palette)]
        _FluidColor  ("Fresh Fluid (Beads)", Color) = (0.95, 0.15, 0.18, 1)
        _TrailColor  ("Slime Trail / Film", Color) = (0.62, 0.08, 0.12, 0.65)
        _ScabColor   ("Scab / Frozen", Color) = (0.28, 0.05, 0.06, 0.85)
        _PoolColor   ("Floor Pool", Color) = (0.75, 0.10, 0.14, 0.9)

        //[Header(Lofi & Sizing)]
        _TrackWidth  ("Track Width", Range(0.002, 0.08)) = 0.022
        _TrackCenterX("Track Horizontal Center", Range(0.1, 0.9)) = 0.5
        _PixelSteps  ("Lofi Quantization Steps", Range(16, 144)) = 72
        _BeadHeight  ("Bead Block Size", Range(1, 6)) = 2
        _DitherScale ("Dither Grain Frequency", Range(10, 150)) = 64

        [HideInInspector] _Pool     ("Pool Fill 0..1", Float) = 0
        [HideInInspector] _Aspect   ("Width / Height", Float) = 1
        [HideInInspector] _FieldTex ("Field (R=film, G=scab)", 2D) = "black" {}
    }

    SubShader
    {
        // Set queue to Transparent so it can blend over base image pixels seamlessly
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" }
        LOD 100

        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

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

            sampler2D _MainTex;
            fixed4    _BgTint;

            fixed4    _FluidColor;
            fixed4    _TrailColor;
            fixed4    _ScabColor;
            fixed4    _PoolColor;

            float     _TrackWidth;
            float     _TrackCenterX;
            float     _PixelSteps;
            float     _BeadHeight;
            float     _DitherScale;

            float     _Pool;
            float     _Aspect;
            sampler2D _FieldTex;

            float4    _Beads[96];
            int       _BeadCount;

            // Simple pseudo-random hash for lofi dither
            float dither(float2 p)
            {
                p = frac(p * float2(127.1, 311.7));
                return frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453);
            }

            v2f vert (appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                // 1. Sample Background Image
                fixed4 bg = tex2D(_MainTex, i.uv) * _BgTint;

                // 2. Quantize vertical coordinates into lofi steps
                float qy = (floor(i.uv.y * _PixelSteps) + 0.5) / _PixelSteps;
                float distX = abs((i.uv.x - _TrackCenterX) * _Aspect);

                // Quantize horizontal tracking into coarse chunks
                float stepW = max(0.002, _TrackWidth / 3.0);
                float bandX = floor(distX / stepW) * stepW;

                // If outside the active track, return just the background
                if (bandX > _TrackWidth)
                {
                    return bg;
                }

                // 3. Extract simulation state from Field texture
                float2 fld = tex2D(_FieldTex, float2(qy, 0.5)).rg; // r = film (slime), g = scab
                float dNoise = dither(floor(i.uv * _DitherScale));

                // 4. Determine Overlay Drip Color & Opacity
                fixed4 dripCol = fixed4(0, 0, 0, 0);

                // Slime Trail (Film) - subtle lofi dithered presence
                float filmAmt = saturate(fld.x * 0.8);
                if (filmAmt > 0.08 && bandX <= _TrackWidth * 0.55)
                {
                    float alpha = saturate(filmAmt * 1.5) * _TrailColor.a;
                    if (dNoise < alpha)
                    {
                        dripCol = fixed4(_TrailColor.rgb, alpha);
                    }
                }

                // Scab / Coagulated Crust
                float scabAmt = saturate(fld.y * 1.2);
                if (scabAmt > 0.05 && bandX <= _TrackWidth * 0.75)
                {
                    float alpha = saturate(scabAmt * 1.8) * _ScabColor.a;
                    if (dNoise < alpha * 1.3)
                    {
                        dripCol = fixed4(_ScabColor.rgb * (0.8 + 0.3 * dNoise), alpha);
                    }
                }

                // Floor Pool (Builds at the bottom)
                float poolHeight = floor(_Pool * _PixelSteps * 0.22) / _PixelSteps;
                if (qy <= poolHeight)
                {
                    float edgeFade = smoothstep(poolHeight + 0.01, poolHeight - 0.01, qy);
                    dripCol = fixed4(_PoolColor.rgb, _PoolColor.a * edgeFade);
                }

                // Active Beads / Drops (Metaballs quantized into coarse block steps)
                float cellH = 1.0 / _PixelSteps;
                float halfSpan = cellH * _BeadHeight * 0.5;

                [loop]
                for (int d = 0; d < _BeadCount; d++)
                {
                    float4 b = _Beads[d];
                    float rBlocks = max(1.0, ceil((b.y * 2.2) / cellH));
                    float span = halfSpan * min(rBlocks, 3.5);

                    if (abs(qy - b.x) <= span && bandX <= _TrackWidth)
                    {
                        // Fresh fluid drops: bright arterial vermilion
                        float beadAgeFactor = saturate(1.0 - (b.z * 0.6));
                        fixed3 c = lerp(_ScabColor.rgb, _FluidColor.rgb, beadAgeFactor);
                        dripCol = fixed4(c, _FluidColor.a);
                        break;
                    }
                }

                // 5. Composite Drip Overlay over Background
                fixed4 finalCol;
                finalCol.rgb = lerp(bg.rgb, dripCol.rgb, dripCol.a);
                finalCol.a = max(bg.a, dripCol.a);

                return finalCol;
            }
            ENDCG
        }
    }
}