Shader "Custom/zilog/CobaltBloodRorschachBg"
{
    Properties
    {
        //[Header(Stand-In Gradient & Palette)]
        _CobaltColor   ("Cobalt Shadow",        Color) = (0.04, 0.10, 0.28, 1)
        _MidSlateColor ("Mid Indigo / Slate",   Color) = (0.09, 0.16, 0.36, 1)
        _RustColor     ("Blood-Rust Accent",    Color) = (0.48, 0.07, 0.08, 1)
        _EdgePadding   ("Outer Bounds Padding", Range(0.0, 0.25)) = 0.05

        //[Header(Calm Lane)]
        _CalmCenter    ("Calm Lane Center X",   Range(0.1, 0.9)) = 0.5
        _CalmWidth     ("Calm Lane Half Width", Range(0.0, 0.35)) = 0.09
        _CalmSoftness  ("Calm Lane Edge Soft",  Range(0.005, 0.15)) = 0.035
        _CalmStrength  ("Calm Lane Suppression", Range(0.0, 1.0)) = 0.85

        //[Header(Rorschach Symmetry)]
        _BlotScale     ("Rorschach Scale",      Range(1.0, 12.0)) = 4.2
        _BlotDetail    ("Rorschach Detail",     Range(1.0, 6.0)) = 4.0
        _BlotThreshold ("Rorschach Cutoff",     Range(0.15, 0.85)) = 0.48
        _BlotStrength  ("Rorschach Strength",   Range(0.0, 1.0)) = 0.75

        //[Header(Crosshatch & Engraving)]
        _HatchDensity  ("Crosshatch Density",   Range(10.0, 220.0)) = 95.0
        _HatchAngle    ("Hatch Angle (Deg)",    Range(-1.57, 1.57)) = 0.55
        _CrosshatchMix ("Crosshatch Balance",   Range(0.0, 1.0)) = 0.55
        _HatchStrength ("Engraving Strength",   Range(0.0, 1.0)) = 0.55

        //[Header(Halftone & Wood Stipple)]
        _HalftoneScale ("Halftone Grid",        Range(20.0, 260.0)) = 110.0
        _HalftoneMix   ("Halftone Strength",    Range(0.0, 1.0)) = 0.35
        _WoodGrainFreq ("Wood Stipple Freq",    Range(8.0, 120.0)) = 42.0
        _WoodStrength  ("Wood Stipple Mix",     Range(0.0, 1.0)) = 0.35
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
                float2 uv     : TEXCOORD0;
            };

            struct v2f
            {
                float2 uv     : TEXCOORD0;
                float4 vertex : SV_POSITION;
            };

            fixed4 _CobaltColor;
            fixed4 _MidSlateColor;
            fixed4 _RustColor;
            float  _EdgePadding;

            float  _CalmCenter;
            float  _CalmWidth;
            float  _CalmSoftness;
            float  _CalmStrength;

            float  _BlotScale;
            float  _BlotDetail;
            float  _BlotThreshold;
            float  _BlotStrength;

            float  _HatchDensity;
            float  _HatchAngle;
            float  _CrosshatchMix;
            float  _HatchStrength;

            float  _HalftoneScale;
            float  _HalftoneMix;
            float  _WoodGrainFreq;
            float  _WoodStrength;

            float hash21(float2 p)
            {
                p = frac(p * float2(234.34, 435.345));
                p += dot(p, p + 34.23);
                return frac(p.x * p.y);
            }

            float vnoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);

                float a = hash21(i);
                float b = hash21(i + float2(1.0, 0.0));
                float c = hash21(i + float2(0.0, 1.0));
                float d = hash21(i + float2(1.0, 1.0));

                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            float fbm(float2 p, int octaves)
            {
                float val = 0.0;
                float amp = 0.5;
                float freq = 1.0;
                for (int o = 0; o < 6; o++)
                {
                    if (o >= octaves) break;
                    val += amp * vnoise(p * freq);
                    freq *= 2.03;
                    amp *= 0.5;
                }
                return val;
            }

            float2 rot2(float2 p, float a)
            {
                float s = sin(a);
                float c = cos(a);
                return float2(p.x * c - p.y * s, p.x * s + p.y * c);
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
                float2 uv = i.uv;

                // Outer bounds padding (frame/border margin)
                float padX = smoothstep(0.0, max(1e-4, _EdgePadding), uv.x)
                           * smoothstep(1.0, min(1.0 - 1e-4, 1.0 - _EdgePadding), uv.x);
                float padY = smoothstep(0.0, max(1e-4, _EdgePadding), uv.y)
                           * smoothstep(1.0, min(1.0 - 1e-4, 1.0 - _EdgePadding), uv.y);
                float boundsMask = padX * padY;

                // Stand-in gradient: cobalt/slate base with rust/blood accents
                float gradV = smoothstep(0.0, 1.0, uv.y);
                float horizWave = 0.5 + 0.5 * sin((uv.x - 0.5) * 3.14159);
                float3 baseCol = lerp(_CobaltColor.rgb, _MidSlateColor.rgb, gradV);

                // Mirrored Rorschach inkblot mask (mirrored around x = 0.5)
                float symX = abs(uv.x - 0.5) * 2.0; // 0 at center axis, 1 at outer edges
                float2 blotUv = float2(symX * _BlotScale, (uv.y - 0.5) * _BlotScale * 1.25);

                // Wing/mask envelope pulling ink slightly away from extreme center seam and far edges
                float wingEnvelope = smoothstep(0.04, 0.35, symX) * smoothstep(1.05, 0.55, symX);
                float nBlot = fbm(blotUv, (int)round(_BlotDetail)) * (0.65 + 0.55 * wingEnvelope);
                float rorschachMask = smoothstep(_BlotThreshold - 0.08, _BlotThreshold + 0.08, nBlot) * _BlotStrength;

                // Woodcut / stippled wood grain texture
                float woodWarp = fbm(float2(symX * 3.0, uv.y * 5.0), 4);
                float woodFiber = 0.5 + 0.5 * sin((uv.y * _WoodGrainFreq) + woodWarp * 9.0);
                float stippleDot = step(0.42, hash21(floor(float2(symX, uv.y) * _WoodGrainFreq * 2.4)));
                float woodTex = lerp(woodFiber, stippleDot, 0.55) * _WoodStrength;

                // Crosshatched / engraved lines
                float2 h1 = rot2(uv * _HatchDensity, _HatchAngle);
                float2 h2 = rot2(uv * _HatchDensity, -_HatchAngle + 0.45);
                float line1 = abs(sin(h1.y * 3.14159));
                float line2 = abs(sin(h2.y * 3.14159));
                float groove1 = smoothstep(0.15, 0.85, line1);
                float groove2 = smoothstep(0.15, 0.85, line2);
                float hatchMask = lerp(groove1, min(groove1, groove2), _CrosshatchMix);

                // Halftone dithering grid
                float2 htCell = frac(uv * _HalftoneScale) - 0.5;
                float htDist = length(htCell);
                float toneRef = saturate(0.35 + 0.45 * gradV + 0.25 * rorschachMask);
                float halftoneDot = smoothstep(toneRef * 0.48 + 0.04, toneRef * 0.48 - 0.04, htDist);

                // Calm lane mask (1.0 = outside calm lane, lower = inside calm lane)
                float distToLane = abs(uv.x - _CalmCenter);
                float inLane = 1.0 - smoothstep(_CalmWidth, _CalmWidth + _CalmSoftness, distToLane);
                float activityMask = lerp(1.0, 1.0 - _CalmStrength, inLane);

                // Apply Rorschach blotch with blood-rust tinting & wood/hatch relief
                float activeBlot = rorschachMask * activityMask;
                float3 col = lerp(baseCol, _RustColor.rgb, activeBlot * 0.72);

                // Modulate with engraving/crosshatch (suppressed inside calm lane)
                float engrave = lerp(1.0, hatchMask, _HatchStrength * activityMask);
                col *= lerp(0.55, 1.15, engrave);

                // Modulate with wood stipple and halftone dithering
                float woodMod = lerp(1.0, lerp(0.65, 1.2, woodTex), activityMask);
                float halftoneMod = lerp(1.0, lerp(0.75, 1.15, halftoneDot), _HalftoneMix * activityMask);
                col *= woodMod * halftoneMod;

                // Darken outer margin outside bounds padding
                float3 outerCol = _CobaltColor.rgb * 0.25;
                col = lerp(outerCol, col, boundsMask);

                return fixed4(col, 1.0);
            }
            ENDCG
        }
    }
}