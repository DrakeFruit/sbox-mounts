import sbox.surface.v1;

public struct SR2FireVaryings
{
	public float4 Color : COLOR0;
}

/// <summary>
/// Slime Rancher 2's ToonFire billboard particles. The fire mask is a grayscale shape
/// texture: values below the cutoff are empty, the bright core uses ColorInside and the
/// outer edge uses ColorOutside.
/// </summary>
[Stream( Stream.Color )]
public struct SR2Fire : ISurface
{
	typealias Varyings = SR2FireVaryings;

	[Feature, Blend( BlendMode.Additive )] bool Additive;
	[Feature, Blend( BlendMode.Alpha )] bool Translucent;
	[Feature, TwoSided] bool RenderBackfaces;

	Texture2D FireMask;
	float4 ColorInside = float4( 1, 0.7, 0.2, 1 );
	float4 ColorOutside = float4( 1, 0.2, 0, 1 );
	float Cutoff = 0.5;
	float OpacityScale = 1;

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		float4 m = i.Sample( FireMask, i.Uv ) * i.VertexTint;
		float value = max( m.r, max( m.g, m.b ) );
		float t = saturate( (value - Cutoff) / max( 1 - Cutoff, 0.001 ) );
		float alpha = smoothstep( 0, 0.3, t ) * OpacityScale;
		float3 color = lerp( ColorOutside.rgb, ColorInside.rgb, smoothstep( 0.05, 0.7, t ) );

		// Additive blending can ignore alpha, so fade the color as well as the opacity.
		o.Albedo = color * alpha;
		o.Emission = color * alpha;
		o.Opacity = alpha;
		o.Roughness = 1;
		o.Metalness = 0;
		o.Specular = false;
		o.Unlit = true;
		o.Additive = Additive;
	}
}
