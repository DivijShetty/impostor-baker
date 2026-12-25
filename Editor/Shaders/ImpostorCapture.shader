// Editor only. Draws a source mesh as unlit albedo (pass 0), object-space normals (pass 1) or height towards the camera (pass 2).
Shader "Hidden/Impostor Baker/Capture"
{
    Properties
    {
        _Albedo ("Albedo", 2D) = "white" {}
        _Tint ("Tint", Color) = (1,1,1,1)
        _Normal ("Normal", 2D) = "bump" {}
        _NormalScale ("Normal scale", Float) = 1
        _Clip ("Clip threshold, negative when opaque", Float) = -1
        _TilingOffset ("Tiling and offset", Vector) = (1,1,0,0)
    }
    SubShader
    {
        Cull Off ZWrite On ZTest LEqual

        CGINCLUDE
        #pragma target 3.0
        #include "UnityCG.cginc"

        sampler2D _Albedo, _Normal;
        fixed4 _Tint;
        float4 _TilingOffset;
        float _NormalScale, _Clip;
        float4x4 _CaptureVP, _CaptureM, _CaptureIM;
        float4 _CaptureViewDir; // from the object towards the camera
        float4 _CaptureCentre;  // xyz: middle of the object, w: 1 / half size

        struct Input  { float4 vertex : POSITION; float3 normal : NORMAL; float4 tangent : TANGENT; float2 uv : TEXCOORD0; };
        struct Interp { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 n : TEXCOORD1; float3 t : TEXCOORD2; float3 b : TEXCOORD3; float height : TEXCOORD4; };

        Interp vert(Input v)
        {
            Interp o;
            float4 p = mul(_CaptureM, float4(v.vertex.xyz, 1));
            o.pos = mul(_CaptureVP, p);
            o.height = dot(p.xyz - _CaptureCentre.xyz, _CaptureViewDir.xyz) * _CaptureCentre.w;
            o.uv = v.uv * _TilingOffset.xy + _TilingOffset.zw;
            o.n = mul(v.normal, (float3x3)_CaptureIM);
            o.t = mul((float3x3)_CaptureM, v.tangent.xyz);
            float handedness = determinant((float3x3)_CaptureM) < 0 ? -1 : 1;
            o.b = cross(o.n, o.t) * v.tangent.w * handedness;
            return o;
        }

        float4 SampleAlbedo(float2 uv)
        {
            float4 c = tex2D(_Albedo, uv) * _Tint;
            if (_Clip >= 0) clip(c.a - _Clip);
            return c;
        }

        float3 SafeNormalize(float3 v, float3 fallback)
        {
            float l = dot(v, v);
            return l > 1e-12 ? v * rsqrt(l) : fallback;
        }
        ENDCG

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(Interp i) : SV_Target { return float4(SampleAlbedo(i.uv).rgb, 1); }
            ENDCG
        }

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(Interp i) : SV_Target
            {
                SampleAlbedo(i.uv);
                float4 packed = tex2D(_Normal, i.uv);
                packed.x *= packed.w; // covers RGB, BC5 and DXT5nm encodings
                float3 ts;
                ts.xy = (packed.xy * 2 - 1) * _NormalScale;
                ts.z = sqrt(saturate(1 - dot(ts.xy, ts.xy)));

                float3 view = _CaptureViewDir.xyz;
                float3 n = SafeNormalize(i.n, view);
                // Keep the mesh's own normals on both sides of a leaf, because URP Lit and Simple Lit do too.
                float3 t = SafeNormalize(i.t, float3(0,0,0));
                float3 b = SafeNormalize(i.b, float3(0,0,0));
                n = SafeNormalize(t * ts.x + b * ts.y + n * max(ts.z, 0.001), view);
                return float4(n * 0.5 + 0.5, 1);
            }
            ENDCG
        }

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(Interp i) : SV_Target { SampleAlbedo(i.uv); return float4(saturate(i.height * 0.5 + 0.5).xxx, 1); }
            ENDCG
        }
    }
}
