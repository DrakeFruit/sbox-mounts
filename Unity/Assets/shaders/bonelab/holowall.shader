import sbox.surface.v1;

public struct HoloWallVaryings
{
	public float4 Color : COLOR0;
}

/// <summary>
/// BONELAB's holographic wall emission, matching the compiled DXBC:
/// a box-projected cubemap times the screen colour and emission mask, with scrolling noise.
/// World positions are converted from sbox inches back to Unity metres before the box intersection.
/// </summary>
[Stream( Stream.Color )]
public struct HoloWall : ISurface
{
	typealias Varyings = HoloWallVaryings;

	[Feature, TwoSided] bool RenderBackfaces;

	bool UseCube;

	[Srgb] TextureCube CubeBG;
	[Srgb] Texture2D EmissionMask;
	Texture2D EmissionNoisePattern;

	float4 ScreenColor = float4( 1.5, 1.5, 1.5, 1 );
	float4 EmissionNoiseColor = float4( 0, 0, 0, 0 );
	float4 BoxScale = float4( 1, 1, 1, 0 );
	float4 Pos = float4( 0, 0, 0, 0 );
	float4 Pos2 = float4( 0, 0, 0, 0 );
	float4 EmissionMaskST = float4( 1, 1, 0, 0 );

	float NormalScale = 1;
	float NoiseScale = 1;
	float NoiseSpeed = 0;
	float Threshold = 0;
	float Metallic = 0;
	float Smoothness = 0;

	const float UnityScale = 39.37;

	/// <summary>sbox is right-handed with X forward, Z up, in inches; Unity is left-handed, Y up, in metres.</summary>
	float3 ToUnityMetres( float3 p )
	{
		return float3( -p.y, p.z, p.x ) / UnityScale;
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		float2 uv0 = i.Uv;

		// Box-projected sky lookup, in Unity metres.
		float3 worldPos = ToUnityMetres( i.Position );
		float3 cameraPos = ToUnityMetres( i.Camera );
		float3 toCamera = normalize( cameraPos - worldPos );
		float3 ray = -toCamera;

		float3 boundaryPositive = BoxScale.xyz + Pos.xyz;   // _Boxscale + _Pos
		float3 boundaryNegative = Pos2.xyz - BoxScale.xyz;  // _Pos2 - _Boxscale
		float3 boundary = ray > 0 ? boundaryPositive : boundaryNegative;

		float t = 1e30;
		if ( abs( ray.x ) > 1e-6 ) t = min( t, (boundary.x - worldPos.x) / ray.x );
		if ( abs( ray.y ) > 1e-6 ) t = min( t, (boundary.y - worldPos.y) / ray.y );
		if ( abs( ray.z ) > 1e-6 ) t = min( t, (boundary.z - worldPos.z) / ray.z );
		float3 cubeDirection = (worldPos - Pos.xyz) + ray * t;

		float4 cubeSample = UseCube ? i.Sample( CubeBG, cubeDirection ) : float4( 1, 1, 1, 1 );
		float3 cubeColor = cubeSample.rgb * ScreenColor.rgb;

		// Emission mask in RGB (the shader never reads its alpha).
		float2 maskUv = uv0 * EmissionMaskST.xy + EmissionMaskST.zw;
		float3 mask = i.Sample( EmissionMask, maskUv ).rgb;
		float3 masked = cubeColor * mask;
		float3 lerped = EmissionNoiseColor.a * (1 - masked) + masked;

		// Two scrolling samples of the noise pattern; only their red channel matters.
		float time = i.Time * NoiseSpeed;
		float2 noiseUv1 = uv0 * (0.13 * NoiseScale) + frac( time * float2( 0.01, 0.015 ) );
		float2 noiseUv2 = uv0 * (0.20 * NoiseScale) + frac( time * float2( -0.0135, -0.0105 ) );
		float n1 = i.Sample( EmissionNoisePattern, noiseUv1 ).x;
		float n2 = i.Sample( EmissionNoisePattern, noiseUv2 ).x;
		float noise = saturate( n1 * n2 - Threshold );
		float3 noiseColor = noise * EmissionNoiseColor.rgb;

		float3 hologram = cubeSample.a * (noiseColor * lerped) + masked;

		o.Albedo = hologram * i.VertexTint.rgb;
		o.Opacity = i.VertexTint.a;
		o.Unlit = true;
		o.Roughness = 1 - Smoothness;
		o.Metalness = Metallic;
	}
}
