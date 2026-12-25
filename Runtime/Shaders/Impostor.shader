// Lit by the main light and ambient light only, which keeps distant objects cheap on mobile.
Shader "Impostor Baker/Impostor"
{
    Properties
    {
        [MainTexture] _BaseMap ("Colour atlas", 2D) = "white" {}
        [NoScaleOffset] _NormalMapOS ("Object-space normal atlas", 2D) = "gray" {}
        [MainColor] _BaseColor ("Tint", Color) = (1,1,1,1)
        _Cutoff ("Alpha cutoff", Range(0.05, 0.95)) = 0.4
        [HideInInspector] _Grid ("Columns, rows, pictures, half size", Vector) = (1,1,1,0)
        [HideInInspector] _Cell ("Size of one picture in the atlas", Vector) = (1,1,0,0)
        [Toggle(_IMPOSTOR_BILLBOARD)] _Billboard ("Turn to face the camera", Float) = 0
        [Toggle(_IMPOSTOR_OCTAHEDRAL)] _Octahedral ("Pictures from above too", Float) = 0
        [Toggle(_IMPOSTOR_PARALLAX)] _Parallax ("Parallax", Float) = 0
        _MipBias ("Sharpness (billboard parallax only)", Range(-2, 0)) = 0
        [Toggle(_IMPOSTOR_BLEND)] _Blend ("Blend between angles", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="TransparentCutout" "Queue"="AlphaTest" "DisableBatching"="True" "IgnoreProjector"="True" }

        HLSLINCLUDE
        #pragma target 3.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"

        TEXTURE2D(_BaseMap);     SAMPLER(sampler_BaseMap);
        TEXTURE2D(_NormalMapOS); SAMPLER(sampler_NormalMapOS);

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            float4 _Grid;
            float4 _Cell;
            half _Cutoff;
            half _Billboard;
            half _Blend;
            half _Octahedral;
            half _Parallax;
            half _MipBias;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float2 uv : TEXCOORD0;     // crossed: atlas UV. billboard: UV inside one cell
            float3 centre : TEXCOORD1; // the point or vertical axis the quad turns around
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
        #if defined(_IMPOSTOR_OCTAHEDRAL)
            // Three pictures. Homogeneous picture coordinates stay exact in perspective.
            float3 oct0 : TEXCOORD0;
            float3 oct1 : TEXCOORD1;
            float3 oct2 : TEXCOORD2;
            nointerpolation float4 cells : TEXCOORD3;   // cell of picture 0 and 1
            nointerpolation float4 cell2 : TEXCOORD4;   // cell of picture 2, weight of picture 0 and 1
            nointerpolation float4 slope01 : TEXCOORD5; // how far the view leans away from each picture
            nointerpolation float2 slope2 : TEXCOORD6;
        #else
            float4 uv : TEXCOORD0; // two atlas cells
            nointerpolation half3 blend : TEXCOORD1; // x: next angle, yz: sine and cosine that turn the normals
        #endif
            half fog : TEXCOORD7;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        float2 CellUV(float2 uv, float frame)
        {
            frame = fmod(frame, _Grid.z);
            float row = floor((frame + 0.5) / _Grid.x);
            return (float2(frame - row * _Grid.x, row) + uv) * _Cell.xy;
        }

        // Must match Baker.Basis.
        void Basis(float3 d, out float3 right, out float3 up)
        {
            float2 r = float2(-d.z, d.x);
            float len = length(r);
            right = len > 1e-4 ? float3(r.x / len, 0, r.y / len) : float3(-1, 0, 0);
            up = cross(-d, right);
        }

        // Must match Baker.HemiDirection.
        float3 HemiDirection(float2 cell)
        {
            float2 e = cell / (_Grid.x - 1) * 2 - 1;
            float3 d = float3((e.x + e.y) * 0.5, 0, (e.x - e.y) * 0.5);
            d.y = 1 - abs(d.x) - abs(d.z);
            return normalize(d);
        }

        // Follows the view ray through this vertex to the plane the picture was taken on.
        void ProjectToPicture(float2 cell, float3 offset, float4 viewer, out float3 q, out float2 slope)
        {
            float3 d = HemiDirection(cell), r, u;
            Basis(d, r, u);
            float a = dot(offset, d), c = dot(viewer.xyz, d);
            float3 hit = viewer.xyz * a - offset * c;
            q = float3(dot(hit, r), dot(hit, u), (viewer.w * a - c) * 2 * _Grid.w);
            slope = clamp(float2(dot(viewer.xyz, r), dot(viewer.xyz, u)) / max(c, 1e-4 * length(viewer.xyz)), -2, 2);
        }

        // viewerOS: homogeneous. w = 1 is a position, w = 0 is a direction towards the viewer.
        float3 PlaceVertex(Attributes v, float4 viewerOS, inout Varyings o)
        {
            float3 p = v.positionOS.xyz;
        #if defined(_IMPOSTOR_OCTAHEDRAL)
            float4 viewer = float4(viewerOS.xyz - v.centre * viewerOS.w, viewerOS.w);
            float3 d = viewer.xyz / max(length(viewer.xyz), 1e-6), r, u;
            Basis(d, r, u);
            float3 offset = r * (p.x - v.centre.x) + u * (p.y - v.centre.y);

            float3 s = float3(d.x, max(d.y, 1e-4), d.z); // there are no pictures from below
            s /= dot(abs(s), 1);
            float2 g = (float2(s.x + s.z, s.x - s.z) * 0.5 + 0.5) * (_Grid.x - 1);
            float2 c0 = clamp(floor(g), 0, _Grid.x - 2), f = saturate(g - c0);
            float2 c1 = c0 + (f.x > f.y ? float2(1, 0) : float2(0, 1)), c2 = c0 + 1;
            ProjectToPicture(c0, offset, viewer, o.oct0, o.slope01.xy);
            ProjectToPicture(c1, offset, viewer, o.oct1, o.slope01.zw);
            ProjectToPicture(c2, offset, viewer, o.oct2, o.slope2);
            o.cells = float4(c0, c1);
            o.cell2 = float4(c2, 1 - max(f.x, f.y), abs(f.x - f.y));
            p = v.centre + offset;
        #else
            o.uv = v.uv.xyxy;
            o.blend = half3(0, 0, 1);
            #if defined(_IMPOSTOR_BILLBOARD)
            float2 d = viewerOS.xz - v.centre.xz * viewerOS.w;
            float len = length(d);
            d = len > 1e-5 ? d / len : float2(0, 1);
            p.xz = v.centre.xz + float2(-d.y, d.x) * (v.positionOS.x - v.centre.x);

            if (_Grid.z < 1.5) o.blend.yz = d; // one picture for every side, so its lighting turns with it
            float a = frac(atan2(d.x, d.y) / TWO_PI + 1) * _Grid.z;
                #if defined(_IMPOSTOR_BLEND)
                float f = floor(a);
                o.blend.x = a - f;
                o.uv = float4(CellUV(v.uv, f), CellUV(v.uv, f + 1));
                #else
                float nearest = floor(a + 0.5);
                    #if defined(_IMPOSTOR_PARALLAX)
                    // Follow the view ray through this vertex to the plane the picture was taken on, so perspective and angle both match.
                    float3 taken = 0;
                    sincos(nearest / _Grid.z * TWO_PI, taken.x, taken.z);
                    float3 side = float3(-taken.z, 0, taken.x), offset = p - v.centre, viewer = viewerOS.xyz - v.centre * viewerOS.w;
                    float3 ray = viewer - offset * viewerOS.w;
                    ray /= max(dot(ray, taken), 0.1 * length(ray));
                    float3 hit = offset - ray * dot(offset, taken);
                    o.uv = float4(float2(dot(hit, side), hit.y) / (2 * float2(_Grid.w, _Cell.z)) + 0.5, float2(dot(ray, side), ray.y * _Grid.w / _Cell.z) * 0.5);
                    o.blend.x = nearest;
                    #else
                    o.uv = CellUV(v.uv, nearest).xyxy;
                    #endif
                #endif
            #endif
        #endif
            return p;
        }

        float4 CameraOS()
        {
            float4 viewer = unity_OrthoParams.w > 0.5
                ? float4(-GetViewForwardDir(), 0)
                : float4(GetCameraPositionWS(), 1);
            return mul(UNITY_MATRIX_I_M, viewer);
        }

        Varyings CameraVertex(Attributes v)
        {
            Varyings o = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(v);
            UNITY_TRANSFER_INSTANCE_ID(v, o);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            float3 p = PlaceVertex(v, CameraOS(), o);
            o.positionCS = TransformObjectToHClip(p);
            o.fog = ComputeFogFactor(o.positionCS.z);
            return o;
        }

        #if defined(_IMPOSTOR_OCTAHEDRAL)
        void AddPicture(float3 q, float2 cell, float2 slope, half weight, inout half4 colour, inout half3 normal)
        {
            float2 uv = q.xy / q.z + 0.5;
            #if defined(_IMPOSTOR_PARALLAX)
            half height = SAMPLE_TEXTURE2D(_NormalMapOS, sampler_NormalMapOS, (cell + saturate(uv)) * _Cell.xy).a * 2 - 1;
            uv += height * 0.5 * slope;
            #endif
            float2 atlas = (cell + saturate(uv)) * _Cell.xy;
            half4 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, atlas);
            half2 inside = step(abs(uv - 0.5), 0.5);
            weight *= c.a * inside.x * inside.y;
            colour += half4(c.rgb, 1) * weight;
            normal += (SAMPLE_TEXTURE2D(_NormalMapOS, sampler_NormalMapOS, atlas).rgb * 2 - 1) * weight;
        }
        #endif

        half4 SampleClipped(Varyings i, out half3 normalOS)
        {
        #if defined(_IMPOSTOR_OCTAHEDRAL)
            half4 c = 0;
            normalOS = 0;
            AddPicture(i.oct0, i.cells.xy, i.slope01.xy, i.cell2.z, c, normalOS);
            AddPicture(i.oct1, i.cells.zw, i.slope01.zw, i.cell2.w, c, normalOS);
            AddPicture(i.oct2, i.cell2.xy, i.slope2, 1 - i.cell2.z - i.cell2.w, c, normalOS);
            c.rgb /= max(c.a, 1e-3);
        #elif defined(_IMPOSTOR_BILLBOARD) && defined(_IMPOSTOR_PARALLAX) && !defined(_IMPOSTOR_BLEND)
            float2 dx = ddx(i.uv.xy) * _Cell.xy * exp2(_MipBias), dy = ddy(i.uv.xy) * _Cell.xy * exp2(_MipBias), at = i.uv.xy;
            for (int k = 0; k < 2; k++)
            {
                half height = SAMPLE_TEXTURE2D_GRAD(_NormalMapOS, sampler_NormalMapOS, CellUV(saturate(at), i.blend.x), dx, dy).a * 2 - 1;
                at = i.uv.xy + height * i.uv.zw;
            }
            clip(0.5 - abs(at - 0.5));
            at = CellUV(at, i.blend.x);
            half4 c = SAMPLE_TEXTURE2D_GRAD(_BaseMap, sampler_BaseMap, at, dx, dy);
            normalOS = SAMPLE_TEXTURE2D_GRAD(_NormalMapOS, sampler_NormalMapOS, at, dx, dy).rgb * 2 - 1;
        #else
            half4 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv.xy);
            half3 n = SAMPLE_TEXTURE2D(_NormalMapOS, sampler_NormalMapOS, i.uv.xy).rgb;
            #if defined(_IMPOSTOR_BLEND)
            c = lerp(c, SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv.zw), i.blend.x);
            n = lerp(n, SAMPLE_TEXTURE2D(_NormalMapOS, sampler_NormalMapOS, i.uv.zw).rgb, i.blend.x);
            #endif
            n = n * 2 - 1;
            normalOS = half3(n.x * i.blend.z + n.z * i.blend.y, n.y, n.z * i.blend.z - n.x * i.blend.y);
        #endif
            // Every pass must use the tint. Otherwise the first draw can read it before Unity has filled it in.
            c *= _BaseColor;
            clip(c.a - _Cutoff);
        #if defined(LOD_FADE_CROSSFADE)
            LODFadeCrossFade(i.positionCS);
        #endif
            return c;
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Back

            HLSLPROGRAM
            #pragma vertex CameraVertex
            #pragma fragment Fragment
            #pragma shader_feature_local _ _IMPOSTOR_BILLBOARD _IMPOSTOR_OCTAHEDRAL
            #pragma shader_feature_local _IMPOSTOR_PARALLAX
            #pragma shader_feature_local _IMPOSTOR_BLEND
            #pragma multi_compile_fragment _ LOD_FADE_CROSSFADE
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            half4 Fragment(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half3 n;
                half3 albedo = SampleClipped(i, n).rgb;
                n = TransformObjectToWorldNormal(n);
                Light sun = GetMainLight();
                half3 light = sun.color * saturate(dot(n, sun.direction)) + SampleSH(n);
                return half4(MixFog(albedo * light, i.fog), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Off ColorMask 0

            HLSLPROGRAM
            #pragma vertex ShadowVertex
            #pragma fragment Fragment
            #pragma shader_feature_local _ _IMPOSTOR_BILLBOARD _IMPOSTOR_OCTAHEDRAL
            #pragma shader_feature_local _IMPOSTOR_PARALLAX
            #pragma shader_feature_local _IMPOSTOR_BLEND
            #pragma multi_compile_fragment _ LOD_FADE_CROSSFADE
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            // The quad turns towards the light, so its shadow keeps the full silhouette.
            Varyings ShadowVertex(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
            #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                float4 viewer = float4(_LightPosition, 1);
            #else
                float4 viewer = float4(_LightDirection, 0);
            #endif
                float3 ws = TransformObjectToWorld(PlaceVertex(v, mul(UNITY_MATRIX_I_M, viewer), o));
            #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                float3 toLight = normalize(_LightPosition - ws);
            #else
                float3 toLight = _LightDirection;
            #endif
                o.positionCS = TransformWorldToHClip(ApplyShadowBias(ws, toLight, toLight));
            #if UNITY_REVERSED_Z
                o.positionCS.z = min(o.positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                o.positionCS.z = max(o.positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                return o;
            }

            half4 Fragment(Varyings i) : SV_Target { half3 n; SampleClipped(i, n); return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull Back ColorMask R

            HLSLPROGRAM
            #pragma vertex CameraVertex
            #pragma fragment Fragment
            #pragma shader_feature_local _ _IMPOSTOR_BILLBOARD _IMPOSTOR_OCTAHEDRAL
            #pragma shader_feature_local _IMPOSTOR_PARALLAX
            #pragma shader_feature_local _IMPOSTOR_BLEND
            #pragma multi_compile_fragment _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing

            half4 Fragment(Varyings i) : SV_Target { half3 n; SampleClipped(i, n); return i.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormalsOnly"
            Tags { "LightMode"="DepthNormalsOnly" }
            Cull Back

            HLSLPROGRAM
            #pragma vertex CameraVertex
            #pragma fragment Fragment
            #pragma shader_feature_local _ _IMPOSTOR_BILLBOARD _IMPOSTOR_OCTAHEDRAL
            #pragma shader_feature_local _IMPOSTOR_PARALLAX
            #pragma shader_feature_local _IMPOSTOR_BLEND
            #pragma multi_compile_fragment _ LOD_FADE_CROSSFADE
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile_instancing

            half4 Fragment(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                half3 normalOS;
                SampleClipped(i, normalOS);
                float3 n = TransformObjectToWorldNormal(normalOS);
            #if defined(_GBUFFER_NORMALS_OCT)
                float2 oct = saturate(PackNormalOctQuadEncode(n) * 0.5 + 0.5);
                return half4(PackFloat2To888(oct), 0);
            #else
                return half4(n, 0);
            #endif
            }
            ENDHLSL
        }
    }
    FallBack Off
}
