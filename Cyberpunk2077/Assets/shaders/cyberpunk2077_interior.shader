// window_parallax_interior: a ray from the eye through the pane is intersected with a room box and looked up in a room picture
// by the perspective it was taken with. Textures are uploaded raw, see cyberpunk2077.shader.
import sbox.surface.v1;
import cyberpunk2077_common;

/// Mesh-space position (inches), camera, and signed tangent. Two per-placement random numbers (in 1023rds to survive
/// interpolation) make copies of a building differ.
public struct Cp2077RoomVaryings
{
	public float4 PositionOs;
	public float4 CameraOs;
	public float4 TangentOs;
}

[Features( FeatureSet.None )]
public struct Cyberpunk2077Interior : ISurface
{
	typealias Varyings = Cp2077RoomVaryings;

	[Feature, TwoSided] bool RenderBackfaces;

	[Sampler( Filter.Anisotropic, Address.Clamp )] SamplerState g_sCp2077Atlas;
	[Sampler( Filter.Anisotropic, Address.Wrap )] SamplerState g_sCp2077Pane;
	[Sampler( Filter.Bilinear, Address.Clamp )] SamplerState g_sCp2077Map;

	// Rooms: the atlas of pictures. RGB is a room in its own light, A how brightly its lamps light each part of it.
	Texture2D Rooms;
	// Furniture: things standing in the room, on a plane part way in, cut out by alpha. Laid out like the rooms.
	Texture2D Furniture;
	// Curtains: blinds just behind the pane, by alpha. Laid out like the rooms.
	Texture2D Curtains;
	// Glass: grime on the pane, by alpha, once across each room.
	Texture2D Glass;
	// Districts: a map of the city, north up, tinting every window of a district.
	Texture2D Districts;

	// A room's width, height and depth in meters
	float3 RoomSize = float3( 6, 4, 4 );
	// Where the rooms start, in rooms across and up, then how far each floor's rooms vary in width (meters) and in
	// where they start (rooms)
	float4 RoomLayout = float4( 0, 0, 0, 0 );
	// The atlas: columns and rows of pictures, then the perspective each was taken with: how deep its room is against
	// the camera's distance, and the size its back wall has in it
	float4 RoomAtlas = float4( 1, 1, 1, 0.5 );
	// The furniture's plane: how near it is (the same measure as the curtains'), and whether there is any
	float2 FurniturePlane = float2( 1, 0 );
	// The curtains' plane: how near it is, how far down a blind comes at most (0 to 1), how much that varies from
	// room to room, and how much of a room's light it stops
	float4 CurtainsPlane = float4( 4, 0.4, 0.5, 0.9 );
	// Which of the rooms, furniture, curtains and glass colours are sRGB-encoded, and then the districts map
	float4 RoomSrgb = float4( 1, 1, 1, 1 );
	float DistrictsSrgb = 1;
	// Whether there are curtains, glass and a districts map
	float3 RoomHas = float3( 0, 0, 0 );
	// At night: the colour and strength of the rooms' light, the share of rooms left dark and how far their light's
	// colour temperature varies
	float3 RoomEmission = float3( 0, 0, 0 );
	float2 RoomLights = float2( 0.2, 0 );

	// A room by day glows with its picture: the sun never reaches it, and drawn as a lit surface it would come out as
	// bright as the street. Its lamps (the picture's alpha, in its top eighth) glow far brighter than the rest.
	static const float RoomByDay = 0.08;
	static const float LampsByDay = 1.5;
	// Reflectance head-on and at grazing angles; office glass is tinted and reflects more head-on.
	static const float GlassReflectance = 0.12;
	static const float GlassGrazing = 0.6;
	static const float InchesToMeters = 0.0254;

	static float PlacementRandom( float3 origin, float salt )
	{
		float random = frac( sin( dot( floor( origin ), float3( 12.9898, 78.233, 37.719 ) ) + salt ) * 43758.5453 );
		return floor( random * 1023.0 ) / 1023.0;
	}

	/// Placement rotation from the mesh frame in mesh and world space, scale from the vertex's distance to the origin; the camera
	/// is carried into mesh space with them. The rotation is orthonormal so rooms stay at right angles.
	public void Vertex( inout WorldVertexInput v, inout Varyings values )
	{
		float3 normalOs = normalize( v.ObjectNormal );
		float3 tangentOs = normalize( v.ObjectTangent.xyz - normalOs * dot( v.ObjectTangent.xyz, normalOs ) );
		float3 bitangentOs = cross( normalOs, tangentOs );

		float3 normalWs = normalize( v.Normal );
		float3 tangentWs = normalize( v.TangentU - normalWs * dot( v.TangentU, normalWs ) );
		float3 bitangentWs = cross( normalWs, tangentWs );

		float3 toCamera = v.Camera - v.ObjectOrigin;
		float3 frame = float3( dot( toCamera, tangentWs ), dot( toCamera, bitangentWs ), dot( toCamera, normalWs ) );
		float3 cameraOs = tangentOs * frame.x + bitangentOs * frame.y + normalOs * frame.z;

		float objectLength = length( v.ObjectPosition );
		float scale = objectLength > 1e-3 ? length( v.Position - v.ObjectOrigin ) / objectLength : 1.0;
		cameraOs /= max( scale, 1e-4 );

		values.PositionOs = float4( v.ObjectPosition, PlacementRandom( v.ObjectOrigin, 0.0 ) );
		values.CameraOs = float4( cameraOs, PlacementRandom( v.ObjectOrigin, 17.0 ) );
		values.TangentOs = v.ObjectTangent;
	}

	static float RoomRandom( float2 seed )
	{
		return frac( sin( dot( seed, float2( 12.9898, 78.233 ) ) ) * 43758.5453 );
	}

	static float2 RoomRandom2( float2 seed )
	{
		return frac( sin( float2( dot( seed, float2( 127.1, 311.7 ) ), dot( seed, float2( 269.5, 183.3 ) ) ) ) * 43758.5453 );
	}

	// How far a ray from a point on the room's opening (xy -1 to 1, z -1) travels to each pair of the walls of a box
	// reaching from -1 to 1: across, up and down, and to the back. Rays never run exactly along a wall.
	static float3 RoomTravel( float3 from, float3 ray )
	{
		ray = float3( abs( ray.x ) < 1e-6 ? 1e-6 : ray.x, abs( ray.y ) < 1e-6 ? 1e-6 : ray.y, max( ray.z, 1e-6 ) );
		float3 inverse = 1.0 / ray;
		return abs( inverse ) - from * inverse;
	}

	// A picture of a room is taken from in front of it, so a point further in is drawn smaller. How far in a point at
	// a depth (0 at the opening, 1 at the back) looks in the picture, for the perspective it was taken with.
	static float PictureDepth( float depth, float perspective )
	{
		return ( 1.0 - 1.0 / ( saturate( depth ) / perspective + 1.0 ) ) * ( perspective + 1.0 );
	}

	// A picture of the atlas, looked up by where a ray ends in its room: x across and y up, -1 to 1. The pictures are
	// stored floor first, as the engine reads them. Neighbouring rooms hold different pictures, so the mip comes from
	// how the pane itself crosses the screen, and the lookup keeps off the picture's edges.
	float4 RoomPicture( MaterialTexture2D atlas, float2 at, float2 picture, float4 gradients )
	{
		float2 uv = clamp( at * 0.5 + 0.5, 0.004, 0.996 );
		return atlas.SampleGrad( g_sCp2077Atlas, ( uv + picture ) / RoomAtlas.xy, gradients.xy, gradients.zw );
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		// The pane's own plane, from its position's derivatives: proxies' vertex normals are smoothed across corners.
		// The tangent runs along the facade, and the rooms stand upright on a wall whichever way the mesh's UVs run.
		float3 positionOs = i.Varyings.PositionOs.xyz;
		float3 positionDdx = i.VaryingsDdx.PositionOs.xyz;
		float3 positionDdy = i.VaryingsDdy.PositionOs.xyz;
		float3 fromCamera = positionOs - i.Varyings.CameraOs.xyz;
		float3 normal = normalize( cross( positionDdx, positionDdy ) + 1e-12 );
		normal *= dot( normal, fromCamera ) > 0 ? -1.0 : 1.0;

		float3 tangent = i.Varyings.TangentOs.xyz - normal * dot( i.Varyings.TangentOs.xyz, normal );
		if ( dot( tangent, tangent ) < 1e-6 )
			tangent = cross( float3( 0, 0, 1 ), normal ) + float3( 1e-4, 1e-4, 0 );
		tangent = normalize( tangent );

		float3 up = cross( normal, tangent );
		up *= abs( up.z ) > 0.5 ? ( up.z > 0 ? 1.0 : -1.0 ) : -i.Varyings.TangentOs.w;

		float2 pane = float2( dot( positionOs, tangent ), dot( positionOs, up ) ) * InchesToMeters;
		float3 view = normalize( float3( dot( fromCamera, tangent ), dot( fromCamera, up ), dot( fromCamera, normal ) ) );

		float2 placement = round( float2( i.Varyings.PositionOs.w, i.Varyings.CameraOs.w ) * 1023.0 );
		float floorAt = pane.y / RoomSize.y + RoomLayout.y;
		float floorRandom = RoomRandom( float2( floor( floorAt ), placement.x ) ) * 2.0 - 1.0;
		float width = max( RoomSize.x + ( floorRandom + placement.x / 1023.0 ) * RoomLayout.z, 0.25 );
		float2 grid = float2( pane.x / width + RoomLayout.x + ( floorRandom + placement.y / 1023.0 ) * RoomLayout.w, floorAt );
		float2 room = floor( grid );
		float2 random = RoomRandom2( room + placement * 0.37 );
		float chance = RoomRandom( random * 91.7 );

		float3 from = float3( frac( grid ) * 2.0 - 1.0, -1.0 );
		float2 across = view.xy / float2( width, RoomSize.y );
		float inward = max( -view.z, 0.0 );

		float3 travel = RoomTravel( from, float3( across, inward * RoomAtlas.z / RoomSize.z ) );
		float3 hit = from + float3( across, inward * RoomAtlas.z / RoomSize.z ) * min( min( travel.x, travel.y ), travel.z );
		float depth = PictureDepth( hit.z * 0.5 + 0.5, RoomAtlas.z );

		// Every picture of the atlas is used, and half the rooms are mirrored
		float2 picture = min( floor( random * RoomAtlas.xy ), RoomAtlas.xy - 1.0 );
		float mirror = frac( chance * 100.0 ) > 0.5 ? -1.0 : 1.0;
		float2 paneDdx = float2( dot( positionDdx, tangent ), dot( positionDdx, up ) ) * InchesToMeters / RoomSize.xy;
		float2 paneDdy = float2( dot( positionDdy, tangent ), dot( positionDdy, up ) ) * InchesToMeters / RoomSize.xy;
		float4 gradients = float4( paneDdx, paneDdy ) / RoomAtlas.xyxy;

		float4 walls = RoomPicture( Rooms, float2( hit.x * mirror, hit.y ) * lerp( 1.0, RoomAtlas.w, depth ), picture, gradients );
		float3 day = Cp2077Linearize( walls.rgb, RoomSrgb.x );
		float lamps = walls.a * walls.a * 1.5;
		float3 night = day * lamps;

		// By day only the ceiling lamps stand out, as the game has it: the picture's brightest parts near the top
		float ceiling = pow( saturate( hit.y * 4.0 - 3.0 ), 2.2 );
		float3 lampsByDay = day * pow( walls.a, 6.0 ) * 4.0 * ceiling * LampsByDay;

		// Furniture and curtains stand on planes across the room, where the ray reaches them before a side wall
		if ( FurniturePlane.y > 0.5 )
		{
			float3 ray = float3( across, inward * FurniturePlane.x );
			float3 reach = RoomTravel( from, ray );
			float2 at = from.xy + ray.xy * reach.z;
			float4 furniture = RoomPicture( Furniture, float2( at.x * mirror, at.y ), picture, gradients );
			float3 color = Cp2077Linearize( furniture.rgb, RoomSrgb.y );
			float cover = furniture.a * step( reach.z, reach.x ) * step( reach.z, reach.y );
			day = lerp( day, color, cover );
			night = lerp( night, color * furniture.a, cover );
		}

		if ( RoomHas.x > 0.5 )
		{
			float3 ray = float3( across, inward * CurtainsPlane.x );
			float3 reach = RoomTravel( from, ray );
			float2 at = from.xy + ray.xy * reach.z;

			// A blind hangs from the top of the room, drawn up by a height of its own (in half rooms)
			at.y -= ( 1.0 - CurtainsPlane.y ) * 2.0 + random.x * CurtainsPlane.z * 3.0;
			float4 curtain = RoomPicture( Curtains, at, picture, gradients );
			float cover = curtain.a * step( 0.01, at.y * 0.5 + 0.5 ) * step( reach.z, reach.x );
			day = lerp( day, Cp2077Linearize( curtain.rgb, RoomSrgb.z ), cover );
			night *= saturate( 1.0 - ( cover - ( 1.0 - CurtainsPlane.w ) ) );
		}

		// The game draws a room darker towards its window, which hides where its walls meet the frame
		day *= depth;
		night *= depth;
		lampsByDay *= depth;

		float grime = 0.0;
		if ( RoomHas.y > 0.5 )
		{
			float2 glassUv = frac( grid ) * float2( 1, -1 );
			float4 glass = Glass.SampleGrad( g_sCp2077Pane, glassUv, gradients.xy * RoomAtlas.xy, gradients.zw * RoomAtlas.xy );
			grime = glass.a;
			day = lerp( day, Cp2077Linearize( glass.rgb, RoomSrgb.w ), grime );
			night *= 1.0 - grime;
		}

		// The districts map covers 10.5 km of the game's world, north up; the engine's x is the game's y, its y the
		// game's -x
		float3 district = float3( 1, 1, 1 );
		if ( RoomHas.z > 0.5 )
		{
			float2 game = float2( -i.Position.y, i.Position.x ) * InchesToMeters;
			float2 districtUv = saturate( ( game + float2( 6000.0, 5000.0 ) ) / 10500.0 );
			district = Cp2077Linearize( Districts.SampleLevel( g_sCp2077Map, float2( districtUv.x, 1.0 - districtUv.y ), 0 ).rgb, DistrictsSrgb );
		}

		float lit = step( RoomLights.x, RoomRandom( random.yx + 3.1 ) );
		float temperature = ( chance - 0.5 ) * RoomLights.y;
		float3 light = lit * float3( 1.0 + temperature * 0.3, 1.0, 1.0 - temperature * 0.5 );

		// Reflection is (1 - facing)³, at least 0.1; facing is the squared view-angle cosine, eased in over the first few meters, as the game has it.
		float meters = length( fromCamera ) * InchesToMeters;
		float facing = 1.0 + ( view.z * view.z - 1.0 ) * saturate( ( meters - 4.0 ) / 4.0 );
		float reflection = max( pow( 1.0 - facing, 3.0 ), 0.1 );

		float3 inside = lerp( day * RoomByDay + lampsByDay, night * light * RoomEmission, Cp2077Night );

		float reflectance = lerp( GlassReflectance, GlassGrazing, reflection );
		o.Albedo = reflectance.xxx;
		o.Normal = normalize( i.Normal );
		o.Roughness = lerp( saturate( facing * 0.2 ), 0.6, grime );
		o.Metalness = 1.0 - grime;
		o.Emission = inside * district * ( 1.0 - reflectance );
		o.Opacity = 1.0;
		o.AmbientOcclusion = 1.0;
		o.Transmission = 0.0;
		o.Coverage = Cp2077FadeCoverage( i.ScreenPosition );
	}

	public float4 Shade<L : ISurfaceLighting>( SurfaceInput<Varyings> i, L lighting, inout SurfaceOutput o )
	{
		Evaluate( i, o );
		return Cp2077Shade( i, lighting, o, false );
	}
}
