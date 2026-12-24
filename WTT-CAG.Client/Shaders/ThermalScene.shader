// WTT-CAG thermal scene model. Replaces the game's heat source for every thermal device.
//
// The game renders thermal by switching every material to a fake "heat" colour (_ThermalVisionOn)
// and reading that colour back. This mod leaves the scene rendering normally and works out each
// pixel's temperature in degrees C from what the deferred G-buffer already holds:
//
//   GBuffer0  albedo (how much sunlight the surface absorbs) and occlusion (how much sky it sees)
//   GBuffer1  specular colour and smoothness (metals: low emissivity, they mirror their surroundings)
//   GBuffer2  world normal (facing the sun, facing the open sky)
//   depth     distance (atmosphere) and sky
//   sun shadow mask (optional, copied from the sun light)
//
// Bodies, worn gear, hot barrels and blood are drawn on top by HeatLayer.shader. The temperature
// image is then stretched to the display range (auto gain) and written as a grey heat image where
// the game's GBuffer copy used to go, so each device's own palette, noise and effects still apply.
//
// Passes (ThermalAssets checks the names and order):
//   0 SCENE_HEAT  G-buffer + depth -> degrees C (RHalf)
//   1 STATS       degrees C -> (T*w, T*T*w, w) for the mean and spread of the view (mips averaged)
//   2 AGC         stats -> display range (low, high) in degrees C, eased over time (1x1 RGFloat)
//   3 ENCODE      degrees C -> grey 0..1 on the display range, into the camera target
Shader "Thermals/ThermalScene"
{
    Properties
    {
        _MainTex ("Source", 2D) = "black" {}
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
    struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

    v2f vert(appdata v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = v.uv;
        return o;
    }

    sampler2D _MainTex;
    sampler2D_float _CameraDepthTexture;

    // Set per frame by ThermalWorld (global).
    float4 _WttAir;    // x air C, y atmospheric extinction per metre
    float4 _WttSun;    // xyz towards the sun (world), w C a black surface facing the sun gains
    float4 _WttSky;    // x C lost by a surface facing open sky, y zenith sky C, z C stored by a black surface, w wetness 0..1
    float4 _WttModel;  // x material emissivity on (1) / off (0), y sky weight in the auto gain, z snow on the ground 0..1

    // Set per camera by CagThermalCamera.
    float _WttShadowOn;

    bool IsSky(float rawDepth)
    {
    #if defined(UNITY_REVERSED_Z)
        return rawDepth <= 1e-7;
    #else
        return rawDepth >= 1.0 - 1e-7;
    #endif
    }
    ENDCG

    SubShader
    {
        ZTest Always
        ZWrite Off
        Cull Off

        // Pass 0: the scene's temperature, degrees C.
        Pass
        {
            Name "SCENE_HEAT"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            sampler2D _WttGB0;
            sampler2D _WttGB1;
            sampler2D _WttGB2;
            sampler2D _WttShadow;

            float4 _WttProj;          // P00, P11, P02, P12 of this camera's projection
            float4x4 _WttCamToWorld;  // this camera's view -> world

            // The temperature a direction "sees" when nothing is in the way: the sky above the
            // horizon (coldest straight up, near air temperature low down, where the path through
            // warm air is long), the air over far ground below it.
            float SkyTemperature(float up, float airT)
            {
                return lerp(airT, _WttSky.y, pow(saturate(up), 0.35));
            }

            float frag(v2f i) : SV_Target
            {
                float airT = _WttAir.x;

                float raw = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, i.uv);
                float2 ndc = i.uv * 2.0 - 1.0;
                float3 rayVS = float3((ndc - _WttProj.zw) / _WttProj.xy, -1.0);
                float3 dirWS = normalize(mul((float3x3)_WttCamToWorld, rayVS));

                if (IsSky(raw))
                {
                    return SkyTemperature(dirWS.y, airT);
                }

                float distance = LinearEyeDepth(raw) * length(rayVS);

                float4 gb0 = tex2D(_WttGB0, i.uv);
                float4 gb1 = tex2D(_WttGB1, i.uv);
                float3 n = normalize(tex2D(_WttGB2, i.uv).xyz * 2.0 - 1.0);

                const float3 lumW = float3(0.2126, 0.7152, 0.0722);
                float albedo = dot(gb0.rgb, lumW);
                float specLum = dot(gb1.rgb, lumW);
                float specMax = max(gb1.r, max(gb1.g, gb1.b));

                // Dielectrics have ~0.04 specular; bare metal far more. Metals keep their colour in
                // the specular buffer and absorb what they don't reflect.
                float metal = saturate((specMax - 0.08) / 0.42) * _WttModel.x;
                float absorb = clamp(lerp(1.0 - albedo, 1.0 - specLum, metal), 0.05, 0.97);

                // LWIR emissivity: ~0.95 for paint, wood, soil, concrete, fabric; 0.3-0.5 for rough
                // or oxidised metal; under 0.1 for polished metal.
                float emissivity = lerp(0.95, lerp(0.45, 0.08, gb1.a), metal);

                // Living leaves and grass sweat off most of the sun's heat and stay near air
                // temperature; green albedo is the cue.
                float greenness = saturate((gb0.g - max(gb0.r, gb0.b)) / max(gb0.g, 1e-3) * 3.0) * (1.0 - metal);
                float solarAbsorb = absorb * lerp(1.0, 0.3, greenness);

                float occlusion = gb0.a;
                float skyView = saturate(n.y * 0.5 + 0.5) * occlusion;

                float lit = lerp(1.0, tex2D(_WttShadow, i.uv).r, _WttShadowOn);
                float sunFacing = saturate(dot(n, _WttSun.xyz));

                // Surface temperature: air, plus sunlight absorbed now (lit side only), plus heat
                // stored from earlier in the day, minus what it radiates away to a clear sky.
                float surface = airT + solarAbsorb * (_WttSun.w * sunFacing * lit + _WttSky.z) - _WttSky.x * skyView;

                // Wet surfaces are held near (slightly under) air temperature by evaporation.
                surface = lerp(surface, airT - 1.0, _WttSky.w);

                // Lying snow melts rather than warm past 0 C. Snow is pale, colourless and faces up.
                float colour = max(gb0.r, max(gb0.g, gb0.b)) - min(gb0.r, min(gb0.g, gb0.b));
                float snow = saturate((albedo - 0.45) / 0.25) * saturate(1.0 - colour * 4.0) * saturate(n.y * 2.0 - 0.3) * _WttModel.z;
                surface = lerp(surface, min(surface, 0.0), snow);

                // What the sensor receives: emitted heat plus the surroundings mirrored in the surface.
                float3 r = reflect(dirWS, n);
                float mirrored = lerp(airT, SkyTemperature(r.y, airT), occlusion);
                float apparent = emissivity * surface + (1.0 - emissivity) * mirrored;

                // The air between the sensor and the surface: far things converge on air temperature.
                float transmission = exp(-distance * _WttAir.y);
                return lerp(airT, apparent, transmission);
            }
            ENDCG
        }

        // Pass 1: one stats sample per texel of the small stats texture. Sky counts with a low
        // weight so a skyline does not crush the ground into a few shades.
        Pass
        {
            Name "STATS"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            float4 frag(v2f i) : SV_Target
            {
                float t = clamp(tex2D(_MainTex, i.uv).r, -60.0, 150.0);
                float raw = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, i.uv);
                float w = IsSky(raw) ? _WttModel.y : 1.0;

                return float4(t * w, t * t * w, w, 0.0);
            }
            ENDCG
        }

        // Pass 2: the display range. Low end a little under the view's mean, high end well above
        // it, never narrower than the minimum span, eased from the previous range.
        Pass
        {
            Name "AGC"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            sampler2D _WttStats;
            sampler2D _WttAgcPrev;
            float _WttStatsLod;
            float4 _WttAgcParams;  // x sigmas below the mean, y sigmas above, z minimum span C, w blend (1 = snap)
            float4 _WttAgcFixed;   // x 1 = fixed range, y low C, z high C, w least share of the span kept under the mean

            float4 frag(v2f i) : SV_Target
            {
                float2 previous = tex2D(_WttAgcPrev, float2(0.5, 0.5)).rg;
                float4 s = tex2Dlod(_WttStats, float4(0.5, 0.5, 0.0, _WttStatsLod));

                float2 target = previous;

                if (_WttAgcFixed.x > 0.5)
                {
                    target = _WttAgcFixed.yz;
                }
                else if (s.z > 1e-4)
                {
                    float mean = s.x / s.z;
                    float spread = sqrt(max(s.y / s.z - mean * mean, 0.0));
                    float low = mean - max(_WttAgcParams.x * spread, _WttAgcFixed.w * _WttAgcParams.z);
                    float high = max(mean + _WttAgcParams.y * spread, low + _WttAgcParams.z);
                    target = float2(low, high);
                }

                float2 range = lerp(previous, target, saturate(_WttAgcParams.w));
                return float4(range, 0.0, 1.0);
            }
            ENDCG
        }

        // Pass 3: degrees C -> grey on the display range, where the game's thermal pass reads it.
        Pass
        {
            Name "ENCODE"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            sampler2D _WttAgc;

            float4 frag(v2f i) : SV_Target
            {
                float t = tex2D(_MainTex, i.uv).r;
                float2 range = tex2D(_WttAgc, float2(0.5, 0.5)).rg;
                float level = saturate((t - range.x) / max(range.y - range.x, 0.5));

                return float4(level, level, level, 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}
