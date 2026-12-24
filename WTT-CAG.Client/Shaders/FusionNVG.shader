// FusionNVG.shader
// Fusion goggle overlay — thermal zone, tube character, and device faceplate.
//
// THIS SHADER DOES NOT DO NIGHT VISION, AND DOES NOT READ THE SCREEN.
// It is drawn by FusionOverlayCamera as an alpha-blended full-screen pass AFTER
// the host camera has finished, upscale included. BSG's own NightVision material
// produces the tube image underneath and is never touched; everything here is
// additive on top of it, and anywhere alpha is 0 the vanilla image shows through
// byte for byte.
//
// LAYER ORDER, bottom to top:
//   1. Thermal zone   — the second camera's render, masked to up to four circles
//                       or to one rectangle, with an optional heat key so cold
//                       areas stay transparent.
//   2. Device overlay — the HUD, or a static bezel/reticle texture. Topmost:
//                       hardware occludes.
//
// Layer 2 draws even when the thermal channel is off; a HUD does not vanish
// because the thermal is disabled.
//
// Layer 1 also holds an optional faint right-eye cue (SkeetIR on the right
// PVS-14), drawn under the main zone, which has precedence where they overlap.
//
// With a FusionSensor zone camera (_ThermalCoverageMode 1 or 2), heat and contour
// coverage are recovered from the sensor's RGB: mode 1 inverts the known palette
// (lerp(cold, hot, heat)), mode 2 reads line strength against the hot colour.
// Alpha is NOT used: the game's sensor effects and image effects that run after
// the sensor's pass 0 do not keep it. Brightness is applied here, not in the sensor.
//
// FUSION_GOGGLE_INJECT is separate: the ECOTI's picture as plain light (one channel), which CAG hands to
// Borkel's renderer to add to a tube's input. He cuts it to the display's circle and amplifies it.
//
// Two passes run the same program:
//   FUSION_GOGGLE_OVERLAY - alpha-blended over the finished frame (the path described above).
//   FUSION_GOGGLE_DISPLAY - written straight (colour + coverage, no blending) into a render
//     texture that CAG hands to Borkel's Realistic NVGs as a rear-projection display, which he
//     combines after his tube, inside his own effect. Used only when his external API is there.
//
// Nothing is sampled from the screen, so aspect cannot come from
// _MainTex_TexelSize — it is passed in as _ZoneAspect from C#.

Shader "Thermals/FusionNVG"
{
    Properties
    {
        // _ThermalZoneRT is deliberately NOT declared here. A material-level
        // value shadows a global one in Unity, so declaring it with a "black"
        // default meant the material sampled that default forever. It is a
        // uniform in the CGPROGRAM below, set explicitly on the material.
        _ThermalZoneEnabled  ("Zone Enabled",        Range(0,1))  = 1
        // Zones are pushed as a vector array from C#: xy = centre, z = radius,
        // w = edge softness. _ZoneCount says how many are live.
        _ZoneCount           ("Zone Count",          Range(0,4))  = 1
        // 0 = the circles above, 1 = one rectangle. The rectangle is pushed from
        // C# as _ZoneRect: xy = bottom-left, zw = top-right, in screen UV.
        _ZoneShape           ("Zone Shape",          Range(0,1))  = 0
        _ZoneRect            ("Zone Rectangle",      Vector)      = (0.25,0.25,0.75,0.75)
        _ZoneRectSoftness    ("Rectangle Edge",      Range(0,0.1)) = 0.002
        // 1 fades the tube clip with the mask's own alpha, as the game draws its tubes; 0 cuts at half.
        _TubeMaskSoft        ("Tube Mask Soft",      Range(0,1))  = 0
        _ThermalZoneUvScale  ("Zone Magnification",  Float)       = 1
        _ThermalZoneOpacity  ("Zone Opacity",        Range(0,1))  = 1
        _ThermalZoneZoom     ("Zone Zoom",           Float)       = 1
        _ZoneAspect          ("Aspect (w/h)",        Float)       = 1.777

        // Screen-space remap. Identity in composite mode 2; only the pre-upscale
        // modes need a correction.
        _ScreenUvScale       ("Screen UV Scale",     Vector)      = (1,1,0,0)
        _ScreenUvOffset      ("Screen UV Offset",    Vector)      = (0,0,0,0)

        // Heat keying: draw only hot pixels, let the NVG show through cold ones.
        _HeatKeyOnly         ("Heat Only",           Range(0,1))  = 0
        _HeatKeyThreshold    ("Heat Only Threshold", Range(0,1))  = 0.15
        _HeatKeySoftness     ("Heat Only Softness",  Range(0.001,0.5)) = 0.08
        // How opaque the cold areas are while Heat Only is on. 0 leaves them fully
        // see-through; above 0 lays the cold colour over the night vision, so an
        // outline mode can sit on a dark backing.
        _HeatKeyBackground   ("Heat Only Background", Range(0,1)) = 0

        // Device overlay — bezel, reticle, tube artwork, authored in Unity.
        _OverlayTex          ("Device Overlay",      2D)          = "black" {}
        _OverlayOpacity      ("Overlay Opacity",     Range(0,1))  = 0
        _OverlayTint         ("Overlay Tint",        Color)       = (1,1,1,1)

        // Diagnostic: flat magenta instead of the thermal sample.
        _ZoneDebugFill       ("Debug Fill",          Range(0,1))  = 0

        // How to read heat/coverage from the sensor render:
        //   0 = legacy: max(rgb) (old ThermalTraceOverlay sensor)
        //   1 = alpha is pre-palette heat (FusionSensor mode 1, keyed by the threshold)
        //   2 = alpha is contour coverage, rgb premultiplied (FusionSensor mode 2)
        _ThermalCoverageMode ("Coverage Mode",       Range(0,2))  = 0

        // Faint cue in the other eye's tube. Rect as _ZoneRect; opacity is absolute
        // (already ratio x left opacity). Sampled at registered 1x, never mirrored.
        _RightCueEnabled     ("Right Cue",           Range(0,1))  = 0
        _RightCueRect        ("Right Cue Rect",      Vector)      = (0.5,0.25,0.75,0.75)
        _RightCueSoftness    ("Right Cue Edge",      Range(0,0.2)) = 0.03
        _RightCueOpacity     ("Right Cue Opacity",   Range(0,1))  = 0
        _RightCueUvScale     ("Right Cue UV Scale",  Float)       = 1

        // The sensor's palette and brightness, so heat can be read back from its RGB.
        _SensorHotColor      ("Sensor Hot",          Color)       = (1,1,1,1)
        _SensorColdColor     ("Sensor Cold",         Color)       = (0,0,0,1)
        _SensorIntensity     ("Sensor Brightness",   Float)       = 1
        // (hot - cold) / |hot - cold|^2, worked out in C#: heat = dot(rgb - cold, axis).
        _SensorHeatAxis      ("Sensor Heat Axis",    Vector)      = (0,0,0,0)
        // 1 = read heat back through the palette, 0 = max(rgb) (legacy sensor or flat palette).
        // ECOTI projection: screen to sensor UV scale that keeps it on the world at the current view.
        _InjectUvScale       ("Injection UV Scale",  Float)       = 1
        _InjectHudTex        ("Injection HUD",       2D)          = "black" {}
        _InjectHudGain       ("Injection HUD Gain",  Float)       = 0
        _InjectHudAspect     ("Injection HUD Aspect", Float)      = 1
        _SensorHeatProjection("Sensor Heat Projection", Range(0,1)) = 0
    }

    SubShader
    {
        Tags { "RenderType"="Overlay" }

        CGINCLUDE
        #include "UnityCG.cginc"

        struct appdata { float4 vertex:POSITION; float2 uv:TEXCOORD0; };
        struct v2f     { float4 pos:SV_POSITION; float2 uv:TEXCOORD0; };

        sampler2D _ThermalZoneRT;
        float     _ThermalZoneEnabled;
        float     _ZoneCount;
        float4    _Zones[4];          // xy centre, z radius, w softness
        float     _ZoneShape;         // 0 = circles, 1 = rectangle
        float4    _ZoneRect;          // xy bottom-left, zw top-right
        float     _ZoneRectSoftness;  // edge softness, in screen heights

        // Tube mask — BSG's own, so dual and quad layouts align exactly.
        sampler2D _TubeMask;
        float     _TubeClip;          // 0 = off
        float     _TubeInvMaskSize;   // 1 / TextureMask.Size
        float     _TubeInvAspect;     // maskHeight / maskWidth
        float     _TubeCameraAspect;
        float     _TubeMaskSoftness;
        float     _TubeMaskChannel;   // 0 = alpha, 1 = red
        float     _TubeMaskInvert;
        float     _TubeMaskSoft;
        float     _ThermalZoneUvScale;
        float     _ThermalZoneOpacity;
        float     _ThermalZoneZoom;
        float     _ZoneAspect;

        float4    _ScreenUvScale;
        float4    _ScreenUvOffset;

        float     _HeatKeyOnly;
        float     _HeatKeyThreshold;
        float     _HeatKeySoftness;
        float     _HeatKeyBackground;

        sampler2D _OverlayTex;
        float     _OverlayOpacity;
        float4    _OverlayTint;


        float     _ZoneDebugFill;

        float     _ThermalCoverageMode;
        float     _RightCueEnabled;
        float4    _RightCueRect;
        float     _RightCueSoftness;
        float     _RightCueOpacity;
        float     _RightCueUvScale;

        float4    _SensorHotColor;
        float4    _SensorColdColor;
        float     _SensorIntensity;
        float4    _SensorHeatAxis;
        float     _SensorHeatProjection;
        float     _InjectUvScale;
        sampler2D _InjectHudTex;
        float     _InjectHudGain;
        float     _InjectHudAspect;
        float4    _InjectHudCircles[4];   // per tube: centre (screen UV), radius (screen heights), 1 = on
        float4    _ThermalZoneRT_TexelSize;

        // Standard blit vertex path. No manual y-flip: Blit's own quad
        // already carries the right UV orientation for the platform.
        v2f vert(appdata v)
        {
            v2f o;
            o.pos = UnityObjectToClipPos(v.vertex);
            o.uv  = v.uv;
            return o;
        }

        // Source-over compositing with straight (non-premultiplied) alpha.
        // Layers go bottom to top; the accumulated pair is what the
        // fixed-function blend then puts over the night vision image.
        void Over(inout float3 col, inout float a, float3 layerCol, float layerA)
        {
            float outA = layerA + a * (1.0 - layerA);
            if (outA > 0.0001)
                col = (layerCol * layerA + col * a * (1.0 - layerA)) / outA;
            a = outA;
        }

        // The device faceplate or HUD. Applied over whatever the thermal left in
        // the accumulator, including nothing.
        void ApplyDeviceLayers(inout float3 col, inout float a, float2 screenUv)
        {
            [branch]
            if (_OverlayOpacity > 0.001)
            {
                float4 ov = tex2Dlod(_OverlayTex, float4(screenUv, 0, 0));
                Over(col, a, ov.rgb * _OverlayTint.rgb, ov.a * _OverlayOpacity);
            }
        }

        // Coverage of the thermal circles at this pixel. Zones are combined
        // with max rather than summed, so where two tubes overlap the
        // thermal does not double up into a bright seam.
        float ZoneCoverage(float2 screenUv)
        {
            float cov = 0.0;
            int count = (int)min(_ZoneCount, 4.0);

            [unroll(4)]
            for (int z = 0; z < 4; z++)
            {
                if (z >= count) break;

                float4 zd = _Zones[z];

                // Radius 0 marks a disabled zone — C# zeroes it rather than
                // packing a separate flag.
                if (zd.z <= 0.0001) continue;

                float2 d = screenUv - zd.xy;
                d.x *= _ZoneAspect;
                cov = max(cov, 1.0 - smoothstep(zd.z - zd.w, zd.z + zd.w, length(d)));
            }
            return cov;
        }

        // Coverage of the single rectangular zone. A box signed distance:
        // negative inside, positive outside, measured in screen heights so
        // the edge is equally soft on all four sides at any aspect.
        float RectCoverageOf(float2 screenUv, float4 rect, float softness)
        {
            float2 d = max(rect.xy - screenUv, screenUv - rect.zw);
            d.x *= _ZoneAspect;

            float outside = max(d.x, d.y);
            float soft = max(softness, 0.00001);

            return 1.0 - smoothstep(-soft, soft, outside);
        }

        float RectCoverage(float2 screenUv)
        {
            return RectCoverageOf(screenUv, _ZoneRect, _ZoneRectSoftness);
        }

        // Feathered validity of a sensor UV: 1 well inside the render, 0 past its edge.
        float SensorUvFade(float2 zoneUv)
        {
            float2 d = min(zoneUv, 1.0 - zoneUv);
            return saturate(min(d.x, d.y) / 0.02);
        }

        // Pre-palette heat. FusionSensor mode 1 writes lerp(cold, hot, heat): project the
        // colour back onto that line. A legacy sensor (or a flat palette) falls back to max(rgb).
        // The palette maths lives in C# (_SensorHeatAxis, _SensorHeatProjection): the
        // in-shader version crashed Unity 2022.3's D3D11 shader compiler.
        float SensorHeat(float3 rgb)
        {
            float legacy    = max(rgb.r, max(rgb.g, rgb.b));
            float projected = saturate(dot(rgb - _SensorColdColor.rgb, _SensorHeatAxis.xyz));

            return lerp(legacy, projected, _SensorHeatProjection);
        }

        float HeatKey(float3 rgb)
        {
            return smoothstep(_HeatKeyThreshold - _HeatKeySoftness,
                              _HeatKeyThreshold + _HeatKeySoftness, SensorHeat(rgb));
        }

        // Contour sample (mode 2): the sensor writes hotColour x strength x coverage on black,
        // so strength x coverage = the colour's size relative to the hot colour. Returns the
        // straight line colour (Brightness applied) and that combined coverage.
        void ContourSample(float3 rgb, out float3 lineCol, out float cov)
        {
            float hotMax = max(_SensorHotColor.r, max(_SensorHotColor.g, _SensorHotColor.b));
            cov     = saturate(max(rgb.r, max(rgb.g, rgb.b)) / max(hotMax, 0.001));
            lineCol = rgb / max(cov, 0.001) * _SensorIntensity;
        }

        // Samples the goggle's tube mask. Reconstructs TextureMask's own UV
        // math: _InvMaskSize = 1/Size, _InvAspect = maskH/maskW, and the
        // camera aspect squares it up against the screen.
        float TubeMaskValue(float2 screenUv)
        {
            if (_TubeClip < 0.5) return 1.0;

            float2 muv = screenUv - 0.5;
            muv.x *= _TubeCameraAspect * _TubeInvAspect;
            muv   *= _TubeInvMaskSize;
            muv   += 0.5;

            // Past the texture's edge there is no tube either way — the
            // invert below must not turn that into "everywhere is tube".
            if (muv.x < 0.0 || muv.x > 1.0 || muv.y < 0.0 || muv.y > 1.0)
                return 0.0;

            float4 m = tex2Dlod(_TubeMask, float4(muv, 0, 0));
            float  v = (_TubeMaskChannel > 0.5) ? m.r : m.a;

            // BSG's masks mark the SURROUND, not the tube, because they are
            // used to darken outside the optic. Taken raw, the clip keeps
            // exactly the wrong region.
            if (_TubeMaskInvert > 0.5) v = 1.0 - v;

            if (_TubeMaskSoft > 0.5) return saturate(v);

            return (_TubeMaskSoftness > 0.001)
                ? smoothstep(0.5 - _TubeMaskSoftness, 0.5 + _TubeMaskSoftness, v)
                : step(0.5, v);
        }

        // The light an ECOTI's display gives off at this point of the view: black is no light at all.
        float4 fragInject(v2f i) : SV_Target
        {
            float2 uv = 0.5 + (i.uv - 0.5) * _InjectUvScale;
            float fade = SensorUvFade(uv);
            // The sensor is coarser than the screen, and it is seen through the collimator and the objective:
            // a small soft filter takes the pixel steps off edges.
            float2 t = _ThermalZoneRT_TexelSize.xy * 0.5;
            float3 rgb = (tex2Dlod(_ThermalZoneRT, float4(uv + float2( t.x,  t.y), 0, 0)).rgb
                        + tex2Dlod(_ThermalZoneRT, float4(uv + float2(-t.x,  t.y), 0, 0)).rgb
                        + tex2Dlod(_ThermalZoneRT, float4(uv + float2( t.x, -t.y), 0, 0)).rgb
                        + tex2Dlod(_ThermalZoneRT, float4(uv + float2(-t.x, -t.y), 0, 0)).rgb) * 0.25;

            float3 lineCol;
            float cov;
            ContourSample(rgb, lineCol, cov);

            float picture = dot(rgb, float3(0.2126, 0.7152, 0.0722)) * min(_SensorIntensity, 1.0);
            float light = (_ThermalCoverageMode > 1.5) ? cov : picture;

            light *= fade;

            // The ECOTI's HUD, once in each ECOTI's circle: its square canvas exactly holds the circle.
            [branch]
            if (_InjectHudGain > 0.0)
            {
                [unroll]
                for (int k = 0; k < 4; k++)
                {
                    float4 c = _InjectHudCircles[k];
                    float2 p = (i.uv - c.xy) * float2(_InjectHudAspect, 1.0) / max(c.z, 0.0001);
                    float4 h = tex2Dlod(_InjectHudTex, float4(p * 0.5 + 0.5, 0, 0));
                    float inside = step(dot(p, p), 1.0) * c.w;
                    light += dot(h.rgb, float3(0.2126, 0.7152, 0.0722)) * h.a * inside * _InjectHudGain;
                }
            }

            return float4(light, 0, 0, 1);
        }

        float4 frag(v2f i) : SV_Target
        {
            // Work in SCREEN space. Identity in composite mode 2; the
            // pre-upscale modes need the remap.
            float2 screenUv = i.uv * _ScreenUvScale.xy + _ScreenUvOffset.xy;

            // Accumulator. Starts fully transparent, so anywhere no layer
            // draws, the night vision underneath shows through untouched.
            float3 col = float3(0, 0, 0);
            float  a   = 0.0;

            [branch]
            if (_ThermalZoneEnabled > 0.001)
            {
                float tube = TubeMaskValue(screenUv);

                float zone = (_ZoneShape > 0.5)
                           ? RectCoverage(screenUv)
                           : ZoneCoverage(screenUv);

                // Clip to the tubes. Thermal bleeding into the black around
                // the tubes reads as a bug, so the mask gates everything.
                zone *= tube;

                // ── Right-eye cue, drawn first; the left zone has precedence ──
                // Same sensor render, sampled at registered 1x so it stays on the
                // world whatever the left zoom. No background in any mode: only
                // contour coverage (mode 2) or keyed hot pixels (mode 1), in the
                // selected palette's own polarity.
                [branch]
                if (_RightCueEnabled > 0.5 && _ThermalCoverageMode > 0.5)
                {
                    float cue = RectCoverageOf(screenUv, _RightCueRect, _RightCueSoftness)
                              * tube * (1.0 - saturate(zone));

                    [branch]
                    if (cue > 0.001)
                    {
                        float2 cueUv = 0.5 + (screenUv - 0.5) * _RightCueUvScale;
                        cue *= SensorUvFade(cueUv);

                        if (_ZoneDebugFill > 0.5)
                        {
                            Over(col, a, float3(0, 1, 1), cue);
                        }
                        else if (cue > 0.001)
                        {
                            float4 s = tex2Dlod(_ThermalZoneRT, float4(cueUv, 0, 0));
                            float3 cueCol;
                            float  cueA;

                            if (_ThermalCoverageMode > 1.5)
                            {
                                ContourSample(s.rgb, cueCol, cueA);
                            }
                            else
                            {
                                cueCol = s.rgb * _SensorIntensity;
                                cueA   = HeatKey(s.rgb);
                            }

                            Over(col, a, cueCol, cue * cueA * _RightCueOpacity);
                        }
                    }
                }

                // ── Main (left) zone ──
                [branch]
                if (zone > 0.001)
                {
                    if (_ZoneDebugFill > 0.5)
                    {
                        Over(col, a, float3(1, 0, 1), zone);
                    }
                    else
                    {
                        // Scale UVs about the SCREEN CENTRE, not a zone
                        // centre. The thermal camera looks straight ahead, so
                        // the middle of its render is the forward axis.
                        float scale = _ThermalZoneUvScale
                                    / max(_ThermalZoneZoom, 0.01);
                        float2 zoneUv = 0.5 + (screenUv - 0.5) * scale;

                        float inBounds = step(0.0, zoneUv.x) * step(zoneUv.x, 1.0)
                                       * step(0.0, zoneUv.y) * step(zoneUv.y, 1.0);

                        float4 s = tex2Dlod(_ThermalZoneRT, float4(zoneUv, 0, 0));
                        float3 thermal = s.rgb;
                        float alpha = zone * inBounds * _ThermalZoneOpacity;

                        if (_ThermalCoverageMode > 1.5)
                        {
                            // Contour: lines over an optional cold backing. Straight colour of
                            // "line over black backing" = line x coverage / combined alpha.
                            float3 lineCol;
                            float  cov;
                            ContourSample(s.rgb, lineCol, cov);

                            float layerA = (_HeatKeyOnly > 0.5)
                                         ? lerp(_HeatKeyBackground, 1.0, cov)
                                         : 1.0;
                            thermal = lineCol * cov / max(layerA, 0.001);
                            alpha  *= layerA;
                        }
                        else
                        {
                            // Brightness above 1 only clips a full palette to white, so White/Black Hot
                            // can be dimmed with it but not pushed over.
                            if (_ThermalCoverageMode > 0.5) thermal *= min(_SensorIntensity, 1.0);

                            // HEAT KEYING on the pre-palette heat, so cold areas go
                            // transparent and the night vision shows through.
                            if (_HeatKeyOnly > 0.5)
                            {
                                alpha *= lerp(_HeatKeyBackground, 1.0, HeatKey(s.rgb));
                            }
                        }

                        Over(col, a, thermal, alpha);
                    }
                }
            }

            ApplyDeviceLayers(col, a, screenUv);

            return float4(col, a);
        }
        ENDCG

        Pass
        {
            Name "FUSION_GOGGLE_OVERLAY"
            Cull Off
            ZWrite Off
            ZTest Always
            Fog { Mode Off }
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex   vert
            #pragma fragment frag
            // Unity's default target (2.5) compiles for D3D11 feature level 9.3, whose instruction and
            // branching limits this pass outgrew; when it fails, Unity silently substitutes its error
            // shader. 3.5 is full shader model 4, which every machine running EFT has.
            #pragma target 3.5
            ENDCG
        }

        Pass
        {
            Name "FUSION_GOGGLE_DISPLAY"
            // Straight colour + coverage into a cleared texture: Borkel adds colour x coverage.
            Cull Off
            ZWrite Off
            ZTest Always
            Fog { Mode Off }
            Blend One Zero

            CGPROGRAM
            #pragma vertex   vert
            #pragma fragment frag
            // Unity's default target (2.5) compiles for D3D11 feature level 9.3, whose instruction and
            // branching limits this pass outgrew; when it fails, Unity silently substitutes its error
            // shader. 3.5 is full shader model 4, which every machine running EFT has.
            #pragma target 3.5
            ENDCG
        }

        Pass
        {
            Name "FUSION_GOGGLE_INJECT"
            Cull Off
            ZWrite Off
            ZTest Always
            Fog { Mode Off }
            Blend One Zero

            CGPROGRAM
            #pragma vertex   vert
            #pragma fragment fragInject
            #pragma target 3.5
            ENDCG
        }
    }

    Fallback Off
}
