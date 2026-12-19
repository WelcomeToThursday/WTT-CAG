// Effects applied in front of a night vision tube's objective, before the tube (Borkel's renderer, or
// the game's NightVision) sees the image. Drawn onto the head camera at BeforeImageEffects.
//
// Tubes are circles in screen space (TubeOptics.cs fills them from Borkel's lens layout):
//   _WttTube[k] = (centre u, centre v, radius in screen heights, enabled)
// Where tubes overlap (binocular and the inner pair of a quad share one fused view), the eye sees
// the average of them, so each effect is weighted over every tube that covers the pixel.
Shader "Hidden/WTT-CAG/TubeOptics"
{
    Properties
    {
        _MainTex ("Unused", 2D) = "white" {}
    }

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        // Pass 0 IRIS: an iris on the objective (Tarsier Eclipse) passes light in proportion to its
        // open area. Multiplies the frame by the transmission, so the tube's auto gain, bloom and
        // noise all react to the darker input the way the real tube does.
        Pass
        {
            Name "IRIS"
            Blend DstColor Zero

            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"

            float4 _WttTube[4];
            float4 _WttTubeIris;
            float _WttAspect;
            float _WttTubeSoft;

            float4 Frag(v2f_img i) : SV_Target
            {
                float weight = 0.0;
                float light = 0.0;

                [unroll]
                for (int k = 0; k < 4; k++)
                {
                    float4 tube = _WttTube[k];
                    float2 offset = (i.uv - tube.xy) * float2(_WttAspect, 1.0);
                    float inside = tube.w * (1.0 - smoothstep(tube.z - _WttTubeSoft, tube.z, length(offset)));

                    weight += inside;
                    light += inside * _WttTubeIris[k];
                }

                // Outside every tube the eye sees past the goggle, through no iris.
                float covered = saturate(weight);
                float transmission = lerp(1.0, light / max(weight, 0.0001), covered);

                return float4(transmission, transmission, transmission, 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}
