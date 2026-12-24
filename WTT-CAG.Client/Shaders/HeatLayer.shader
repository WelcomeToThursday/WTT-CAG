// WTT-CAG heat layer. Draws warm objects (bodies, worn gear, hot barrels, fresh blood) into the
// thermal scene's temperature image, in degrees C, at temperatures ThermalHeatLayer works out.
//
// The temperature image has no depth buffer of its own, so each fragment is tested by hand against
// the camera's depth texture: only the surface the camera actually sees passes, so walls still hide
// people and the back of a body never shows through its front.
Shader "Thermals/HeatLayer"
{
    CGINCLUDE
    #include "UnityCG.cginc"

    UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);

    // Globals, set per draw by ThermalHeatLayer / ThermalWeaponHeat / ThermalBloodHeat - deliberately
    // not material properties.
    float _WttHeat;          // degrees C (pass 0: the air under a weapon's excess)
    float _WttSeed;
    float _WttHeatExcess;    // degrees C over _WttHeat, shaped by the bore gradient when one is set
    float4 _WttHeatAxis;     // world position of the breech
    float4 _WttHeatDir;      // xyz bore direction (unit), w bore length in m; w = 0: no gradient
    float4 _WttHeatGas;      // x gas port along the bore (0-1), y its extra share of the excess
    float4 _WttDepthSlack;   // x relative, y absolute (m) slack against the scene depth

    // Glass (ThermalGlass): eye depth of the nearest glass at each pixel. Glass is transparent to the
    // eye, so it isn't in the camera's depth, but long-wave infrared doesn't pass through it.
    sampler2D _WttOccluder;
    float _WttOccluderOn;
    float4 _WttGlass;        // x air C, y glass's own share against what it reflects
    float4 _WttAir;          // ThermalWorld: x air C, y atmospheric extinction per metre

    // Share of a surface's heat that makes it through the air to the sensor, as in ThermalScene's
    // SCENE_HEAT, so people fade into fog and distance with the ground they stand on.
    float AirTransmission(float3 worldPos)
    {
        return exp(-distance(worldPos, _WorldSpaceCameraPos) * _WttAir.y);
    }

    float ThroughAir(float celsius, float3 worldPos)
    {
        return lerp(_WttAir.x, celsius, AirTransmission(worldPos));
    }

    float SceneEyeDepth(float4 screenPos)
    {
        return LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_PROJ(_CameraDepthTexture, UNITY_PROJ_COORD(screenPos)));
    }

    float GlassEyeDepth(float4 screenPos)
    {
        return tex2Dlod(_WttOccluder, float4(screenPos.xy / screenPos.w, 0, 0)).r;
    }

    // A fragment passes when it is no farther than the visible surface, give or take the gap between
    // two LODs of the same mesh (bodies), or almost nothing (weapon parts, millimetres apart). Glass
    // counts as a surface.
    bool Visible(float4 screenPos, float eyeDepth)
    {
        float limit = SceneEyeDepth(screenPos);

        if (_WttOccluderOn > 0.5)
        {
            limit = min(limit, GlassEyeDepth(screenPos));
        }

        return eyeDepth <= limit * (1.0 + _WttDepthSlack.x) + _WttDepthSlack.y;
    }

    // Share of a barrel's excess at a point along the bore: the chamber, in the barrel extension's
    // extra steel, a little under the throat just ahead of it; then falling off toward the muzzle; a
    // bump at the gas port where hot gas is tapped off.
    float BoreShare(float3 worldPos)
    {
        if (_WttHeatDir.w <= 0.0) return 1.0;

        float t = saturate(dot(worldPos - _WttHeatAxis.xyz, _WttHeatDir.xyz) / _WttHeatDir.w);
        float share = lerp(0.85, 1.0, smoothstep(0.0, 0.12, t)) * (1.0 - 0.45 * smoothstep(0.12, 1.0, t));

        if (_WttHeatGas.y > 0.0)
        {
            float d = (t - _WttHeatGas.x) / 0.06;
            share += _WttHeatGas.y * exp(-d * d);
        }

        return share;
    }
    ENDCG

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }

        // Pass 0: a mesh at one temperature, or a barrel along its bore gradient. BlendOp Max: the scene model's own value wins
        // where it is warmer (sun-baked dark clothing on a hot day).
        Pass
        {
            Name "HEAT_LAYER"

            ZWrite Off
            ZTest Always
            Cull Off
            BlendOp Max
            Blend One One

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            struct appdata { float4 vertex : POSITION; };
            struct v2f { float4 pos : SV_POSITION; float4 screenPos : TEXCOORD0; float eye : TEXCOORD1; float3 world : TEXCOORD2; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.screenPos = ComputeScreenPos(o.pos);
                o.eye = -UnityObjectToViewPos(v.vertex).z;
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                if (!Visible(i.screenPos, i.eye)) discard;

                return float4(ThroughAir(_WttHeat + _WttHeatExcess * BoreShare(i.world), i.world), 0, 0, 1);
            }
            ENDCG
        }

        // Pass 1: a soft, slightly irregular splat on a quad (fresh blood), blended over the scene by
        // its coverage, so it can read warmer or cooler than what it lies on. _WttSeed varies the shape.
        Pass
        {
            Name "HEAT_SPLAT"

            ZWrite Off
            ZTest Always
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 screenPos : TEXCOORD1; float eye : TEXCOORD2; float3 world : TEXCOORD3; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv * 2.0 - 1.0;
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.screenPos = ComputeScreenPos(o.pos);
                o.eye = -UnityObjectToViewPos(v.vertex).z;
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                if (!Visible(i.screenPos, i.eye)) discard;

                // Lobed edge so splats aren't perfect discs.
                float angle = atan2(i.uv.y, i.uv.x);
                float lobes = 1.0 + 0.18 * sin(angle * 5.0 + _WttSeed) + 0.10 * sin(angle * 9.0 + _WttSeed * 2.3);
                float r = length(i.uv) * lobes;
                float coverage = 1.0 - smoothstep(0.45, 1.0, r);

                return float4(ThroughAir(_WttHeat, i.world), 0, 0, coverage);
            }
            ENDCG
        }

        // Pass 2: a footprint, added to whatever the scene model says the ground is (_WttHeat is a
        // difference in C here, positive or negative). A boot sole on a quad: uv.y runs heel to toe.
        Pass
        {
            Name "HEAT_DELTA"

            ZWrite Off
            ZTest Always
            Cull Off
            Blend One One

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 screenPos : TEXCOORD1; float eye : TEXCOORD2; float3 world : TEXCOORD3; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.screenPos = ComputeScreenPos(o.pos);
                o.eye = -UnityObjectToViewPos(v.vertex).z;
                return o;
            }

            float Blob(float2 uv, float2 centre, float2 radius)
            {
                float2 d = (uv - centre) / radius;
                return 1.0 - smoothstep(0.7, 1.0, length(d));
            }

            float4 frag(v2f i) : SV_Target
            {
                if (!Visible(i.screenPos, i.eye)) discard;

                // Forefoot and heel, a narrow waist between.
                float sole = max(Blob(i.uv, float2(0.5, 0.68), float2(0.46, 0.30)),
                                 Blob(i.uv, float2(0.5, 0.20), float2(0.38, 0.19)));
                sole = max(sole, Blob(i.uv, float2(0.5, 0.44), float2(0.30, 0.16)));

                return float4(_WttHeat * sole * AirTransmission(i.world), 0, 0, 0);
            }
            ENDCG
        }

        // Pass 3: glass depth into _WttOccluder (BlendOp Min keeps the nearest pane). Only glass in
        // front of the opaque scene counts.
        Pass
        {
            Name "GLASS_DEPTH"

            ZWrite Off
            ZTest Always
            Cull Off
            BlendOp Min
            Blend One One

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            struct appdata { float4 vertex : POSITION; };
            struct v2f { float4 pos : SV_POSITION; float4 screenPos : TEXCOORD0; float eye : TEXCOORD1; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.screenPos = ComputeScreenPos(o.pos);
                o.eye = -UnityObjectToViewPos(v.vertex).z;
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                if (i.eye > SceneEyeDepth(i.screenPos) * 1.002 + 0.01) discard;

                return float4(i.eye, 0, 0, 0);
            }
            ENDCG
        }

        // Pass 4: glass's temperature over whatever was behind it. In long-wave infrared window glass
        // is opaque, with an emissivity of about 0.85: it shows mostly its own temperature (near the
        // air), plus a reflection - of the sky where it faces up, of the surroundings otherwise -
        // that grows toward grazing angles. Only the nearest pane writes.
        Pass
        {
            Name "GLASS_TEMP"

            ZWrite Off
            ZTest Always
            Cull Off
            Blend Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            float4 _WttSky;   // ThermalWorld: x sky cooling C, y sky C

            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; };
            struct v2f { float4 pos : SV_POSITION; float4 screenPos : TEXCOORD0; float eye : TEXCOORD1; float3 world : TEXCOORD2; float3 normal : TEXCOORD3; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.screenPos = ComputeScreenPos(o.pos);
                o.eye = -UnityObjectToViewPos(v.vertex).z;
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.normal = UnityObjectToWorldNormal(v.normal);
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                if (i.eye > SceneEyeDepth(i.screenPos) * 1.002 + 0.01) discard;
                if (i.eye > GlassEyeDepth(i.screenPos) * 1.002 + 0.01) discard;

                float3 view = normalize(i.world - _WorldSpaceCameraPos);
                float3 n = normalize(i.normal);
                n = dot(n, view) > 0.0 ? -n : n;   // panes are drawn from both sides

                float air = _WttGlass.x;
                float own = air - _WttSky.x * saturate(n.y) * 0.5;   // a pane facing the sky cools a little

                float3 r = reflect(view, n);
                float reflected = lerp(air, _WttSky.y, saturate(r.y * 2.0));

                float cosine = saturate(dot(-view, n));
                float reflectance = (1.0 - _WttGlass.y) + _WttGlass.y * pow(1.0 - cosine, 5.0);

                return float4(ThroughAir(lerp(own, reflected, reflectance), i.world), 0, 0, 1);
            }
            ENDCG
        }
    }

    Fallback Off
}
