using Sandbox;
using Sandbox.Mounting;
using System;
using System.IO;
using System.Threading.Tasks;

namespace UnrealEngine2.BioshockLegacy;

public sealed partial class GameMount : Base.GameMount
{
	public override string Ident => "bioshocklegacy";
	public override string Title => "BioShock: Legacy Edition";
	public override long? SteamAppId => 409710;
	protected override float UnitsToInches => 100f / (80f * 2.54f);

	// Localized map packages duplicate the map's content with localized sounds and text.
	protected override bool IncludePackage( string path )
	{
		if ( !path.EndsWith( ".bsm", StringComparison.OrdinalIgnoreCase ) ) return false;
		string name = Path.GetFileNameWithoutExtension( path );
		if ( name.Length < 4 || name[^4] != '_' ) return true;
		return name[^3..] is not ( "chn" or "cht" or "deu" or "esp" or "fra" or "int" or "ita" or "jpn" or "kor" );
	}

	protected override Task Mount( MountContext context )
	{
		AddPackages( context, "ContentBaked/pc/Maps", "*.bsm" );
		IsMounted = true;
		return Task.CompletedTask;
	}
}
