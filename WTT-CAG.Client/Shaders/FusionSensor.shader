// FusionSensor.shader
// Goggle thermal SENSOR — what the goggles' zone camera ThermalVision renders with. The Holosun optic
// keeps ThermalTraceOverlay; nothing here is shared with it, so goggle contour/AGC work cannot change
// the optic's look.
//
// EFT's ThermalVision hard-codes the pass indices, so the ORDER here is fixed:
//   Pass 0  SENSOR_DISPLAY_0     — EFT: Blit(rt, tmp, material, 0). Palette (mode 1) or contour (mode 2).
//   Pass 1  PASSTHROUGH_1        — unused by EFT, kept so indices line up.
//   Pass 2  SENSOR_PREPROCESS_2  — EFT: Blit(tmp, rt, material, 2). The game's unsharp mask.
//   Pass 3  AGC_SAMPLE_3         — not EFT. Scalar heat for the auto-gain readback.
// C# checks every name sits at its index before using this shader.
//
// OUTPUT CONTRACT (read by FusionNVG through _ThermalCoverageMode):
//   mode 1 (White Hot / Black Hot): rgb = lerp(cold, hot, heat) - the palette WITHOUT Brightness,
//                                   so FusionNVG can invert it back to heat.
//   mode 2 (Outline / Edge Detect): rgb = hot colour x line strength x coverage, black elsewhere.
//   FusionNVG applies Brightness (_TraceIntensity) itself.
//
// Everything the compositor needs is in RGB. Alpha is also written (heat / coverage) but NOT relied
// on: the game's frame hold, motion blur, glitch and the camera's image effects run after pass 0 on
// the same texture and do not keep it.
//
// QUALIFYING vs DISPLAY heat. Whether a pixel is "hot enough to outline" uses heat WITHOUT auto gain,
// so an AGC swing in a cool scene can never create an edge. AGC and the gain curve only change how
// bright an already-qualified line, or the mode 1 palette, is drawn.

Shader "Thermals/FusionSensor"
{
    Properties
    {
        // EFT-assigned in ThermalVision.SetMaterialProperties.
        _MainTex                ("Camera RT",           2D)     = "white" {}
        _RampTex                ("Thermal Palette",     2D)     = "white" {}
        _MainTexColorCoef       ("Main Tex Color Coef", Float)  = 1.0
        _MinimumTemperatureValue("Min Temperature",     Float)  = 0.05
        _Noise                  ("Noise Texture",       2D)     = "white" {}
        _NoiseIntensity         ("Noise Intensity",     Float)  = 0.0
        _DepthFade              ("Depth Fade",          Float)  = 0.0
        _RampShift              ("Ramp Shift",          Float)  = 0.0
        _RadiusBlur             ("Radius Blur",         Float)  = 5.0
        _Bias                   ("Bias",                Float)  = 2.0

        // Per-profile, from ThermalMaterialProperties.ApplyZone.
        _RenderMode             ("Render Mode (1 full, 2 contour)", Float) = 2
        _HotColor               ("Hot Color",            Color)        = (1, 1, 1, 1)
        _ColdColor              ("Cold Color",           Color)        = (0, 0, 0, 1)
        _UseRampColor           ("Use EFT Palette",      Range(0,1))   = 0
        _HeatPower              ("Heat Power",           Range(0.2,3)) = 0.6
        _HeatGain               ("Heat Gain",            Range(1,4))   = 2.5
        _HeatFloor              ("Heat Floor",           Range(0,1))   = 0
        _TraceThreshold         ("Hot Threshold",        Range(0,1))   = 0.3
        _TraceSoftness          ("Hot Softness",         Range(0.01,0.5)) = 0.15
        _TraceIntensity         ("Brightness",           Range(0,2))   = 1.2
        _OutlineIntensity       ("Contour Strength",     Range(0,5))   = 1.08
        _OutlineWidth           ("Contour Width",        Range(0.001,0.02)) = 0.005
        _DebugHeat              ("DEBUG: Raw Heat",      Range(0,1))   = 0

        // Contour shaping.
        _ContourFadeStart       ("Contour Fade Start (m)", Float)      = 150
        _ContourFadeEnd         ("Contour Fade End (m)",   Float)      = 600
        _ContourFadeMin         ("Contour Fade Min",       Range(0,1)) = 0.4
        _ContourContrastGain    ("Contour Contrast Gain",  Float)      = 4

        // Zone camera sensor effects and auto gain, from FusionThermalZoneCamera.
        _ZoneSensorFx           ("Goggle Sensor Effects",  Range(0,1)) = 1
        _ZoneNoiseTex           ("Goggle Noise Texture",   2D)         = "black" {}
        _ZoneNoiseIntensity     ("Goggle Noise Intensity", Float)      = 0
        _ZoneDepthFade          ("Goggle Distance Fade",   Float)      = 0
        _AgcOn                  ("Auto Gain",              Range(0,1)) = 0
        _AgcLow                 ("Auto Gain Low",          Float)      = 0
        _AgcHigh                ("Auto Gain High",         Float)      = 1

        // The game's heat curve, from ThermalMaterialProperties (T-7 values by default).
        _GameCurve              ("Use Game Heat Curve",    Range(0,1)) = 0
        _CalColorCoef           ("Cal: Color Coef",        Float)      = 0.2
        _CalMinTemp             ("Cal: Minimum Temp",      Float)      = 0.25
        _CalRampShift           ("Cal: Ramp Shift",        Float)      = -0.059
    }

    SubShader
    {
        CGINCLUDE
        #include "UnityCG.cginc"

        struct appdata { float4 vertex:POSITION; float2 uv:TEXCOORD0; };
        struct v2f     { float4 pos:SV_POSITION; float2 uv:TEXCOORD0; };

        v2f vert(appdata v)
        {
            v2f o;
            o.pos = UnityObjectToClipPos(v.vertex);
            o.uv  = v.uv;
            return o;
        }

        sampler2D       _MainTex;
        float4          _MainTex_TexelSize;
        sampler2D_float _CameraDepthTexture;
        float           _ZoneSensorFx;
        float           _ZoneDepthFade;

        float SceneMetres(float2 uv)
        {
            return LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv));
        }

        bool DistanceFadeOn() { return _ZoneSensorFx > 0.5 && _ZoneDepthFade > 0.0; }

        // ThermalVision assigns its current palette here; the zone camera pins it to BlackHot.
        sampler2D _RampTex;
        float     _GameCurve;
        float     _CalColorCoef;
        float     _CalMinTemp;
        float     _CalRampShift;

        // Heat in 0..1 from one sensor texel. When thermal is on, every surface renders as a grey
        // temperature value, so brightness IS heat. With the game curve on, it is mapped exactly as the
        // game's Hidden/ThermalVision pass 0 does, through the BlackHot palette, then inverted so
        // 1 = hot. Off: raw brightness, as before.
        float SensorHeat(float3 rgb, float fade)
        {
            float lum = Luminance(rgb);

            if (_GameCurve < 0.5) return lum * fade;

            // Where the game's maths can land: lum 0 (sky, nothing) to lum 1 (hottest possible).
            float shift = _CalRampShift / (1.0 - _CalRampShift);
            float base  = _CalMinTemp * 0.5 - shift;
            float pos   = saturate(saturate(lum * _CalColorCoef) * fade + base);

            float h  = 1.0 - Luminance(tex2Dlod(_RampTex, float4(pos, 0.5, 0, 0)).rgb);
            float h0 = 1.0 - Luminance(tex2Dlod(_RampTex, float4(saturate(base), 0.5, 0, 0)).rgb);
            float h1 = 1.0 - Luminance(tex2Dlod(_RampTex, float4(saturate(_CalColorCoef + base), 0.5, 0, 0)).rgb);

            // The T-7 only uses a narrow slice of its palette, so the raw value sits in a thin band
            // (about 0.04-0.35 in game). Stretch that slice to 0..1 - the curve's shape is the game's,
            // the scale is 0 = no heat, 1 = the hottest the game can draw - so thresholds make sense.
            return saturate((h - h0) / max(h1 - h0, 0.001));
        }

        // The game's thermal fade: heat x exp(-metres x fade) ^ 0.25.
        float DistanceFade(float metres)
        {
            return sqrt(sqrt(saturate(exp(-metres * _ZoneDepthFade))));
        }
        ENDCG

        // ── Pass 0: display ──────────────────────────────────────────────────
        Pass
        {
            Name "SENSOR_DISPLAY_0"
            Blend Off
            Cull Off ZWrite Off ZTest Always
            Fog { Mode Off }

            CGPROGRAM
            #pragma vertex   vert
            #pragma fragment frag

            float  _RenderMode;
            float4 _HotColor;
            float4 _ColdColor;
            float  _UseRampColor;
            float  _HeatPower;
            float  _HeatGain;
            float  _HeatFloor;
            float  _TraceThreshold;
            float  _TraceSoftness;
            float  _TraceIntensity;
            float  _OutlineIntensity;
            float  _OutlineWidth;
            float  _DebugHeat;
            float  _ContourFadeStart;
            float  _ContourFadeEnd;
            float  _ContourFadeMin;
            float  _ContourContrastGain;
            sampler2D _ZoneNoiseTex;
            float  _ZoneNoiseIntensity;
            float  _AgcOn;
            float  _AgcLow;
            float  _AgcHigh;

            // One tap: distance-faded luminance and, when asked for, its depth. Each texel is read
            // once and both heat flavours are derived from it.
            struct Tap { float lum; float metres; };

            Tap ReadTap(float2 uv, bool needDepth)
            {
                Tap t;
                t.metres = needDepth ? SceneMetres(uv) : 0.0;

                float fade = DistanceFadeOn() ? DistanceFade(t.metres) : 1.0;
                t.lum = SensorHeat(tex2D(_MainTex, uv).rgb, fade);

                return t;
            }

            float Floor(float lum)
            {
                return saturate((lum - _HeatFloor) / max(1.0 - _HeatFloor, 0.001));
            }

            // Heat with no auto gain. Decides what qualifies as hot.
            float QualifyHeat(float lum) { return Floor(lum); }

            // Heat with auto gain. Only changes how bright things are drawn.
            float DisplayHeat(float lum)
            {
                if (_AgcOn > 0.5) lum = saturate((lum - _AgcLow) / max(_AgcHigh - _AgcLow, 0.001));
                return Floor(lum);
            }

            float Gain(float h) { return saturate(pow(h, _HeatPower) * _HeatGain); }

            // Brightness curve for what is DRAWN. Auto gain already stretches the scene to 0..1, so
            // multiplying by Heat Gain on top only pushes most of the view to white. With AGC on, Heat
            // Gain is left out here; it still sets what qualifies as hot (Gain above).
            float DisplayGain(float h)
            {
                return _AgcOn > 0.5 ? saturate(pow(h, _HeatPower)) : Gain(h);
            }

            // 0..1 "is this hot". The band is clamped at 0, so zero heat is always exactly zero.
            float HotMask(float gained)
            {
                float lo = max(_TraceThreshold - _TraceSoftness, 0.0);
                float hi = max(_TraceThreshold + _TraceSoftness, lo + 0.001);
                return smoothstep(lo, hi, gained);
            }

            float3 HeatColor(float heat)
            {
                float3 ramp     = tex2D(_RampTex, float2(heat, 0.5)).rgb;
                float3 gradient = lerp(_ColdColor.rgb, _HotColor.rgb, heat);
                return lerp(gradient, ramp, _UseRampColor);
            }

            float3 ApplyNoise(float3 col, float2 uv)
            {
                if (_ZoneSensorFx < 0.5 || _ZoneNoiseIntensity <= 0.0) return col;

                float2 offset = frac(_Time.x * float2(14345.677734375, -12345.677734375));
                float  n      = tex2D(_ZoneNoiseTex, uv + offset).r * _ZoneNoiseIntensity * 0.785;
                return sqrt(col * col + n);
            }

            // Mode 2. A thin line on the HOT side of the boundary between hot and not-hot:
            //   coverage = this texel's hot mask minus the coldest neighbour's.
            // About one sensor texel wide, anti-aliased by the smooth hot mask.
            float4 Contour(float2 uv)
            {
                Tap c = ReadTap(uv, true);

                float hc = QualifyHeat(c.lum);
                float qc = HotMask(Gain(hc));

                // The cold side never draws. One return at the end: an early return inside a
                // [branch] makes the D3D compiler warn that the result may be uninitialised.
                float4 result = float4(0, 0, 0, 0);

                [branch]
                if (qc > 0.001)
                {
                    float2 t = _MainTex_TexelSize.xy * max(_OutlineWidth * 200.0, 1.0);
                    float2 o[8] = {
                        float2(-t.x,  t.y), float2(0.0,  t.y), float2(t.x,  t.y),
                        float2(-t.x,  0.0),                    float2(t.x,  0.0),
                        float2(-t.x, -t.y), float2(0.0, -t.y), float2(t.x, -t.y) };

                    float qMin = qc;
                    float hMin = hc;
                    float hotNeighbours = 0.0;
                    bool  fade = DistanceFadeOn();

                    [unroll]
                    for (int k = 0; k < 8; k++)
                    {
                        Tap n   = ReadTap(uv + o[k], fade);
                        float h = QualifyHeat(n.lum);
                        float q = HotMask(Gain(h));

                        qMin = min(qMin, q);
                        hMin = min(hMin, h);
                        hotNeighbours += step(0.5, q);
                    }

                    float cov = saturate((qc - qMin) * _OutlineIntensity);

                    // A lone hot texel is unresolved at this range; dim it rather than draw a bright dot.
                    if (hotNeighbours < 0.5) cov *= 0.6;

                    // Distant strokes fade towards _ContourFadeMin, measured at the hotter (centre) sample.
                    float far = saturate((c.metres - _ContourFadeStart) / max(_ContourFadeEnd - _ContourFadeStart, 1.0));
                    cov *= lerp(1.0, _ContourFadeMin, far);

                    // Line strength: the gained heat (with AGC), so a hotter object draws a stronger line
                    // than one that only just qualifies, times the local heat contrast (no AGC).
                    float contrast = saturate((hc - hMin) * _ContourContrastGain);
                    float heatW    = lerp(0.35, 1.0, DisplayGain(DisplayHeat(c.lum)));
                    float3 lineCol = _HotColor.rgb * heatW * lerp(0.45, 1.0, contrast);

                    result = float4(ApplyNoise(lineCol, uv) * cov, cov);
                }

                return result;
            }

            // Mode 1. Palette over the whole sensor image; alpha carries the pre-palette heat so the
            // compositor keys on heat, not on palette brightness or noise.
            float4 Full(float2 uv)
            {
                Tap c = ReadTap(uv, DistanceFadeOn());
                float g = DisplayGain(DisplayHeat(c.lum));

                return float4(ApplyNoise(HeatColor(g), uv), g);
            }

            float4 frag(v2f i) : SV_Target
            {
                // Debug: the sensor's input exactly as the game rendered it, before any of this shader.
                if (_DebugHeat > 1.5)
                {
                    return float4(tex2D(_MainTex, i.uv).rgb, 1);
                }

                if (_DebugHeat > 0.5)
                {
                    Tap c = ReadTap(i.uv, DistanceFadeOn());
                    return float4(QualifyHeat(c.lum), DisplayHeat(c.lum), 0, 1);
                }

                return ((int)round(_RenderMode) == 2) ? Contour(i.uv) : Full(i.uv);
            }
            ENDCG
        }

        // ── Pass 1: unused passthrough ───────────────────────────────────────
        Pass
        {
            Name "PASSTHROUGH_1"
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex   vert
            #pragma fragment frag_p1
            float4 frag_p1(v2f i) : SV_Target { return tex2D(_MainTex, i.uv); }
            ENDCG
        }

        // ── Pass 2: preprocess (the game's unsharp mask) ─────────────────────
        // Its output is pass 0's input. Short-circuits wherever the result is the input unchanged:
        // Bias 0 is max(c, 0) = c, and radius 0 with Bias 2 is 2c - c = c.
        Pass
        {
            Name "SENSOR_PREPROCESS_2"
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex   vert
            #pragma fragment frag_p2
            float _RadiusBlur;
            float _Bias;

            float4 frag_p2(v2f i) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv);

                if (_ZoneSensorFx < 0.5 || abs(_Bias) < 1e-5 || (_RadiusBlur <= 0.0 && abs(_Bias - 2.0) < 1e-5)) return c;

                float2 r = _MainTex_TexelSize.xy * _RadiusBlur;

                float4 edges   = tex2D(_MainTex, i.uv + float2(0, -r.y)) + tex2D(_MainTex, i.uv + float2(-r.x, 0))
                               + tex2D(_MainTex, i.uv + float2(r.x, 0))  + tex2D(_MainTex, i.uv + float2(0, r.y));
                float4 corners = tex2D(_MainTex, i.uv + float2(-r.x, -r.y)) + tex2D(_MainTex, i.uv + float2(r.x, -r.y))
                               + tex2D(_MainTex, i.uv + float2(-r.x, r.y))  + tex2D(_MainTex, i.uv + float2(r.x, r.y));
                float4 blur = (c * 4.0 + edges * 2.0 + corners) * 0.0625;

                return _Bias > 0.0 ? _Bias * c - blur : max(c, -_Bias * blur);
            }
            ENDCG
        }

        // ── Pass 3: auto gain sample ─────────────────────────────────────────
        // The scalar the display meters: distance-faded luminance, before AGC, palette, contours
        // and the temporal effects. C# runs it before ThermalVision's own buffer on the same event.
        Pass
        {
            Name "AGC_SAMPLE_3"
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex   vert
            #pragma fragment frag_p3

            float4 frag_p3(v2f i) : SV_Target
            {
                float fade = DistanceFadeOn() ? DistanceFade(SceneMetres(i.uv)) : 1.0;

                return float4(SensorHeat(tex2D(_MainTex, i.uv).rgb, fade), 0, 0, 1);
            }
            ENDCG
        }
    }

    Fallback Off
}
