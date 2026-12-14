using System.Text;

namespace Cyberpunk2077;

internal sealed class RedArchive
{
	const uint Magic = 0x52414452;
	const uint Version = 12;
	const int HeaderSize = 40;
	const int IndexHeaderSize = 28;
	const int FileEntrySize = 56;
	const int SegmentSize = 16;
	const int DependencySize = 8;

	internal readonly record struct Entry( ulong NameHash, long Timestamp, uint InlineBufferCount, uint SegmentStart, uint SegmentEnd, uint DependencyStart, uint DependencyEnd );
	internal readonly record struct Segment( ulong Offset, uint CompressedSize, uint Size );

	internal Entry[] Entries { get; private init; }
	internal Segment[] Segments { get; private init; }

	internal static RedArchive Read( Stream stream )
	{
		if ( stream == null ) throw new ArgumentNullException( nameof( stream ) );
		if ( !stream.CanRead || !stream.CanSeek ) throw new ArgumentException( "Archive stream must be readable and seekable.", nameof( stream ) );
		if ( stream.Length < HeaderSize ) throw new InvalidDataException( "Archive header is truncated." );

		using var reader = new BinaryReader( stream, Encoding.UTF8, true );
		stream.Position = 0;
		if ( reader.ReadUInt32() != Magic ) throw new InvalidDataException( "Not a RED4 archive." );
		if ( reader.ReadUInt32() != Version ) throw new InvalidDataException( "Unsupported RED4 archive version." );
		var indexOffset = reader.ReadUInt64();
		var indexSize = reader.ReadUInt32();
		if ( indexSize < IndexHeaderSize || indexOffset > (ulong)stream.Length || indexSize > (ulong)stream.Length - indexOffset )
			throw new InvalidDataException( "Archive index is outside the file." );

		stream.Position = (long)indexOffset + 16; // file table offset and size, index CRC
		var entryCount = reader.ReadUInt32();
		var segmentCount = reader.ReadUInt32();
		var dependencyCount = reader.ReadUInt32();
		var requiredSize = (ulong)IndexHeaderSize + (ulong)entryCount * FileEntrySize + (ulong)segmentCount * SegmentSize + (ulong)dependencyCount * DependencySize;
		if ( requiredSize > indexSize || entryCount > int.MaxValue || segmentCount > int.MaxValue || dependencyCount > int.MaxValue )
			throw new InvalidDataException( "Archive index tables are truncated or too large." );

		var entries = new Entry[(int)entryCount];
		var segments = new Segment[(int)segmentCount];
		Span<byte> sha1 = stackalloc byte[20];
		for ( var i = 0; i < entries.Length; i++ )
		{
			var hash = reader.ReadUInt64();
			var timestamp = reader.ReadInt64();
			var inlineCount = reader.ReadUInt32();
			var segmentStart = reader.ReadUInt32();
			var segmentEnd = reader.ReadUInt32();
			var dependencyStart = reader.ReadUInt32();
			var dependencyEnd = reader.ReadUInt32();
			stream.ReadExactly( sha1 );
			if ( segmentStart > segmentEnd || segmentEnd > segmentCount || dependencyStart > dependencyEnd || dependencyEnd > dependencyCount )
				throw new InvalidDataException( "Invalid archive entry." );
			entries[i] = new Entry( hash, timestamp, inlineCount, segmentStart, segmentEnd, dependencyStart, dependencyEnd );
		}

		for ( var i = 0; i < segments.Length; i++ )
		{
			var offset = reader.ReadUInt64();
			var compressedSize = reader.ReadUInt32();
			var size = reader.ReadUInt32();
			if ( offset > (ulong)stream.Length || compressedSize > (ulong)stream.Length - offset )
				throw new InvalidDataException( "Archive segment is outside the file." );
			segments[i] = new Segment( offset, compressedSize, size );
		}

		return new RedArchive
		{
			Entries = entries,
			Segments = segments
		};
	}
}
