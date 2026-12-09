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

    // Globals, set per draw by ThermalHeatLayer / ThermalBloodHeat - deliberately not material properties.
    float _WttHeat;   // degrees C
    float _WttSeed;

    // A fragment passes when it is no farther than the visible surface, give or take the gap between
    // two LODs of the same mesh.
    bool Visible(float4 screenPos, float eyeDepth)
    {
        float scene = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_PROJ(_CameraDepthTexture, UNITY_PROJ_COORD(screenPos)));
        return eyeDepth <= scene * 1.02 + 0.08;
    }
    ENDCG

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }

        // Pass 0: a whole mesh at one temperature. BlendOp Max: the scene model's own value wins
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
                if (!Visible(i.screenPos, i.eye)) discard;

                return float4(_WttHeat, 0, 0, 1);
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
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 screenPos : TEXCOORD1; float eye : TEXCOORD2; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv * 2.0 - 1.0;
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

                return float4(_WttHeat, 0, 0, coverage);
            }
            ENDCG
        }
    }

    Fallback Off
}
