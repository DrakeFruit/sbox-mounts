import sbox.surface.v1;

public struct SR2RecolorVaryings
{
	public float4 Color : COLOR0;
}

/// <summary>
/// Slime Rancher 2's Recolor x8 material family. The color mask stores three layer channels
/// (R, G, B) that pick between eight palettes (K, R, G, B, M, Y, C, W), each with a dark
/// and a light color. We blend the two palettes by the mask channels and pick a mid tone.
/// </summary>
[Stream( Stream.Color )]
public struct SR2Recolor : ISurface
{
	typealias Varyings = SR2RecolorVaryings;

	[Feature, Blend( BlendMode.Alpha )] bool Translucent;
	[Feature, TwoSided] bool RenderBackfaces;

	Texture2D ColorMask;
	Texture2D Normal;

	bool UseSecondUv;
	bool UseNormal;
	float4 TexCoordTransform = float4( 1, 1, 0, 0 );
	float4 MainColor = 1;
	float NormalStrength;
	float Metalness;
	float Roughness = 0.55;

	// Each palette has a dark/min color (0) and a light/max color (1).
	float4 PaletteK0 = float4( 0, 0, 0, 1 );
	float4 PaletteK1 = float4( 0.5, 0.5, 0.5, 1 );
	float4 PaletteR0 = float4( 0.5, 0, 0, 1 );
	float4 PaletteR1 = float4( 1, 0, 0, 1 );
	float4 PaletteG0 = float4( 0, 0.5, 0, 1 );
	float4 PaletteG1 = float4( 0, 1, 0, 1 );
	float4 PaletteB0 = float4( 0, 0, 0.5, 1 );
	float4 PaletteB1 = float4( 0, 0, 1, 1 );
	float4 PaletteM0 = float4( 0.5, 0, 0.5, 1 );
	float4 PaletteM1 = float4( 1, 0, 1, 1 );
	float4 PaletteY0 = float4( 0.5, 0.5, 0, 1 );
	float4 PaletteY1 = float4( 1, 1, 0, 1 );
	float4 PaletteC0 = float4( 0, 0.5, 0.5, 1 );
	float4 PaletteC1 = float4( 0, 1, 1, 1 );
	float4 PaletteW0 = float4( 0.5, 0.5, 0.5, 1 );
	float4 PaletteW1 = float4( 1, 1, 1, 1 );

	static float3 Blend( float3 k, float3 r, float3 g, float3 b, float3 y, float3 m, float3 c, float3 w, float3 mask )
	{
		float3 x0 = lerp( k, r, mask.r );
		float3 x1 = lerp( g, y, mask.r );
		float3 x2 = lerp( b, m, mask.r );
		float3 x3 = lerp( c, w, mask.r );
		return lerp( lerp( x0, x1, mask.g ), lerp( x2, x3, mask.g ), mask.b );
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		float2 uv = i.Uv * TexCoordTransform.xy + TexCoordTransform.zw;
		float2 maskUv = UseSecondUv ? i.Uv2 : uv;
		float3 mask = saturate( i.Sample( ColorMask, maskUv ).rgb );

		float3 dark = Blend( PaletteK0.rgb, PaletteR0.rgb, PaletteG0.rgb, PaletteB0.rgb,
			PaletteY0.rgb, PaletteM0.rgb, PaletteC0.rgb, PaletteW0.rgb, mask );
		float3 light = Blend( PaletteK1.rgb, PaletteR1.rgb, PaletteG1.rgb, PaletteB1.rgb,
			PaletteY1.rgb, PaletteM1.rgb, PaletteC1.rgb, PaletteW1.rgb, mask );
		float3 color = lerp( dark, light, 0.6 ) * MainColor.rgb;

		o.Albedo = color * i.VertexTint.rgb;
		o.Roughness = Roughness;
		o.Metalness = Metalness;
		o.Opacity = Translucent ? MainColor.a * i.VertexTint.a : 1;

		if ( UseNormal && NormalStrength != 0 )
		{
			float4 packed = i.Sample( Normal, uv );
			float3 normal = ComputeNormalFromRGTexture( float2( packed.r * packed.a, packed.g ) );
			o.Normal = i.ToWorld( normal * float3( NormalStrength, NormalStrength, 1 ) );
		}
	}
}
