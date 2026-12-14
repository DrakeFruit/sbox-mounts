namespace Cyberpunk2077;

// Decodes Oodle Kraken quanta. Owns the scratch buffers, which are reused across chunks and calls: use one instance per thread.
// A quantum is split into 128 KiB chunks. A chunk is stored, a single entropy-coded array, or LZ: entropy-coded arrays
// of literals, commands, offset codes and length codes, plus a bit stream of offset and length extra bits read from
// both ends at once. Commands then interleave literal runs and matches.
internal sealed partial class KrakenDecoder
{
	const int ChunkSize = 0x20000;

	byte[] literals = Array.Empty<byte>();
	byte[] commands = Array.Empty<byte>();
	byte[] offsetCodes = Array.Empty<byte>();
	byte[] offsetLowBits = Array.Empty<byte>();
	byte[] lengthCodes = Array.Empty<byte>();
	int[] offsets = Array.Empty<int>();
	int[] lengths = Array.Empty<int>();

	internal static InvalidDataException Corrupt( string what ) => new( $"Corrupt Oodle Kraken data: {what}." );

	public void DecodeQuantum( ReadOnlySpan<byte> src, Span<byte> output, int start, int size )
	{
		EnsureScratch( Math.Min( size, ChunkSize ) );
		arenaTop = 0;

		int read = 0;
		for ( int pos = start, end = start + size; pos < end; )
		{
			int count = Math.Min( ChunkSize, end - pos );
			if ( src.Length - read < 4 ) throw Corrupt( "truncated chunk" );
			int header = src[read] << 16 | src[read + 1] << 8 | src[read + 2];

			if ( (header & 0x800000) == 0 )
			{
				read += DecodeArray( src[read..], output.Slice( pos, count ), out int decoded, 0 );
				if ( decoded != count ) throw Corrupt( "chunk size mismatch" );
			}
			else
			{
				read += 3;
				int length = header & 0x7FFFF;
				int mode = (header >> 19) & 0xF;
				if ( length > src.Length - read ) throw Corrupt( "truncated chunk" );

				var chunk = src.Slice( read, length );
				if ( length < count )
					DecodeLz( chunk, output, pos, count, mode );
				else if ( length == count && mode == 0 )
					chunk.CopyTo( output.Slice( pos ) );
				else
					throw Corrupt( "invalid chunk header" );

				read += length;
			}

			pos += count;
		}

		if ( read != src.Length ) throw Corrupt( "quantum size mismatch" );
	}

	void EnsureScratch( int chunk )
	{
		if ( literals.Length >= chunk ) return;

		literals = new byte[chunk];
		commands = new byte[chunk];
		offsetCodes = new byte[chunk];
		offsetLowBits = new byte[chunk];
		lengthCodes = new byte[chunk >> 2];
		offsets = new int[chunk];
		lengths = new int[chunk >> 2];
	}

	// Decode an LZ chunk into output[start..start + size]. Mode 0 adds literals to the bytes at the last match offset, mode 1 stores them raw.
	void DecodeLz( ReadOnlySpan<byte> src, Span<byte> output, int start, int size, int mode )
	{
		if ( mode > 1 ) throw Corrupt( $"unknown LZ mode {mode}" );
		if ( src.Length < 13 ) throw Corrupt( "truncated LZ chunk" );

		int read = 0, pos = start;
		if ( start == 0 )
		{
			// The first 8 bytes of a stream are stored raw.
			src[..8].CopyTo( output );
			read = pos = 8;
		}

		if ( (src[read] & 0x80) != 0 ) throw Corrupt( "unsupported LZ chunk flags" );

		read += DecodeArray( src[read..], literals.AsSpan( 0, size ), out int literalCount, 0 );
		read += DecodeArray( src[read..], commands.AsSpan( 0, size ), out int commandCount, 0 );
		if ( src.Length - read < 3 ) throw Corrupt( "truncated LZ chunk" );

		int scale = 0;
		if ( (src[read] & 0x80) != 0 ) scale = src[read++] - 127;

		read += DecodeArray( src[read..], offsetCodes.AsSpan( 0, commandCount ), out int offsetCount, 0 );
		if ( scale > 1 )
		{
			read += DecodeArray( src[read..], offsetLowBits.AsSpan( 0, offsetCount ), out int lowCount, 0 );
			if ( lowCount != offsetCount ) throw Corrupt( "offset array size mismatch" );
		}

		read += DecodeArray( src[read..], lengthCodes.AsSpan( 0, size >> 2 ), out int lengthCount, 0 );

		UnpackOffsetsAndLengths( src[read..], offsetCount, scale, lengthCount );
		RunCommands( output, pos, start + size, mode == 1, literalCount, commandCount, offsetCount, lengthCount );
	}

	void UnpackOffsetsAndLengths( ReadOnlySpan<byte> bits, int offsetCount, int scale, int lengthCount )
	{
		var forward = new MsbBits( bits );
		var backward = new MsbBits( bits, true );

		// The backward stream starts with how many lengths overflow a byte.
		int zeros = backward.LeadingZeros();
		if ( zeros > 18 ) throw Corrupt( "bad long length count" );
		int longCount = (int)backward.ReadAfterZeros( zeros, zeros + 1 ) - 1;

		var codes = offsetCodes.AsSpan( 0, offsetCount );
		var lowBits = offsetLowBits.AsSpan( 0, scale > 1 ? offsetCount : 0 );
		var values = offsets.AsSpan( 0, offsetCount );
		for ( int i = 0; i < codes.Length; i++ )
		{
			long offset = (i & 1) == 0 ? ReadOffset( ref forward, codes[i], scale ) : ReadOffset( ref backward, codes[i], scale );
			if ( scale > 1 ) offset = offset * scale + lowBits[i];
			if ( offset <= 0 || offset > int.MaxValue ) throw Corrupt( "offset out of range" );
			values[i] = (int)offset;
		}

		var lengthValues = lengths.AsSpan( 0, lengthCount );
		var lengthBytes = lengthCodes.AsSpan( 0, lengthCount );
		int longIndex = 0;
		for ( int i = 0; i < lengthBytes.Length; i++ )
		{
			int length = lengthBytes[i];
			if ( length == 255 )
			{
				if ( longIndex == longCount ) throw Corrupt( "missing long length" );
				length += (longIndex++ & 1) == 0 ? ReadLongLength( ref forward ) : ReadLongLength( ref backward );
			}

			lengthValues[i] = length + 3;
		}

		if ( longIndex != longCount ) throw Corrupt( "unused long lengths" );
		if ( forward.BytesUsed + backward.BytesUsed != bits.Length ) throw Corrupt( "offset bit stream size mismatch" );
	}

	// Match distance for an offset code. Scale 0 is the original scheme; otherwise the code holds a bit count and 3 mantissa bits.
	static long ReadOffset( ref MsbBits bits, int code, int scale )
	{
		if ( scale == 0 )
		{
			if ( code < 0xF0 )
			{
				int count = (code >> 4) + 4;
				return ((long)(bits.Read( count ) | 1u << count) << 4) + (code & 15) - 248;
			}

			int high = code - 0xF0 + 4;
			long value = (long)(bits.Read( high ) | 1u << high) << 12;
			return value + 8322816 + bits.Read( 12 );
		}

		int extra = code >> 3;
		if ( extra > 26 ) throw Corrupt( "bad offset code" );
		return ((long)(8 + (code & 7)) << extra | bits.Read( extra )) - 8;
	}

	static int ReadLongLength( ref MsbBits bits )
	{
		int zeros = bits.LeadingZeros();
		if ( zeros > 12 ) throw Corrupt( "bad long length" );
		return (int)bits.ReadAfterZeros( zeros, zeros + 7 ) - 64;
	}

	void RunCommands( Span<byte> output, int pos, int end, bool rawLiterals, int literalCount, int commandCount, int offsetCount, int lengthCount )
	{
		var lits = literals.AsSpan( 0, literalCount );
		var commandBytes = commands.AsSpan( 0, commandCount );
		var offsetValues = offsets.AsSpan( 0, offsetCount );
		var lengthValues = lengths.AsSpan( 0, lengthCount );

		int lit = 0, nextOffset = 0, nextLength = 0;

		int recent0 = 8, recent1 = 8, recent2 = 8;

		foreach ( byte command in commandBytes )
		{
			int literalLength = command & 3;
			if ( literalLength == 3 )
			{
				if ( nextLength == lengthValues.Length ) throw Corrupt( "missing length" );
				literalLength = lengthValues[nextLength++];
			}

			if ( literalLength > lits.Length - lit || literalLength > end - pos ) throw Corrupt( "literal run out of range" );
			CopyLiterals( output, pos, lits.Slice( lit, literalLength ), rawLiterals, recent0 );
			pos += literalLength;
			lit += literalLength;

			int distance;
			switch ( command >> 6 )
			{
				case 0:
					distance = recent0;
					break;
				case 1:
					distance = recent1;
					recent1 = recent0;
					break;
				case 2:
					distance = recent2;
					recent2 = recent1;
					recent1 = recent0;
					break;
				default:
					if ( nextOffset == offsetValues.Length ) throw Corrupt( "missing offset" );
					distance = offsetValues[nextOffset++];
					recent2 = recent1;
					recent1 = recent0;
					break;
			}
			recent0 = distance;

			int matchLength = (command >> 2) & 15;
			if ( matchLength == 15 )
			{
				if ( nextLength == lengthValues.Length ) throw Corrupt( "missing length" );
				matchLength = 14 + lengthValues[nextLength++];
			}
			else
			{
				matchLength += 2;
			}

			if ( distance > pos ) throw Corrupt( "match offset before start of data" );
			if ( matchLength > end - pos ) throw Corrupt( "match out of range" );
			CopyMatch( output, pos, distance, matchLength );
			pos += matchLength;
		}

		if ( nextOffset != offsetValues.Length || nextLength != lengthValues.Length ) throw Corrupt( "unused offsets or lengths" );
		if ( end - pos != lits.Length - lit ) throw Corrupt( "literal count mismatch" );
		CopyLiterals( output, pos, lits[lit..], rawLiterals, recent0 );
	}

	static void CopyLiterals( Span<byte> output, int pos, ReadOnlySpan<byte> lits, bool raw, int delta )
	{
		if ( raw )
		{
			lits.CopyTo( output.Slice( pos ) );
			return;
		}

		var dst = output.Slice( pos, lits.Length );
		var reference = output.Slice( pos - delta, lits.Length );
		for ( int i = 0; i < lits.Length; i++ )
			dst[i] = (byte)(lits[i] + reference[i]);
	}

	static void CopyMatch( Span<byte> output, int pos, int distance, int length )
	{
		int from = pos - distance;
		if ( distance >= length )
		{
			output.Slice( from, length ).CopyTo( output.Slice( pos ) );
			return;
		}

		if ( distance == 1 )
		{
			output.Slice( pos, length ).Fill( output[from] );
			return;
		}

		while ( length > 0 )
		{
			int count = Math.Min( length, pos - from );
			output.Slice( from, count ).CopyTo( output.Slice( pos ) );
			pos += count;
			length -= count;
		}
	}
}
