import sbox.surface.v1;

public struct NullManVaryings
{
	public float4 Color : COLOR0;
}

/// <summary>
/// BONELAB's "Null Man" shader: the orange Null Body suit with the tiled triangle wire/crack overlay.
/// The wire texture is the original triangle_tile texture, sampled at the material's _WireScale.
/// </summary>
[Stream( Stream.Color )]
public struct NullMan : ISurface
{
	typealias Varyings = NullManVaryings;

	[Feature, Blend( BlendMode.Additive )] bool Additive;
	[Feature, TwoSided] bool RenderBackfaces;

	bool Unlit;

	[Srgb, TextureAttribute( "RepresentativeTexture" )] Texture2D Color;
	[Srgb] Texture2D Wire;
	[Srgb] Texture2D HitRamp;

	float4 TexCoordTransform = float4( 1, 1, 0, 0 );
	float4 MainColor = 1;
	float WireScale = 3;
	float WireBoost = 1.4;
	float WireOpacity = 1;
	float Metalness = 0;
	float Roughness = 0.75;
	float DisplacementAmount = 0;

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		float2 uv = i.Uv * TexCoordTransform.xy + TexCoordTransform.zw;
		float4 baseCol = i.Sample( Color, uv ) * MainColor;

		// Tiled triangle wire/crack overlay. Its background is black, so it adds directly over the orange suit.
		float2 wireUv = uv * WireScale;
		float4 wire = i.Sample( Wire, wireUv );
		float3 wireRgb = wire.rgb * WireBoost * WireOpacity;
		float wireMask = saturate( max( wire.r, max( wire.g, wire.b ) ) * WireOpacity );

		// The wire slightly darkens/cools the suit underneath and glows as emission, as in BONELAB.
		float3 body = baseCol.rgb * lerp( float3( 1, 1, 1 ), float3( 0.82, 0.78, 0.72 ), wireMask );
		o.Albedo = saturate( body + wireRgb * 0.35 ) * i.VertexTint.rgb;
		o.Emission = wireRgb * 0.85;
		o.Opacity = i.VertexTint.a * (Additive || Unlit ? baseCol.a : 1);
		o.Metalness = Unlit ? 0 : Metalness;
		o.Roughness = Roughness;
		o.Unlit = Unlit;
		o.Additive = Additive;
	}
}
