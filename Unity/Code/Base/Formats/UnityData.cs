namespace Unity;

/// <summary>Files are relative to the game's data directory. Keep handles only for files we actually use.</summary>
internal sealed class UnityData( BaseFileSystem root ) : IDisposable
{
	readonly Dictionary<string, SerializedFile> files = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, Stream> streams = new( StringComparer.OrdinalIgnoreCase );

	public SerializedFile File( string path )
	{
		if ( path.StartsWith( "Library/", StringComparison.OrdinalIgnoreCase ) ) path = $"Resources/{path[8..]}";
		lock ( files )
		{
			if ( files.TryGetValue( path, out var file ) ) return file;
			return files[path] = root.FileExists( path ) ? new( this, path ) : null;
		}
	}

	public Stream Open( string path )
	{
		lock ( streams )
		{
			if ( !streams.TryGetValue( path, out var stream ) )
				streams.Add( path, stream = root.OpenRead( path ) );
			return stream;
		}
	}

	public byte[] Read( string path, long offset, int size )
	{
		var stream = Open( Path.GetFileName( path ) );
		lock ( stream )
		{
			if ( offset < 0 || size < 0 || offset > stream.Length - size )
				throw new InvalidDataException( $"Invalid range in {path}." );
			var bytes = new byte[size];
			stream.Position = offset;
			stream.ReadExactly( bytes );
			return bytes;
		}
	}

	public void Dispose()
	{
		foreach ( var stream in streams.Values ) stream.Dispose();
	}
}
