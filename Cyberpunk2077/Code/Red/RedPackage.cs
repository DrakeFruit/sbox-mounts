using System.Buffers.Binary;

namespace Cyberpunk2077.Red;

// RED package layout (little endian): u16 version (low byte 2-4, high byte flags), u16 section count (6, or 7 with a reference
// pool), u32 CRUID count, [reference descriptors, reference data] when 7 sections, name descriptors, name data, chunk
// descriptors, chunk data (offsets relative to the base), u16 unknown, u16 CRUID count, the CRUIDs; the base follows.
// Names: u32 (offset: 24, size including NUL: 8). References: u32 (offset: 23, size: 8, flag: 1) to a depot path or
// an 8 byte path hash. Chunks: (u32 class name, u32 offset). A class is a field count, (name, type, offset from the
// class start) descriptors, then the values. Names and handles are 0-based; strings are u16 length + UTF-8.
internal static class RedPackage
{
	const int MinimumVersion = 2;
	const int MaximumVersion = 4;

	public static IReadOnlyList<RedObject> Read( byte[] data )
	{
		ArgumentNullException.ThrowIfNull( data );
		return new Reader( data ).ReadAll();
	}

	sealed class Reader : RedValueReader
	{
		readonly int _version;
		readonly string[] _names;
		readonly RedResourceRef[] _references;
		readonly int[] _chunkOffsets;
		readonly int[] _chunkEnds;
		readonly RedObject[] _objects;

		public Reader( byte[] data ) : base( data )
		{
			var position = 0;
			var limit = data.Length;

			var version = ReadUInt16( ref position, limit );
			_version = version & 0xFF;
			if ( _version < MinimumVersion || _version > MaximumVersion ) throw new InvalidDataException( $"Unsupported RED package version 0x{version:X}." );

			var sections = ReadUInt16( ref position, limit );
			if ( sections is not (6 or 7) ) throw new InvalidDataException( $"Unsupported RED package section count {sections}." );

			ReadUInt32( ref position, limit );
			var offsets = new uint[sections == 7 ? 6 : 4];
			for ( var i = 0; i < offsets.Length; i++ )
				offsets[i] = ReadUInt32( ref position, limit );

			ReadUInt16( ref position, limit );
			var cruids = ReadUInt16( ref position, limit );
			Take( ref position, cruids * 8, limit );

			var start = position;
			var size = limit - start;
			for ( var i = 0; i < offsets.Length; i++ )
			{
				if ( offsets[i] > size || (i > 0 && offsets[i] < offsets[i - 1]) )
					throw new InvalidDataException( "RED package section offsets are invalid." );
			}

			var at = offsets.Length - 4;
			_references = sections == 7 ? ReadReferences( start, (int)offsets[0], (int)offsets[1], start + (int)offsets[2] ) : [];
			_names = ReadNames( start, (int)offsets[at], (int)offsets[at + 1], start + (int)offsets[at + 2] );

			var chunkTable = (int)offsets[at + 2];
			var chunkData = (int)offsets[at + 3];
			if ( (chunkData - chunkTable) % 8 != 0 ) throw new InvalidDataException( "RED package chunk table is invalid." );

			var count = (chunkData - chunkTable) / 8;
			_objects = new RedObject[count];
			_chunkOffsets = new int[count];
			for ( var i = 0; i < count; i++ )
			{
				var entry = start + chunkTable + i * 8;
				var type = ReadUInt32( ref entry, limit );
				var offset = ReadUInt32( ref entry, limit );
				if ( offset < chunkData || offset > size ) throw new InvalidDataException( $"RED package chunk {i} is outside the chunk data." );

				_objects[i] = new RedObject( Name( type > int.MaxValue ? -1 : (int)type ) );
				_chunkOffsets[i] = start + (int)offset;
			}

			var sorted = _chunkOffsets.Distinct().Order().ToArray();
			_chunkEnds = _chunkOffsets.Select( x => Array.BinarySearch( sorted, x ) is var i && i + 1 < sorted.Length ? sorted[i + 1] : limit ).ToArray();
		}

		public IReadOnlyList<RedObject> ReadAll()
		{
			for ( var i = 0; i < _objects.Length; i++ )
			{
				var target = _objects[i];
				var start = _chunkOffsets[i];
				var end = _chunkEnds[i];
				var position = start;

				try
				{
					ReadFields( target, ref position, end, end );
				}
				catch ( InvalidDataException )
				{
					target.Fields.Clear();
					position = start;
				}

				if ( position < end ) target.Fields[NativeField] = Slice( position, end );
			}

			return _objects;
		}

		string[] ReadNames( int start, int table, int data, int end )
		{
			if ( (data - table) % 4 != 0 ) throw new InvalidDataException( "RED package name table is invalid." );

			var names = new string[(data - table) / 4];
			for ( var i = 0; i < names.Length; i++ )
			{
				var position = start + table + i * 4;
				var descriptor = ReadUInt32( ref position, end );
				var text = Pool( start, (int)(descriptor & 0xFFFFFF), (int)(descriptor >> 24), end );
				if ( text.Length > 0 && text[^1] == 0 ) text = text[..^1];

				names[i] = System.Text.Encoding.UTF8.GetString( text );
			}

			return names;
		}

		RedResourceRef[] ReadReferences( int start, int table, int data, int end )
		{
			if ( (data - table) % 4 != 0 ) throw new InvalidDataException( "RED package reference table is invalid." );

			var references = new RedResourceRef[(data - table) / 4];
			for ( var i = 0; i < references.Length; i++ )
			{
				var position = start + table + i * 4;
				var descriptor = ReadUInt32( ref position, end );
				var text = Pool( start, (int)(descriptor & 0x7FFFFF), (int)((descriptor >> 23) & 0xFF), end );

				if ( text.Length == 8 && !IsPath( text ) )
				{
					var hash = BinaryPrimitives.ReadUInt64LittleEndian( text );
					references[i] = hash == 0 ? null : new RedResourceRef( null, hash );
				}
				else
				{
					references[i] = RedResourceRef.FromPath( System.Text.Encoding.UTF8.GetString( text ) );
				}
			}

			return references;
		}

		ReadOnlySpan<byte> Pool( int start, int offset, int length, int end )
		{
			var position = start + offset;
			return Take( ref position, length, end );
		}

		// Paths and 8 byte hashes share the reference pool; a hash is practically never printable with a separator and a dot.
		static bool IsPath( ReadOnlySpan<byte> text )
		{
			foreach ( var b in text )
			{
				if ( b < 0x20 || b > 0x7E ) return false;
			}

			return text.Contains( (byte)'.' ) && (text.Contains( (byte)'\\' ) || text.Contains( (byte)'/' ));
		}

		// Fields are located by offset; each one's size runs to the next field's offset, the last one's to
		// rawEnd (the containing value's end, -1 when unknown) if it can't be decoded.
		void ReadFields( RedObject target, ref int position, int limit, int rawEnd )
		{
			var start = position;
			var count = ReadUInt16( ref position, limit );
			var descriptors = Take( ref position, count * 8, limit );
			var valuesStart = position;

			var offsets = new int[count];
			for ( var i = 0; i < count; i++ )
			{
				var offset = BinaryPrimitives.ReadUInt32LittleEndian( descriptors[(i * 8 + 4)..] );
				if ( offset < valuesStart - start || offset > limit - start ) throw new InvalidDataException( $"{target.Type} field {i} is outside its class." );

				offsets[i] = (int)offset;
			}

			var sorted = offsets.Order().ToArray();
			var next = valuesStart;

			for ( var i = 0; i < count; i++ )
			{
				var name = Name( BinaryPrimitives.ReadUInt16LittleEndian( descriptors[(i * 8)..] ) );
				var type = Name( BinaryPrimitives.ReadUInt16LittleEndian( descriptors[(i * 8 + 2)..] ) );
				var offset = offsets[i];

				var following = Array.BinarySearch( sorted, offset ) is var s && s + 1 < sorted.Length ? sorted[s + 1] : -1;
				var end = following >= 0 ? start + following : -1;
				target.Fields[name] = ReadField( Type( type ), start + offset, end, end >= 0 ? end : rawEnd, limit, out var after );
				next = Math.Max( next, after );
			}

			position = next;
		}

		protected override string Name( int index ) => index >= 0 && index < _names.Length ? _names[index] : throw new InvalidDataException( $"Name index {index} is out of range." );

		protected override RedObject ReadClass( string type, ref int position, int limit, int end )
		{
			var value = new RedObject( type );
			ReadFields( value, ref position, limit, end );
			return value;
		}

		protected override string ReadString( ref int position, int limit )
		{
			var length = ReadUInt16( ref position, limit );
			return ReadUtf8( ref position, length, limit );
		}

		// Version 4 stores the id; older versions store the record name, whose id is its CRC32 with the length above it.
		protected override ulong ReadTweakDbId( ref int position, int limit )
		{
			if ( _version >= 4 ) return ReadUInt64( ref position, limit );

			var length = ReadUInt16( ref position, limit );
			return Crc32( Take( ref position, length, limit ) ) | ((ulong)length << 32);
		}

		// A 0-based chunk index. 0xFFFFFFFF is assumed to be an empty handle; game data hasn't shown one.
		protected override RedObject ReadHandle( ref int position, int limit )
		{
			var index = ReadUInt32( ref position, limit );
			if ( index == uint.MaxValue ) return null;
			if ( index >= _objects.Length ) throw new InvalidDataException( $"Handle to missing chunk {index}." );

			return _objects[index];
		}

		protected override RedResourceRef ReadResourceRef( ref int position, int limit )
		{
			var index = ReadUInt16( ref position, limit );
			if ( index >= _references.Length ) throw new InvalidDataException( $"Reference to missing entry {index}." );

			return _references[index];
		}

		protected override string[] ReadBitfield( ref int position, int limit )
		{
			var flags = new string[Take( ref position, 1, limit )[0]];
			for ( var i = 0; i < flags.Length; i++ )
				flags[i] = Name( ReadUInt16( ref position, limit ) );

			return flags;
		}

		// Packages have no buffer table: a byte count followed by the bytes.
		protected override RedBuffer ReadDataBuffer( ref int position, int limit )
		{
			var size = ReadUInt32( ref position, limit );
			if ( (size & 0x80000000) != 0 ) throw new InvalidDataException( "RED packages can't reference buffer tables." );

			var data = Take( ref position, ReadCount( size, position, limit ), limit ).ToArray();
			return new RedBuffer( data );
		}

		protected override RedBuffer ReadDeferredBuffer( ref int position, int limit ) => throw new InvalidDataException( "serializationDeferredDataBuffer isn't supported in RED packages." );

		protected override RedVariant ReadVariant( ref int position, int limit ) => throw new InvalidDataException( "Variant isn't supported in RED packages." );
	}

	static readonly uint[] CrcTable = BuildCrcTable();

	static uint[] BuildCrcTable()
	{
		var table = new uint[256];
		for ( uint i = 0; i < table.Length; i++ )
		{
			var c = i;
			for ( var bit = 0; bit < 8; bit++ )
				c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;

			table[i] = c;
		}

		return table;
	}

	static uint Crc32( ReadOnlySpan<byte> data )
	{
		var crc = 0xFFFFFFFF;
		foreach ( var b in data )
			crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);

		return ~crc;
	}
}
