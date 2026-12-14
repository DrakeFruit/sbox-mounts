// Shared lighting, fog, overlay depth bias and sRGB switches. Reads the view only through the surface API so every pass compiles it the same way.
import sbox.surface.v1;

// Whether it's dark enough for lights to be on, a scene-wide attribute: 0 by day (the default), 1 at night
[Attribute( "Cp2077Night" )] float Cp2077Night = 0;

[Attribute( "Cp2077Fade" )] float Cp2077Fade = 0;

static const float Cp2077FadePattern[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

float Cp2077FadeCoverage( float4 screenPosition )
{
	if ( Cp2077Fade == 0 )
		return 1;

	uint2 cell = uint2( screenPosition.xy ) & 3;
	float threshold = ( Cp2077FadePattern[cell.y * 4 + cell.x] + 0.5 ) / 16;
	return ( Cp2077Fade > 0 ? threshold < Cp2077Fade : threshold >= -Cp2077Fade ) ? 1 : 0;
}

float3 Cp2077Linearize( float3 color, float srgb )
{
	return srgb > 0.5 ? SrgbGammaToLinear( color ) : color;
}

/// Decals and lenses lie exactly on their surface and z-fight; they are pulled towards the camera by this share of their distance along the view ray.
void Cp2077PullTowardsCamera( inout WorldVertexInput v, float pull )
{
	if ( pull > 0 )
		v.Position = v.Camera + ( v.Position - v.Camera ) / ( 1.0 + pull );
}

// Sun shadows past the shadow maps, which end a few hundred metres out: a ray towards the sun is marched through screen depth;
// off-screen or occluded casters are missed. DistantSunShadows.cs sets where the shadow maps end.
[Attribute( "Cp2077SunShadowDistance" )] float Cp2077SunShadowDistance = 0;

static const int Cp2077SunSteps = 32;

// How far towards the sun a ray looks for something in its way, in inches: the shadow of a 500 m tower at the sun's
// height reaches about this far
static const float Cp2077SunReach = 60000;

/// 1 lit, 0 shadowed. Steps grow with the square of their count and are jittered per pixel for TAA. The ray is straight in clip space
/// and view depth, so each step only scales the two ends.
float Cp2077SunTrace<V, L : ISurfaceLighting>( SurfaceInput<V> i, L lighting, float3 toSun )
{
	// Lifted off its own surface by a sliver of its distance, which depth's precision out there needs
	float3 origin = i.Position + toSun * i.ViewDistance * 0.003;
	float jitter = frac( 52.9829189 * frac( dot( i.ScreenPosition.xy, float2( 0.06711056, 0.00583715 ) ) ) );

	float4 clipOrigin = lighting.ProjectPosition( origin );
	float4 clipAlong = lighting.ProjectDirection( toSun );
	float depthOrigin = dot( origin - i.Camera, i.CameraDirection );
	float depthAlong = dot( toSun, i.CameraDirection );

	[loop]
	for ( int step = 0; step < Cp2077SunSteps; step++ )
	{
		float along = ( step + jitter ) / Cp2077SunSteps;
		float travel = Cp2077SunReach * along * along;

		float4 clip = clipOrigin + clipAlong * travel;
		if ( clip.w <= 0 )
			return 1;

		float2 uv = clip.xy / clip.w * float2( 0.5, -0.5 ) + 0.5;
		if ( any( uv <= 0 ) || any( uv >= 1 ) )
			return 1;

		float3 scene = lighting.ScenePosition( uv * i.ViewportSize + i.ViewportOffset );
		if ( !all( isfinite( scene ) ) )
			continue;

		float rayDepth = depthOrigin + depthAlong * travel;
		float sceneDepth = dot( scene - i.Camera, i.CameraDirection );

		// Depth is one layer: what's drawn is taken as solid a little way back (a building's width far off), so a ray
		// passing well behind it isn't taken for blocked
		float thickness = clamp( sceneDepth * 0.03, 200, 4000 );
		float behind = rayDepth - sceneDepth;
		if ( behind > rayDepth * 0.002 + 8 && behind < thickness )
		{
			float2 border = smoothstep( 0, 0.05, min( uv, 1 - uv ) );
			return 1 - border.x * border.y;
		}
	}

	return 1;
}

/// Share of sun light past the shadow maps: all inside them, fading to the trace over their last stretch. Translucent surfaces
/// aren't in the depth buffer and would shade themselves.
float Cp2077SunVisibility<V, L : ISurfaceLighting>( SurfaceInput<V> i, L lighting, float3 normal, bool translucent )
{
	if ( translucent || Cp2077SunShadowDistance <= 0 || i.Skybox || i.Orthographic || dot( i.SunColor, i.SunColor ) <= 0 )
		return 1;

	float coverage = smoothstep( Cp2077SunShadowDistance * 0.85, Cp2077SunShadowDistance, i.ViewDistance );
	float3 toSun = -normalize( i.SunDirection );
	if ( coverage <= 0 || dot( normal, toSun ) <= 0 )
		return 1;

	return lerp( 1, Cp2077SunTrace( i, lighting, toSun ), coverage );
}

float3 Cp2077Fog<L : ISurfaceLighting>( L lighting, SurfaceOutput o, float3 color )
{
	if ( o.Fog && lighting.FogEnabled() )
		color = lighting.Fog( color );
	return lighting.VolumetricFog( color );
}

/// Engine lighting with direct light scaled by the distant sun shadow (out there direct light is all sun); decals first, fog after if asked.
float4 Cp2077Shade<V, L : ISurfaceLighting>( SurfaceInput<V> i, L lighting, inout SurfaceOutput o, bool translucent, bool fog = true )
{
	o = lighting.ApplyDecals( o );
	SurfaceLight light = lighting.LightMaterial( o );
	float sun = Cp2077SunVisibility( i, lighting, o.Normal, translucent );
	light.Diffuse *= sun;
	light.Specular *= sun;

	float3 color = light.Color( o );
	if ( fog )
		color = Cp2077Fog( lighting, o, color );
	return float4( color, o.Opacity );
}
