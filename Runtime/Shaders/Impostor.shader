// Lit by the main light and ambient light only, which keeps distant objects cheap on mobile.
Shader "Impostor Baker/Impostor"
{
    Properties
    {
        [MainTexture] _BaseMap ("Colour atlas", 2D) = "white" {}
        [NoScaleOffset] _NormalMapOS ("Object-space normal atlas", 2D) = "gray" {}
        [MainColor] _BaseColor ("Tint", Color) = (1,1,1,1)
        _Cutoff ("Alpha cutoff", Range(0.05, 0.95)) = 0.4
        [HideInInspector] _Grid ("Columns, rows, angles", Vector) = (1,1,1,0)
        [Toggle(_IMPOSTOR_BILLBOARD)] _Billboard ("Turn to face the camera", Float) = 0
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
            half _Cutoff;
            half _Billboard;
            half _Blend;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float2 uv : TEXCOORD0;     // crossed: atlas UV. billboard: UV inside one cell
            float2 centre : TEXCOORD1; // XZ of the vertical axis the quad turns around
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float4 uv : TEXCOORD0; // two atlas cells
            nointerpolation half3 blend : TEXCOORD1; // x: next angle, yz: sine and cosine that turn the normals
            half fog : TEXCOORD2;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        float2 CellUV(float2 uv, float frame)
        {
            frame = fmod(frame, _Grid.z);
            float row = floor((frame + 0.5) / _Grid.x);
            return (float2(frame - row * _Grid.x, row) + uv) / _Grid.xy;
        }

        // viewerOS: homogeneous. w = 1 is a position, w = 0 is a direction towards the viewer.
        float3 PlaceVertex(Attributes v, float4 viewerOS, out float4 uv, out half3 blend)
        {
            float3 p = v.positionOS.xyz;
            uv = v.uv.xyxy;
            blend = half3(0, 0, 1);
        #if defined(_IMPOSTOR_BILLBOARD)
            float2 d = viewerOS.xz - v.centre * viewerOS.w;
            float len = length(d);
            d = len > 1e-5 ? d / len : float2(0, 1);
            p.xz = v.centre + float2(-d.y, d.x) * (v.positionOS.x - v.centre.x);

            if (_Grid.z < 1.5) blend.yz = d; // one picture for every side, so its lighting turns with it
            float a = frac(atan2(d.x, d.y) / TWO_PI + 1) * _Grid.z;
            #if defined(_IMPOSTOR_BLEND)
                float f = floor(a);
                blend.x = a - f;
                uv = float4(CellUV(v.uv, f), CellUV(v.uv, f + 1));
            #else
                uv = CellUV(v.uv, floor(a + 0.5)).xyxy;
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
            float3 p = PlaceVertex(v, CameraOS(), o.uv, o.blend);
            o.positionCS = TransformObjectToHClip(p);
            o.fog = ComputeFogFactor(o.positionCS.z);
            return o;
        }

        half4 SampleClipped(Varyings i)
        {
            half4 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv.xy);
        #if defined(_IMPOSTOR_BLEND)
            c = lerp(c, SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv.zw), i.blend.x);
        #endif
            // Every pass must use the tint. Otherwise the first draw can read it before Unity has filled it in.
            c *= _BaseColor;
            clip(c.a - _Cutoff);
        #if defined(LOD_FADE_CROSSFADE)
            LODFadeCrossFade(i.positionCS);
        #endif
            return c;
        }

        half3 SampleNormalWS(Varyings i)
        {
            half3 n = SAMPLE_TEXTURE2D(_NormalMapOS, sampler_NormalMapOS, i.uv.xy).rgb;
        #if defined(_IMPOSTOR_BLEND)
            n = lerp(n, SAMPLE_TEXTURE2D(_NormalMapOS, sampler_NormalMapOS, i.uv.zw).rgb, i.blend.x);
        #endif
            n = n * 2 - 1;
            n.xz = half2(n.x * i.blend.z + n.z * i.blend.y, n.z * i.blend.z - n.x * i.blend.y);
            return TransformObjectToWorldNormal(n);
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
            #pragma shader_feature_local _IMPOSTOR_BILLBOARD
            #pragma shader_feature_local _IMPOSTOR_BLEND
            #pragma multi_compile_fragment _ LOD_FADE_CROSSFADE
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            half4 Fragment(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half3 albedo = SampleClipped(i).rgb;
                half3 n = SampleNormalWS(i);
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
            #pragma shader_feature_local _IMPOSTOR_BILLBOARD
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
                float3 ws = TransformObjectToWorld(PlaceVertex(v, mul(UNITY_MATRIX_I_M, viewer), o.uv, o.blend));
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

            half4 Fragment(Varyings i) : SV_Target { SampleClipped(i); return 0; }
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
            #pragma shader_feature_local _IMPOSTOR_BILLBOARD
            #pragma shader_feature_local _IMPOSTOR_BLEND
            #pragma multi_compile_fragment _ LOD_FADE_CROSSFADE
            #pragma multi_compile_instancing

            half4 Fragment(Varyings i) : SV_Target { SampleClipped(i); return i.positionCS.z; }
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
            #pragma shader_feature_local _IMPOSTOR_BILLBOARD
            #pragma shader_feature_local _IMPOSTOR_BLEND
            #pragma multi_compile_fragment _ LOD_FADE_CROSSFADE
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile_instancing

            half4 Fragment(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                SampleClipped(i);
                float3 n = SampleNormalWS(i);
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
