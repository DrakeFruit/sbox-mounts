using Sandbox;
using System.Collections.Generic;

namespace SourceEngine2.Underlords;

sealed partial class GameMount
{
	protected override string ResolveMapEntity( string name ) =>
		name is "info_player_start_goodguys" or "info_player_start_badguys" ? "info_player_start" : name;

	internal override void CreateMapEntities( GameObject world, IReadOnlyList<MapLoader.ObjectEntry> entities, List<MapLoader.ObjectEntry> starts )
	{
		base.CreateMapEntities( world, entities, starts );
		foreach ( var entity in entities )
		{
			if ( entity.TypeName != "env_global_light" ) continue;
			var color = entity.GetValue( "ao_gradient_bottom_color", Color.White );
			if ( color != Color.White ) world.AddComponent<HeightGradient>().BottomColor = color;
			break;
		}
	}
}
