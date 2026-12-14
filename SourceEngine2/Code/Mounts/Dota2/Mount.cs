using Sandbox;
using SourceEngine2;
using System;
using System.IO;

namespace Dota2;

sealed class Mount : GameMount
{
	public override string Ident => "dota2";
	public override string Title => "Dota 2";
	public override long? SteamAppId => 570;
	protected override string ContentPath => "game/dota/pak01_dir.vpk";

	protected override bool IncludeMap( string name ) => name.StartsWith( "dota" ) && name is not ("dota_loadout" or "dota_sfm");

	// Terrain variants replace the world nodes but share the base map's collision.
	protected override string GetMapDependencyArchive( string name, string worldFolder ) =>
		name != "dota" && worldFolder == "maps/dota" ? "game/dota/maps/dota.vpk" : null;

	protected override string ResolveMapEntity( string name ) => name switch
	{
		"info_player_start_goodguys" or "info_player_start_badguys" => "info_player_start",
		"ent_dota_tree" or "ent_dota_shop" or "ent_dota_fountain" or "ent_dota_halloffame" or "ent_dota_neutral_item_stash"
			or "npc_dota_tower" or "npc_dota_barracks" or "npc_dota_fort" or "npc_dota_building" or "npc_dota_lantern"
			or "npc_dota_lotus_pool" or "npc_dota_watch_tower" or "npc_dota_xp_fountain" or "npc_dota_unit_twin_gate"
			or "dota_prop_customtexture" or "prop_dynamic_client_fadeout" => "prop_dynamic",
		_ => name
	};

	protected override void ApplyBodyGroups( ModelRenderer renderer, MapLoader.ObjectEntry entity )
	{
		// Standing trees select the first model after the empty choice. Some terrain
		// variants leave body blank. The separate stump group stays at its default.
		if ( entity.TypeName == "ent_dota_tree" )
		{
			var body = entity.GetValue( "body", 1 );
			if ( renderer.Model.Parts.Get( "default" ) is { } part && (uint)body < part.Choices.Count )
				renderer.SetBodyGroup( part.Index, body );
		}

		base.ApplyBodyGroups( renderer, entity );
	}

	protected override string[] GetMaterialFallbacks( string modelPath, string path )
	{
		string BesideModel() => "materials/" + modelPath[..(modelPath.LastIndexOf( '/' ) + 1)] + Path.GetFileName( path );
		if ( !path.Contains( '/' ) )
			return [BesideModel()];

		const string cogliacci = "materials/models/items/ringmaster/cogliacci/";
		if ( path.StartsWith( cogliacci + "wheel/", StringComparison.OrdinalIgnoreCase ) )
			return [cogliacci + "pve/" + path[cogliacci.Length..]];

		if ( path.StartsWith( "models/heroes_staging/", StringComparison.OrdinalIgnoreCase ) )
			return ["models/heroes/" + path["models/heroes_staging/".Length..]];

		const string staging = "materials/models/heroes_staging/";
		if ( !path.StartsWith( staging, StringComparison.OrdinalIgnoreCase ) ) return [];
		var relative = path[staging.Length..];
		var hero = "materials/models/heroes/" + relative;
		return relative.StartsWith( "items/", StringComparison.OrdinalIgnoreCase )
			? [hero, "materials/models/" + relative, BesideModel()]
			: [hero, BesideModel()];
	}

	protected override void ConfigureMaterial( Material material, string shader )
	{
		if ( shader is "water_dota.vfx" or "ice_surface_dota.vfx" )
			material.Attributes.Set( "bWantsFBCopyTexture", 1 );
	}

	protected override string ResolveShader( string shader ) => shader switch
	{
		"water_dota.vfx" => "shaders/dota/water.shader",
		"ice_surface_dota.vfx" => "shaders/dota/ice_surface.shader",
		"black.vfx" => "shaders/cs2/black_unlit.shader",
		"spring_meteor.vfx" => "shaders/dota/spring_meteor.shader",
		"stickers.vfx" => "shaders/dota/sticker.shader",
		"ui.vfx" => "shaders/unlit.shader",
		_ => base.ResolveShader( shader )
	};
}
