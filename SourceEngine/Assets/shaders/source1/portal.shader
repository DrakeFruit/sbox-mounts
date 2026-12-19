HEADER
{
	Description = "Portal's PortalRefract stage 1 (the hole the linked view shows through) and stage 2 (the static overlay rim)";
}

FEATURES
{
	#include "common/features.hlsl"
}

MODES
{
	Forward();
}

COMMON
{
	#define S_TRANSLUCENT 1
	#define CUSTOM_MATERIAL_INPUTS
	#include "common/shared.hlsl"
}

struct VertexInput
{
	#include "common/vertexinput.hlsl"
};

struct PixelInput
{
	#include "common/pixelinput.hlsl"
};

VS
{
	#include "common/vertex.hlsl"

	PixelInput MainVs( VertexInput v )
	{
		return FinalizeVertex( ProcessVertex( v ) );
	}
}

PS
{
	#define DEPTH_STATE_ALREADY_SET 1
	#define BLEND_MODE_ALREADY_SET 1
	#include "common/pixel.hlsl"

	RenderState( DepthEnable, true );
	RenderState( DepthWriteEnable, false );
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, ONE );
	RenderState( DstBlend, INV_SRC_ALPHA );
	RenderState( CullMode, BACK );
	BoolAttribute( DoNotCastShadows, true );

	SamplerState g_sPortalClamp < Filter( BILINEAR ); AddressU( CLAMP ); AddressV( CLAMP ); >;
	SamplerState g_sPortalWrap < Filter( TRILINEAR ); AddressU( WRAP ); AddressV( WRAP ); >;

	// The linked portal's view, rendered this frame for this camera.
	Texture2D g_tPortalView < Attribute( "PortalView" ); SrgbRead( false ); >;
	float4 g_vPortalViewport < Attribute( "PortalViewport" ); Default4( 0, 0, 1, 1 ); >;
	bool g_bPortalHasView < Attribute( "PortalHasView" ); Default( 0 ); >;

	// $PortalColorTexture (models/portals/portal-{blue,orange}-color) and $PortalMaskTexture
	// (models/portals/noise-blur-256x256) from models/portals/portalstaticoverlay_{1,2}.vmt.
	Texture2D g_tPortalColor < Attribute( "PortalColor" ); SrgbRead( true ); >;
	Texture2D g_tPortalNoise < Attribute( "PortalNoise" ); SrgbRead( false ); >;

	// The PortalOpenAmount and PortalStatic proxies, and $PortalColorScale.
	float g_flPortalOpen < Attribute( "PortalOpen" ); Default( 1 ); >;
	float g_flPortalStatic < Attribute( "PortalStatic" ); Default( 0 ); >;
	float g_flPortalColorScale < Attribute( "PortalColorScale" ); Default( 4 ); >;

	float Smooth( float x ) { return x * x * ( 3 - 2 * x ); }

	// Stage 0 refracts what's behind the portal while it opens.
	// What was drawn before the portal this frame, grabbed just before it while it opens.
	Texture2D g_tPortalScene < Attribute( "PortalRefraction" ); SrgbRead( false ); >;
	float3 g_vPortalLeft < Attribute( "PortalLeft" ); Default3( 0, 1, 0 ); >;
	float3 g_vPortalUp < Attribute( "PortalUp" ); Default3( 0, 0, 1 ); >;

	float2 ScreenUv( float3 positionWs )
	{
		float4 clip = Position3WsToPs( positionWs );
		return clip.xy / clip.w * float2( 0.5, -0.5 ) + 0.5;
	}

	// portal_refract_ps20b stage 0: inside the oval, the scene is drawn pulled in toward the middle by up to
	// 32 units along the surface while the portal opens, ringed by a slight darkening.
	float3 Refraction( float3 positionWs, float2 screenPosition, float2 p, float d, float open )
	{
		float edgeFade = 1 - pow( saturate( d ), 64 );
		float pinch = Smooth( saturate( ( 1.5 * open - d ) * 2 / max( open, 0.0001 ) ) );
		float2 toward = -( p / max( d, 0.0001 ) ) * open * open * edgeFade * pinch * 32;
		// p.x runs along the portal's left and p.y down it.
		float3 offset = g_vPortalLeft * toward.x - g_vPortalUp * toward.y;
		// The offset projected to the screen, added to where this pixel already is.
		float2 shift = ScreenUv( positionWs + offset ) - ScreenUv( positionWs );
		float2 uv = saturate( CalculateViewportUv( screenPosition ) + shift );
		float3 scene = g_tPortalScene.SampleLevel( g_sPortalClamp, uv, 0 ).rgb;

		float inner = open * open - 0.01;
		float ring = saturate( ( d - inner ) / ( saturate( 2 * open ) - inner ) );
		return scene * ( abs( 2 * ring - 1 ) * 0.15 + 0.85 );
	}

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		// Portal's mesh has u = 0 on its right edge and v = 0 at its top; this quad's u runs the other way.
		float2 uv = float2( 1 - i.vTextureCoords.x, i.vTextureCoords.y );

		// portal_refract_vs20: the oval is a little smaller than the quad, and the noise covers 0.3 of
		// its texture across the portal, scaled with the opening and scrolling both ways along u.
		float open = Smooth( saturate( g_flPortalOpen ) );
		float radius = open * open;
		float2 t0 = uv * 1.075 - 0.0375;
		float2 noiseUv = ( ( uv - 0.5 ) / clamp( g_flPortalOpen + 0.001, 0, 1 ) + 0.5 ) * 0.3;
		float4 t5 = float4( noiseUv + float2( 0.0275, 0 ) * g_flTime, noiseUv + float2( -0.0275, 0 ) * g_flTime );

		float d = length( t0 * 2 - 1 );

		// portal_refract_ps20b stage 2: a band from radius - 0.3 out to the edge, falling off over 0.075 outside it.
		float inside = radius - d >= 0 ? 1 : 0;
		float band = saturate( ( d - ( radius - 0.3 ) ) / 0.3 );
		float outer = 1 - saturate( ( d - radius ) * 13.333333 );
		float edge = lerp( outer, band, inside );

		float clarity = 1 - saturate( g_flPortalStatic );
		float strength = max( saturate( open * 2.5 ), 1 - clarity );
		float e = edge * strength;

		// The static: noise read through itself, twice, so it churns rather than just scrolls.
		float2 n0 = g_tPortalNoise.Sample( g_sPortalWrap, t5.xy ).xy;
		float2 n1 = g_tPortalNoise.Sample( g_sPortalWrap, t5.wz - n0 * 0.02 ).xy;
		float2 n2 = g_tPortalNoise.Sample( g_sPortalWrap, t5.xy - n1 * 0.02 ).xy;
		float noise = ( n1.y + n2.y ) * 0.5;

		float rim = 1 - Smooth( saturate( ( noise - e + 0.875 ) / 1.75 ) );
		float fill = 1 - Smooth( saturate( clarity / max( noise, 0.0001 ) ) );
		float coverage = saturate( e * rim + inside * fill );

		// Brighter toward the bottom of the oval.
		float height = pow( abs( t0.y ), 1.5 ) * 0.8 + 0.2;
		float rampU = coverage * 1.5 * sqrt( rim ) * height;
		float3 color = saturate( g_tPortalColor.SampleLevel( g_sPortalClamp, float2( rampU, rampU ), 0 ).rgb * g_flPortalColorScale );
		float alpha = saturate( coverage * 1.5 );

		// Stage 1: inside the opening the linked view replaces the wall, and the overlay blends over it.
		if ( inside > 0 && g_bPortalHasView )
		{
			float2 screen = saturate( CalculateViewportUv( i.vPositionSs.xy ) );
			screen = g_vPortalViewport.xy + screen * g_vPortalViewport.zw;
			float3 view = g_tPortalView.SampleLevel( g_sPortalClamp, screen, 0 ).rgb;
			return float4( lerp( view, color, alpha ), 1 );
		}

		// Stage 0, only drawn while the portal is opening.
		if ( g_flPortalOpen < 1 && d <= 1 )
		{
			float2 p = t0 * 2 - 1;
			float3 behind = Refraction( i.vPositionWithOffsetWs, i.vPositionSs.xy, p, d, open );
			return float4( lerp( behind, color, alpha ), 1 );
		}

		if ( alpha <= 0 ) discard;
		return float4( color * alpha, alpha );
	}
}
