// Holosun DRS-NV sensor and screen. Passes are checked by name in HolosunNightVision:
// 0 NV_METER (scene brightness), 1 NV_EXPOSE (eases the gain), 2 NV_DISPLAY (sensor, noise, HUD).
Shader "Hidden/WTT-CAG/DigitalNightVision"
{
    Properties
    {
        _MainTex ("Scene", 2D) = "black" {}
        [HideInInspector] _HudTex ("HUD", 2D) = "black" {}
        [HideInInspector] _HudOpacity ("HUD opacity", Float) = 0
        [HideInInspector] _HudRect ("HUD rectangle", Vector) = (0, 0.125, 1, 0.75)
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    sampler2D _NvMeter;
    sampler2D _NvPrevious;
    sampler2D _NvExposure;
    float4 _NvExpose;    // x target brightness, y lowest gain, z highest gain (stops), w share to ease this frame
    float4 _NvSensor;    // x sensor pixels across the picture, y read noise, z shot noise, w frame number
    float4 _NvDisplay;   // x display brightness, y share of the direct view, z sharpening, w meter's last mip

    struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
    struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

    v2f vert(appdata v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = v.uv;
        return o;
    }

    // A silicon sensor without an infrared filter is most sensitive to red and the near infrared, where the
    // game draws its infrared lasers and floodlights.
    float SensorLight(float3 rgb)
    {
        return max(dot(rgb, float3(0.55, 0.33, 0.12)), 0.0);
    }
    ENDCG

    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            Name "NV_METER"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            float4 frag(v2f i) : SV_Target
            {
                // Only the part of the picture the window shows: 4:3.
                float2 uv = float2(i.uv.x, 0.125 + i.uv.y * 0.75);
                return float4(log2(min(SensorLight(tex2Dlod(_MainTex, float4(uv, 0, 0)).rgb), 16.0) + 0.0002), 0, 0, 1);
            }
            ENDCG
        }

        Pass
        {
            Name "NV_EXPOSE"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            float4 frag(v2f i) : SV_Target
            {
                float brightness = tex2Dlod(_NvMeter, float4(0.5, 0.5, 0, _NvDisplay.w)).r;
                float wanted = clamp(log2(_NvExpose.x) - brightness, _NvExpose.y, _NvExpose.z);
                float before = tex2Dlod(_NvPrevious, float4(0.5, 0.5, 0, 0)).r;

                return float4(lerp(before, wanted, _NvExpose.w), 0, 0, 1);
            }
            ENDCG
        }

        Pass
        {
            Name "NV_DISPLAY"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            sampler2D _HudTex;
            float _HudOpacity;
            float4 _HudRect;

            float Hash(float2 p, float seed)
            {
                float3 q = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973) + seed * 0.0137);
                q += dot(q, q.yzx + 33.33);
                return frac((q.x + q.y) * q.z);
            }

            // One sensor pixel: the light on it, and the noise it is read out with. A little of the noise is
            // shared along a row, as sensors read out row by row.
            float SensorPixel(float2 pixel, float size)
            {
                float light = SensorLight(tex2Dlod(_MainTex, float4((pixel + 0.5) * size, 0, 0)).rgb);
                float frame = _NvSensor.w;
                float grain = Hash(pixel, frame) + Hash(pixel + 71.7, frame) + Hash(pixel + 13.1, frame + 9.0) - 1.5;
                float row = Hash(float2(3.0, pixel.y), frame) - 0.5;

                return light + grain * (_NvSensor.y + _NvSensor.z * sqrt(light)) + row * _NvSensor.y * 0.35;
            }

            float Sensor(float2 uv, float size)
            {
                float2 p = uv / size - 0.5;
                float2 pixel = floor(p);
                float2 f = p - pixel;

                float low = lerp(SensorPixel(pixel, size), SensorPixel(pixel + float2(1, 0), size), f.x);
                float high = lerp(SensorPixel(pixel + float2(0, 1), size), SensorPixel(pixel + float2(1, 1), size), f.x);
                return lerp(low, high, f.y);
            }

            float4 frag(v2f i) : SV_Target
            {
                float3 direct = tex2Dlod(_MainTex, float4(i.uv, 0, 0)).rgb;
                float size = 1.0 / max(_NvSensor.x, 16.0);

                float light = Sensor(i.uv, size);

                // The sight's sharpening: against the scene a pixel and a half away, so it doesn't sharpen noise.
                float o = size * 1.5;
                float around = 0.25 * (
                    SensorLight(tex2Dlod(_MainTex, float4(i.uv + float2( o, 0), 0, 0)).rgb) +
                    SensorLight(tex2Dlod(_MainTex, float4(i.uv + float2(-o, 0), 0, 0)).rgb) +
                    SensorLight(tex2Dlod(_MainTex, float4(i.uv + float2(0,  o), 0, 0)).rgb) +
                    SensorLight(tex2Dlod(_MainTex, float4(i.uv + float2(0, -o), 0, 0)).rgb));
                float centre = SensorLight(direct);
                light += (centre - around) * _NvDisplay.z;

                float signal = max(light, 0.0) * exp2(tex2Dlod(_NvExposure, float4(0.5, 0.5, 0, 0)).r);

                // The display's range: straight through the middle, rolled off into white.
                float shown = signal < 0.6 ? signal : 0.6 + 0.4 * (1.0 - exp(-(signal - 0.6) / 0.4));

                // The screen is a green OLED (only its recordings are black and white), and black still glows a little.
                const float3 green = float3(0.02, 1.0, 0.05);
                float3 picture = (0.02 + 0.98 * shown) * _NvDisplay.x * green;
                float2 huv = (i.uv - _HudRect.xy) / _HudRect.zw;
                float4 hud = tex2Dlod(_HudTex, float4(huv, 0, 0));
                float on = step(abs(huv.x - 0.5), 0.5) * step(abs(huv.y - 0.5), 0.5);
                picture = lerp(picture, hud.rgb * float3(0.12, 1.0, 0.25) * _NvDisplay.x, hud.a * on * _HudOpacity);

                return float4(direct * _NvDisplay.y + picture, 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}
