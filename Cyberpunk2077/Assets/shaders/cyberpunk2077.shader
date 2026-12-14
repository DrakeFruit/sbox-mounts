// Single-layer materials: metal_base and relatives, glass, decals, emissive, foliage cards, SpeedTree billboards, window facades.
// Textures are uploaded raw; the *Srgb switches linearize base colours. Normal maps are tangent-space XY with +Y up the image
// (decreasing V), so Y is negated against the engine's tangent frame; Z is reconstructed.
import sbox.surface.v1;
import cyberpunk2077_common;

[Features( FeatureSet.None )]
public struct Cyberpunk2077 : ISurface
{
	[Feature, ParameterKey( "AlphaTest" ), AlphaTest] bool UseAlphaTest;
	[Feature, ParameterKey( "Translucent" ), Translucent, Blend( BlendMode.Alpha )] bool UseTranslucent;
	[Feature, TwoSided] bool RenderBackfaces;

	[Sampler( Filter.Anisotropic, Address.Wrap )] SamplerState g_sCp2077Wrap;
	[Sampler( Filter.Bilinear, Address.Clamp )] SamplerState g_sCp2077Clamp;

	Texture2D Color;
	Texture2D Normal;
	Texture2D Roughness;
	Texture2D Metalness;
	Texture2D Emissive;
	Texture2D Opacity;
	Texture2D Mask;
	Texture2D Gradient;

	float4 ColorUv = float4( 1, 1, 0, 0 );
	float4 NormalUv = float4( 1, 1, 0, 0 );
	// A sheet of x columns by y rows played at z frames per second (zero for none), and scrolling in UVs per second
	float3 Flipbook = float3( 1, 1, 0 );
	float2 UvScroll = float2( 0, 0 );
	float3 ColorTint = float3( 1, 1, 1 );
	float ColorSrgb = 1;
	float EmissiveSrgb = 1;
	float GradientSrgb = 1;
	// Single-channel colour or emissive maps, read as grey rather than red
	float ColorGrey = 0;
	float EmissiveGrey = 0;
	float2 RoughnessRange = float2( 0, 1 );
	float2 MetalnessRange = float2( 0, 1 );
	float NormalStrength = 1;
	float3 Emission = float3( 0, 0, 0 );
	float OpacityScale = 1;
	float GradientMode = 0;
	float Billboard = 0;
	float DepthPull = 0;
	float AlphaTestReference = 0.5;

	// Rooms behind lit windows: x, y room width and height in inches, z share left dark, w colour temperature variance. Zero elsewhere.
	float4 WindowRooms = float4( 0, 0, 0, 0 );

	public void Vertex( inout WorldVertexInput v, inout Varyings values )
	{
		Cp2077PullTowardsCamera( v, DepthPull );
	}

	// SpeedTree billboards are a star of cards, one view each; only cards facing the camera are drawn. The plane comes from the face
	// normal, since vertex normals are bent for lighting.
	static float BillboardFade( SurfaceInput i )
	{
		float2 across = normalize( i.FaceNormal.xy + 1e-6 );
		float2 toCamera = normalize( i.View.xy + 1e-6 );

		// Neighbouring views are 45 degrees apart: full strength within about 18 degrees of a card, gone by 37
		return smoothstep( 0.8, 0.95, abs( dot( across, toCamera ) ) );
	}

	static float WindowHash( float3 cell )
	{
		return frac( sin( dot( cell, float3( 12.9898, 78.233, 37.719 ) ) ) * 43758.5453 );
	}

	// Window light at night: each room cell is dark or lit at its own colour temperature. Cells follow the face-normal plane;
	// smoothed vertex normals would break them into speckle.
	float3 WindowLight( SurfaceInput i )
	{
		float3 face = i.FaceNormal;
		face *= dot( face, i.Normal ) < 0 ? -1.0 : 1.0;

		float3 across = normalize( cross( float3( 0, 0, 1 ), face ) + float3( 1e-4, 1e-4, 0 ) );
		float3 cell = floor( float3(
			dot( i.Position, across ) / WindowRooms.x,
			i.Position.z / WindowRooms.y,
			dot( i.Position, face ) / WindowRooms.x + 0.5 ) );

		float lit = step( WindowRooms.z, WindowHash( cell ) );
		float temperature = ( WindowHash( cell + 17.0 ) - 0.5 ) * WindowRooms.w;
		return lit * float3( 1.0 + temperature * 0.3, 1.0, 1.0 - temperature * 0.5 );
	}

	float2 UvAnimation( float time )
	{
		float2 offset = frac( UvScroll * time );
		if ( Flipbook.z > 0 )
		{
			float2 whole = floor( Flipbook.xy );
			float frame = fmod( floor( time * Flipbook.z ), whole.x * whole.y );
			offset += float2( fmod( frame, whole.x ), floor( frame / whole.x ) ) / Flipbook.xy;
		}

		return offset;
	}

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		float2 animation = UvAnimation( i.Time );
		float2 colorUv = i.Uv * ColorUv.xy + ColorUv.zw + animation;
		float2 normalUv = i.Uv * NormalUv.xy + NormalUv.zw + animation;
		float2 colorDdx = i.UvDdx * ColorUv.xy, colorDdy = i.UvDdy * ColorUv.xy;

		float4 color = i.SampleGrad( Color, colorUv, colorDdx, colorDdy, g_sCp2077Wrap );
		if ( ColorGrey > 0.5 )
			color.rgb = color.rrr;
		if ( GradientMode > 0.5 )
		{
			// 1: recolour a greyscale map through a gradient. 2: hair, root-to-tip gradient in row 0 tinted by the
			// strand ID gradient in row 1, both looked up by greyscale maps.
			float3 gradient = i.SampleLevel( Gradient, float2( color.r, 0.25 ), 0, g_sCp2077Clamp ).rgb;
			if ( GradientMode > 1.5 )
				gradient *= i.SampleLevel( Gradient, float2( i.Sample( Mask, i.Uv, g_sCp2077Wrap ).r, 0.75 ), 0, g_sCp2077Clamp ).rgb;

			color.rgb = Cp2077Linearize( gradient, GradientSrgb );
		}
		else
		{
			color.rgb = Cp2077Linearize( color.rgb, ColorSrgb );
		}

		float2 normalXy = ( i.SampleGrad( Normal, normalUv, i.UvDdx * NormalUv.xy, i.UvDdy * NormalUv.xy, g_sCp2077Wrap ).rg * 2.0 - 1.0 ) * float2( 1, -1 ) * NormalStrength;
		float3 normalTs = normalize( float3( normalXy, sqrt( saturate( 1.0 - dot( normalXy, normalXy ) ) ) ) );

		o.Albedo = color.rgb * ColorTint;
		o.Normal = i.ToWorld( normalTs );
		o.Roughness = lerp( RoughnessRange.x, RoughnessRange.y, i.SampleGrad( Roughness, colorUv, colorDdx, colorDdy, g_sCp2077Wrap ).r );
		o.Metalness = lerp( MetalnessRange.x, MetalnessRange.y, i.SampleGrad( Metalness, colorUv, colorDdx, colorDdy, g_sCp2077Wrap ).r );

		float3 emissive = i.SampleGrad( Emissive, colorUv, colorDdx, colorDdy, g_sCp2077Wrap ).rgb;
		if ( EmissiveGrey > 0.5 )
			emissive = emissive.rrr;

		// The mask says where it glows: a proxy sign's lettering, a facade's windows. White for everything else.
		o.Emission = Cp2077Linearize( emissive, EmissiveSrgb ) * Emission * i.SampleGrad( Mask, colorUv, colorDdx, colorDdy, g_sCp2077Wrap ).r;
		if ( WindowRooms.x > 0 )
			o.Emission *= WindowLight( i ) * Cp2077Night;

		o.Opacity = color.a * i.Sample( Opacity, i.Uv, g_sCp2077Wrap ).r * OpacityScale;
		if ( Billboard > 0.5 )
			o.Opacity *= BillboardFade( i );
		o.AlphaTestReference = AlphaTestReference;
		o.AmbientOcclusion = 1.0;
		o.Transmission = 0.0;
		o.Coverage = Cp2077FadeCoverage( i.ScreenPosition );
	}

	public float4 Shade<L : ISurfaceLighting>( SurfaceInput i, L lighting, inout SurfaceOutput o )
	{
		Evaluate( i, o );
		return Cp2077Shade( i, lighting, o, UseTranslucent );
	}
}
