using Cyberpunk2077.Red;

namespace Cyberpunk2077;

// What a game material maps to in cyberpunk2077.shader. Compares by value: MaterialCache builds one material per
// distinct description, so don't mutate one once handed over.
internal sealed record MaterialDescription
{
	public RedResourceRef ColorMap;
	public RedResourceRef NormalMap;
	public RedResourceRef RoughnessMap;
	public RedResourceRef MetalnessMap;
	public RedResourceRef EmissiveMap;
	public RedResourceRef OpacityMap;
	public RedResourceRef MaskMap;

	public RedResourceRef GradientMap;

	// Gradient built from data (hair profiles): GradientWidth x 2 sRGB RGBA8 pixels
	public byte[] GradientPixels;

	public const int GradientWidth = 64;

	public bool ColorSrgb = true;
	public bool EmissiveSrgb = true;
	public bool GradientSrgb = true;

	// UV scale (xy) and offset (zw) for color, roughness, metalness and emissive maps
	public Vector4 ColorUv = new( 1, 1, 0, 0 );

	public Vector4 NormalUv = new( 1, 1, 0, 0 );

	// Columns, rows, frames per second; ColorUv and NormalUv frame the first frame. Zero speed for none
	public Vector3 Flipbook = new( 1, 1, 0 );

	public Vector2 UvScroll;

	public Vector3 Tint = Vector3.One;

	// Roughness and metalness are lerp( x, y, map.r )
	public Vector2 RoughnessRange = new( 0, 1 );

	public Vector2 MetalnessRange = new( 0, 0 );
	public float NormalStrength = 1;
	public Vector3 Emission;

	// Lit windows: room width and height in inches, share of rooms left dark, colour temperature variation.
	// Emission then only shows at night, room by room.
	public Vector4 WindowRooms;
	public float Opacity = 1;

	public float AlphaTest;

	public bool Translucent;
	public bool TwoSided;

	// SpeedTree billboard: a star of one-sided cards, faded in only while facing the camera
	public bool Billboard;

	// Terrain: tiled layers get random rotations and offsets, which only suits direction-less surfaces.
	// Never metallic: the templates' metalness levels (mud fully metallic) are evidently ignored by the game.
	public bool Terrain;

	// 0: color map. 1: color map red looked up in the gradient. 2: hair, see the shader
	public int GradientMode;

	// Effect-only shaders and unconfigured placeholders; meshes skip chunks using it
	public bool Hidden;

	// Decals, stickers, cutouts, glass: pulled towards the camera to win the depth test
	public bool Overlay;

	// Multilayered materials use their own shader and ignore the single-layer fields
	public MultilayerDescription Multilayer;

	public ClearCoat Coat;

	// Windows onto rooms use their own shader and ignore the single-layer fields
	public InteriorDescription Interior;

	public IEnumerable<RedResourceRef> Textures()
	{
		RedResourceRef[] maps = [ColorMap, NormalMap, RoughnessMap, MetalnessMap, EmissiveMap, OpacityMap, MaskMap, GradientPixels is null ? GradientMap : null];
		foreach ( var map in maps )
			if ( map is not null ) yield return map;

		if ( Interior is not null )
			foreach ( var map in Interior.Textures() ) yield return map;

		if ( Multilayer is null ) yield break;

		if ( Multilayer.GlobalNormal is not null ) yield return Multilayer.GlobalNormal;
		if ( Multilayer.MacroColor is not null ) yield return Multilayer.MacroColor;
		foreach ( var layer in Multilayer.Layers )
		{
			RedResourceRef[] layerMaps = [layer.Color, layer.Normal, layer.Roughness, layer.Metalness, layer.Microblend];
			foreach ( var map in layerMaps )
				if ( map is not null ) yield return map;
		}
	}
}

// vehicle_destr_blendshape lacquer over layers FirstLayer..LastLayer: a glossy coat reflecting in Reflection.
// Paint shifts from Facing to Grazing towards the edges, faster with higher Shift.
internal sealed record ClearCoat( float FirstLayer, float LastLayer, Vector3 Reflection, Vector3 Facing, Vector3 Grazing, float Shift )
{
	public bool Covers( LayerDefinition layer ) => layer.Index >= FirstLayer && layer.Index <= LastLayer;
}
