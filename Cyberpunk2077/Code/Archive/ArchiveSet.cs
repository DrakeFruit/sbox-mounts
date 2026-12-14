namespace Cyberpunk2077;

// Later archives replace earlier entries. Reads are thread safe: an archive is opened again whenever a read finds all its streams busy.
internal sealed class ArchiveSet : IDisposable
{
	sealed class Source
	{
		public required string Path;
		public required RedArchive Index;

		public required int Number;

		public readonly Stack<Stream> Idle = [];
	}

	readonly record struct Location( Source Source, int Entry );

	public readonly record struct StoredSegment( int Archive, long Offset, int StoredSize, int Size );

	readonly BaseFileSystem _fileSystem;
	readonly List<Source> _sources = [];
	readonly Dictionary<ulong, Location> _files = [];
	bool _disposed;

	ArchiveSet( BaseFileSystem fileSystem ) => _fileSystem = fileSystem;

	public int Count => _files.Count;

	// Every file, in the order stored: reading them all then goes through each archive front to back
	public ulong[] HashesInStorageOrder() => _files
		.OrderBy( f => f.Value.Source.Number )
		.ThenBy( f => FirstOffset( f.Value ) )
		.Select( f => f.Key )
		.ToArray();

	static ulong FirstOffset( Location location )
	{
		var entry = location.Source.Index.Entries[location.Entry];
		return entry.SegmentStart == entry.SegmentEnd ? 0 : location.Source.Index.Segments[entry.SegmentStart].Offset;
	}

	public static ArchiveSet Open( BaseFileSystem fileSystem, IEnumerable<string> paths, Action<string> error )
	{
		var set = new ArchiveSet( fileSystem );

		foreach ( var path in paths )
		{
			Stream stream = null;
			try
			{
				stream = fileSystem.OpenRead( path );
				var source = new Source { Path = path, Index = RedArchive.Read( stream ), Number = set._sources.Count };
				source.Idle.Push( stream );
				set._sources.Add( source );

				var entries = source.Index.Entries;
				for ( var i = 0; i < entries.Length; i++ )
					set._files[entries[i].NameHash] = new Location( source, i );
			}
			catch ( Exception e ) when ( e is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException )
			{
				stream?.Dispose();
				error?.Invoke( $"Couldn't read {path}: {e.Message}" );
			}
		}

		return set;
	}

	public bool Contains( ulong hash ) => _files.ContainsKey( hash );

	public bool Contains( string depotPath ) => _files.ContainsKey( ResourcePath.Hash( depotPath ) );

	// Segment 0 is the file itself; for CR2W resources the rest are its buffers, in buffer table order
	public int SegmentCount( ulong hash )
	{
		if ( !_files.TryGetValue( hash, out var location ) ) return 0;

		var entry = location.Source.Index.Entries[location.Entry];
		return (int)(entry.SegmentEnd - entry.SegmentStart);
	}

	// The first bytes of a file stored uncompressed, or null for a compressed one, which only decoding can tell
	public byte[] PeekStored( ulong hash, int length )
	{
		if ( !_files.TryGetValue( hash, out var location ) ) return null;

		var entry = location.Source.Index.Entries[location.Entry];
		if ( entry.SegmentStart == entry.SegmentEnd ) return null;

		var segment = location.Source.Index.Segments[entry.SegmentStart];
		if ( segment.CompressedSize != segment.Size || segment.Size < length ) return null;

		var data = new byte[length];
		ReadRaw( location.Source, (long)segment.Offset, data );
		return data;
	}

	public byte[] ReadSegment( ulong hash, int index )
	{
		if ( !_files.TryGetValue( hash, out var location ) ) return null;

		var entry = location.Source.Index.Entries[location.Entry];
		var segmentIndex = entry.SegmentStart + (uint)index;
		if ( index < 0 || segmentIndex >= entry.SegmentEnd ) return null;

		var segment = Stored( location.Source, location.Source.Index.Segments[segmentIndex] );
		var data = new byte[segment.Size];
		Read( segment, data );
		return data;
	}

	public StoredSegment? FindSegment( ulong hash, long offset, long storedSize )
	{
		if ( !_files.TryGetValue( hash, out var location ) ) return null;

		var index = location.Source.Index;
		var entry = index.Entries[location.Entry];
		if ( entry.SegmentStart == entry.SegmentEnd ) return null;

		long start = index.Segments[entry.SegmentStart].Size;
		for ( var i = entry.SegmentStart + 1; i < entry.SegmentEnd && start <= offset; i++ )
		{
			var segment = index.Segments[i];
			if ( start == offset && segment.CompressedSize == storedSize ) return Stored( location.Source, segment );

			start += segment.CompressedSize;
		}

		return null;
	}

	public void Read( in StoredSegment segment, Span<byte> destination )
	{
		if ( segment.StoredSize == segment.Size && destination.Length == segment.Size )
		{
			ReadRaw( _sources[segment.Archive], segment.Offset, destination );
			return;
		}

		var scratch = Scratch.Rent( segment.StoredSize );
		try
		{
			var stored = scratch.AsSpan( 0, segment.StoredSize );
			ReadRaw( _sources[segment.Archive], segment.Offset, stored );
			Kark.Decompress( stored, destination );
		}
		finally
		{
			Scratch.Return( scratch );
		}
	}

	static StoredSegment Stored( Source source, RedArchive.Segment segment ) =>
		new( source.Number, (long)segment.Offset, (int)segment.CompressedSize, (int)segment.Size );

	// maxBytes should be a multiple of Oodle's 256 KiB block size. Enough for CR2W headers and imports without decoding the whole file.
	public byte[] ReadHead( ulong hash, int maxBytes = Kark.BlockSize )
	{
		if ( !_files.TryGetValue( hash, out var location ) ) return null;

		var entry = location.Source.Index.Entries[location.Entry];
		if ( entry.SegmentStart == entry.SegmentEnd ) return [];

		var segment = location.Source.Index.Segments[entry.SegmentStart];
		if ( segment.Size <= maxBytes ) return ReadSegment( hash, 0 );

		if ( segment.CompressedSize == segment.Size && maxBytes >= 0 && maxBytes % Kark.BlockSize == 0 )
		{
			var head = new byte[maxBytes];
			ReadRaw( location.Source, (long)segment.Offset, head );
			return head;
		}

		var scratch = Scratch.Rent( (int)segment.CompressedSize );
		try
		{
			var stored = scratch.AsSpan( 0, (int)segment.CompressedSize );
			ReadRaw( location.Source, (long)segment.Offset, stored );

			var head = new byte[maxBytes];
			Kark.DecompressPrefix( stored, (int)segment.Size, head );
			return head;
		}
		finally
		{
			Scratch.Return( scratch );
		}
	}

	// The layout the game's tools extract: first segment decompressed, the rest as stored. CR2W buffer tables address this layout.
	public byte[] ReadFile( ulong hash )
	{
		if ( !_files.TryGetValue( hash, out var location ) ) return null;

		var index = location.Source.Index;
		var entry = index.Entries[location.Entry];
		if ( entry.SegmentStart == entry.SegmentEnd ) return [];

		var first = index.Segments[entry.SegmentStart];
		long length = first.Size;
		for ( var i = entry.SegmentStart + 1; i < entry.SegmentEnd; i++ )
			length += index.Segments[i].CompressedSize;

		if ( length > Array.MaxLength ) throw new InvalidDataException( "Archive file is too large." );

		var file = new byte[length];
		Read( Stored( location.Source, first ), file.AsSpan( 0, (int)first.Size ) );

		var offset = (int)first.Size;
		for ( var i = entry.SegmentStart + 1; i < entry.SegmentEnd; i++ )
		{
			var segment = index.Segments[i];
			ReadRaw( location.Source, (long)segment.Offset, file.AsSpan( offset, (int)segment.CompressedSize ) );
			offset += (int)segment.CompressedSize;
		}

		return file;
	}

	public byte[] ReadFile( string depotPath ) => ReadFile( ResourcePath.Hash( depotPath ) );

	void ReadRaw( Source source, long offset, Span<byte> destination )
	{
		var stream = Take( source );
		try
		{
			stream.Position = offset;
			stream.ReadExactly( destination );
		}
		finally
		{
			Return( source, stream );
		}
	}

	Stream Take( Source source )
	{
		lock ( source.Idle )
		{
			if ( _disposed ) throw new ObjectDisposedException( nameof( ArchiveSet ) );
			if ( source.Idle.TryPop( out var idle ) ) return idle;
		}

		return _fileSystem.OpenRead( source.Path );
	}

	void Return( Source source, Stream stream )
	{
		lock ( source.Idle )
		{
			if ( !_disposed )
			{
				source.Idle.Push( stream );
				return;
			}
		}

		stream.Dispose();
	}

	public void Dispose()
	{
		foreach ( var source in _sources )
		{
			lock ( source.Idle )
			{
				_disposed = true;
				while ( source.Idle.TryPop( out var stream ) )
					stream.Dispose();
			}
		}
	}
}
