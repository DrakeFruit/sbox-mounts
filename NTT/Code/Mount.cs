namespace NTT;

public sealed class SkywalkerMount : BaseGameMount
{
	const long AppId = 920210;
	static readonly string[] DlcArchives =
	[
		"CP_1STPARTYPURCHASE.DAT",
		"CP_20THANNIVERSARY.DAT",
		"CP_ANDOR.DAT",
		"CP_BADBATCH.DAT",
		"CP_BOOKOFBOBAFETT.DAT",
		"CP_CLONEWARS.DAT",
		"CP_HOLIDAY.DAT",
		"CP_MANDALORIAN1.DAT",
		"CP_MANDALORIAN2.DAT",
		"CP_OBIWANKENOBI.DAT",
		"CP_REBELS.DAT",
		"CP_ROGUEONE.DAT",
		"CP_SOLOSTORY.DAT",
		"CP_STORMTROOPER.DAT"
	];

	BaseFileSystem files;

	public override string Ident => "skywalkersaga";
	public override string Title => "LEGO Star Wars: The Skywalker Saga";
	public override long? SteamAppId => AppId;

	protected override void Initialize( InitializeContext context )
	{
		files = context.GetFileSystem( AppId );
		IsInstalled = files?.FileExists( "GAME.DAT" ) == true;
	}

	protected override void Shutdown()
	{
		files = null;
		base.Shutdown();
	}

	protected override Task Mount( MountContext context )
	{
		if ( files is null ) return Task.CompletedTask;

		var paths = new List<string> { "GAME.DAT" };
		for ( int i = 0; i <= 6; i++ )
			paths.Add( $"GAME{i}.DAT" );
		paths.AddRange( DlcArchives );

		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var archivePath in paths )
		{
			if ( !files.FileExists( archivePath ) ) continue;

			var archive = NTTArchive.Open( archivePath, () => files.OpenRead( archivePath ) );
			foreach ( var asset in archive.Models )
			{
				var name = Path.ChangeExtension( asset.Name.Replace( '\\', '/' ), null );
				if ( name.StartsWith( "assets/", StringComparison.OrdinalIgnoreCase ) )
					name = name["assets/".Length..];
				var path = name;
				if ( !seen.Add( path ) ) continue;
				context.Add( ResourceType.Model, path, new NTTModelLoader( archive, asset ) );
			}
		}

		IsMounted = true;
		return Task.CompletedTask;
	}
}
