using System.Text.RegularExpressions;

namespace Unity.SR2;

public sealed class Mount : GameMount
{
	public override string Ident => "slimerancher2";
	public override string Title => "Slime Rancher 2";
	public override long? SteamAppId => 1657630;
	protected override string DataFolder => "SlimeRancher2_Data";

	uint? solidLayers;
	readonly Dictionary<string, Material> remapped = [];

	protected override void Shutdown()
	{
		remapped.Clear();
		base.Shutdown();
	}

	internal override bool IsPassable( SceneNode node )
	{
		// Trigger, UI, interaction and trace-only layers are not physical shapes.
		solidLayers ??= Data.CollisionMask( "Player", "Actor", "ActorStatic" );
		return (solidLayers.Value & (1u << node.Layer)) == 0;
	}

	internal override bool IsHidden( int layer ) => layer is 2 or 6 or 12 or 14 or 16 or 17 or 22 or 23 or 24 or 25 or 26;

	internal override IEnumerable<string> BundleFiles( BaseFileSystem files )
	{
		solidLayers = null;
		var folder = $"{DataFolder}/StreamingAssets/aa/StandaloneWindows64";
		foreach ( var name in files.FindFile( folder, "*.bundle" ).Order( StringComparer.OrdinalIgnoreCase ) )
		{
			if ( !IsAssetBundle( name ) ) continue;
			foreach ( var file in Data.AddBundle( files, $"{folder}/{name}" ) )
				yield return file;
		}
	}

	static bool IsAssetBundle( string name ) =>
		!name.StartsWith( "fullarticons_", StringComparison.OrdinalIgnoreCase ) &&
		!name.StartsWith( "tutorials_", StringComparison.OrdinalIgnoreCase ) &&
		!name.StartsWith( "music_assets_", StringComparison.OrdinalIgnoreCase ) &&
		!name.StartsWith( "sfx_assets_", StringComparison.OrdinalIgnoreCase ) &&
		!name.StartsWith( "fonts(", StringComparison.OrdinalIgnoreCase ) &&
		!name.StartsWith( "localization-", StringComparison.OrdinalIgnoreCase ) &&
		!name.StartsWith( "shop_assets_", StringComparison.OrdinalIgnoreCase ) &&
		!name.Contains( "_scenes_", StringComparison.OrdinalIgnoreCase );

	// Match CollisionMeshImportSettings.IsDedicatedCollisionModel. Leave these meshes
	// available to colliders without listing them as props in the spawn menu.
	// Also hide the game's environment and map construction pieces.
	static readonly Regex MapPiece = new(
		@"^(laby|ruin|endcap|walls|floor($| )|floor_|ceiling|stage($|floor|glass|_edge)|trim$|hexfloor|sanctuaryroom_|bouncy(roomwalls|planter|quilt)|rn_(floor|ramp)|"
		+ @"objlabyrinth|cave|cliff|icecliff|area|environment gradient card|portal|mesh_(skydome|distantland|horizonclouds)$|clouddome$|aurorahero$|pivot$|"
		+ @"quad( |01$|$)|polyquad|numbercard\d*$|lava deformation quad$|snowtopper|weather_rain_puddle|water_stream_|waterfall_|lavavolume|honey splat$|honeywall_mesh$|"
		+ @"light cone$|gold_shine$|shadowaura$|shinerotator$|radiant sphere light$|patch|gardensoil$|veggiebeds$|fruittreesnew$|fruitsandveggies|"
		+ @"fence|glassscreens$|greenhouse|barnlab$|labantenna$|labblockout$|rampblockout$|ranchcomms$|ranchset$|extractdrill$|incinerator$|coopdeluxe_tv$|"
		+ @"nestchicken02$|pond_pump_pads$|pillardrums$|spookytree|icetree|ice(cube|shard|snow|fireflower)|objicebush|snowballnaturalprefab$|singlerock$|"
		+ @"moss( |$)|setruins|localvolumefog|corral$|magma|overgrown|gorge|platformreef|oceanblade|archreef$|bushesreef$|"
		+ @"deco(fields|reef|cave|gorge|hanging|magma|overgrown|ruin|seaweed)|fields|tarrgrowth|tentacle|tree|"
		+ @"rock(boulder|crystal|fields|geyser|layered|setpretty|socean)|mtnrocks|sanddunes|moundsand|blobs$|spheres123$|surface$)",
		RegexOptions.IgnoreCase | RegexOptions.Compiled );

	internal override bool IsModel( string name )
	{
		var file = Path.GetFileName( name.AsSpan() );
		foreach ( var range in file.SplitAny( "._- " ) )
		{
			var part = file[range].TrimEnd( "0123456789" );
			if ( part.EndsWith( "col", StringComparison.OrdinalIgnoreCase ) ||
				part.Contains( "collision", StringComparison.OrdinalIgnoreCase ) ||
				part.Contains( "collider", StringComparison.OrdinalIgnoreCase ) ) return false;
		}
		return true;
	}

	internal override int ResourceIndexVersion => 1;

	internal override bool IsModelNode( string name )
	{
		if ( !IsModel( name ) ) return false;
		var baseName = Path.GetFileNameWithoutExtension( name );
		while ( true )
		{
			var trimmed = Regex.Replace( baseName, @"(?: \(\d+\)|_-?\d+)$", "" );
			if ( trimmed == baseName ) break;
			baseName = trimmed;
		}
		return !MapPiece.IsMatch( baseName );
	}

	internal override Material ResolveMaterial( string model, ObjectRef material )
	{
		var path = PathOf( material );
		if ( path is not null && SlimeRancher2Material.IsDefaultMaterial( path ) )
		{
			var key = $"{model}|{path}";
			if ( !remapped.TryGetValue( key, out var result ) )
			{
				result = SlimeRancher2Material.CreateRemap( this, model, path );
				remapped[key] = result;
			}
			return result;
		}
		return LoadMaterial( material );
	}

	internal override Material CreateMaterial( string path, MaterialData data )
	{
		var shaderName = ShaderName( data.Shader );
		if ( shaderName == "SR/Null Render" || Path.GetFileName( path ) == "Null Render.vmat" )
			return SlimeRancher2Material.CreateNull( path );
		if ( FindTexture( data, out _, "_ColorMask" ) )
			return SlimeRancher2Material.CreateRecolor( this, path, data );
		if ( FindTexture( data, out _, "_FireMask" ) )
			return SlimeRancher2Material.CreateFire( this, path, data );
		if ( FindTexture( data, out _, "_BlendMask" ) )
			return SlimeRancher2Material.CreateGlow( this, path, data );
		if ( SlimeRancher2Material.IsMaskFx( data ) )
			return SlimeRancher2Material.CreateMaskFx( this, path, data );

		var material = base.CreateMaterial( path, data );

		// SR2 stores most albedo, normal and mask maps in shader-specific properties
		// rather than the legacy Unity Standard shader slots.
		bool hasColor = FindTexture( data, out var color, "_BaseColorMap", "_UnlitColorMap", "_Albedo", "_BaseTexture", "_Diffuse", "_FaceAtlas", "_PrimaryTex", "_MainTexture", "_MainTex", "_BaseMap", "_TopTexture", "_EmissiveColorMap" );
		if ( hasColor )
		{
			if ( color is not ("_MainTex" or "_BaseMap") )
			{
				material.SetTexture( this, "g_tColor", data, color );
				material.SetTransform( data, color );
			}

			// Some SR2 shaders leave _Color black and store their albedo in the texture; using
			// that black as a tint makes the model invisible. SR2 custom shaders also put their
			// real tint in _Color while leaving HDRP's _BaseColor white.
			if ( data.Colors.TryGetValue( "_Color", out var colorTint ) && !SlimeRancher2Material.IsBlack( colorTint ) )
				material.Set( "g_vMainColor", SlimeRancher2Material.Hdr( colorTint ) );
			else if ( data.Colors.TryGetValue( "_BaseColor", out var baseTint ) && !SlimeRancher2Material.IsBlack( baseTint ) )
				material.Set( "g_vMainColor", SlimeRancher2Material.Hdr( baseTint ) );
			else
				material.Set( "g_vMainColor", new Vector4( 1, 1, 1, data.Color( "_Color", Color.White ).a ) );
		}
		else
		{
			// The game's slime and plort shaders blend their top/middle/bottom colors procedurally.
			Color? mainColor = null;
			if ( data.Colors.TryGetValue( "_MiddleColor", out var slimeColor ) ) mainColor = slimeColor;
			else if ( data.Colors.TryGetValue( "_AlbedoColor", out var albedoColor ) ) mainColor = albedoColor;
			else if ( data.Colors.TryGetValue( "_Albedo", out var albedo ) && albedo.a > 0.001f && !SlimeRancher2Material.IsBlack( albedo ) ) mainColor = albedo;
			else if ( data.Colors.TryGetValue( "_GlowColor", out var glow ) && !SlimeRancher2Material.IsBlack( glow ) )
				mainColor = new Color( glow.r, glow.g, glow.b, glow.a > 0.001f ? glow.a : 0.35f );
			else if ( data.Colors.TryGetValue( "_Color", out var baseTintColor ) ) mainColor = baseTintColor;
			else if ( data.Colors.TryGetValue( "_BaseColor", out var hdrpColor ) ) mainColor = hdrpColor;
			if ( mainColor is { } value ) material.Set( "g_vMainColor", SlimeRancher2Material.Hdr( value ) );
		}

		if ( FindTexture( data, out var normal, "_NormalMap", "_BumpMap", "_Normal", "_Normal1", "_normal", "_CrystalNormalMap" )
			&& material.SetTexture( this, "g_tNormal", data, normal ) )
			material.Set( "g_flNormalStrength", data.Float( "_NormalScale", data.Float( "_BumpScale", 1 ) ) );

		if ( FindTexture( data, out var gloss, "_MetallicGlossMap", "_SpecGlossMap", "_MaskMap" ) )
		{
			if ( gloss == "_SpecGlossMap" ) material.Set( "g_flMetalness", 0f );
			if ( material.SetTexture( this, "g_tGlossMap", data, gloss ) )
				material.Set( "g_bUseGlossMap", true );
		}

		if ( FindTexture( data, out var occlusion, "_OcclusionMap", "_MaskMap" )
			&& material.SetTexture( this, "g_tOcclusionMap", data, occlusion ) )
			material.Set( "g_flOcclusionStrength", data.Float( "_OcclusionStrength", 1 ) );

		if ( data.Float( "_DoubleSided" ) != 0 || data.Float( "_DoubleSidedEnable" ) != 0
			|| data.Keywords.Contains( "_DOUBLESIDED_ON" ) )
			material.SetFeature( "F_RENDER_BACKFACES", 1 );

		return material;
	}

	internal static bool FindTexture( MaterialData data, out string slot, params string[] candidates )
	{
		foreach ( var candidate in candidates )
		{
			if ( data.Textures.TryGetValue( candidate, out var texture ) && !texture.Texture.IsNull )
			{
				slot = candidate;
				return true;
			}
		}
		slot = null;
		return false;
	}

	internal override bool IsMap( string scene ) => false;
}
