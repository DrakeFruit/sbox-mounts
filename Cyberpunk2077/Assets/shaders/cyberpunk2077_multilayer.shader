// Multilayered materials: up to 8 tiled layers blended in order; layer k's mask is slice k - 1 of the masks. Terrain adds baked
// colour, vehicle paint a clear coat. Textures are uploaded raw, see cyberpunk2077.shader.
import sbox.surface.v1;
import cyberpunk2077_common;

/// What the layers blend to at a pixel.
struct Cp2077LayerSurface
{
	float3 Color;
	float3 Average;
	float3 Normal;
	float Roughness;
	float Metalness;
	float2 Microblend;
	float Coat;
}

struct Cp2077LayerSample
{
	float3 Albedo;
	float2 NormalXy;
	float Roughness;
	float Metalness;
}

[Features( FeatureSet.None )]
public struct Cyberpunk2077Multilayer : ISurface
{
	[Feature, TwoSided] bool RenderBackfaces;

	// Vehicle paint's clear coat, over the layers whose params' z is 1: how strongly it reflects, in what colour, and
	// the tint the paint takes on seen through it, from facing the viewer to its edges (w: how fast).
	[Feature] bool ClearCoat;
	float3 CoatReflection = float3( 1, 1, 1 );
	float3 CoatFacing = float3( 1, 1, 1 );
	float4 CoatGrazing = float4( 1, 1, 1, 0 );

	[Sampler( Filter.Anisotropic, Address.Wrap )] SamplerState g_sCp2077Wrap;
	[Sampler( Filter.Bilinear, Address.Wrap )] SamplerState g_sCp2077Mask;
	[Sampler( Filter.Anisotropic, Address.Clamp )] SamplerState g_sCp2077Clamp;

	// The layers' masks, one per layer after the first, stacked top to bottom in one texture (MultilayerMaskTexture)
	Texture2D Masks;
	float MaskSlices = 1;
	Texture2D GlobalNormal;
	Texture2D MacroColor;
	Texture2D LayerColor0;
	Texture2D LayerNormal0;
	Texture2D LayerRoughness0;
	Texture2D LayerMetalness0;
	Texture2D LayerMicroblend0;
	Texture2D LayerColor1;
	Texture2D LayerNormal1;
	Texture2D LayerRoughness1;
	Texture2D LayerMetalness1;
	Texture2D LayerMicroblend1;
	Texture2D LayerColor2;
	Texture2D LayerNormal2;
	Texture2D LayerRoughness2;
	Texture2D LayerMetalness2;
	Texture2D LayerMicroblend2;
	Texture2D LayerColor3;
	Texture2D LayerNormal3;
	Texture2D LayerRoughness3;
	Texture2D LayerMetalness3;
	Texture2D LayerMicroblend3;
	Texture2D LayerColor4;
	Texture2D LayerNormal4;
	Texture2D LayerRoughness4;
	Texture2D LayerMetalness4;
	Texture2D LayerMicroblend4;
	Texture2D LayerColor5;
	Texture2D LayerNormal5;
	Texture2D LayerRoughness5;
	Texture2D LayerMetalness5;
	Texture2D LayerMicroblend5;
	Texture2D LayerColor6;
	Texture2D LayerNormal6;
	Texture2D LayerRoughness6;
	Texture2D LayerMetalness6;
	Texture2D LayerMicroblend6;
	Texture2D LayerColor7;
	Texture2D LayerNormal7;
	Texture2D LayerRoughness7;
	Texture2D LayerMetalness7;
	Texture2D LayerMicroblend7;

	float LayerCount = 1;

	// 1 breaks up visible tiling (terrain): each layer is sampled under two random rotations and offsets, crossfaded
	// by smooth noise over its tile grid.
	float AntiTile = 0;

	// Terrain baked colour (1 when bound) sets the surface colour; layers add only detail (brightness over their average), as tiled
	// layers average to grey.
	float MacroColorBound = 0;

	// Terrain cells' baked maps carry a border around the cell (260 texels for 256): scale and offset from the mesh's
	// 0-1 across the cell to the texels inside it, so neighbouring cells meet without seams.
	float4 MacroUv = float4( 1, 1, 0, 0 );
	float4 GlobalNormalUv = float4( 1, 1, 0, 0 );
	float GlobalNormalStrength = 1;
	float4 LayerUv0 = float4( 1, 1, 0, 0 );
	float4 LayerTint0 = float4( 1, 1, 1, 1 );
	float4 LayerRoughnessLevels0 = float4( 0, 1, 0, 1 );
	float4 LayerMetalnessLevels0 = float4( 0, 1, 0, 1 );
	float3 LayerParams0 = float3( 1, 1, 0 );
	float4 LayerMicroblendUv0 = float4( 1, 1, 0, 0 );
	float2 LayerMicroblendParams0 = float2( 1, 0 );
	float4 LayerUv1 = float4( 1, 1, 0, 0 );
	float4 LayerTint1 = float4( 1, 1, 1, 1 );
	float4 LayerRoughnessLevels1 = float4( 0, 1, 0, 1 );
	float4 LayerMetalnessLevels1 = float4( 0, 1, 0, 1 );
	float3 LayerParams1 = float3( 1, 1, 0 );
	float4 LayerMicroblendUv1 = float4( 1, 1, 0, 0 );
	float2 LayerMicroblendParams1 = float2( 1, 0 );
	float4 LayerUv2 = float4( 1, 1, 0, 0 );
	float4 LayerTint2 = float4( 1, 1, 1, 1 );
	float4 LayerRoughnessLevels2 = float4( 0, 1, 0, 1 );
	float4 LayerMetalnessLevels2 = float4( 0, 1, 0, 1 );
	float3 LayerParams2 = float3( 1, 1, 0 );
	float4 LayerMicroblendUv2 = float4( 1, 1, 0, 0 );
	float2 LayerMicroblendParams2 = float2( 1, 0 );
	float4 LayerUv3 = float4( 1, 1, 0, 0 );
	float4 LayerTint3 = float4( 1, 1, 1, 1 );
	float4 LayerRoughnessLevels3 = float4( 0, 1, 0, 1 );
	float4 LayerMetalnessLevels3 = float4( 0, 1, 0, 1 );
	float3 LayerParams3 = float3( 1, 1, 0 );
	float4 LayerMicroblendUv3 = float4( 1, 1, 0, 0 );
	float2 LayerMicroblendParams3 = float2( 1, 0 );
	float4 LayerUv4 = float4( 1, 1, 0, 0 );
	float4 LayerTint4 = float4( 1, 1, 1, 1 );
	float4 LayerRoughnessLevels4 = float4( 0, 1, 0, 1 );
	float4 LayerMetalnessLevels4 = float4( 0, 1, 0, 1 );
	float3 LayerParams4 = float3( 1, 1, 0 );
	float4 LayerMicroblendUv4 = float4( 1, 1, 0, 0 );
	float2 LayerMicroblendParams4 = float2( 1, 0 );
	float4 LayerUv5 = float4( 1, 1, 0, 0 );
	float4 LayerTint5 = float4( 1, 1, 1, 1 );
	float4 LayerRoughnessLevels5 = float4( 0, 1, 0, 1 );
	float4 LayerMetalnessLevels5 = float4( 0, 1, 0, 1 );
	float3 LayerParams5 = float3( 1, 1, 0 );
	float4 LayerMicroblendUv5 = float4( 1, 1, 0, 0 );
	float2 LayerMicroblendParams5 = float2( 1, 0 );
	float4 LayerUv6 = float4( 1, 1, 0, 0 );
	float4 LayerTint6 = float4( 1, 1, 1, 1 );
	float4 LayerRoughnessLevels6 = float4( 0, 1, 0, 1 );
	float4 LayerMetalnessLevels6 = float4( 0, 1, 0, 1 );
	float3 LayerParams6 = float3( 1, 1, 0 );
	float4 LayerMicroblendUv6 = float4( 1, 1, 0, 0 );
	float2 LayerMicroblendParams6 = float2( 1, 0 );
	float4 LayerUv7 = float4( 1, 1, 0, 0 );
	float4 LayerTint7 = float4( 1, 1, 1, 1 );
	float4 LayerRoughnessLevels7 = float4( 0, 1, 0, 1 );
	float4 LayerMetalnessLevels7 = float4( 0, 1, 0, 1 );
	float3 LayerParams7 = float3( 1, 1, 0 );
	float4 LayerMicroblendUv7 = float4( 1, 1, 0, 0 );
	float2 LayerMicroblendParams7 = float2( 1, 0 );

	/// A layer's mask at the mesh's uv: its slice of the stack, kept half a texel inside it so filtering never reads
	/// the next one, and wrapped across like the game's masks
	float Mask( SurfaceInput i, int slice )
	{
		float inset = 0.5 * MaskSlices / max( (float)Masks.Size().y, 1.0 );
		float v = ( clamp( frac( i.Uv.y ), inset, 1.0 - inset ) + slice ) / MaskSlices;
		float2 scale = float2( 1.0, 1.0 / MaskSlices );
		return Masks.SampleGrad( g_sCp2077Mask, float2( i.Uv.x, v ), i.UvDdx * scale, i.UvDdy * scale ).r;
	}

	/// Input levels then output levels, each ( scale, offset ) as the game stores them: value × scale + offset. The input
	static float Levels( float value, float4 levels )
	{
		return saturate( saturate( value * levels.x + levels.y ) * levels.z + levels.w );
	}

	/// A texture's average colour, from its last mip: 4x4 for block-compressed textures, which go no smaller (see
	/// TextureConverter.Decode), 1x1 otherwise. Asked for a level past the last, sampling read black or false colour.
	float3 AverageColor( MaterialTexture2D texture, SamplerState state )
	{
		uint width, height, levels;
		texture.Get().GetDimensions( 0, width, height, levels );
		return texture.SampleLevel( state, float2( 0.5, 0.5 ), (float)levels - 1.0 ).rgb;
	}

	static float3 UnpackNormal( float2 xy, float strength )
	{
		xy *= strength;
		return float3( xy, sqrt( saturate( 1.0 - dot( xy, xy ) ) ) );
	}

	Cp2077LayerSample SampleLayer( float2 uv, float2 dx, float2 dy, MaterialTexture2D color, MaterialTexture2D normal, MaterialTexture2D roughness, MaterialTexture2D metalness )
	{
		Cp2077LayerSample l;
		l.Albedo = color.SampleGrad( g_sCp2077Wrap, uv, dx, dy ).rgb;
		l.NormalXy = ( normal.SampleGrad( g_sCp2077Wrap, uv, dx, dy ).rg * 2.0 - 1.0 ) * float2( 1, -1 );
		l.Roughness = roughness.SampleGrad( g_sCp2077Wrap, uv, dx, dy ).r;
		l.Metalness = metalness.SampleGrad( g_sCp2077Wrap, uv, dx, dy ).r;
		return l;
	}

	static float Hash( float2 p )
	{
		return frac( sin( dot( p, float2( 127.1, 311.7 ) ) ) * 43758.5453 );
	}

	static float ValueNoise( float2 p )
	{
		float2 i = floor( p );
		float2 f = frac( p );
		f = f * f * ( 3.0 - 2.0 * f );
		return lerp( lerp( Hash( i ), Hash( i + float2( 1, 0 ) ), f.x ), lerp( Hash( i + float2( 0, 1 ) ), Hash( i + float2( 1, 1 ) ), f.x ), f.y );
	}

	static float2x2 TileRotation( float variant )
	{
		float s, c;
		sincos( Hash( float2( variant, 17.0 ) ) * 6.2831853, s, c );
		return float2x2( c, -s, s, c );
	}

	static float2 TileOffset( float variant )
	{
		return sin( float2( 3.0, 7.0 ) * variant );
	}

	/// Smooth noise over the tile grid picks between eight random tilings; neighbours crossfade, favouring the brighter so the seam follows the texture.
	Cp2077LayerSample SampleLayerVaried( float2 uv, float2 dx, float2 dy, MaterialTexture2D color, MaterialTexture2D normal, MaterialTexture2D roughness, MaterialTexture2D metalness )
	{
		float k = ValueNoise( uv * 0.3 ) * 8.0;
		float variantA = floor( k );
		float variantB = variantA + 1.0;
		float2x2 rotationA = TileRotation( variantA );
		float2x2 rotationB = TileRotation( variantB );

		Cp2077LayerSample a = SampleLayer( mul( rotationA, uv ) + TileOffset( variantA ), mul( rotationA, dx ), mul( rotationA, dy ), color, normal, roughness, metalness );
		Cp2077LayerSample b = SampleLayer( mul( rotationB, uv ) + TileOffset( variantB ), mul( rotationB, dx ), mul( rotationB, dy ), color, normal, roughness, metalness );

		// Normals were sampled in each tiling's rotated frame; turn them back to the surface's
		a.NormalXy = mul( a.NormalXy, rotationA );
		b.NormalXy = mul( b.NormalXy, rotationB );

		float w = smoothstep( 0.2, 0.8, frac( k ) - 0.1 * dot( a.Albedo - b.Albedo, float3( 1, 1, 1 ) ) );

		Cp2077LayerSample l;
		l.Albedo = lerp( a.Albedo, b.Albedo, w );
		l.NormalXy = lerp( a.NormalXy, b.NormalXy, w );
		l.Roughness = lerp( a.Roughness, b.Roughness, w );
		l.Metalness = lerp( a.Metalness, b.Metalness, w );
		return l;
	}

	/// Masked-out layers are skipped, so samples use gradients computed up front. The microblend height shapes the mask edge as in
	/// the game's Multilayered shader (contrast 1: mask as is, lower: crisp edge along the microblend); partly covered areas add its normal.
	void BlendLayer( inout Cp2077LayerSurface s, float mask, float opacity, float2 uv, float2 dx, float2 dy, float4 transform, MaterialTexture2D color, MaterialTexture2D normal,
		MaterialTexture2D roughness, MaterialTexture2D metalness, float4 tint, float4 roughnessLevels, float4 metalnessLevels, float normalStrength,
		MaterialTexture2D microblend, float4 microblendTransform, float2 microblendParams, float coat )
	{
		if ( mask <= 0.001 || opacity <= 0.001 )
			return;

		float4 detail = microblend.SampleGrad( g_sCp2077Wrap, uv * microblendTransform.xy + microblendTransform.zw, dx * microblendTransform.xy, dy * microblendTransform.xy );
		float contrast = max( microblendParams.x, 0.00001 );
		float coverage = saturate( lerp( detail.a + mask - 1.0, mask, contrast ) / contrast );
		float weight = coverage * opacity;
		if ( weight <= 0.001 )
			return;
		float2 microblendXy = coverage < 1.0 ? ( detail.rg * 2.0 - 1.0 ) * float2( 1, -1 ) * microblendParams.y : float2( 0, 0 );

		float2 layerUv = uv * transform.xy + transform.zw;
		float2 layerDx = dx * transform.xy;
		float2 layerDy = dy * transform.xy;

		Cp2077LayerSample l;
		if ( AntiTile > 0.5 )
			l = SampleLayerVaried( layerUv, layerDx, layerDy, color, normal, roughness, metalness );
		else
			l = SampleLayer( layerUv, layerDx, layerDy, color, normal, roughness, metalness );

		float3 albedo = l.Albedo;
		float3 average = AverageColor( color, g_sCp2077Wrap );
		if ( tint.a > 0.5 )
		{
			albedo = SrgbGammaToLinear( albedo );
			average = SrgbGammaToLinear( average );
		}

		s.Color = lerp( s.Color, albedo * tint.rgb, weight );
		s.Average = lerp( s.Average, average * tint.rgb, weight );
		s.Normal = lerp( s.Normal, UnpackNormal( l.NormalXy, normalStrength ), weight );
		s.Roughness = lerp( s.Roughness, Levels( l.Roughness, roughnessLevels ), weight );
		s.Metalness = lerp( s.Metalness, Levels( l.Metalness, metalnessLevels ), weight );
		s.Microblend = lerp( s.Microblend, microblendXy, weight );
		s.Coat = lerp( s.Coat, coat, weight );
	}

	/// The layers blended, the mesh's own normal map (the shape the coat follows) in tangent space beside them.
	Cp2077LayerSurface Layers( SurfaceInput i, out float3 meshNormal )
	{
		Cp2077LayerSurface s;
		s.Color = float3( 0.5, 0.5, 0.5 );
		s.Average = s.Color;
		s.Normal = float3( 0, 0, 1 );
		s.Roughness = 0.5;
		s.Metalness = 0.0;
		s.Microblend = float2( 0, 0 );
		s.Coat = 0.0;

		BlendLayer( s, 1.0, 1.0, i.Uv, i.UvDdx, i.UvDdy, LayerUv0, LayerColor0, LayerNormal0, LayerRoughness0, LayerMetalness0, LayerTint0,
			LayerRoughnessLevels0, LayerMetalnessLevels0, LayerParams0.x, LayerMicroblend0, LayerMicroblendUv0, LayerMicroblendParams0, LayerParams0.z );
		BlendLayer( s, ( LayerCount > 1.5 ) ? Mask( i, 0 ) : 0.0, LayerParams1.y, i.Uv, i.UvDdx, i.UvDdy, LayerUv1, LayerColor1, LayerNormal1, LayerRoughness1, LayerMetalness1, LayerTint1,
			LayerRoughnessLevels1, LayerMetalnessLevels1, LayerParams1.x, LayerMicroblend1, LayerMicroblendUv1, LayerMicroblendParams1, LayerParams1.z );
		BlendLayer( s, ( LayerCount > 2.5 ) ? Mask( i, 1 ) : 0.0, LayerParams2.y, i.Uv, i.UvDdx, i.UvDdy, LayerUv2, LayerColor2, LayerNormal2, LayerRoughness2, LayerMetalness2, LayerTint2,
			LayerRoughnessLevels2, LayerMetalnessLevels2, LayerParams2.x, LayerMicroblend2, LayerMicroblendUv2, LayerMicroblendParams2, LayerParams2.z );
		BlendLayer( s, ( LayerCount > 3.5 ) ? Mask( i, 2 ) : 0.0, LayerParams3.y, i.Uv, i.UvDdx, i.UvDdy, LayerUv3, LayerColor3, LayerNormal3, LayerRoughness3, LayerMetalness3, LayerTint3,
			LayerRoughnessLevels3, LayerMetalnessLevels3, LayerParams3.x, LayerMicroblend3, LayerMicroblendUv3, LayerMicroblendParams3, LayerParams3.z );
		BlendLayer( s, ( LayerCount > 4.5 ) ? Mask( i, 3 ) : 0.0, LayerParams4.y, i.Uv, i.UvDdx, i.UvDdy, LayerUv4, LayerColor4, LayerNormal4, LayerRoughness4, LayerMetalness4, LayerTint4,
			LayerRoughnessLevels4, LayerMetalnessLevels4, LayerParams4.x, LayerMicroblend4, LayerMicroblendUv4, LayerMicroblendParams4, LayerParams4.z );
		BlendLayer( s, ( LayerCount > 5.5 ) ? Mask( i, 4 ) : 0.0, LayerParams5.y, i.Uv, i.UvDdx, i.UvDdy, LayerUv5, LayerColor5, LayerNormal5, LayerRoughness5, LayerMetalness5, LayerTint5,
			LayerRoughnessLevels5, LayerMetalnessLevels5, LayerParams5.x, LayerMicroblend5, LayerMicroblendUv5, LayerMicroblendParams5, LayerParams5.z );
		BlendLayer( s, ( LayerCount > 6.5 ) ? Mask( i, 5 ) : 0.0, LayerParams6.y, i.Uv, i.UvDdx, i.UvDdy, LayerUv6, LayerColor6, LayerNormal6, LayerRoughness6, LayerMetalness6, LayerTint6,
			LayerRoughnessLevels6, LayerMetalnessLevels6, LayerParams6.x, LayerMicroblend6, LayerMicroblendUv6, LayerMicroblendParams6, LayerParams6.z );
		BlendLayer( s, ( LayerCount > 7.5 ) ? Mask( i, 6 ) : 0.0, LayerParams7.y, i.Uv, i.UvDdx, i.UvDdy, LayerUv7, LayerColor7, LayerNormal7, LayerRoughness7, LayerMetalness7, LayerTint7,
			LayerRoughnessLevels7, LayerMetalnessLevels7, LayerParams7.x, LayerMicroblend7, LayerMicroblendUv7, LayerMicroblendParams7, LayerParams7.z );

		// Terrain cells' baked maps run north to south, opposite to the texture coordinates: V is mirrored. Their global normal is the
		// height field's own (red east, green north, up), not detail relative to the surface frame, which would tilt slopes twice.
		float2 cellUv = float2( i.Uv.x, 1.0 - i.Uv.y );
		if ( MacroColorBound > 0.5 )
		{
			float2 globalXy = i.Sample( GlobalNormal, cellUv * GlobalNormalUv.xy + GlobalNormalUv.zw, g_sCp2077Clamp ).rg * 2.0 - 1.0;
			float3 geometric = normalize( i.Normal );
			float3 east = normalize( float3( i.TangentU.xy, 0.0 ) + float3( 1e-5, 0, 0 ) );
			float3 north = cross( float3( 0, 0, 1 ), east );
			float3 world = normalize( east * globalXy.x + north * globalXy.y + float3( 0, 0, 1 ) * sqrt( saturate( 1.0 - dot( globalXy, globalXy ) ) ) );
			meshNormal = normalize( float3( dot( world, i.TangentU ), dot( world, i.TangentV ), dot( world, geometric ) ) );
		}
		else
		{
			float2 globalXy = i.Sample( GlobalNormal, i.Uv, g_sCp2077Wrap ).rg * 2.0 - 1.0;
			meshNormal = UnpackNormal( globalXy * float2( 1, -1 ), GlobalNormalStrength );
		}

		return s;
	}

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		float3 meshNormal;
		float coat;
		Fill( i, o, meshNormal, coat );
	}

	void Fill( SurfaceInput i, inout SurfaceOutput o, out float3 meshNormal, out float coat )
	{
		Cp2077LayerSurface s = Layers( i, meshNormal );
		coat = s.Coat;

		float3 detail = normalize( s.Normal + float3( s.Microblend, 0 ) );
		float3 normalTs = normalize( float3( meshNormal.xy + detail.xy, meshNormal.z * detail.z ) );

		o.Albedo = s.Color;
		if ( MacroColorBound > 0.5 )
		{
			float2 cellUv = float2( i.Uv.x, 1.0 - i.Uv.y );
			float2 macroUv = cellUv * MacroUv.xy + MacroUv.zw;
			float3 macro = SrgbGammaToLinear( i.Sample( MacroColor, macroUv, g_sCp2077Clamp ).rgb );
			float3 luma = float3( 0.2126, 0.7152, 0.0722 );

			// Most cells bake ground colour, which layer grains vary within reason, never washing out to white
			float3 baked = macro * clamp( dot( s.Color, luma ) / max( dot( s.Average, luma ), 0.01 ), 0.6, 1.5 );

			// Others bake only grey shading (drainage, erosion), which the game multiplies into the layers' colour; used as colour it turns the
			// ground pale grey. The average tells the two apart.
			float3 average = SrgbGammaToLinear( AverageColor( MacroColor, g_sCp2077Clamp ) );
			float chroma = ( max( average.r, max( average.g, average.b ) ) - min( average.r, min( average.g, average.b ) ) ) / max( max( average.r, max( average.g, average.b ) ), 0.001 );
			float3 shaded = s.Color * clamp( dot( macro, luma ) / max( dot( average, luma ), 0.01 ), 0.5, 1.5 );

			o.Albedo = lerp( shaded, baked, smoothstep( 0.15, 0.25, chroma ) );
		}

		o.Normal = i.ToWorld( normalTs );
		o.Roughness = saturate( s.Roughness );
		o.Metalness = saturate( s.Metalness );
		o.AmbientOcclusion = 1.0;
		o.Transmission = 0.0;
		o.Opacity = 1.0;
		o.Coverage = Cp2077FadeCoverage( i.ScreenPosition );
	}

	public float4 Shade<L : ISurfaceLighting>( SurfaceInput i, L lighting, inout SurfaceOutput o )
	{
		float3 meshNormal;
		float coat;
		Fill( i, o, meshNormal, coat );

		if ( ClearCoat && coat > 0.001 )
			return ShadeCoated( i, lighting, o, coat, i.ToWorld( meshNormal ) );

		return Cp2077Shade( i, lighting, o, false );
	}

	/// Car paint: the layers seen through a smooth lacquer that tints more towards the edges, plus its own reflection. The lacquer follows
	/// the mesh's normal map, not the layers' grain, and is lit as a second dielectric surface.
	float4 ShadeCoated<L : ISurfaceLighting>( SurfaceInput i, L lighting, inout SurfaceOutput o, float coat, float3 coatNormal )
	{
		const float CoatRoughness = 0.04;

		float facing = saturate( dot( coatNormal, i.View ) );
		float edge = CoatGrazing.w > 0.0 ? pow( 1.0 - facing, CoatGrazing.w ) : 0.0;
		o.Albedo *= lerp( 1.0, lerp( CoatFacing, CoatGrazing.rgb, edge ), coat );

		SurfaceOutput lacquer = o;
		lacquer.Albedo = 0.0;
		lacquer.Metalness = 0.0;
		lacquer.Roughness = CoatRoughness;
		lacquer.Normal = coatNormal;
		lacquer.Emission = 0.0;

		float4 paint = Cp2077Shade( i, lighting, o, false, false );
		float4 reflection = Cp2077Shade( i, lighting, lacquer, false, false );

		// Schlick's Fresnel for lacquer (F0 0.04): the share of light the coat reflects rather than lets through
		float reflected = ( 0.04 + 0.96 * pow( 1.0 - facing, 5.0 ) ) * coat * dot( CoatReflection, float3( 0.2126, 0.7152, 0.0722 ) );
		float3 color = paint.rgb * ( 1.0 - reflected ) + reflection.rgb * CoatReflection * coat;
		return float4( Cp2077Fog( lighting, o, color ), paint.a );
	}
}
