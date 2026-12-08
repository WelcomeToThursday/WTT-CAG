// WTT-CAG goggle heat layer. The goggle's thermal camera redraws warm objects (bodies, worn gear, hot
// barrels) with this after the game's own thermal render, so their heat comes from temperatures this
// mod controls, not from whatever the installed material shaders write. Output is a grey heat value
// (_WttHeat, set per draw from C#), combined with BlendOp Max: it can only raise a pixel, never lower
// it, and scenery is untouched.
Shader "Thermals/HeatLayer"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }

        Pass
        {
            Name "HEAT_LAYER"

            ZWrite Off
            ZTest LEqual
            Cull Off
            Offset -1, -1
            BlendOp Max
            Blend One One

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            // Global, set per draw by ThermalHeatLayer - deliberately not a material property.
            float _WttHeat;

            struct appdata { float4 vertex : POSITION; };
            struct v2f { float4 pos : SV_POSITION; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                return float4(_WttHeat, _WttHeat, _WttHeat, 1);
            }
            ENDCG
        }
    }

    Fallback Off
}
