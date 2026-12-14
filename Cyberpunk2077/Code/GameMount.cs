namespace Cyberpunk2077;

public sealed partial class GameMount : BaseGameMount
{
	const long AppId = 1091500;

	// Phantom Liberty's archives override the base game's
	static readonly string[] ArchiveDirectories = ["archive/pc/content", "archive/pc/ep1"];

	internal const string MountIdent = "cyberpunk2077";

	public override string Ident => MountIdent;
	public override string Title => "Cyberpunk 2077";
	public override long? SteamAppId => AppId;

	internal BaseFileSystem FileSystem { get; private set; }

	internal ArchiveSet Archives { get; private set; }

	internal IReadOnlyDictionary<string, SoundCue> SoundEvents { get; set; } = new Dictionary<string, SoundCue>();

	protected override void Initialize( InitializeContext context )
	{
		FileSystem = context.IsAppInstalled( AppId ) ? context.GetFileSystem( AppId ) : null;
		IsInstalled = FileSystem?.DirectoryExists( ArchiveDirectories[0] ) == true;
	}

	protected override Task Mount( MountContext context )
	{
		if ( FileSystem is null )
		{
			context.AddError( "Cyberpunk 2077's install folder isn't available." );
			return Task.CompletedTask;
		}

		ClearAssetCache();

		var archives = ArchiveDirectories
			.Where( FileSystem.DirectoryExists )
			.SelectMany( dir => FileSystem.FindFile( dir, "*.archive" ).Order( StringComparer.OrdinalIgnoreCase ).Select( file => $"{dir}/{file}" ) );

		var errors = new List<string>();
		Archives = ArchiveSet.Open( FileSystem, archives, errors.Add );

		foreach ( var error in errors )
			context.AddError( error );

		if ( Archives.Count == 0 )
		{
			context.AddError( "No Cyberpunk 2077 archives could be read." );
			return Task.CompletedTask;
		}

		RegisterResources( context );

		IsMounted = true;
		return Task.CompletedTask;
	}

	protected override void Shutdown()
	{
		var archives = Archives;
		Archives = null;
		SoundEvents = new Dictionary<string, SoundCue>();
		ClearTweakDb();

		// A shutdown that throws leaves the mount registered, and every later mount fails with "Already exists" until
		// the editor restarts: freeing the caches can fail when it lands mid-render (a code reload's)
		try
		{
			ClearAssetCache();
		}
		catch ( Exception e )
		{
			Log.Warning( e, "Couldn't free Cyberpunk 2077's converted assets while shutting down" );
		}

		archives?.Dispose();
	}
}
