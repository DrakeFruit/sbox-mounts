using SourceEngine2;

namespace ArtifactFoundry;

sealed class Mount : GameMount
{
	public override string Ident => "artifactfoundry";
	public override string Title => "Artifact Foundry";
	public override long? SteamAppId => 1269260;
	protected override string ContentPath => "game/dcg/pak01_dir.vpk";

	protected override string ResolveShader( string shader ) => shader == "glass.vfx" ? "shaders/artifact/glass.shader" : base.ResolveShader( shader );

	protected override bool IncludeMap( string name ) => name is "artifact_board" or "dcg_world" or "dcg_single_lane_world";
}
