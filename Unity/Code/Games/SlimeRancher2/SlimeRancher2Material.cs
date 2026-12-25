using System.Text.RegularExpressions;

namespace Unity.SR2;

/// <summary>Material helpers for Slime Rancher 2's custom shader families.</summary>
internal static class SlimeRancher2Material
{
	const string RecolorShader = "shaders/slimerancher2/sr2_recolor.shader";
	const string FireShader = "shaders/slimerancher2/sr2_fire.shader";
	const string FxShader = "shaders/slimerancher2/sr2_fx.shader";

	static bool DoubleSided( MaterialData data ) =>
		data.Float( "_DoubleSided" ) != 0 || data.Float( "_DoubleSidedEnable" ) != 0
		|| data.Keywords.Contains( "_DOUBLESIDED_ON" );

	static Vector4 Linear( Color color ) => StandardMaterial.ToLinear( color );

	/// <summary>LDR colors are stored as they look in the editor; HDR colors (over 1) are already linear.</summary>
	public static Vector4 Hdr( Color color ) =>
		color.r > 1 || color.g > 1 || color.b > 1
			? new Vector4( color.r, color.g, color.b, color.a )
			: StandardMaterial.ToLinear( color );

	static Material Create( string path, string shader ) => Material.Create( path, shader );

	/// <summary>Slime Rancher 2's Recolor x8 family (toys, ranch tech, telepads, gadgets).</summary>
	public static Material CreateRecolor( GameMount mount, string path, MaterialData data )
	{
		var material = Create( path, RecolorShader );
		bool translucent = data.Float( "_SurfaceType" ) != 0 || data.Keywords.Contains( "_SURFACE_TYPE_TRANSPARENT" ) || data.RenderQueue >= 3000;
		material.SetFeature( "F_TRANSLUCENT", translucent ? 1 : 0 );
		material.SetFeature( "F_RENDER_BACKFACES", DoubleSided( data ) ? 1 : 0 );

		material.SetTexture( mount, "g_tColorMask", data, "_ColorMask" );
		material.Set( "g_bUseSecondUv", data.Keywords.Contains( "_COLORMASKUV_UV2" ) );
		material.Set( "g_vMainColor", Linear( data.Color( "_Color", Color.White ) ) );
		material.Set( "g_flMetalness", data.Float( "_Metallic" ) );
		material.Set( "g_flRoughness", 1 - data.Float( "_Smoothness", data.Float( "_Glossiness", 0.5f ) ) );

		SetPalette( material, data, "K", "_Color30", "_Color31", new( 0, 0, 0 ), new( 0.5f, 0.5f, 0.5f ) );
		SetPalette( material, data, "R", "_Color00", "_Color01", new( 0.5f, 0, 0 ), new( 1, 0, 0 ) );
		SetPalette( material, data, "G", "_Color10", "_Color11", new( 0, 0.5f, 0 ), new( 0, 1, 0 ) );
		SetPalette( material, data, "B", "_Color20", "_Color21", new( 0, 0, 0.5f ), new( 0, 0, 1 ) );
		SetPalette( material, data, "M", "_Color40", "_Color41", new( 0.5f, 0, 0.5f ), new( 1, 0, 1 ) );
		SetPalette( material, data, "Y", "_Color50", "_Color51", new( 0.5f, 0.5f, 0 ), new( 1, 1, 0 ) );
		SetPalette( material, data, "C", "_Color60", "_Color61", new( 0, 0.5f, 0.5f ), new( 0, 1, 1 ) );
		SetPalette( material, data, "W", "_Color70", "_Color71", new( 0.5f, 0.5f, 0.5f ), new( 1, 1, 1 ) );

		if ( Mount.FindTexture( data, out var normal, "_Normal", "_NormalMap" ) )
		{
			material.SetTexture( mount, "g_tNormal", data, normal );
			material.Set( "g_bUseNormal", true );
			material.Set( "g_flNormalStrength", data.Float( "_NormalScale", 1 ) );
		}
		else
		{
			material.Set( "g_bUseNormal", false );
			material.Set( "g_flNormalStrength", 0f );
		}
		return material;
	}

	static void SetPalette( Material material, MaterialData data, string key, string darkSlot, string lightSlot, Color darkDefault, Color lightDefault )
	{
		material.Set( $"g_vPalette{key}0", Linear( data.Color( darkSlot, darkDefault ) ) );
		material.Set( $"g_vPalette{key}1", Linear( data.Color( lightSlot, lightDefault ) ) );
	}

	/// <summary>ToonFire billboard particles, like flames, auras and fire plorts.</summary>
	public static Material CreateFire( GameMount mount, string path, MaterialData data )
	{
		var material = Create( path, FireShader );
		material.SetFeature( "F_TRANSLUCENT", 1 );
		material.SetFeature( "F_ADDITIVE", 1 );
		material.SetFeature( "F_RENDER_BACKFACES", 1 );
		material.SetTexture( mount, "g_tFireMask", data, "_FireMask" );
		material.Set( "g_vColorInside", Hdr( data.Color( "_ColorInside", new Color( 1f, 0.7f, 0.2f ) ) ) );
		material.Set( "g_vColorOutside", Hdr( data.Color( "_ColorOutside", new Color( 1f, 0.2f, 0f ) ) ) );
		material.Set( "g_flCutoff", data.Float( "_Cutoff", data.Float( "_AlphaClipThreshold", 0.5f ) ) );
		material.Set( "g_flOpacityScale", 1f );
		return material;
	}

	/// <summary>Additive glow cards using the _BlendMask / _EmissiveColor0-1 ramp.</summary>
	public static Material CreateGlow( GameMount mount, string path, MaterialData data )
	{
		var material = Create( path, FxShader );
		material.SetFeature( "F_TRANSLUCENT", 1 );
		material.SetFeature( "F_ADDITIVE", 1 );
		material.SetFeature( "F_RENDER_BACKFACES", 1 );
		material.SetTexture( mount, "g_tMask", data, "_BlendMask" );
		bool gradient = data.Colors.ContainsKey( "_EmissiveColor0" ) && data.Colors.ContainsKey( "_EmissiveColor1" );
		material.Set( "g_bUseGradient", gradient );
		var first = data.Color( "_EmissiveColor0", data.Color( "_EmissiveColor", data.Color( "_Color", Color.White ) ) );
		var second = data.Color( "_EmissiveColor1", first );
		material.Set( "g_vColor0", Hdr( first ) );
		material.Set( "g_vColor1", Hdr( second ) );
		material.Set( "g_flOpacityScale", 1f );
		return material;
	}

	/// <summary>Simple colored mask quads, like hologram scan lines and bubble shells.</summary>
	public static Material CreateMaskFx( GameMount mount, string path, MaterialData data )
	{
		var material = Create( path, FxShader );
		material.SetFeature( "F_TRANSLUCENT", 1 );
		material.SetFeature( "F_ADDITIVE", 1 );
		material.SetFeature( "F_RENDER_BACKFACES", 1 );
		material.SetTexture( mount, "g_tMask", data, "_Mask" );
		material.Set( "g_bUseGradient", false );
		var color = data.Color( "_ColorTint", data.Color( "_Color", Color.White ) );
		material.Set( "g_vColor0", Hdr( color ) );
		material.Set( "g_vColor1", Hdr( color ) );
		material.Set( "g_flOpacityScale", 1f );
		return material;
	}

	public static Material CreateNull( string path )
	{
		var material = Create( path, "shaders/unity/standard.shader" );
		material.SetFeature( "F_TRANSLUCENT", 1 );
		material.Set( "g_bUnlit", true );
		material.Set( "g_vMainColor", new Vector4( 0, 0, 0, 0 ) );
		return material;
	}

	public static bool IsMaskFx( MaterialData data )
	{
		if ( !Mount.FindTexture( data, out _, "_Mask" ) ) return false;
		if ( FindColorTexture( data ) ) return false;
		bool transparent = data.Float( "_SurfaceType" ) != 0
			|| data.Keywords.Contains( "_SURFACE_TYPE_TRANSPARENT" ) || data.RenderQueue >= 2750;
		if ( !transparent ) return false;
		return data.Colors.ContainsKey( "_Color" ) || data.Colors.ContainsKey( "_ColorTint" );
	}

	public static bool FindColorTexture( MaterialData data ) =>
		Mount.FindTexture( data, out _, "_BaseColorMap", "_UnlitColorMap", "_Albedo", "_BaseTexture", "_Diffuse",
			"_FaceAtlas", "_PrimaryTex", "_MainTexture", "_MainTex", "_BaseMap" );

	public static bool IsBlack( Color color ) => color.r < 0.001f && color.g < 0.001f && color.b < 0.001f;

	public static bool IsDefaultMaterial( string path )
	{
		var file = Path.GetFileName( path );
		if ( !file.EndsWith( ".vmat", StringComparison.OrdinalIgnoreCase ) ) return false;
		var stem = file[..^5];
		return stem.Equals( "DefaultHDMaterial", StringComparison.OrdinalIgnoreCase )
			|| stem.StartsWith( "DefaultHDMaterial_", StringComparison.OrdinalIgnoreCase )
			|| stem.Equals( "Default-Material", StringComparison.OrdinalIgnoreCase )
			|| stem.StartsWith( "Default-Material_", StringComparison.OrdinalIgnoreCase );
	}

	static string CleanName( string model ) =>
		Regex.Replace( Path.GetFileNameWithoutExtension( model ), @"_-?\d+$", "" ).ToLowerInvariant();

	/// <summary>The real material asset a placeholder model should use, inferred from its name.</summary>
	static string MappedMaterial( string model )
	{
		var name = CleanName( model );

		if ( name.StartsWith( "slime_default" ) || name.StartsWith( "slime_face" ) || name is "nodeslime" or "model_slime_v4" or "model_slime_ears" or "model_slime_glop" )
			return "slimePinkBase";
		if ( name.StartsWith( "slime_fire" ) || name == "slimefire" ) return "slimeFireBase";
		if ( name.StartsWith( "slime_gold" ) || name.StartsWith( "slimegold" ) ) return "slimeGoldBase";
		if ( name.StartsWith( "slime_puddle" ) ) return "slimePuddleBase";
		if ( name.StartsWith( "slime_saber" ) ) return "slimeSaberBase";
		if ( name.StartsWith( "slime_tarr_bite" ) ) return "slimeTarrBite";
		if ( name.StartsWith( "slime_tarr" ) ) return "slimeTarrNoSquashWobbleNoFace";
		if ( name.StartsWith( "slimebat" ) || name.StartsWith( "lf_bat" ) ) return "slimeBatBase";
		if ( name.StartsWith( "slimecotton" ) || name.StartsWith( "lf_cotton" ) )
			return name.Contains( "whisker" ) ? "slimeCottonWhiskersBase" : "slimeCottonBase";
		if ( name.StartsWith( "slimeflutter" ) || name.StartsWith( "lf_flutter" ) || name.StartsWith( "wing_" ) || name.StartsWith( "anten" ) )
			return "slimeFlutterBase";
		if ( name.StartsWith( "slimeringtail" ) || name.StartsWith( "lf_ringtail" ) ) return "slimeRingtailBase";
		if ( name.StartsWith( "slimeangler" ) || name.StartsWith( "lf_angler" ) )
		{
			if ( name.Contains( "bait" ) || name.Contains( "lure" ) ) return "slimeBaseAnglerLure";
			if ( name.Contains( "fin" ) ) return "slimeBaseAnglerFin";
			return "slimeBaseAngler";
		}
		if ( name.StartsWith( "slimehunter" ) || name.StartsWith( "hunter_" ) ) return "slimeHunterBase";
		if ( name.StartsWith( "slimetabby" ) || name.StartsWith( "tabby_" ) ) return "slimeTabbyBase";
		if ( name.StartsWith( "slimephosphor" ) || name.StartsWith( "phosphor_" ) ) return "slimePhosphorBase";
		if ( name.StartsWith( "slimedervish" ) || name.StartsWith( "dervishring" ) ) return "slimeDervishBase";
		if ( name.StartsWith( "slimecrystal" ) || name.StartsWith( "crystals_spine" ) ) return "slimeCrystalBase";
		if ( name.StartsWith( "slimerock" ) || name.StartsWith( "rocks_" ) ) return "slimeRockBase";
		if ( name.StartsWith( "slimehoney" ) || name.StartsWith( "honneyplate" ) ) return "slimeHoneyBase";
		if ( name.StartsWith( "slimetangle" ) || name.StartsWith( "tangleflower" ) ) return "slimeTangleBase";
		if ( name.StartsWith( "slimehyper" ) || name.StartsWith( "sr2_hyper" ) ) return "slimeHyperBase";
		if ( name.StartsWith( "slimetwin" ) || name.StartsWith( "sr2_twin" ) ) return "slimeTwinBase";
		if ( name.StartsWith( "slimeyolky" ) || name.StartsWith( "sr2_yolky" ) ) return "slimeYolkyBase";
		if ( name.StartsWith( "slimeluckycat" ) || name.StartsWith( "luckycat_coin" ) ) return "slimeLuckyCatBase";
		if ( name.StartsWith( "slimesloomber" ) || name.StartsWith( "sr2_sloomber" ) ) return "slimeSloomberBase";

		if ( name.StartsWith( "treasurepod_lightrays" ) ) return "fx_lightrays_treasurePod";
		if ( name.StartsWith( "treasurepod" ) ) return "TreasurePod_Radiant";
		if ( name.StartsWith( "resourcenode_ore" ) ) return "rscNode_ore_base";
		if ( name.StartsWith( "resourcenode_hive" ) ) return "rscNodeHiveWax";
		if ( name.StartsWith( "resourcenode_slimefossil" ) ) return "rscNodeSlimeFossil01";
		if ( name.StartsWith( "resourcenode_sunsapore" ) ) return "rscNodeSunSap";
		if ( name.StartsWith( "resourcenode_spoutperfectsnowflake" ) ) return "rscNode_perfectSnowflakeBase";
		if ( name.StartsWith( "resourcenode_spout" ) ) return "rscNode_spout_base";

		if ( name.StartsWith( "beatrix_sr2_rig" ) ) return "beatrix_SR2_body";
		if ( name.StartsWith( "beascale" ) ) return "beatrix_SR2_body_skin";
		if ( name.Contains( "bea_mug" ) ) return "Beatrix_mug_honey";
		if ( name.Contains( "sandwich" ) ) return "beatrix_sandwich";
		if ( name is "mesh_vacpac" or "mesh_vacpac_hose" ) return "VacPac";
		if ( name is "mesh_vac" or "model_vac_v3" or "model_vaccone" ) return "Vac Material";
		if ( name.StartsWith( "model_drone_2" ) ) return "Drone Advanced";
		if ( name.StartsWith( "model_drone" ) ) return "Drone";
		if ( name.StartsWith( "model_telepad" ) ) return "Telepad_Blue";
		if ( name.StartsWith( "objsign" ) ) return "objSignDanger";
		return null;
	}

	static Color FallbackColor( string model )
	{
		var name = CleanName( model );
		if ( name.Contains( "droplet" ) || name.Contains( "water" ) ) return new( 0.35f, 0.62f, 0.78f );
		if ( name.Contains( "diamond" ) ) return new( 0.72f, 0.55f, 0.9f );
		if ( name.Contains( "wood" ) || name.Contains( "fishing" ) ) return new( 0.5f, 0.36f, 0.22f );
		if ( name.Contains( "button" ) || name.Contains( "sign" ) ) return new( 0.65f, 0.58f, 0.42f );
		return new( 0.55f, 0.5f, 0.42f );
	}

	public static Material CreateRemap( GameMount mount, string model, string sourcePath )
	{
		if ( MappedMaterial( model ) is { } mapped )
		{
			var folder = sourcePath[..(sourcePath.LastIndexOf( '/' ) + 1)];
			var loaded = Material.Load( $"{folder}{mapped}.vmat" );
			if ( loaded is not null ) return loaded;
		}

		var material = Create( $"remap/{model.Replace( '/', '_' ).Replace( '\\', '_' )}.vmat", "shaders/unity/standard.shader" );
		material.Set( "g_vMainColor", StandardMaterial.ToLinear( FallbackColor( model ) ) );
		material.Set( "g_flRoughness", 0.6f );
		material.Set( "g_flMetalness", 0f );
		return material;
	}
}
