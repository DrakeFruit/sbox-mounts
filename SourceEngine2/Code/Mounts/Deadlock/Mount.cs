using SourceEngine2;

namespace Deadlock;

sealed class Mount : GameMount
{
	public override string Ident => "deadlock";
	public override string Title => "Deadlock";
	public override long? SteamAppId => 1422450;
	protected override string ContentPath => "game/citadel/pak01_dir.vpk";

	protected override bool IncludeMap( string name ) => name != "start";

	protected override string ResolveMapEntity( string name ) => name switch
	{
		"info_team_spawn" => "info_player_start",
		"citadel_prop_dynamic" => "prop_dynamic",
		_ => name
	};

	protected override string[] GetMaterialFallbacks( string modelPath, string path )
		=> path == "models/props_gameplay/shop/maya/models/props_gameplay/shop/maya/models/props_gameplay/shop/maya/models/props_gameplay/shop/materials/shop_sign.vmat"
			? ["models/props_gameplay/shop/materials/shop_sign.vmat"] : [];

	protected override string ResolveShader( string shader ) => shader switch
	{
		"environment_parallax_layered.vfx" => "shaders/deadlock/environment_parallax_layered.shader",
		"environment_simple.vfx" => "shaders/deadlock/environment_simple.shader",
		"citadel_overlay.vfx" => "shaders/deadlock/overlay.shader",
		"environment_layer.vfx" or "environment_blend.vfx" => "shaders/deadlock/environment_layer.shader",
		"pbr.vfx" => "shaders/deadlock/pbr.shader",
		"black_unlit.vfx" => "shaders/cs2/black_unlit.shader",
		_ => base.ResolveShader( shader )
	};
}
