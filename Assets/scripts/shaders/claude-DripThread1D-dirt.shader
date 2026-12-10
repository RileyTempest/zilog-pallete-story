Shader "Custom/zilog/DripThread1D"
{
    Properties
    {
        _BgColor     ("Background",      Color) = (0.035, 0.035, 0.045, 1)
        _ThreadColor ("Thread",          Color) = (0.55, 0.52, 0.46, 1)
        _FilmColor   ("Film / Aquafabwa", Color) = (0.75, 0.25, 0.28, 0.9)
        _ScabColor   ("Scab",            Color) = (0.22, 0.07, 0.07, 1)
        _FluidColor  ("Fluid",           Color) = (0.92, 0.18, 0.22, 1)

        _ThreadWidth ("Thread Half Width", Range(0.001, 0.02)) = 0.004
        _FilmMax     ("Max Film Thickness", Range(0, 0.02)) = 0.006
        _ScabMax     ("Max Scab Thickness", Range(0, 0.03)) = 0.012
        _FilmGain    ("Film Gain", Range(0.1, 5)) = 1.5
        _ScabGain    ("Scab Gain", Range(0.05, 2)) = 0.3
        _PoolWidth   ("Pool Half Width", Range(0.01, 0.2)) = 0.04

        [HideInInspector] _Pool   ("Pool Fill 0..1", Float) = 0
        [HideInInspector] _Aspect ("Width / Height", Float) = 1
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

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f     { float2 uv : TEXCOORD0; float4 vertex : SV_POSITION; };

            fixed4 _BgColor, _ThreadColor, _FilmColor, _ScabColor, _FluidColor;
            float _ThreadWidth, _FilmMax, _ScabMax, _FilmGain, _ScabGain, _PoolWidth;
            float _Pool, _Aspect;
            sampler2D _FieldTex;

            // x = y position (0..1), y = radius, z = freeze 0..1, w = state (0 off, 1 pinned, 2 moving)
            float4 _Beads[96];
            int _BeadCount;

            v2f vert (appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                // Physical coords in "heights" so circles stay round on a tall quad
                float2 p  = float2((i.uv.x - 0.5) * _Aspect, i.uv.y);
                float  ax = abs(p.x);
                float  aa = 0.0012;

                float2 fld  = tex2D(_FieldTex, float2(i.uv.y, 0.5)).rg; // film, scab density
                float3 col  = _BgColor.rgb;

                // Pool at the floor
                float poolH = _Pool * 0.15;
                float poolM = (1 - smoothstep(poolH - aa, poolH + aa, i.uv.y))
                            * (1 - smoothstep(_PoolWidth - aa, _PoolWidth + aa, ax))
                            * step(0.0001, _Pool);
                col = lerp(col, _FluidColor.rgb * 0.7, poolM);

                // Film (the slime trail)
                float filmW = _ThreadWidth + _FilmMax * (1 - exp(-fld.x * _FilmGain));
                float filmM = 1 - smoothstep(filmW - aa, filmW + aa, ax);
                col = lerp(col, _FilmColor.rgb, filmM * _FilmColor.a * step(0.001, fld.x));

                // Scab (hardened film / frozen beads), crusty
                float scabW = _ThreadWidth + _ScabMax * (1 - exp(-fld.y * _ScabGain));
                float scabM = 1 - smoothstep(scabW - aa, scabW + aa, ax);
                float n = frac(sin(dot(floor(float2(p.x, p.y) * 420.0), float2(12.9898, 78.233))) * 43758.5453);
                col = lerp(col, _ScabColor.rgb * (0.65 + 0.7 * n), scabM * step(0.001, fld.y));

                // Thread core
                float coreM = 1 - smoothstep(_ThreadWidth - aa, _ThreadWidth + aa, ax);
                col = lerp(col, _ThreadColor.rgb, coreM);

                // Beads as soft metaballs, so they visibly blob together before merging
                float f = 0, fr = 0, pin = 0;
                [loop]
                for (int d = 0; d < _BeadCount; d++)
                {
                    float4 b = _Beads[d];
                    float2 q = float2(p.x, (p.y - b.x) / 1.25); // slightly taller than wide
                    float  R = b.y * 2.0;
                    float  w = saturate(1 - dot(q, q) / (R * R));
                    w = w * w * w;                              // = 0.42 at distance b.y
                    f   += w;
                    fr  += w * b.z;
                    pin += w * (b.w < 1.5 ? 1 : 0);
                }

                const float T = 0.42;
                float inside = smoothstep(T - 0.03, T + 0.03, f);
                if (inside > 0)
                {
                    float freeze = fr / max(f, 1e-4);
                    float3 baseC = lerp(_FluidColor.rgb, _ScabColor.rgb * 1.6, freeze);
                    float shade  = saturate((f - T) / 0.6);
                    float3 c = lerp(baseC * 0.55, baseC, shade);
                    c += pow(saturate((f - 0.7) / 0.3), 3) * 0.35 * (1 - freeze); // glint
                    c *= lerp(1.0, 0.82, pin / max(f, 1e-4));                      // pinned beads read darker
                    col = lerp(col, c, inside);
                }

                return fixed4(col, 1);
            }
            ENDCG
        }
    }
}