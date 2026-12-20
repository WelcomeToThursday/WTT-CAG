// WTT-CAG footprints (Content/Ground/FootprintDecals.cs). A screen-space decal: each print is a box
// laid on the ground (x across the boot, y the ground's normal, z heel to toe), drawn instanced into
// the G-buffer after the game's snow and before lighting. Inside the box the ground is read back from
// the depth buffer; where it lies on the sole, the albedo is darkened and the normal bent into a
// depression (with a raised rim in snow), so the scene's own lighting shades it.
//
// Per print (_Print):  x surface (0 snow, 1 leaves, 2 soil), y how much is left (0-1),
//                      z softness (0 crisp tread - 1 worn smooth), w side (+1 right, -1 left)
//            (_Print2): x depth (m), y wet (0-1: thawing snow, damp leaves, mud)

Shader "Hidden/WTT-CAG/FootprintDecal"
{
    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" }

        Pass
        {
            Name "FOOTPRINT"

            // One back face per pixel of the box, wherever the scene lies.
            Cull Front
            ZTest Always
            ZWrite Off

            // Target 0: albedo, multiplied (its alpha, occlusion, kept). Target 1: normal, blended.
            Blend 0 DstColor Zero
            Blend 1 SrcAlpha OneMinusSrcAlpha
            ColorMask RGB 0
            ColorMask RGB 1

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);

            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Print)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Print2)
            UNITY_INSTANCING_BUFFER_END(Props)

            struct appdata
            {
                float4 vertex : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 screenPos : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float eye : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct targets
            {
                float4 albedo : SV_Target0;
                float4 normal : SV_Target1;
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.screenPos = ComputeScreenPos(o.pos);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.eye = -UnityObjectToViewPos(v.vertex).z;
                return o;
            }

            float Blob(float2 uv, float2 centre, float2 radius, float soft)
            {
                float2 d = (uv - centre) / radius;
                return 1.0 - smoothstep(0.72 - 0.35 * soft, 1.0 + 0.15 * soft, length(d));
            }

            // Boot sole, uv 0-1 across and heel (0) to toe (1), right foot; mirrored for the left.
            float Sole(float2 uv, float soft)
            {
                float fore = Blob(uv, float2(0.53, 0.68), float2(0.46, 0.30), soft);
                float heel = Blob(uv, float2(0.50, 0.20), float2(0.38, 0.19), soft);
                float waist = Blob(uv, float2(0.48, 0.44), float2(0.30, 0.16), soft);
                return max(max(fore, heel), waist);
            }

            // Lugs: bars across the forefoot and heel, chevrons where the sole is wide.
            float Tread(float2 uv)
            {
                float bars = step(0.5, frac(uv.y * 15.0 + abs(uv.x - 0.5) * 3.0));
                float gap = step(abs(uv.y - 0.40), 0.07);
                return bars * (1.0 - gap);
            }

            // Height of the ground (m, + up) at object-space p (x, z in -0.5..0.5).
            float Height(float2 p, float side, float depth, float soft, float rim)
            {
                float2 uv = float2(p.x * side + 0.5, p.y + 0.5);
                float sole = Sole(uv, soft);
                float lugs = Tread(uv) * (1.0 - soft) * 0.25;
                float press = sole * (1.0 - lugs);

                // Snow pushed out from under the boot heaps into a low rim just outside it.
                float halo = Sole(float2((uv.x - 0.5) / 1.25 + 0.5, (uv.y - 0.5) / 1.12 + 0.5), 0.6);
                float ring = saturate(halo - sole);

                return -depth * press + rim * depth * 0.35 * ring;
            }

            targets frag(v2f i)
            {
                UNITY_SETUP_INSTANCE_ID(i);

                float4 print = UNITY_ACCESS_INSTANCED_PROP(Props, _Print);
                float4 print2 = UNITY_ACCESS_INSTANCED_PROP(Props, _Print2);

                // The scene under this pixel, in world space and in the print's box.
                float2 screenUV = i.screenPos.xy / i.screenPos.w;
                float sceneEye = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, screenUV));
                float3 world = _WorldSpaceCameraPos + (i.worldPos - _WorldSpaceCameraPos) * (sceneEye / max(i.eye, 1e-4));

                // The box's axes and centre: the columns of its object-to-world matrix.
                float4x4 m = unity_ObjectToWorld;
                float3 axisX = float3(m[0][0], m[1][0], m[2][0]);
                float3 axisY = float3(m[0][1], m[1][1], m[2][1]);
                float3 axisZ = float3(m[0][2], m[1][2], m[2][2]);
                float3 centre = float3(m[0][3], m[1][3], m[2][3]);
                float3 rel = world - centre;
                float3 local = float3(dot(rel, axisX) / dot(axisX, axisX), dot(rel, axisY) / dot(axisY, axisY), dot(rel, axisZ) / dot(axisZ, axisZ));

                clip(0.5 - abs(local));

                float3 up = normalize(axisY);

                // Only ground facing the way the print does: not a boot standing in it, not a wall.
                float3 sceneNormal = normalize(cross(ddy(world), ddx(world)));
                if (dot(sceneNormal, up) < 0.0) sceneNormal = -sceneNormal;
                clip(dot(sceneNormal, up) - 0.55);

                float surface = print.x;
                float remain = saturate(print.y);
                float soft = saturate(print.z);
                float side = print.w;
                float depth = print2.x * remain;
                float wet = saturate(print2.y);
                float rim = surface < 0.5 ? 1.0 : 0.0;

                float2 p = local.xz;
                float h = Height(p, side, depth, soft, rim);

                // Slope from neighbouring heights, in metres per metre along the ground.
                float lengthX = length(axisX);
                float lengthZ = length(axisZ);
                float2 e = float2(0.02, 0.02);
                float dhdx = (Height(p + float2(e.x, 0), side, depth, soft, rim) - Height(p - float2(e.x, 0), side, depth, soft, rim)) / (2.0 * e.x * lengthX);
                float dhdz = (Height(p + float2(0, e.y), side, depth, soft, rim) - Height(p - float2(0, e.y), side, depth, soft, rim)) / (2.0 * e.y * lengthZ);

                float3 bent = normalize(up - dhdx * normalize(axisX) - dhdz * normalize(axisZ));

                float2 uv = float2(p.x * side + 0.5, p.y + 0.5);
                float sole = Sole(uv, soft);
                float cover = sole * remain;

                // Snow: packed snow is a little greyer, bluer in the shade of the print; thawing snow
                // goes grey and wet. Leaves: the damp dark layer under the litter. Soil: wet, dark.
                float3 tint = surface < 0.5 ? lerp(float3(0.86, 0.89, 0.95), float3(0.62, 0.66, 0.72), wet)
                            : surface < 1.5 ? float3(0.52, 0.47, 0.42)
                            : float3(0.62, 0.59, 0.56);

                targets o;
                o.albedo = float4(lerp(float3(1, 1, 1), tint, cover), 1);

                // Bent where the ground slopes (walls of the print, rim, lugs); the floor of the
                // print is flattened (packed), smoothing the surface's own bumps.
                float slope = saturate(length(float2(dhdx, dhdz)) * 4.0);
                float weight = saturate(max(slope, cover * 0.6)) * saturate(remain * 4.0);
                o.normal = float4(bent * 0.5 + 0.5, weight);
                return o;
            }
            ENDCG
        }
    }
}
