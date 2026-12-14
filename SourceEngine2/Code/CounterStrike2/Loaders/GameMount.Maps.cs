using Sandbox;
using System.Collections.Generic;

namespace SourceEngine2.CounterStrike2;

sealed partial class GameMount
{
	// CS2 positions its sky camera relative to the world origin, even when the reference is offset.
	protected override Vector3 SkyboxOrigin( MapLoader.ObjectEntry reference ) => Vector3.Zero;

	protected override bool ClampToWhite => true;

	protected override string ResolveMapEntity( string name ) => name switch
	{
		"info_player_counterterrorist" or "info_player_terrorist" => "info_player_start",
		"prop_physics_multiplayer" => "prop_physics",
		_ => name
	};

	internal override void CreateMapEntities( GameObject world, IReadOnlyList<MapLoader.ObjectEntry> entities, List<MapLoader.ObjectEntry> starts )
	{
		base.CreateMapEntities( world, entities, starts );
		foreach ( var entity in entities )
		{
			if ( entity.TypeName == "path_particle_rope_clientside" && !entity.GetValue<bool>( "startdisabled" ) )
				StaticParticleCable.Create( world, entity );
		}
	}
}
