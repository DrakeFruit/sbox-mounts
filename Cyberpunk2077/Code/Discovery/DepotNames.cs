using System.Collections.Concurrent;
using System.Diagnostics;
using Cyberpunk2077.Red;

namespace Cyberpunk2077;

// Archives store only path hashes, so names come from paths the game mentions: fixed roots, path literals in
// shipped scripts/TweakDB (and REDmod sources), then a breadth-first crawl over CR2W import tables, then the import
// table of every remaining file, which also names what only the world's streaming sectors reference.
// Each file is read once, and only its head is read for the import table.
internal static class DepotNames
{
	static readonly string[] Roots =
	[
		@"base\quest\cyberpunk2077.quest",
		@"base\gameplay\factories\vehicles\vehicles.csv",
		@"base\gameplay\factories\items\clothing.csv",
		@"base\gameplay\factories\items\items.csv",
		@"base\gameplay\factories\items\cyberware.csv",
		@"base\gameplay\factories\items\consumables.csv",
		@"base\gameplay\factories\items\weapons\weapons.csv",
		@"base\characters\entities\player\player_ma_fpp.ent",
		@"base\characters\entities\player\player_wa_fpp.ent",
		@"base\characters\entities\player\player_ma_tpp.ent",
		@"base\characters\entities\player\player_wa_tpp.ent",
		@"base\characters\entities\player\player_ma_tpp_cutscene.ent",
		@"base\characters\entities\player\player_wa_tpp_cutscene.ent",
	];

	static readonly string[] SeedFiles = ["r6/cache/final.redscripts", "r6/cache/tweakdb.bin"];
	static readonly string[] SeedDirectories = ["engine/config", "tools/redmod/tweaks", "tools/redmod/scripts"];

	static readonly HashSet<string> Descend = new( StringComparer.Ordinal )
	{
		".quest", ".questphase", ".scene",
		".ent", ".app", ".mesh", ".morphtarget", ".cfoliage", ".physicalscene",
		".mi", ".mt", ".remt", ".mlsetup", ".mltemplate",
		".effect", ".particle",
		".csv", ".json",
	};

	static readonly HashSet<string> ScanContents = new( StringComparer.Ordinal ) { ".csv", ".json" };

	// Data and sound files import nothing worth naming
	static readonly HashSet<string> Leaves = new( StringComparer.Ordinal ) { ".xbm", ".wem", ".bk2", ".mlmask", ".gidata" };

	// Kinds of file nothing here opens by name: not worth keeping tens of thousands of strings for
	static readonly HashSet<string> Unused = new( StringComparer.Ordinal ) { ".wem", ".json", ".gidata", ".streamingsector", ".streamingsector_inplace", ".envprobe", ".bk2" };

	readonly record struct Name( ulong Hash, string Path );

	public sealed record Result( IReadOnlyCollection<string> Paths, int Failures, string FirstFailure );

	public static Result Discover( GameMount mount )
	{
		var timer = Stopwatch.StartNew();
		var archives = mount.Archives;
		var known = new Dictionary<ulong, string>();
		var frontier = new List<string>();
		var failureLock = new object();
		var failures = 0;
		string firstFailure = null;

		void Accept( IEnumerable<Name> names )
		{
			foreach ( var name in names )
			{
				if ( known.TryAdd( name.Hash, name.Path ) && Descend.Contains( Extension( name.Path ) ) )
					frontier.Add( name.Path );
			}
		}

		void Fail( string path, Exception e )
		{
			lock ( failureLock )
			{
				failures++;
				firstFailure ??= $"{path}: {e.Message}";
			}
		}

		Accept( Existing( archives, Roots ) );

		var seedFiles = SeedFiles.Where( mount.FileSystem.FileExists )
			.Concat( SeedDirectories.Where( mount.FileSystem.DirectoryExists ).SelectMany( dir => mount.FileSystem.FindFile( dir, "*", true ).Select( file => $"{dir}/{file}" ) ) )
			.ToArray();

		var seeds = new List<Name>[seedFiles.Length];
		Sandbox.Utility.Parallel.For( 0, seedFiles.Length, i =>
		{
			try
			{
				var literals = new List<string>();
				PathLiterals.Find( mount.FileSystem.ReadAllBytes( seedFiles[i] ), literals );
				seeds[i] = Existing( archives, literals );
			}
			catch ( Exception e )
			{
				Fail( seedFiles[i], e );
			}
		} );

		foreach ( var names in seeds )
		{
			if ( names is not null ) Accept( names );
		}

		while ( frontier.Count > 0 )
		{
			var current = frontier.ToArray();
			var found = new List<Name>[current.Length];
			frontier.Clear();

			Sandbox.Utility.Parallel.For( 0, current.Length, i =>
			{
				try
				{
					found[i] = References( archives, current[i] );
				}
				catch ( Exception e )
				{
					Fail( current[i], e );
				}
			} );

			foreach ( var names in found )
			{
				if ( names is not null ) Accept( names );
			}
		}

		var crawled = known.Count;
		var crawlTime = timer.ElapsedMilliseconds;
		var scanned = NameImported( archives, known, Fail );

		Log.Info( $"Cyberpunk 2077: crawled {crawled} names in {crawlTime} ms, then {scanned} import tables for {known.Count - crawled} more in {timer.ElapsedMilliseconds - crawlTime} ms" );
		return new Result( known.Values, failures, firstFailure );
	}

	// Names everything referenced by files the crawl hasn't read, and returns how many that was
	static int NameImported( ArchiveSet archives, Dictionary<ulong, string> known, Action<string, Exception> fail )
	{
		var unread = archives.HashesInStorageOrder().Where( hash => !known.TryGetValue( hash, out var path ) || !(Descend.Contains( Extension( path ) ) || Leaves.Contains( Extension( path ) )) ).ToArray();
		var found = new ConcurrentDictionary<ulong, string>();

		Sandbox.Utility.Parallel.For( 0, unread.Length, i =>
		{
			try
			{
				foreach ( var import in Imports( archives, unread[i] ) )
				{
					var hash = ResourcePath.Hash( import.Path );
					if ( !known.ContainsKey( hash ) && archives.Contains( hash ) && !Unused.Contains( Extension( import.Path ) ) )
						found.TryAdd( hash, import.Path );
				}
			}
			catch ( InvalidDataException )
			{
				// Entries that only look like CR2W files
			}
			catch ( Exception e )
			{
				fail( $"0x{unread[i]:x16}", e );
			}
		} );

		foreach ( var (hash, path) in found )
			known.TryAdd( hash, path );

		return unread.Length;
	}

	static List<Name> References( ArchiveSet archives, string path )
	{
		var hash = ResourcePath.Hash( path );

		if ( ScanContents.Contains( Extension( path ) ) )
		{
			var file = archives.ReadSegment( hash, 0 );
			if ( file is null ) return null;

			var literals = new List<string>();
			PathLiterals.Find( file, literals );
			if ( file.AsSpan().StartsWith( "CR2W"u8 ) ) literals.AddRange( Cr2wFile.ReadImports( file ).Select( i => i.Path ) );

			return Existing( archives, literals );
		}

		return Existing( archives, Imports( archives, hash ).Select( i => i.Path ) );
	}

	static IReadOnlyList<RedImport> Imports( ArchiveSet archives, ulong hash )
	{
		// Sounds and videos are most of the archives' bytes, and are stored uncompressed: skip them without reading their heads
		if ( archives.PeekStored( hash, 4 ) is { } magic && !magic.AsSpan().SequenceEqual( "CR2W"u8 ) ) return [];

		var head = archives.ReadHead( hash );
		if ( head is null || !head.AsSpan().StartsWith( "CR2W"u8 ) ) return [];

		try
		{
			return Cr2wFile.ReadImports( head );
		}
		catch ( EndOfStreamException )
		{
			return Cr2wFile.ReadImports( archives.ReadSegment( hash, 0 ) );
		}
	}

	public static string Extension( string path )
	{
		var dot = path.LastIndexOf( '.' );
		return dot > path.LastIndexOf( '\\' ) ? path[dot..] : "";
	}

	static List<Name> Existing( ArchiveSet archives, IEnumerable<string> paths )
	{
		var names = new List<Name>();
		foreach ( var path in paths )
		{
			if ( string.IsNullOrWhiteSpace( path ) ) continue;

			var normalized = ResourcePath.Normalize( path );
			var hash = ResourcePath.Hash( normalized );
			if ( archives.Contains( hash ) ) names.Add( new Name( hash, normalized ) );
		}

		return names;
	}
}
