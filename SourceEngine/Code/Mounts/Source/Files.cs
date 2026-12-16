using System;
using System.Globalization;
using System.Threading;

namespace Source1;

public abstract partial class SourceGameMount
{
	// Share one filesystem reference across a loose source.
	private sealed class LooseFiles( BaseFileSystem fs, IEnumerable<string> paths ) : IContentArchive
	{
		public IEnumerable<string> GetFilePaths() => paths;
		public Stream OpenFile( string path ) => fs.OpenRead( path );
		public void Dispose() { } // The mount host owns the filesystem.
	}

	internal readonly record struct SourceFile( string Filename, IContentArchive Package, int ArchiveEntry = -1 )
	{
		public Stream Open() => Package.OpenFile( Filename );
		public string ReadText()
		{
			using var reader = new StreamReader( Open() );
			return reader.ReadToEnd();
		}

		public Stream OpenHeader( int length ) => Package.OpenFileHeader( Filename, length );
	}

	/// <summary>
	/// A directory or archive in <paramref name="FileSystem"/>. Paths are relative to the filesystem root
	/// and use '/' separators; the root directory itself is "".
	/// <paramref name="Replaces"/> selects files of an archive that take the place of an earlier source's file
	/// at the same path, and are left out where there is none.
	/// </summary>
	internal readonly record struct ContentSource( BaseFileSystem FileSystem, string Path, bool IsArchive, bool Recursive = true,
		string Prefix = "", IReadOnlyList<string> Files = null, Func<string, bool> Include = null, Func<string, bool> Replaces = null );

	private protected virtual string ArchiveRoot => "";

	private static bool IsArchive( string path ) => path.EndsWith( ".vpk", StringComparison.OrdinalIgnoreCase )
		|| path.EndsWith( ".gma", StringComparison.OrdinalIgnoreCase );

	private static string CombinePath( string directory, string name ) => directory.Length == 0 ? name : $"{directory}/{name}";

	private IEnumerable<string> EnumerateContentFiles( BaseFileSystem fs, string directory, bool recursive )
	{
		try
		{
			return fs.FindFile( directory, recursive: recursive ).Select( name => CombinePath( directory, name ) ).ToArray();
		}
		catch ( ArgumentException e ) when ( e.ParamName == "path" )
		{
			// Zio rejects some physical filenames before FindFile returns any results.
			// Retry one directory at a time so a bad name cannot discard an entire content tree.
			if ( recursive )
			{
				var files = EnumerateContentFiles( fs, directory, false ).ToList();
				try
				{
					foreach ( var child in fs.FindDirectory( directory ) )
						files.AddRange( EnumerateContentFiles( fs, CombinePath( directory, child ), true ) );
				}
				catch ( Exception childError ) when ( childError is ArgumentException { ParamName: "path" } or IOException or UnauthorizedAccessException )
				{
					Log.Warning( $"{directory}: could not enumerate child directories: {childError.Message}" );
				}
				return files;
			}
			Log.Warning( $"{directory}: could not enumerate loose files: {e.Message}" );
			return [];
		}
		catch ( Exception e ) when ( e is IOException or UnauthorizedAccessException )
		{
			Log.Trace( $"{directory}: content directory was not indexed: {e.Message}" );
			return [];
		}
	}

	private protected virtual bool IncludeContentDirectory( string folder ) => true;

	internal IEnumerable<ContentSource> ScanContent( BaseFileSystem fs )
	{
		var primary = ContentDirectory;
		var sources = new List<ContentSource>();
		foreach ( var folder in fs.FindDirectory( "" )
			.Where( IncludeContentDirectory )
			.OrderBy( path => !path.Equals( primary, StringComparison.OrdinalIgnoreCase ) )
			.ThenBy( path => path, StringComparer.OrdinalIgnoreCase ) )
		{
			var name = Path.GetFileName( folder );
			// Asset folders at the installation root are not separate game/content roots.
			var prefix = name.ToLowerInvariant() is "materials" or "models" or "sound" or "scripts" or "maps" ? $"{name}/" : "";
			sources.Add( new( fs, folder, false, Prefix: prefix ) );
		}
		sources.Add( new( fs, "", false, false ) );

		// Walk each directory once; keep loose paths while collecting archive precedence.
		var archives = new List<string>();
		for ( var i = 0; i < sources.Count; i++ )
		{
			var source = sources[i];
			var loose = new List<string>();
			foreach ( var path in EnumerateContentFiles( fs, source.Path, source.Recursive ) )
			{
				if ( IsArchive( path ) ) archives.Add( path );
				else loose.Add( path );
			}
			sources[i] = source with { Files = loose };
		}

		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var path in archives
			.OrderBy( path => !path.StartsWith( primary + "/", StringComparison.OrdinalIgnoreCase ) )
			.ThenBy( path => !path.EndsWith( ".gma", StringComparison.OrdinalIgnoreCase ) )
			.ThenBy( path => path, StringComparer.OrdinalIgnoreCase ) )
		{
			var archive = ResolveArchive( fs, path );
			if ( archive is not null && seen.Add( archive ) )
				yield return new( fs, archive, true );
		}
		foreach ( var source in sources )
			yield return source;
	}

	private static string ResolveArchive( BaseFileSystem fs, string path )
	{
		if ( path.EndsWith( ".gma", StringComparison.OrdinalIgnoreCase ) )
			return path;
		var stem = Path.GetFileNameWithoutExtension( path );
		var separator = stem.LastIndexOf( '_' );
		if ( separator >= 0 && stem.Length - separator == 4
			&& int.TryParse( stem.AsSpan( separator + 1 ), NumberStyles.None, CultureInfo.InvariantCulture, out _ )
			&& fs.FileExists( path[..(path.LastIndexOf( '/' ) + 1)] + stem[..separator] + "_dir.vpk" ) )
			return null;
		var directoryArchive = path[..^4] + "_dir.vpk";
		return !path.EndsWith( "_dir.vpk", StringComparison.OrdinalIgnoreCase ) && fs.FileExists( directoryArchive )
			? directoryArchive : path;
	}

	// Most paths exactly match a VPK entry. Reference its name by index across mounts.
	// Aliases, loose files and other archive formats retain their original spelling.
	private sealed class FileTable : PathTable<SourceFile>
	{
		private readonly int[] sources;
		private readonly SourceFile[] files;
		private readonly int[] names;
		private readonly string[] other;
		private string[] initial;

		public FileTable( Dictionary<string, SourceFile> directory ) : this( directory, directory.Keys.ToArray() ) { }

		private FileTable( Dictionary<string, SourceFile> directory, string[] keys ) : base( keys )
		{
			initial = keys;
			sources = new int[Count];
			var packages = new Dictionary<IContentArchive, int>( ReferenceEqualityComparer.Instance );
			var entries = new List<SourceFile>();
			// For VPK mounts, negative name IDs select the remaining plain strings.
			// Other mounts can use the original key array directly.
			if ( directory.Values.Any( file => file.ArchiveEntry >= 0 ) ) names = new int[Count];
			var paths = new List<string>();
			int i = 0;
			foreach ( var (path, file) in directory )
			{
				if ( path != file.Filename )
				{
					sources[i] = entries.Count;
					entries.Add( file );
				}
				else
				{
					if ( !packages.TryGetValue( file.Package, out var id ) )
					{
						packages[file.Package] = id = entries.Count;
						entries.Add( new( null, file.Package ) );
					}
					sources[i] = id;
				}

				if ( names is not null )
				{
					if ( file.ArchiveEntry >= 0 && path == file.Filename )
						names[i] = file.ArchiveEntry;
					else
					{
						names[i] = ~paths.Count;
						paths.Add( path );
					}
				}
				i++;
			}

			files = entries.ToArray();
			other = paths.ToArray();
		}

		public void FinishRegistration()
		{
			if ( names is not null ) initial = null;
		}

		private VpkArchive Archive( int index ) => (VpkArchive)files[sources[index]].Package;

		internal override bool Matches( int index, ReadOnlySpan<char> path )
		{
			if ( initial is { } keys ) return path.Equals( keys[index], StringComparison.OrdinalIgnoreCase );
			int id = names[index];
			return id < 0 ? path.Equals( other[~id], StringComparison.OrdinalIgnoreCase ) : Archive( index ).Matches( id, path );
		}

		internal override string KeyAt( int index )
		{
			if ( initial is { } keys ) return keys[index];
			int id = names[index];
			return id < 0 ? other[~id] : Archive( index ).NameAt( id );
		}

		public string FindName( ReadOnlySpan<char> path )
		{
			int index = IndexOf( path );
			if ( index < 0 ) return null;
			if ( names is null || names[index] < 0 ) return KeyAt( index );
			return Archive( index ).LoaderName( names[index], initial?[index] );
		}

		protected override SourceFile ValueAt( int index, string key )
		{
			var file = files[sources[index]];
			if ( file.Filename is not null ) return file;
			var path = initial is null && names[index] >= 0 ? Archive( index ).NameAt( names[index], key ) : KeyAt( index );
			return new SourceFile( path, file.Package );
		}
	}

	private sealed class FileIndex( Dictionary<string, ResourceFactory> types = null ) : IDisposable
	{
		private readonly Dictionary<string, ResourceFactory>.AlternateLookup<ReadOnlySpan<char>> extensions = (types ?? FileTypes).GetAlternateLookup<ReadOnlySpan<char>>();
		private int references = 1;
		public readonly object Scope = new();
		public readonly List<IContentArchive> Packages = [];
		public Dictionary<string, SourceFile> Pending { get; private set; } = new( StringComparer.OrdinalIgnoreCase );
		public FileTable Directory { get; private set; }
		public IReadOnlyDictionary<string, SourceFile> Files => Directory is null ? Pending : Directory;

		public void Seal()
		{
			Directory = new FileTable( Pending );
			Pending = null;
		}

		public readonly Dictionary<string, BspPakArchive> MapPaks = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, string> ContentParents = new( StringComparer.OrdinalIgnoreCase );
		public readonly HashSet<string> SoundscapeRoots = new( StringComparer.OrdinalIgnoreCase );
		public readonly HashSet<string> PackedAudioRoots = new( StringComparer.OrdinalIgnoreCase );
		public readonly List<(string Path, string Root)> MapDecals = [];
		public readonly List<(string Path, ResourceFactory Factory)> Resources = [];
		public BspFormat MapFormat { get; init; } = BspFormat.Default;
		public readonly List<string> Errors = [];
		public readonly HashSet<string> FemaleActors = new( StringComparer.OrdinalIgnoreCase );
		public SoundMix SoundMix;
		public SourceSceneSounds Scenes;
		public readonly Dictionary<string, FaceScene> FaceScenes = new( StringComparer.OrdinalIgnoreCase );
		public readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Dictionary<string, string>>> Captions = new();
		public readonly Dictionary<string, List<SourceFile>> CaptionFiles = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, SourceSurfaceDefinition> Surfaces = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, SourceSoundDefinition> SurfaceSounds = new( StringComparer.OrdinalIgnoreCase );
		public readonly System.Collections.Concurrent.ConcurrentDictionary<string, Dictionary<string, WeakReference<MdlFile.AnimationFile>>> AnimationFiles = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, SourceModelWeaponData> WeaponClasses = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, List<SourceModelWeaponData>> Weapons = new( StringComparer.OrdinalIgnoreCase );
		public SourceDecalLibrary Decals = new();
		public readonly Dictionary<string, SourceDecalMaterial> DecalMaterials = new( StringComparer.OrdinalIgnoreCase );
		public SourcePropData PropData;
		public readonly List<string> PropDataScripts = [];
		public readonly Dictionary<string, Lazy<SourceMaterial>> MaterialSources = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, Lazy<SourceTexture>> TextureSources = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<Material, SourceMaterialVariant> MaterialVariants = new( ReferenceEqualityComparer.Instance );
		public readonly Dictionary<string, MapImportEntry> MapImports = new( StringComparer.OrdinalIgnoreCase );
		public Texture CameraRenderTarget;

		public readonly List<SourceFile> TalkerManifests = [];

		public SourceFile? FindPackedFile( string path )
		{
			path = path.Replace( '\\', '/' );
			var split = path.LastIndexOf( '/' ) + 1;
			if ( split == 0 || !MapPaks.TryGetValue( path[..split], out var pak ) ) return null;
			var name = path[split..];
			return pak.Contains( name ) ? new SourceFile( name, pak ) : null;
		}

		public bool Add( string path, SourceFile file )
		{
			// Caption dictionaries overlay tokens, unlike ordinary files: DLC catalogs
			// contain only their new lines and must not hide the base game's dialogue.
			if ( (path.StartsWith( "resource/subtitles_", StringComparison.OrdinalIgnoreCase )
				|| path.StartsWith( "resource/closecaption_", StringComparison.OrdinalIgnoreCase ))
				&& (path.EndsWith( ".dat", StringComparison.OrdinalIgnoreCase ) || path.EndsWith( ".txt", StringComparison.OrdinalIgnoreCase )) )
			{
				if ( !CaptionFiles.TryGetValue( path, out var captions ) ) CaptionFiles[path] = captions = [];
				captions.Add( file );
			}
			if ( path.Equals( "scripts/talker/response_rules.txt", StringComparison.OrdinalIgnoreCase ) )
				TalkerManifests.Add( file );
			if ( !Pending.TryAdd( path, file ) )
				return false;

			if ( path.StartsWith( "scripts/propdata/", StringComparison.OrdinalIgnoreCase )
				&& path.EndsWith( ".txt", StringComparison.OrdinalIgnoreCase ) )
				PropDataScripts.Add( path );

			var extension = Path.GetExtension( path.AsSpan() );
			if ( extensions.TryGetValue( extension, out var resource ) )
			{
				if ( extension.Equals( ".raw", StringComparison.OrdinalIgnoreCase ) )
				{
					try
					{
						using var stream = Files[path].OpenHeader( SourceColorLookup.DataLength + 1 );
						if ( stream.Length != SourceColorLookup.DataLength )
							return true;
					}
					catch ( Exception e ) when ( e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException )
					{
						Errors.Add( $"{path}: color-correction texture was not registered: {e.Message}" );
						return true;
					}
				}
				Resources.Add( (path, resource) );
			}
			return true;
		}

		public void RemoveUnavailableModels()
		{
			Resources.RemoveAll( resource =>
			{
				if ( resource.Factory.Type != ResourceType.Model )
					return false;
				var vvdPath = Path.ChangeExtension( resource.Path, ".vvd" );
				var vtxPath = Path.ChangeExtension( resource.Path, ".dx90.vtx" );
				var hasVertices = Files.ContainsKey( vvdPath );
				var hasIndices = Files.ContainsKey( vtxPath ) || Files.ContainsKey( Path.ChangeExtension( resource.Path, ".vtx" ) );
				return !(hasVertices && hasIndices) && !Files.ContainsKey( Path.ChangeExtension( resource.Path, ".phy" ) );
			} );
		}

		public void Retain() => Interlocked.Increment( ref references );

		public void Dispose()
		{
			if ( Interlocked.Decrement( ref references ) != 0 )
				return;
			foreach ( var source in TextureSources.Values )
				if ( source.IsValueCreated ) source.Value.Dispose();
			foreach ( var source in MaterialSources.Values )
				if ( source.IsValueCreated ) source.Value.Dispose();
			TextureSources.Clear();
			MaterialSources.Clear();
			MaterialVariants.Clear();
			CameraRenderTarget?.Dispose();
			foreach ( var package in Packages )
				package.Dispose();
			Packages.Clear();
		}
	}

	private void IndexSources( FileIndex files, IEnumerable<ContentSource> sources )
	{
		foreach ( var source in sources )
		{
			if ( source.IsArchive )
			{
				IContentArchive indexed;
				IContentArchive package = null;
				try
				{
					package = source.Path.EndsWith( ".gma", StringComparison.OrdinalIgnoreCase ) ? new GmaArchive( source.FileSystem, source.Path )
						: RespawnVpkArchive.IsRespawnDirectory( source.FileSystem, source.Path ) ? new RespawnVpkArchive( source.FileSystem, source.Path )
						: new VpkArchive( source.FileSystem, source.Path );
					files.Packages.Add( package );
					indexed = package;
					package = null;
				}
				catch ( Exception e ) when ( e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException )
				{
					var error = $"{source.Path}: archive was not indexed: {e.Message}";
					files.Errors.Add( error );
					Log.Trace( error );
					continue;
				}
				finally
				{
					package?.Dispose();
				}
				// VPK enumeration follows directory order, including paths skipped by filters.
				int ordinal = 0;
				foreach ( var path in indexed.GetFilePaths() )
				{
					int entry = indexed is VpkArchive ? ordinal++ : -1;
					if ( !path.StartsWith( ArchiveRoot, StringComparison.OrdinalIgnoreCase ) ) continue;
					var virtualPath = path[ArchiveRoot.Length..];
					if ( source.Include?.Invoke( virtualPath ) == false )
						continue;
					if ( source.Replaces?.Invoke( virtualPath ) != true )
						files.Add( virtualPath, new SourceFile( path, indexed, entry ) );
					else if ( files.Files.ContainsKey( virtualPath ) )
						files.Pending[virtualPath] = new SourceFile( path, indexed, entry );
				}
				continue;
			}

			var loose = new LooseFiles( source.FileSystem, source.Files ?? EnumerateContentFiles( source.FileSystem, source.Path, source.Recursive ) );
			foreach ( var path in loose.GetFilePaths() )
			{
				if ( IsArchive( path ) )
					continue;
				var virtualPath = source.Prefix + (source.Path.Length == 0 ? path : path[(source.Path.Length + 1)..]);
				if ( source.Include?.Invoke( virtualPath ) == false )
					continue;
				if ( !files.Add( virtualPath, new SourceFile( path, loose ) ) )
					Log.Trace( $"{path}: '{virtualPath}' was not indexed because an earlier content source takes precedence." );
			}
		}
	}

	internal Stream OpenContentFile( string filename )
		=> OpenContentFile( filename, "" );

	internal Stream OpenContentFile( string filename, string contentRoot )
	{
		if ( TryOpenContentFile( filename, contentRoot, out var stream ) )
			return stream;
		throw new FileNotFoundException( $"File '{filename}' not found in {Title} content.", filename );
	}

	internal Texture GetCameraRenderTarget()
	{
		lock ( indexLock )
		{
			if ( index.CameraRenderTarget is { } target )
				return target;
			var texture = Texture.CreateRenderTarget().WithSize( 256, 256 )
				.WithFormat( ImageFormat.RGBA8888 ).WithInitialColor( Color.Black )
				.Create( $"source1/{Ident}/_rt_camera" );
			if ( texture is null || !texture.IsValid || texture.IsError )
				throw new InvalidOperationException( $"Mount '{Ident}' could not create its camera render target." );
			return index.CameraRenderTarget = texture;
		}
	}
	internal byte[] GetFileBytes( string filename )
	{
		using var stream = OpenContentFile( filename );
		var bytes = new byte[checked((int)stream.Length)];
		stream.ReadExactly( bytes );
		return bytes;
	}

	internal bool TryOpenContentFile( string filename, out Stream stream )
		=> TryOpenContentFile( filename, "", out stream );

	internal bool TryOpenContentFile( string filename, string contentRoot, out Stream stream )
	{
		ArgumentException.ThrowIfNullOrWhiteSpace( filename );
		var files = AcquireIndex();
		try
		{
			var path = FindContentFile( files, filename, contentRoot );
			var source = path is null ? files.FindPackedFile( filename ) : files.Files[path];
			if ( source is null )
			{
				stream = null;
				return false;
			}
			stream = new ContentStream( source.Value, files );
			files = null;
			return true;
		}
		finally
		{
			files?.Dispose();
		}
	}

	private static Stream OpenContentFile( FileIndex files, string filename, string contentRoot = "" ) =>
		files.Files[ResolveContentFile( files, filename, contentRoot )].Open();

	private sealed class ContentStream( SourceFile source, FileIndex files ) : Stream
	{
		private readonly Stream stream = source.Open();
		private FileIndex snapshot = files;
		public override bool CanRead => stream.CanRead;
		public override bool CanSeek => stream.CanSeek;
		public override bool CanWrite => false;
		public override long Length => stream.Length;
		public override long Position { get => stream.Position; set => stream.Position = value; }
		public override int Read( byte[] buffer, int offset, int count ) => stream.Read( buffer, offset, count );
		public override int Read( Span<byte> buffer ) => stream.Read( buffer );
		public override int ReadByte() => stream.ReadByte();
		public override long Seek( long offset, SeekOrigin origin ) => stream.Seek( offset, origin );
		public override void Flush() => stream.Flush();
		public override void SetLength( long value ) => throw new NotSupportedException();
		public override void Write( byte[] buffer, int offset, int count ) => throw new NotSupportedException();

		protected override void Dispose( bool disposing )
		{
			if ( disposing && Interlocked.Exchange( ref snapshot, null ) is { } owner )
			{
				try
				{
					stream.Dispose();
				}
				finally
				{
					owner.Dispose();
				}
			}
			base.Dispose( disposing );
		}
	}
}
