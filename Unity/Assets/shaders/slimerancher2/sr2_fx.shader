import sbox.surface.v1;

public struct SR2FxVaryings
{
	public float4 Color : COLOR0;
}

/// <summary>
/// Glow and mask FX quads in Slime Rancher 2. Samples a linear grayscale mask; with
/// UseGradient the brightness picks between Color0 and Color1 (emissive ramps), otherwise
/// Color0 is used directly. The mask value also fades the output so black areas are empty.
/// </summary>
[Stream( Stream.Color )]
public struct SR2Fx : ISurface
{
	typealias Varyings = SR2FxVaryings;

	[Feature, Blend( BlendMode.Additive )] bool Additive;
	[Feature, Blend( BlendMode.Alpha )] bool Translucent;
	[Feature, TwoSided] bool RenderBackfaces;

	Texture2D Mask;
	bool UseGradient;
	float4 Color0 = float4( 1, 1, 1, 1 );
	float4 Color1 = float4( 0, 0, 0, 1 );
	float OpacityScale = 1;

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		float4 m = i.Sample( Mask, i.Uv ) * i.VertexTint;
		float value = saturate( max( m.r, max( m.g, m.b ) ) );
		float alpha = value * OpacityScale;
		float3 color = UseGradient ? lerp( Color0.rgb, Color1.rgb, value ) : Color0.rgb;
		color *= alpha;

		o.Albedo = color;
		o.Emission = color;
		o.Opacity = Translucent ? alpha : 1;
		o.Roughness = 1;
		o.Metalness = 0;
		o.Specular = false;
		o.Unlit = true;
		o.Additive = Additive;
	}
}
