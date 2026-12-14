using Cyberpunk2077.Red;
using System.Collections.Concurrent;

namespace Cyberpunk2077;

internal static class MaterialMapping
{
	enum Kind { Standard, Hidden, Ghost, Hologram, HologramSign, Hair, Light, Sign, Screen, ScreenOff, Diodes, Fluid }

	static readonly string[] ColorKeys = ["BaseColor", "DiffuseTexture", "Albedo", "DiffuseMap", "Diffuse", "MainTexture", "ColorTexture", "BaseTexture"];
	static readonly string[] TintKeys = ["BaseColorScale", "DiffuseColor", "BaseColor", "Color", "ColorScale"];
	static readonly string[] NormalKeys = ["Normal", "NormalTexture", "NormalMap", "GlobalNormal", "BakedNormal"];
	static readonly string[] RoughnessKeys = ["Roughness", "RoughnessTexture", "RoughnessMap"];
	static readonly string[] MetalnessKeys = ["Metalness", "MetalnessTexture", "MetalnessMap"];
	static readonly string[] EmissiveKeys = ["Emissive", "EmissiveTexture", "EmissiveMap"];
	static readonly string[] ScreenKeys = ["ParalaxTexture", "AdTexture", "MainTexture"];
	static readonly string[] SurfaceScalars = ["RoughnessBias", "RoughnessScale", "MetalnessBias", "MetalnessScale"];

	const float DefaultRoughness = 0.6f;
	// The game lights hair with a highlight that runs along the strands. A plain highlight off each flat card's own normal
	// glints in patches the shape of the cards, so hair is left matte.
	const float HairRoughness = 0.9f;
	const float GlassOpacity = 0.3f;
	const float FluidOpacity = 0.6f;
	const float GhostOpacity = 0.5f;
	const float HologramAlbedo = 0.1f;
	const float HologramGlow = 2f;
	const float MinCoatingSaturation = 0.5f;
	const float MaxGlobalNormalStrength = 4f;
	const float UnlayeredAlbedo = 0.15f;
	const float UnlayeredRoughness = 0.5f;
	const float CutoutReference = 0.5f;
	const float MaxEmissiveScale = 16f;
	const float HiddenOpacity = 0.01f;
	static readonly Vector3 UntexturedGrey = new( 0.5f );
	static readonly Vector3 ScreenGlass = new( 0.02f );

	// Glass reflects and tints what's behind it; its own diffuse colour is close to black.
	const float GlassAlbedo = 0.06f;
	const float VehicleGlassRoughness = 0.2f;

	// Parallax rooms are projected by the game's own shader; a dim interior stands in for them by day
	static readonly Vector3 WindowInterior = new( 0.035f, 0.033f, 0.03f );
	const float WindowInteriorRoughness = 0.8f;

	// Scales a flat lit pane's emission to stand in for the picture of a room behind it (warm, far darker than its
	// lamps, curtains and furniture in the way): takes the usual EV 4 to a little over 1
	static readonly Vector3 LitRoom = new Vector3( 1, 0.75f, 0.5f ) * 0.07f;

	// Share of the window's emission a room picture glows with at night; leaves its lamps a few times brighter than a lit wall
	const float RoomLamps = 0.25f;

	// Back wall size in a square room's picture for each AtlasDepth from 1 to 4
	static readonly float[] AtlasBackWalls = [0.5f, 0.333f, 0.25f, 0.195f];

	// Terrain proxies have no roughness maps; open ground is matte.
	const float BakedTerrainRoughness = 0.9f;

	// Terrain proxies' baked maps run north to south the other way from the texture coordinates terrain is given,
	// which follow its layer masks (checked against the baked normals and the mesh's own slopes): V is mirrored.
	static readonly Vector4 BakedTerrainUv = new( 1, -1, 0, 1 );

	// Spread of a bake's average across channels over the brightest, linear: coloured bakes measure 0.4 and up, grey 0.1 and under
	const float MinBakeChroma = 0.2f;

	static readonly ConcurrentDictionary<ulong, bool> BakesHoldingColour = new();

	// Road proxies have no maps of their own: the game colours them from a top-down map of the city (WorldColorMap)
	// by a projection in its shader. Seen from afar that's asphalt.
	static readonly Vector3 CityMapAsphalt = new( 0.045f, 0.045f, 0.05f );
	const float CityMapRoughness = 0.9f;

	public static MaterialDescription Describe( GameMount mount, MaterialParameters parameters )
	{
		var description = new MaterialDescription();
		var template = parameters.TemplateName;

		// Unshipped maps read as their template's defaults (see Shipped), but not what a material is there for: a
		// sign's or a screen's picture, or its layers. Those go by what the material names, and without it, it's hidden
		var named = parameters;
		parameters = parameters.Shipped( mount );

		if ( named.Ref( "MultilayerSetup" ) is { } setup && mount.Exists( setup ) && !(IsBakedTerrain( parameters ) && HoldsColour( mount, Real( parameters.Ref( "BaseColor" ) ) )) )
		{
			// A vehicle's GlobalNormal is its crumpling, faded in by damage in the game: its own normal is BakedNormal
			var globalNormal = Real( template.StartsWith( "vehicle_destr" ) ? parameters.Ref( "BakedNormal" ) : parameters.Ref( "GlobalNormal", "BakedNormal" ) );
			var macroColor = template.Contains( "terrain" ) ? Real( parameters.Ref( "BaseColor" ) ) : null;

			// The template's default mask doesn't decode (its tile table is cut short): without a mask of its own a
			// material is its base layer, as it is for any mask that can't be read
			var mask = named.IsSet( "MultilayerMask" ) && named.Ref( "MultilayerMask" ) is { } own && mount.Exists( own ) ? own : null;
			description.Multilayer = Multilayer.Describe( mount, setup, mask, globalNormal, macroColor ) is { } multilayer
				? multilayer with { GlobalNormalStrength = Math.Clamp( parameters.Float( "GlobalNormalIntensity" ) ?? 1, 0, MaxGlobalNormalStrength ) }
				: null;
			if ( description.Multilayer is not null )
			{
				description.TwoSided = IsTwoSided( template );
				description.Terrain = template.Contains( "terrain" ) || setup.Path?.Contains( "terrain", StringComparison.OrdinalIgnoreCase ) == true;
				if ( template.StartsWith( "vehicle_destr" ) ) description.Coat = Coat( parameters, description.Multilayer );
				return description;
			}
		}

		switch ( Classify( parameters ) )
		{
			case Kind.Hidden:
				description.Hidden = true;
				return description;
			case Kind.Ghost:
				Ghost( parameters, description );
				break;
			case Kind.Hologram:
				Hologram( parameters, description );
				break;
			case Kind.HologramSign:
				HologramSign( parameters, description );
				break;
			case Kind.Hair:
				Hair( mount, parameters, description );
				break;
			case Kind.Light:
				Light( parameters, description );
				break;
			case Kind.Sign:
				Sign( mount, named, description );
				break;
			case Kind.Screen:
				Screen( mount, named, description );
				break;
			case Kind.ScreenOff:
				ScreenOff( description );
				break;
			case Kind.Diodes:
				Diodes( mount, named, description );
				break;
			case Kind.Fluid:
				Fluid( parameters, description );
				break;
			default:
				Standard( parameters, description );
				if ( NamesMissing( mount, named, "MultilayerSetup" ) ) Unlayered( description );
				break;
		}

		if ( template.StartsWith( "window_parallax_interior" ) && !description.Hidden )
			description.Interior = Rooms( mount, parameters );

		// A sticker whose picture isn't shipped has nothing to show: drawn, it'd be a flat patch of its tint
		if ( template.Contains( "decal" ) && (NamesMissing( mount, named, ColorKeys ) || NamesMissing( mount, named, "MaskTexture" )) )
			description.Hidden = true;

		// A hair cap is the game's gradient decal on a shell over the scalp. Blended, it shows the sky through where the
		// hair cards leave gaps, and sorts against the head and the cards: cut out, it's the scalp's dark base
		if ( description.Translucent && description.GradientMode == 1 && description.ColorMap?.Path?.Contains( @"\hair\", StringComparison.OrdinalIgnoreCase ) == true )
		{
			description.Translucent = false;
			description.AlphaTest = CutoutReference;
		}

		if ( description.Translucent ) description.AlphaTest = 0;
		if ( description.Translucent && description.Opacity <= HiddenOpacity ) description.Hidden = true;
		description.TwoSided |= IsTwoSided( template );
		description.Overlay = template.Contains( "decal" ) || description.Translucent || description.AlphaTest > 0;

		// Terrain proxies' baked colour maps carry no isGamma flag, but hold sRGB colour: read as linear, sand would
		// reflect about 60% of the light and the desert would bleach white
		description.ColorSrgb = description.ColorMap is null || TextureConverter.NeedsShaderSrgbDecode( mount, description.ColorMap ) || IsBakedTerrain( parameters );
		description.EmissiveSrgb = description.EmissiveMap is null || TextureConverter.NeedsShaderSrgbDecode( mount, description.EmissiveMap );
		description.GradientSrgb = description.GradientPixels is not null || (description.GradientMap is not null && TextureConverter.NeedsShaderSrgbDecode( mount, description.GradientMap ));

		return description;
	}

	static Kind Classify( MaterialParameters parameters )
	{
		var template = parameters.TemplateName;
		var path = parameters.Template ?? "";

		if ( template.Contains( "invisible" ) ) return Kind.Hidden;
		// Crystal domes and cloaks are effects the game switches on over a car or a prop; their meshes are always there, so
		// drawn they'd cover it
		if ( template.StartsWith( "crystal_dome" ) || template.StartsWith( "cloak" ) || template.StartsWith( "optical_camouflage" ) ) return Kind.Hidden;
		if ( template.StartsWith( "particles_hologram" ) ) return Kind.HologramSign;
		if ( template.Contains( "hologram" ) ) return Kind.Hologram;
		if ( template.EndsWith( "_overlay" ) ) return Kind.Ghost;
		if ( parameters.Ref( "HairProfile" ) is not null && parameters.Ref( "Strand_Gradient" ) is not null ) return Kind.Hair;
		if ( template.StartsWith( "signages" ) || template.StartsWith( "neon" ) ) return Kind.Sign;
		if ( template.StartsWith( "parallaxscreen" ) || template.StartsWith( "television" ) ) return Kind.Screen;
		if ( template.StartsWith( "metal_base_ui" ) ) return Kind.ScreenOff;
		if ( template.StartsWith( "lights_" ) || template.StartsWith( "emissive" ) || template.StartsWith( "device_diode" ) ) return Kind.Light;
		if ( template.StartsWith( "diode_pavements" ) ) return Kind.Diodes;
		if ( template.StartsWith( "fillable_fluid" ) ) return Kind.Fluid;

		// Other effect shaders (dissolves, distortions, particles on meshes) have little a lit surface can show: at
		// best their picture, faintly. Blackwall "blendable" variants and metal_base ones (glitter, blackbody) wrap
		// ordinary materials, and decals stay decals.
		if ( path.StartsWith( @"base\fx\" ) && !template.StartsWith( "blackwall_blendable" ) && !template.Contains( "metal_base" ) && !template.Contains( "decal" ) ) return Kind.Ghost;

		return Kind.Standard;
	}

	static bool IsTwoSided( string template ) => template.Contains( "twosided" ) || template.Contains( "double_sided" );

	// A vehicle paint's lacquer: CoatLayerMin to CoatLayerMax pick the layers it covers, CoatSpecularColor times
	// CoatFresnelBias how strongly it reflects. Its tints also darken the paint where it faces the viewer (191 of 255 by
	// default); here they're scaled to keep the paint's own colour there, leaving the shift towards its edges. Null
	// when it reflects nothing or covers none of the layers drawn.
	static ClearCoat Coat( MaterialParameters parameters, MultilayerDescription multilayer )
	{
		var reflection = (Tint( parameters, "CoatSpecularColor" ) ?? Vector3.One) * Math.Clamp( parameters.Float( "CoatFresnelBias" ) ?? 1, 0, 1 );
		var facing = Tint( parameters, "CoatTintFwd" ) ?? Vector3.One;
		var grazing = Tint( parameters, "CoatTintSide" ) ?? facing;
		var brightest = Math.Max( facing.x, Math.Max( facing.y, facing.z ) );
		(facing, grazing) = brightest > 0.001f ? (facing / brightest, grazing / brightest) : (Vector3.One, Vector3.One);

		var coat = new ClearCoat( parameters.Float( "CoatLayerMin" ) ?? 0, parameters.Float( "CoatLayerMax" ) ?? 0, reflection, facing, grazing,
			Math.Max( parameters.Float( "CoatTintFresnelBias" ) ?? 0, 0 ) );
		return reflection.Length > 0.001f && multilayer.Layers.Any( coat.Covers ) ? coat : null;
	}

	static Vector3? Tint( MaterialParameters parameters, string key )
	{
		if ( parameters.Color( key ) is { } color ) return color;
		if ( parameters.Vector( key ) is { } vector ) return new Vector3( vector.x, vector.y, vector.z );
		return null;
	}

	// The colour a lens reflects, if it has one: a scope's tint, or the specular colour a sight's glass is set to.
	// Neutral ones are plain glass.
	static Vector3? LensCoating( MaterialParameters parameters )
	{
		var color = parameters.TemplateName == "glass_scope" ? Tint( parameters, "GlassTintMultiplier" )
			: parameters.IsSet( "GlassSpecularColor" ) ? Tint( parameters, "GlassSpecularColor" )
			: null;

		if ( color is not { } c ) return null;

		var brightest = Math.Max( c.x, Math.Max( c.y, c.z ) );
		return brightest > 0.01f && (brightest - Math.Min( c.x, Math.Min( c.y, c.z ) )) / brightest > MinCoatingSaturation ? c : null;
	}

	// A resource the material names that isn't shipped; placeholders are stand-ins, not resources
	static bool NamesMissing( GameMount mount, MaterialParameters parameters, params string[] keys ) =>
		parameters.Ref( keys ) is { } texture && !IsPlaceholder( texture ) && !mount.Exists( texture );

	static Vector3? Tint( MaterialParameters parameters, string[] keys )
	{
		foreach ( var key in keys )
			if ( Tint( parameters, key ) is { } tint ) return tint;

		return null;
	}

	static void Standard( MaterialParameters parameters, MaterialDescription description )
	{
		var template = parameters.TemplateName;
		var color = parameters.Ref( ColorKeys );
		var colorValue = PlaceholderValue( color, srgb: true );
		description.ColorMap = Real( color );

		var tint = Tint( parameters, TintKeys );
		var explicitTint = TintKeys.Any( parameters.IsSet );
		description.Tint = (tint ?? (description.ColorMap is null && colorValue is null ? UntexturedGrey : Vector3.One)) * (colorValue ?? 1);

		// Decal templates name a white gradient by default and switch it on with UseGradientMap: off, the gradient would
		// turn every sticker on a sheet the same flat colour
		if ( parameters.Ref( "GradientMap" ) is { } gradient && description.ColorMap is not null && parameters.Float( "UseGradientMap" ) is not 0f )
		{
			description.GradientMode = 1;
			description.GradientMap = gradient;
			description.OpacityMap = Real( parameters.Ref( "MaskTexture" ) );
		}
		else if ( template.Contains( "decal" ) && description.ColorMap is null && Real( parameters.Ref( "MaskTexture" ) ) is { } mask )
		{
			// Without a picture of their own, recolouring decals are their tint in the shape of the mask
			description.OpacityMap = mask;
			description.Tint = tint ?? Vector3.One;
		}

		description.NormalMap = Real( parameters.Ref( NormalKeys ) );
		description.NormalStrength = parameters.Float( "NormalStrength" ) ?? 1;

		(description.RoughnessMap, description.RoughnessRange) = Scalar( parameters, RoughnessKeys, "RoughnessBias", "RoughnessScale", DefaultRoughness );
		(description.MetalnessMap, description.MetalnessRange) = Scalar( parameters, MetalnessKeys, "MetalnessBias", "MetalnessScale", 0 );

		// Templates default to a white emissive map as often as a black one, and what they make of it is their
		// shader's business: lights_interactive glows by zone, gradient-mapped metal through a second gradient. Only a
		// map the material sets itself is taken for its glow. EmissiveLift raises the map's black level, so lamps
		// with a black map glow by it alone.
		var lift = Math.Clamp( parameters.Float( "EmissiveLift" ) ?? 0, 0, 1 );
		var glow = PlaceholderValue( parameters.Ref( EmissiveKeys ), srgb: true ) switch
		{
			0f => lift,
			_ when !EmissiveKeys.Any( parameters.IsSet ) => 0,
			var level => level ?? 1,
		};

		if ( glow > 0 && parameters.Ref( EmissiveKeys ) is { } emissive )
		{
			var emissiveColor = Tint( parameters, "EmissiveColor" ) ?? Vector3.One;
			if ( emissiveColor != Vector3.Zero )
			{
				description.EmissiveMap = Real( emissive );
				description.Emission = emissiveColor * EmissiveScale( parameters.Float( "EmissiveEV" ) ?? 0 ) * glow;
			}
		}

		// Proxies bake a sign's glow as a greyscale mask over their colour map: lit, the sign shows its own colours
		if ( template.StartsWith( "metal_base_proxy" ) && description.EmissiveMap is { } glowMask && description.ColorMap is not null )
		{
			description.MaskMap = glowMask;
			description.EmissiveMap = description.ColorMap;
		}

		if ( parameters.IsSet( "AlphaThreshold" ) && parameters.Float( "AlphaThreshold" ) is > 0 and < 1 and var threshold )
			description.AlphaTest = threshold;

		if ( parameters.IsSet( "Opacity" ) && parameters.Float( "Opacity" ) is < 1 and var opacity )
		{
			description.Opacity = Math.Max( opacity, 0 );
			description.Translucent = true;
		}

		// Grates and meshes cut out by a tiled detail map (metal_base_det): the detail map is what shows.
		if ( Real( parameters.Ref( "DetailColor" ) ) is { } detail )
		{
			var u = parameters.Float( "DetailU" ) is > 0 and var du ? du : 1;
			var v = parameters.Float( "DetailV" ) is > 0 and var dv ? dv : 1;
			description.ColorMap = detail;
			description.ColorUv = new Vector4( u, v, 0, 0 );
			if ( Real( parameters.Ref( "DetailNormal" ) ) is { } detailNormal )
			{
				description.NormalMap = detailNormal;
				description.NormalUv = description.ColorUv;
			}

			if ( description.AlphaTest == 0 ) description.AlphaTest = CutoutReference;
		}

		// A material is configured by a colour, a map, an emission, or the roughness and metalness it sets: bare metal
		// (mirrors, chrome) is nothing but those
		var visible = description.ColorMap is not null || description.NormalMap is not null || explicitTint || description.Emission != Vector3.Zero
			|| (description.RoughnessMap is not null && RoughnessKeys.Any( parameters.IsSet )) || (description.MetalnessMap is not null && MetalnessKeys.Any( parameters.IsSet ))
			|| (!template.Contains( "decal" ) && SurfaceScalars.Any( parameters.IsSet ));

		if ( template.Contains( "decal" ) )
		{
			description.Translucent = true;
			description.Opacity *= Math.Clamp( parameters.Float( "DiffuseAlpha" ) ?? 1, 0, 1 );
			Flipbook( description, parameters.Float( "AnimationFramesWidth" ), parameters.Float( "AnimationFramesHeight" ), parameters.Float( "AnimationSpeed" ) );

			if ( template.Contains( "emissive" ) )
			{
				description.EmissiveMap = description.ColorMap;
				description.Emission = (Tint( parameters, "DiffuseColor" ) ?? Vector3.One) * EmissiveScale( parameters.Float( "EmissiveEV" ) ?? 0 );
			}
		}
		else if ( template.Contains( "glass" ) )
		{
			description.Translucent = true;
			var vehicle = template.StartsWith( "vehicle_glass" );

			// Vehicle glass sets its Opacity to 1 and is still seen through: there it scales how much the glass shows.
			// Other glass sets how fogged it is, 0 for clear glass, which still shows in its reflections.
			description.Opacity = vehicle ? GlassOpacity * Math.Clamp( parameters.Float( "Opacity" ) ?? 1, 0, 1 )
				: parameters.IsSet( "Opacity" ) ? Math.Max( description.Opacity, GlassOpacity ) : GlassOpacity;
			description.RoughnessMap = null;

			// A mirror-smooth pane reflects one direction across all of it, so as a car turns the whole window flips
			// between the bright sky and the dark ground. Car glass is blurred enough that it fades between them.
			description.RoughnessRange = Constant( vehicle ? VehicleGlassRoughness : 0.05f );
			description.MetalnessMap = null;
			description.MetalnessRange = default;

			// Black is the "no tint" default of most glass instances.
			var glassTint = Tint( parameters, "TintColor" );
			description.Tint = (glassTint is { } t && t.Length > 0.01f ? t : Vector3.One) * GlassAlbedo;

			// Scope and sight lenses are coated: a mirror in the coating's colour, which is all of the lens that shows
			if ( !vehicle && LensCoating( parameters ) is { } coating )
			{
				description.Tint = coating;
				description.MetalnessRange = Constant( 1 );
			}

			visible = true;
		}
		else if ( template.StartsWith( "window_parallax" ) )
		{
			// Rooms behind the facade's glass, building proxies' windows among them: hidden, they'd leave holes. At
			// night most light up.
			var night = (Tint( parameters, "TintColorAtNight" ) ?? Vector3.One) * EmissiveScale( parameters.Float( "EmissiveEV" ) ?? 4 );
			var rooms = new Vector4(
				(parameters.Float( "roomWidth" ) is > 0 and var width ? width : 6) * RedSpace.MetersToInches,
				(parameters.Float( "roomHeight" ) is > 0 and var height ? height : 4) * RedSpace.MetersToInches,
				Math.Clamp( parameters.Float( "AmountTurnOffAtNight" ) ?? 0.2f, 0, 1 ),
				Math.Clamp( parameters.Float( "LightsTempVariationAtNight" ) ?? 0, 0, 1 ) );
			Windows( description, night, rooms );
			visible = true;
		}
		else if ( template.StartsWith( "window_very_long_distance" ) )
		{
			// Skyline buildings' facades: their own colour and roughness, with windows of one size where the mask is
			// white, lit at night
			var size = (parameters.Float( "WindowsSize" ) is > 0 and var windowSize ? windowSize : 3) * RedSpace.MetersToInches;
			var strength = Math.Min( EmissiveScale( parameters.Float( "EmissiveEV" ) ?? 1 ) * (parameters.Float( "LightsIntensityMultiplier" ) ?? 10), MaxEmissiveScale );
			description.MaskMap = Real( parameters.Ref( "Mask" ) );
			description.EmissiveMap = null;
			description.Emission = strength * LitRoom;
			description.WindowRooms = new Vector4( size, size, Math.Clamp( parameters.Float( "TurnedOff" ) ?? 0.45f, 0, 1 ), 0 );
			visible = true;
		}
		else if ( description.ColorMap is null && parameters.Ref( "WorldColorMap" ) is not null )
		{
			description.Tint = CityMapAsphalt;
			description.RoughnessMap = null;
			description.RoughnessRange = Constant( CityMapRoughness );
			description.MetalnessMap = null;
			description.MetalnessRange = default;
			visible = true;
		}
		else if ( template.StartsWith( "speedtree" ) || template.Contains( "foliage" ) )
		{
			description.AlphaTest = CutoutReference;
			description.Billboard = template.Contains( "billboard" );
		}
		else if ( template.Contains( "terrain" ) )
		{
			description.RoughnessMap = null;
			description.RoughnessRange = Constant( BakedTerrainRoughness );
			description.MetalnessMap = null;
			description.MetalnessRange = default;

			if ( IsBakedTerrain( parameters ) )
			{
				description.ColorUv = BakedTerrainUv;

				// The bake's normals are the height field's own, and the mesh's normals are already generated from that
				// height field: laid over them as detail they'd tilt every slope twice, washing sunlit slopes out white
				description.NormalMap = null;
			}
		}

		// Unconfigured materials (template defaults, editor placeholder maps): the game hides these chunks or never
		// shows them; drawn, they'd be flat white or grey cards.
		if ( !visible ) description.Hidden = true;
	}

	// terrain_*_prefab_lodN proxies carry the game's own colour bake, made to be seen from afar; re-blending the 16
	// tiling layers (8 at most here) over kilometres strays from it: grey sand, red cliffs.
	static bool IsBakedTerrain( MaterialParameters parameters ) =>
		parameters.TemplateName.Contains( "terrain" ) &&
		Real( parameters.Ref( "BaseColor" ) )?.Path?.Contains( "_prefab_lod", StringComparison.OrdinalIgnoreCase ) == true;

	// Whether a terrain bake holds the ground's colour. Some hold only its shading in grey (drainage, erosion), which
	// the game multiplies into the terrain's layers: drawn as the colour, the ground turns pale grey. Judged by the
	// average of its block colours, so only block-compressed bakes are judged; anything else counts as colour.
	static bool HoldsColour( GameMount mount, RedResourceRef bake ) =>
		bake is null || BakesHoldingColour.GetOrAdd( bake.Hash, _ => BakeChroma( mount, bake ) >= MinBakeChroma );

	static float BakeChroma( GameMount mount, RedResourceRef bake )
	{
		DecodedTexture texture;
		try
		{
			texture = TextureConverter.Decode( mount, bake );
		}
		catch ( Exception e ) when ( e is InvalidDataException or NotSupportedException or FileNotFoundException )
		{
			return 1;
		}

		using var owner = texture;

		if ( texture.Format is not (ImageFormat.DXT1 or ImageFormat.DXT1_ONEBITALPHA) ) return 1;

		// Every mip averages to much the same colour, so all of the blocks will do, each two RGB565 end points
		var sum = Vector3.Zero;
		var data = texture.Data;
		for ( var offset = 0; offset + 8 <= texture.DataLength; offset += 8 )
			sum += Linear565( data[offset] | data[offset + 1] << 8 ) + Linear565( data[offset + 2] | data[offset + 3] << 8 );

		var high = MathF.Max( sum.x, MathF.Max( sum.y, sum.z ) );
		var low = MathF.Min( sum.x, MathF.Min( sum.y, sum.z ) );
		return high > 0 ? (high - low) / high : 0;
	}

	static Vector3 Linear565( int packed ) => new(
		MathF.Pow( (packed >> 11 & 31) / 31f, 2.2f ),
		MathF.Pow( (packed >> 5 & 63) / 63f, 2.2f ),
		MathF.Pow( (packed & 31) / 31f, 2.2f ) );

	static (RedResourceRef Map, Vector2 Range) Scalar( MaterialParameters parameters, string[] keys, string bias, string scale, float fallback )
	{
		var biasValue = parameters.Float( bias ) ?? 0;
		var scaleValue = parameters.Float( scale ) ?? 1;
		var map = parameters.Ref( keys );

		if ( Real( map ) is { } real ) return (real, Range( biasValue, scaleValue ));
		if ( PlaceholderValue( map, srgb: false ) is { } value ) return (null, Constant( biasValue + scaleValue * value ));

		foreach ( var key in keys )
			if ( parameters.Float( key ) is { } constant ) return (null, Constant( constant ));

		return (null, Constant( fallback ));
	}

	static void Light( MaterialParameters parameters, MaterialDescription description )
	{
		Standard( parameters, description );
		description.Hidden = false;

		if ( description.Emission != Vector3.Zero ) return;

		var color = Tint( parameters, "EmissiveColor" ) is { } emissiveColor && emissiveColor != Vector3.Zero
			? emissiveColor
			: Tint( parameters, TintKeys ) ?? Vector3.One;
		var ev = parameters.Float( "EmissiveEV" ) is > 0 and var e ? e : parameters.Float( "Zone0EmissiveEV" ) ?? 0;

		description.EmissiveMap = Real( parameters.Ref( EmissiveKeys ) );
		description.Emission = color * EmissiveScale( ev );
	}

	static void Sign( GameMount mount, MaterialParameters parameters, MaterialDescription description )
	{
		if ( parameters.TemplateName.StartsWith( "neon_parallax" ) )
		{
			ImageSign( mount, parameters, description );
			return;
		}

		var color = Tint( parameters, "ColorOneStart" ) ?? Tint( parameters, "color" ) ?? Vector3.One;

		description.Tint = ScreenGlass;
		description.RoughnessRange = Constant( parameters.Float( "Roughness" ) ?? 0.2f );
		description.Emission = color * EmissiveScale( parameters.Float( "EmissiveEV" ) ?? 6 );
	}

	static void ImageSign( GameMount mount, MaterialParameters parameters, MaterialDescription description )
	{
		var image = Picture( mount, parameters.Ref( "BaseColor" ) );
		if ( image is null )
		{
			description.Hidden = true;
			return;
		}

		var scale = parameters.Vector( "BaseColorScale" ) is { } s ? new Vector3( s.x, s.y, s.z ) : Vector3.One;

		description.ColorMap = image;
		description.ColorUv = new Vector4(
			parameters.Float( "UvTilingX" ) ?? 1, parameters.Float( "UvTilingY" ) ?? 1,
			parameters.Float( "UvOffsetX" ) ?? 0, parameters.Float( "UvOffsetY" ) ?? 0 );
		description.AlphaTest = parameters.Float( "AlphaThreshold" ) ?? 0.5f;
		description.Tint = ScreenGlass;
		description.RoughnessRange = Constant( 0.2f );
		description.EmissiveMap = image;
		description.Emission = scale * EmissiveScale( parameters.Float( "EmissiveEV" ) ?? 6 );
	}

	static void Screen( GameMount mount, MaterialParameters parameters, MaterialDescription description )
	{
		var image = Picture( mount, parameters.Ref( ScreenKeys ) );
		if ( image is null )
		{
			// A screen without its picture is switched off; a sticker without one has nothing to show
			if ( parameters.TemplateName.Contains( "transparent" ) ) description.Hidden = true;
			else ScreenOff( description );
			return;
		}

		var tint = parameters.IsSet( "HSV_Mod" ) && parameters.Vector( "HSV_Mod" ) is { } hsv
			? HsvToRgb( hsv.x, Math.Clamp( hsv.y, 0, 1 ) )
			: Tint( parameters, "Color" ) ?? Vector3.One;
		var ev = parameters.Float( "EmissiveEV" ) ?? parameters.Float( "Emissive" ) ?? 3;

		description.Tint = ScreenGlass;
		description.RoughnessRange = Constant( 0.1f );
		description.ColorUv = new Vector4( 1, 1, parameters.Float( "TextureOffsetX" ) ?? 0, parameters.Float( "TextureOffsetY" ) ?? 0 );
		Flipbook( description, parameters.Float( "TilesWidth" ), parameters.Float( "TilesHeight" ), parameters.Float( "PlaySpeed" ) );
		description.EmissiveMap = image;
		description.Emission = tint * EmissiveScale( ev );

		if ( parameters.TemplateName.Contains( "transparent" ) )
		{
			// Stickers and overlays: the image's alpha cuts it out, nothing but its glow shows.
			description.Translucent = true;
			description.ColorMap = image;
			description.Tint = Vector3.Zero;
		}
	}

	static void Diodes( GameMount mount, MaterialParameters parameters, MaterialDescription description )
	{
		var sign = Picture( mount, parameters.Ref( "SignTexture" ) );
		if ( sign is null )
		{
			description.Hidden = true;
			return;
		}

		var rows = parameters.Float( "NumberOfRows" ) is >= 1 and var n ? n : 1;
		var tilingAndScroll = parameters.Vector( "DiodesTilingAndScrollSpeed" ) ?? default;

		description.Tint = ScreenGlass;
		description.RoughnessRange = Constant( 0.3f );
		description.EmissiveMap = sign;
		description.ColorUv = new Vector4( 1, 1 / rows, 0, (parameters.Float( "DisplayRow" ) ?? 0) / rows );
		description.UvScroll = new Vector2( tilingAndScroll.z, tilingAndScroll.w );
		description.Emission = Vector3.One * EmissiveScale( parameters.Float( "EmissiveEV" ) ?? 3 );
	}

	static void Flipbook( MaterialDescription description, float? columns, float? rows, float? framesPerSecond )
	{
		var x = columns is >= 1 and var c ? c : 1;
		var y = rows is >= 1 and var r ? r : 1;
		description.ColorUv = new Vector4( description.ColorUv.x / x, description.ColorUv.y / y, description.ColorUv.z, description.ColorUv.w );
		description.NormalUv = new Vector4( description.NormalUv.x / x, description.NormalUv.y / y, description.NormalUv.z, description.NormalUv.w );

		if ( framesPerSecond is > 0 and var fps && MathF.Floor( x ) * MathF.Floor( y ) > 1 )
			description.Flipbook = new Vector3( x, y, fps );
	}

	// In-game UI screens render dynamic UI that doesn't exist here: show them switched off.
	static void ScreenOff( MaterialDescription description )
	{
		description.Tint = ScreenGlass;
		description.RoughnessRange = Constant( 0.1f );
	}

	// A layered material whose setup isn't shipped (cut or expansion content) is still the shape of something: neutral
	// dark satin, with its baked normals if it has them, rather than a hole
	static void Unlayered( MaterialDescription description )
	{
		description.Hidden = false;
		description.Tint = new Vector3( UnlayeredAlbedo );
		description.RoughnessRange = Constant( UnlayeredRoughness );
		description.MetalnessRange = default;
	}

	// Overlays and effect shaders with a picture of their own are drawn as that picture, faintly. The game's effect is
	// lost, but geometry on a prop, weapon or vehicle isn't. Without a picture there's nothing to draw.
	static void Ghost( MaterialParameters parameters, MaterialDescription description )
	{
		Standard( parameters, description );

		if ( description.ColorMap is null && description.OpacityMap is null )
		{
			description.Hidden = true;
			return;
		}

		description.Hidden = false;
		description.Translucent = true;
		description.Opacity = Math.Min( description.Opacity, GhostOpacity );
	}

	// Holograms are additive and unlit in the game, broken up by scanlines and dots. A faint surface glowing in the
	// hologram's colour (and picture, if it has one) stands in: what a prop or weapon shows is still its shape.
	static void Hologram( MaterialParameters parameters, MaterialDescription description )
	{
		var color = Tint( parameters, "SurfaceColor" ) ?? Tint( parameters, "DotsColor" ) ?? Vector3.One;

		description.ColorMap = Real( parameters.Ref( ColorKeys ) );
		description.EmissiveMap = description.ColorMap;
		description.NormalMap = Real( parameters.Ref( NormalKeys ) );
		description.NormalStrength = parameters.Float( "NormalStrength" ) ?? 1;
		description.Translucent = true;
		description.Opacity = GhostOpacity;
		description.Tint = color * HologramAlbedo;
		description.RoughnessRange = Constant( 0.3f );
		description.Emission = color * HologramGlow;
	}

	// Hologram signs and ads: a mask picture in one colour, glowing
	static void HologramSign( MaterialParameters parameters, MaterialDescription description )
	{
		description.OpacityMap = Real( parameters.Ref( "AlphaMask" ) );
		if ( description.OpacityMap is null )
		{
			description.Hidden = true;
			return;
		}

		description.Translucent = true;
		description.Tint = Vector3.Zero;
		description.RoughnessRange = Constant( 0.5f );
		description.Emission = (Tint( parameters, "ColorParam" ) ?? Vector3.One) * Math.Clamp( parameters.Float( "ColorMultiplier" ) ?? 1, 0, MaxEmissiveScale );
	}

	static void Fluid( MaterialParameters parameters, MaterialDescription description )
	{
		description.Translucent = true;
		description.Tint = Tint( parameters, "TintColor" ) ?? Vector3.One;
		description.Opacity = parameters.Float( "Opacity" ) is > 0 and var opacity ? opacity : FluidOpacity;
		description.RoughnessRange = Constant( 0.05f );
	}

	static void Hair( GameMount mount, MaterialParameters parameters, MaterialDescription description )
	{
		var root = mount.OpenCr2w( parameters.Ref( "HairProfile" ) )?.Root;

		description.ColorMap = parameters.Ref( "Strand_Gradient" );
		description.MaskMap = parameters.Ref( "Strand_ID" );
		description.OpacityMap = parameters.Ref( "Strand_Alpha" );
		description.RoughnessRange = Constant( HairRoughness );
		description.TwoSided = true;
		description.AlphaTest = parameters.Float( "AlphaCutoff" ) is > 0 and < 1 and var cutoff ? cutoff : CutoutReference;

		if ( root?.Type == "CHairProfile" )
		{
			description.GradientMode = 2;
			description.GradientPixels = HairGradient( root );
		}
		else
		{
			description.Tint = UntexturedGrey;
		}
	}

	// Editor placeholder maps stand for a constant: 1, 0, 0.5 grey or a flat normal. Templates also default to test
	// maps (level design checkers), which stand for nothing.
	static bool IsPlaceholder( RedResourceRef texture ) => texture?.Path is { } path && (
		path.StartsWith( @"engine\textures\", StringComparison.OrdinalIgnoreCase ) ||
		path.StartsWith( @"base\materials\placeholder\", StringComparison.OrdinalIgnoreCase ) ||
		path.StartsWith( @"base\surfaces\materials\default\", StringComparison.OrdinalIgnoreCase ) ||
		path.StartsWith( @"test\", StringComparison.OrdinalIgnoreCase ));

	static RedResourceRef Real( RedResourceRef texture ) => texture is null || IsPlaceholder( texture ) ? null : texture;

	// The picture a sign or a screen shows, if it has a real one that's shipped. Some aren't, and the sign would be a
	// blank glowing slab.
	static RedResourceRef Picture( GameMount mount, RedResourceRef texture ) => Real( texture ) is { } real && mount.Exists( real ) ? real : null;

	static float? PlaceholderValue( RedResourceRef texture, bool srgb )
	{
		if ( !IsPlaceholder( texture ) ) return null;

		var name = System.IO.Path.GetFileNameWithoutExtension( texture.Path.Replace( '\\', '/' ) ).ToLowerInvariant();
		if ( name.Contains( "white" ) ) return 1;
		if ( name.Contains( "black" ) ) return 0;
		if ( name.Contains( "grey" ) || name.Contains( "gray" ) ) return srgb ? RedColor.ToLinear( 128 ) : 0.5f;
		return null;
	}

	static Vector3 HsvToRgb( float hue, float saturation )
	{
		var h = (hue % 1 + 1) % 1 * 6;
		var x = 1 - MathF.Abs( h % 2 - 1 );
		var rgb = h switch
		{
			< 1 => new Vector3( 1, x, 0 ),
			< 2 => new Vector3( x, 1, 0 ),
			< 3 => new Vector3( 0, 1, x ),
			< 4 => new Vector3( 0, x, 1 ),
			< 5 => new Vector3( x, 0, 1 ),
			_ => new Vector3( 1, 0, x ),
		};

		return Vector3.Lerp( Vector3.One, rgb, saturation );
	}

	// Row 0: root-to-tip gradient. Row 1: strand ID gradient. sRGB RGBA8.
	static byte[] HairGradient( RedObject profile )
	{
		const int width = MaterialDescription.GradientWidth;
		var pixels = new byte[width * 2 * 4];
		FillGradient( profile.Objects( "gradientEntriesRootToTip" ), pixels.AsSpan( 0, width * 4 ) );
		FillGradient( profile.Objects( "gradientEntriesID" ), pixels.AsSpan( width * 4, width * 4 ) );
		return pixels;
	}

	static void FillGradient( IEnumerable<RedObject> entries, Span<byte> row )
	{
		var stops = entries
			.Select( e => (Position: e.Float( "value" ), Color: e.Object( "color" )) )
			.OrderBy( s => s.Position )
			.ToArray();

		var count = row.Length / 4;
		for ( var i = 0; i < count; i++ )
		{
			var t = i / (float)(count - 1);
			var color = stops.Length == 0 ? new Vector4( 255 ) : Sample( stops, t );
			row[i * 4 + 0] = (byte)color.x;
			row[i * 4 + 1] = (byte)color.y;
			row[i * 4 + 2] = (byte)color.z;
			row[i * 4 + 3] = 255;
		}
	}

	static Vector4 Sample( (float Position, RedObject Color)[] stops, float t )
	{
		static Vector4 Bytes( RedObject color ) => color is null
			? new Vector4( 0, 0, 0, 255 )
			: new Vector4( color.Integer( "Red" ), color.Integer( "Green" ), color.Integer( "Blue" ), color.Integer( "Alpha" ) );

		if ( t <= stops[0].Position ) return Bytes( stops[0].Color );

		for ( var i = 1; i < stops.Length; i++ )
		{
			if ( t > stops[i].Position ) continue;

			var span = stops[i].Position - stops[i - 1].Position;
			var f = span > 0 ? (t - stops[i - 1].Position) / span : 1;
			return Vector4.Lerp( Bytes( stops[i - 1].Color ), Bytes( stops[i].Color ), f );
		}

		return Bytes( stops[^1].Color );
	}

	public static Vector2 Range( float bias, float scale ) => new( Math.Clamp( bias, 0, 1 ), Math.Clamp( bias + scale, 0, 1 ) );

	public static Vector2 Constant( float value ) => new( Math.Clamp( value, 0, 1 ), Math.Clamp( value, 0, 1 ) );

	static void Windows( MaterialDescription description, Vector3 night, Vector4 rooms )
	{
		description.ColorMap = null;
		description.NormalMap = null;
		description.Tint = WindowInterior;
		description.RoughnessMap = null;
		description.RoughnessRange = Constant( WindowInteriorRoughness );
		description.MetalnessMap = null;
		description.MetalnessRange = default;
		description.EmissiveMap = null;
		description.Emission = night * LitRoom;
		description.WindowRooms = rooms;
	}

	static InteriorDescription Rooms( GameMount mount, MaterialParameters parameters )
	{
		if ( Real( parameters.Ref( "RoomAtlas" ) ) is not { } rooms ) return null;

		// The grid counts the atlas's rows, then its columns, then gives a picture's proportions. Materials that
		// leave it all zero get the template's: four square pictures in a row.
		var grid = parameters.Vector( "AtlasGridUvRatio" ) is { x: >= 1, y: >= 1 } set ? set : new Vector4( 1, 4, 1, 1 );
		var backWall = AtlasBackWalls[Math.Clamp( (int)(parameters.Float( "AtlasDepth" ) ?? 1), 1, AtlasBackWalls.Length ) - 1];

		// A picture is taken from as far off as its room is wide (or high, if that's more), so the back wall of a
		// wide room comes out larger in it than a square room's
		var depth = 1 / (1 - backWall) - 1;
		var widest = Math.Max( Math.Max( grid.z, grid.w ), 0.01f );

		var furniture = Real( parameters.Ref( "LayerAtlas" ) );
		var curtains = Real( parameters.Ref( "Curtain" ) );
		var glass = Real( parameters.Ref( "WindowTexture" ) );
		var districts = Real( parameters.Ref( "ColorOverlayTexture" ) );

		float Length( string key, float fallback ) => parameters.Float( key ) is > 0 and var length ? length : fallback;
		float Share( string key, float fallback ) => Math.Clamp( parameters.Float( key ) ?? fallback, 0, 1 );

		// The game gives a plane's depth as a share d, 0 at the pane and 1 endlessly far in: d / (1 - d) meters
		float Nearness( string key, float fallback )
		{
			var share = Math.Clamp( parameters.Float( key ) ?? fallback, 0.02f, 0.98f );
			return (1 - share) / share;
		}

		bool Srgb( RedResourceRef texture ) => texture is null || TextureConverter.NeedsShaderSrgbDecode( mount, texture );

		return new InteriorDescription
		{
			Rooms = rooms,
			Furniture = furniture,
			Curtains = curtains,
			Glass = glass,
			Districts = districts,
			RoomsSrgb = Srgb( rooms ),
			FurnitureSrgb = Srgb( furniture ),
			CurtainsSrgb = Srgb( curtains ),
			GlassSrgb = Srgb( glass ),
			DistrictsSrgb = Srgb( districts ),
			RoomSize = new Vector3( Length( "roomWidth", 6 ), Length( "roomHeight", 4 ), Length( "roomDepth", 4 ) ),
			Layout = new Vector4(
				parameters.Float( "positionXoffset" ) ?? 0, parameters.Float( "positionYoffset" ) ?? 0,
				Math.Max( parameters.Float( "scaleXrandomization" ) ?? 0, 0 ), Math.Max( parameters.Float( "positionXrandomization" ) ?? 0, 0 ) ),
			Pictures = new Vector2( MathF.Floor( grid.y ), MathF.Floor( grid.x ) ),
			Perspective = new Vector2( depth, widest / (widest + 1 / depth) ),
			FurnitureNearness = Nearness( "LayerDepth", 0.4f ),
			Blinds = new Vector4( Nearness( "CurtainDepth", 0.3f ), Share( "CurtainMaxCover", 0.4f ), Math.Max( parameters.Float( "CurtainCoverRandomize" ) ?? 0.5f, 0 ), Share( "CurtainAlpha", 0.9f ) ),
			Emission = (Tint( parameters, "TintColorAtNight" ) ?? Vector3.One) * EmissiveScale( parameters.Float( "EmissiveEV" ) ?? 4 ) * RoomLamps,
			Lights = new Vector2( Share( "AmountTurnOffAtNight", 0.2f ), Share( "LightsTempVariationAtNight", 0 ) ),
		};
	}

	// Game emissives are in exposure values relative to the scene; s&amp;box has no matching exposure, so
	// brighter EVs are clamped to stay readable instead of blowing out.
	static float EmissiveScale( float ev ) => Math.Min( MathF.Pow( 2, ev ), MaxEmissiveScale );
}
