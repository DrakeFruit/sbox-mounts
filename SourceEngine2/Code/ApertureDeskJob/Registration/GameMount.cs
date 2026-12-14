namespace SourceEngine2.ApertureDeskJob;

sealed class GameMount : Base.GameMount
{
	public override string Ident => "deskjob";
	public override string Title => "Aperture Desk Job";
	public override long? SteamAppId => 1902490;
	protected override string ContentPath => "game/steampal/pak01_dir.vpk";

	internal override string ResolveShader( string shader ) => shader == "steampal_2way_blend_mask.vfx"
		? "shaders/deskjob/blend_mask.shader" : base.ResolveShader( shader );
}
