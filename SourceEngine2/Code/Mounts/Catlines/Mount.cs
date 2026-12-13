using Sandbox.Mounting;
using SourceEngine2;

namespace Catlines;

public sealed class Mount : GameMount
{
	public override string Ident => "catlines";
	public override string Title => "CATLINES";
	public override long? SteamAppId => 5300870;
	protected override string ContentPath => "assets";

	protected override string ResolveShader( string shader ) => shader;

	// CATLINES can reference common s&box materials and textures outside its assets folder.
	protected override string MissingDependency( string path, ResourceType type ) =>
		type is ResourceType.Material or ResourceType.Texture ? path : null;
}
