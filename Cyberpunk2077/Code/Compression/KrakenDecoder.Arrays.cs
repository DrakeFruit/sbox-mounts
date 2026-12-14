using System.Buffers.Binary;
using System.Numerics;

namespace Cyberpunk2077;

// Entropy-coded byte arrays. Each starts with a header holding its type, its coded size and its decoded size:
// 0 stored, 1 tANS, 2 Huffman (3 streams), 3 RLE, 4 Huffman (6 streams), 5 a sequence of arrays or a multi-array.
internal sealed partial class KrakenDecoder
{
	const int MaxDepth = 16;

	byte[] arena = Array.Empty<byte>();
	int arenaTop;

	Span<byte> Rent( int size )
	{
		if ( arena.Length - arenaTop < size ) arena = new byte[Math.Max( arena.Length * 2, arenaTop + size )];

		var span = arena.AsSpan( arenaTop, size );
		arenaTop += size;
		return span;
	}

	int DecodeArray( ReadOnlySpan<byte> src, Span<byte> dst, out int size, int depth )
	{
		int header = ReadArrayHeader( src, out int type, out int packedSize, out size );
		if ( size > dst.Length ) throw Corrupt( "array larger than expected" );
		if ( packedSize > src.Length - header ) throw Corrupt( "truncated array" );

		var payload = src.Slice( header, packedSize );
		var output = dst[..size];
		if ( type != 0 && depth >= MaxDepth ) throw Corrupt( "arrays nested too deeply" );

		switch ( type )
		{
			case 0: payload.CopyTo( output ); break;
			case 1: DecodeTans( payload, output ); break;
			case 2: DecodeHuffman( payload, output, false ); break;
			case 3: DecodeRle( payload, output, depth + 1 ); break;
			case 4: DecodeHuffman( payload, output, true ); break;
			case 5: DecodeRecursive( payload, output, depth + 1 ); break;
			default: throw Corrupt( $"unknown array type {type}" );
		}

		return header + packedSize;
	}

	// Returns the header length. Stored arrays use a 2-byte (12-bit size) or 3-byte (18-bit size) header; the others
	// a 3-byte header with two 10-bit sizes or a 5-byte header with two 18-bit sizes. The top bit selects the short form.
	static int ReadArrayHeader( ReadOnlySpan<byte> src, out int type, out int packedSize, out int size )
	{
		if ( src.Length < 2 ) throw Corrupt( "truncated array header" );
		int first = src[0];
		type = (first >> 4) & 7;

		if ( type == 0 )
		{
			if ( first >= 0x80 )
			{
				packedSize = size = (first << 8 | src[1]) & 0xFFF;
				return 2;
			}

			if ( src.Length < 3 ) throw Corrupt( "truncated array header" );
			packedSize = size = first << 16 | src[1] << 8 | src[2];
			if ( size > 0x3FFFF ) throw Corrupt( "bad array header" );
			return 3;
		}

		if ( first >= 0x80 )
		{
			if ( src.Length < 3 ) throw Corrupt( "truncated array header" );
			int bits = first << 16 | src[1] << 8 | src[2];
			packedSize = bits & 0x3FF;
			size = packedSize + ((bits >> 10) & 0x3FF) + 1;
			return 3;
		}

		if ( src.Length < 5 ) throw Corrupt( "truncated array header" );
		uint value = BinaryPrimitives.ReadUInt32BigEndian( src[1..] );
		packedSize = (int)(value & 0x3FFFF);
		size = (int)(((value >> 18) | (uint)first << 14) & 0x3FFFF) + 1;
		if ( packedSize >= size ) throw Corrupt( "bad array header" );
		return 5;
	}

	// Run-length coding: literal bytes are read forwards from the front, commands backwards from the back.
	// A non-zero first byte means the front of that buffer is itself an entropy-coded array.
	void DecodeRle( ReadOnlySpan<byte> src, Span<byte> dst, int depth )
	{
		if ( src.Length <= 1 )
		{
			if ( src.Length == 0 ) throw Corrupt( "empty RLE array" );
			dst.Fill( src[0] );
			return;
		}

		int mark = arenaTop;
		ReadOnlySpan<byte> stream;
		if ( src[0] != 0 )
		{
			ReadArrayHeader( src, out _, out _, out int prefixSize );
			var buffer = Rent( prefixSize + src.Length );
			int used = DecodeArray( src, buffer, out int decoded, depth );
			var rest = src[used..];
			rest.CopyTo( buffer[decoded..] );
			stream = buffer[..(decoded + rest.Length)];
		}
		else
		{
			stream = src[1..];
		}

		int front = 0, back = stream.Length, pos = 0;
		byte fill = 0;
		while ( front < back )
		{
			int command = stream[back - 1];
			int copy, run;

			if ( command == 0 || command >= 0x30 )
			{
				copy = ~command & 0xF;
				run = command >> 4;
				back--;
			}
			else
			{
				if ( back - front < 2 ) throw Corrupt( "truncated RLE command" );
				int extended = command << 8 | stream[back - 2];

				if ( command == 1 )
				{
					fill = stream[front++];
					back--;
					continue;
				}

				back -= 2;
				if ( command >= 0x10 )
				{
					extended -= 0x1000;
					copy = extended & 0x3F;
					run = extended >> 6;
				}
				else if ( command >= 9 )
				{
					copy = 0;
					run = (extended - 0x8FF) * 128;
				}
				else
				{
					copy = (extended - 0x1FF) * 64;
					run = 0;
				}
			}

			if ( copy > back - front || copy + run > dst.Length - pos ) throw Corrupt( "RLE run out of range" );
			stream.Slice( front, copy ).CopyTo( dst[pos..] );
			front += copy;
			pos += copy;
			dst.Slice( pos, run ).Fill( fill );
			pos += run;
		}

		if ( front != back || pos != dst.Length ) throw Corrupt( "RLE size mismatch" );
		arenaTop = mark;
	}

	void DecodeRecursive( ReadOnlySpan<byte> src, Span<byte> dst, int depth )
	{
		if ( src.Length < 6 ) throw Corrupt( "truncated recursive array" );
		int count = src[0] & 0x7F;
		if ( count < 2 ) throw Corrupt( "bad recursive array" );

		if ( (src[0] & 0x80) != 0 )
		{
			DecodeMultiArray( src, dst, depth );
			return;
		}

		int read = 1, written = 0;
		for ( int i = 0; i < count; i++ )
		{
			read += DecodeArray( src[read..], dst[written..], out int size, depth );
			written += size;
		}

		if ( written != dst.Length || read != src.Length ) throw Corrupt( "recursive array size mismatch" );
	}

	// The output is stitched together from intervals of several source arrays: a list of source indexes
	// (0 terminates) plus a length per interval, coded as a bit count with the extra bits in a two-ended bit stream.
	void DecodeMultiArray( ReadOnlySpan<byte> src, Span<byte> dst, int depth )
	{
		int sourceCount = src[0] & 0x3F;
		if ( sourceCount == 0 ) throw Corrupt( "bad multi-array" );

		int mark = arenaTop;
		Span<int> starts = stackalloc int[64];
		Span<int> remaining = stackalloc int[64];

		var sources = Rent( dst.Length );
		int read = 1, total = 0;
		for ( int i = 0; i < sourceCount; i++ )
		{
			read += DecodeArray( src[read..], sources[total..], out int size, depth );
			starts[i] = total;
			remaining[i] = size;
			total += size;
		}

		if ( src.Length - read < 3 ) throw Corrupt( "truncated multi-array" );
		int flags = src[read] | src[read + 1] << 8;
		read += 2;

		ReadArrayHeader( src[read..], out _, out _, out int intervalCount );
		if ( intervalCount < 2 || intervalCount > total ) throw Corrupt( "bad multi-array interval count" );

		var indexes = Rent( intervalCount );
		var lengthBits = Rent( intervalCount );
		read += DecodeArray( src[read..], indexes, out int indexCount, depth );
		if ( indexCount != intervalCount ) throw Corrupt( "multi-array size mismatch" );

		if ( (flags & 0x8000) != 0 )
		{
			// Index in the low nibble, length bit count in the high nibble.
			for ( int i = 0; i < intervalCount; i++ )
			{
				lengthBits[i] = (byte)(indexes[i] >> 4);
				indexes[i] &= 0xF;
			}
		}
		else
		{
			read += DecodeArray( src[read..], lengthBits, out int lengthCount, depth );
			if ( lengthCount != intervalCount - 1 ) throw Corrupt( "multi-array size mismatch" );
			for ( int i = 0; i < lengthCount; i++ )
			{
				if ( lengthBits[i] > 16 ) throw Corrupt( "bad multi-array length" );
			}
		}

		int bitBytes = flags & 0x3FFF;
		if ( bitBytes != src.Length - read ) throw Corrupt( "multi-array size mismatch" );
		var bits = src.Slice( read, bitBytes );
		var forward = new MsbBits( bits );
		var backward = new MsbBits( bits, true );

		if ( indexes[intervalCount - 1] != 0 ) throw Corrupt( "unterminated multi-array" );

		int written = 0;
		for ( int i = 0; i < intervalCount - 1; i++ )
		{
			int source = indexes[i] - 1;
			if ( source < 0 || source >= sourceCount ) throw Corrupt( "bad multi-array source" );

			int count = lengthBits[i];
			int length = (int)((i & 1) == 0 ? forward.Read( count ) : backward.Read( count )) | 1 << count;
			if ( length > remaining[source] || length > dst.Length - written ) throw Corrupt( "multi-array interval out of range" );

			sources.Slice( starts[source], length ).CopyTo( dst[written..] );
			starts[source] += length;
			remaining[source] -= length;
			written += length;
		}

		if ( written != dst.Length ) throw Corrupt( "multi-array size mismatch" );
		for ( int i = 0; i < sourceCount; i++ )
		{
			if ( remaining[i] != 0 ) throw Corrupt( "multi-array source not fully used" );
		}

		arenaTop = mark;
	}

	// Truncated binary value in [0, 2 * min(257 - symbolCount, symbolCount)): how many Golomb-Rice values describe symbol ranges.
	static int ReadRangeValueCount( ref MsbBits bits, int symbolCount )
	{
		if ( symbolCount == 256 ) return 0;

		int limit = 2 * Math.Min( 257 - symbolCount, symbolCount );
		int width = 32 - BitOperations.LeadingZeroCount( (uint)(limit - 1) );
		int shortCodes = (1 << width) - limit;

		int value = (int)bits.Read( width - 1 );
		if ( value < shortCodes ) return value;
		return (value << 1 | (int)bits.Read( 1 )) - shortCodes;
	}

	// The symbols present, as runs: an optional leading gap, then (run, gap) pairs, the last run taking the remaining symbols.
	// widths holds a Golomb-Rice value per field giving its bit count. Returns the number of runs.
	static int ReadSymbolRanges( ref MsbBits bits, int symbolCount, scoped ReadOnlySpan<int> widths, scoped Span<int> rangeStart, scoped Span<int> rangeCount )
	{
		int next = 0, symbol = 0, used = 0;
		if ( (widths.Length & 1) != 0 )
		{
			int width = widths[next++];
			if ( width >= 8 ) throw Corrupt( "bad symbol range" );
			symbol = (int)bits.Read( width + 1 ) + (1 << (width + 1)) - 1;
		}

		int ranges = widths.Length >> 1;
		for ( int i = 0; i < ranges; i++ )
		{
			int countWidth = widths[next++];
			if ( countWidth >= 9 ) throw Corrupt( "bad symbol range" );
			int count = (int)bits.Read( countWidth ) + (1 << countWidth);

			int gapWidth = widths[next++];
			if ( gapWidth >= 8 ) throw Corrupt( "bad symbol range" );
			int gap = (int)bits.Read( gapWidth + 1 ) + (1 << (gapWidth + 1)) - 1;

			rangeStart[i] = symbol;
			rangeCount[i] = count;
			used += count;
			symbol += count + gap;
		}

		if ( symbol >= 256 || used >= symbolCount || symbol + symbolCount - used > 256 ) throw Corrupt( "bad symbol ranges" );
		rangeStart[ranges] = symbol;
		rangeCount[ranges] = symbolCount - used;
		return ranges + 1;
	}

	static int Unzigzag( int value ) => (value >> 1) ^ -(value & 1);
}
