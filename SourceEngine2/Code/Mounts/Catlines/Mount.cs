using Sandbox.Mounting;

namespace Catlines;

public sealed class Mount : Source2Mount
{
	public override string Ident => "catlines";
	public override string Title => "CATLINES";
	public override long? SteamAppId => 5300870;
	protected override string ContentPath => "assets";
}
