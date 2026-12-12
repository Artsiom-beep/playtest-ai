// Level surface shader: the texture is mapped in world space (top faces use x/z, side faces
// x/y or z/y), so boxes of any size and any split of a floor tile line up without seams.
// _Stretch multiplies the mapping per axis: (1, 1) is correct; the planted "stretched texture"
// bug uses e.g. (0.08, 1), which is what broken UVs look like in a real game.
Shader "PlaytestAI/WorldGrid"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _Scale ("Tiles per metre", Float) = 1
        _Stretch ("Stretch (x, z)", Vector) = (1, 1, 0, 0)
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        CGPROGRAM
        #pragma surface surf Standard fullforwardshadows
        #pragma target 3.0

        sampler2D _MainTex;
        fixed4 _Color;
        float _Scale;
        float4 _Stretch;

        struct Input
        {
            float3 worldPos;
            float3 worldNormal;
        };

        void surf (Input IN, inout SurfaceOutputStandard o)
        {
            float3 n = abs(IN.worldNormal);
            float2 uv = n.y > 0.5 ? IN.worldPos.xz : (n.x > 0.5 ? IN.worldPos.zy : IN.worldPos.xy);
            uv *= _Scale * _Stretch.xy;
            o.Albedo = tex2D(_MainTex, uv).rgb * _Color.rgb;
            o.Metallic = 0;
            o.Smoothness = 0.1;
        }
        ENDCG
    }
    Fallback "Diffuse"
}
