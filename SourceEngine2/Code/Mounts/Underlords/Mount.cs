using Sandbox;
using SourceEngine2;
using System.Collections.Generic;

namespace Underlords;

sealed class Mount : GameMount
{
	public override string Ident => "underlords";
	public override string Title => "Dota Underlords";
	public override long? SteamAppId => 1046930;
	protected override string ContentPath => "game/dac/pak01_dir.vpk";

	protected override bool IncludeMap( string name ) => name.StartsWith( "dac" ) && name is not ("dac_bc_underlord" or "dac_test" or "dac_dev");

	protected override string ResolveMapEntity( string name ) =>
		name is "info_player_start_goodguys" or "info_player_start_badguys" ? "info_player_start" : name;

	protected override void CreateMapEntities( GameObject world, IReadOnlyList<MapLoader.ObjectEntry> entities )
	{
		base.CreateMapEntities( world, entities );
		foreach ( var entity in entities )
		{
			if ( entity.TypeName != "env_global_light" ) continue;
			var color = entity.GetValue( "ao_gradient_bottom_color", Color.White );
			if ( color != Color.White ) world.AddComponent<HeightGradient>().BottomColor = color;
			break;
		}
	}

	protected override string ResolveShader( string shader ) => shader == "global_lit_underlord_fx.vfx"
		? "shaders/underlords/global_lit_fx.shader"
		: base.ResolveShader( shader );

	protected override void ConfigureMaterial( Material material, string shader )
	{
		// Underlords reuses Dota's AO switch for a world-space height gradient.
		if ( shader == "global_lit_simple.vfx" && material.GetFeature( "F_AO_MAP" ) != 0 )
		{
			material.SetFeature( "F_AO_MAP", 0 );
			material.SetFeature( "F_HEIGHT_GRADIENT", 1 );
			return;
		}

		// The Underlords terrain shader has no parallax mask, even on materials
		// that retained Dota's layer flags.
		if ( shader == "multiblend.vfx" )
		{
			for ( int layer = 0; layer < 4; layer++ )
			{
				var feature = $"F_PARALLAX_MAP_ON_{layer}";
				if ( material.GetFeature( feature ) != 0 ) material.SetFeature( feature, 0 );
			}
			return;
		}

		if ( shader != "hero_underlords.vfx" ) return;

		// Underlords binds the packed masks without Dota's feature switches.
		material.SetFeature( "F_MASKS_1", material.GetTexture( "Masks1" ) != null ? 1 : 0 );
		material.SetFeature( "F_MASKS_2", material.GetTexture( "Masks2" ) != null ? 1 : 0 );
		// Its diffuse warp has no 2D lookup texture for the Dota shader to sample.
		material.SetFeature( "F_DIFFUSE_WARP", 0 );
	}
}
