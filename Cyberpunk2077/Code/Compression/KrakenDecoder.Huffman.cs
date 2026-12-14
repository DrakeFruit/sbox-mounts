namespace Cyberpunk2077;

// Huffman arrays: a code length table (MSB-first bits), then the symbols split over 3 interleaved bit streams
// (LSB-first): one forwards from the start, one backwards from the end and one forwards from a split point.
// The 6-stream variant splits the output in two halves of 3 streams each. Codes are canonical, at most 11 bits.
internal sealed partial class KrakenDecoder
{
	const int MaxCodeLength = 11;

	// Indexed by the next 11 stream bits: code length << 8 | symbol.
	readonly ushort[] huffmanTable = new ushort[1 << MaxCodeLength];

	void DecodeHuffman( ReadOnlySpan<byte> src, Span<byte> dst, bool sixStreams )
	{
		Span<byte> symbols = stackalloc byte[256];
		Span<byte> codeLengths = stackalloc byte[256];

		var header = new MsbBits( src );
		int count;
		if ( header.Read( 1 ) == 0 )
			count = ReadGammaTable( ref header, symbols, codeLengths );
		else if ( header.Read( 1 ) == 0 )
			count = ReadRiceTable( ref header, symbols, codeLengths );
		else
			throw Corrupt( "unknown Huffman table format" );

		int read = header.BytesUsed;
		if ( read > src.Length ) throw Corrupt( "truncated Huffman table" );

		if ( count == 1 )
		{
			if ( read != src.Length ) throw Corrupt( "Huffman size mismatch" );
			dst.Fill( symbols[0] );
			return;
		}

		BuildHuffmanTable( symbols[..count], codeLengths[..count] );
		var data = src[read..];

		if ( !sixStreams )
		{
			if ( data.Length < 2 ) throw Corrupt( "truncated Huffman data" );
			DecodeHuffmanStreams( data[2..], data[0] | data[1] << 8, dst );
			return;
		}

		if ( data.Length < 3 ) throw Corrupt( "truncated Huffman data" );
		int firstSize = data[0] | data[1] << 8 | data[2] << 16;
		data = data[3..];
		if ( firstSize > data.Length ) throw Corrupt( "bad Huffman split" );

		var first = data[..firstSize];
		var second = data[firstSize..];
		if ( first.Length < 2 || second.Length < 2 ) throw Corrupt( "bad Huffman split" );

		int half = (dst.Length + 1) >> 1;
		DecodeHuffmanStreams( first[2..], first[0] | first[1] << 8, dst[..half] );
		DecodeHuffmanStreams( second[2..], second[0] | second[1] << 8, dst[half..] );
	}

	void DecodeHuffmanStreams( ReadOnlySpan<byte> src, int split, Span<byte> dst )
	{
		if ( split > src.Length ) throw Corrupt( "bad Huffman split" );

		ReadOnlySpan<ushort> table = huffmanTable;
		var rest = src[split..];
		var a = new LsbBits( src[..split] );
		var b = new LsbBits( rest, true );
		var c = new LsbBits( rest );

		int i = 0;
		for ( ; i + 3 <= dst.Length; i += 3 )
		{
			dst[i] = a.Decode( table );
			dst[i + 1] = b.Decode( table );
			dst[i + 2] = c.Decode( table );
		}

		if ( i < dst.Length ) dst[i++] = a.Decode( table );
		if ( i < dst.Length ) dst[i] = b.Decode( table );

		if ( a.BytesUsed != split || b.BytesUsed + c.BytesUsed != rest.Length ) throw Corrupt( "Huffman stream size mismatch" );
	}

	void BuildHuffmanTable( ReadOnlySpan<byte> symbols, ReadOnlySpan<byte> codeLengths )
	{
		var table = huffmanTable.AsSpan();
		int position = 0; // start of the next code in 11-bit code space, MSB first

		for ( int length = 1; length <= MaxCodeLength; length++ )
		{
			int width = 1 << (MaxCodeLength - length);
			for ( int i = 0; i < symbols.Length; i++ )
			{
				if ( codeLengths[i] != length ) continue;
				if ( position + width > table.Length ) throw Corrupt( "oversubscribed Huffman code" );

				// Streams are LSB-first, so a code appears bit-reversed; fill every entry that starts with it.
				int code = position >> (MaxCodeLength - length);
				int reversed = 0;
				for ( int bit = 0; bit < length; bit++ )
					reversed |= ((code >> bit) & 1) << (length - 1 - bit);

				var entry = (ushort)(length << 8 | symbols[i]);
				for ( int j = reversed; j < table.Length; j += 1 << length )
					table[j] = entry;

				position += width;
			}
		}

		if ( position != table.Length ) throw Corrupt( "incomplete Huffman code" );
	}

	static int ReadGammaTable( ref MsbBits bits, scoped Span<byte> symbols, scoped Span<byte> codeLengths )
	{
		if ( bits.Read( 1 ) == 0 )
		{
			int listed = (int)bits.Read( 8 );
			if ( listed == 0 ) throw Corrupt( "empty Huffman table" );
			if ( listed == 1 )
			{
				symbols[0] = (byte)bits.Read( 8 );
				return 1;
			}

			int lengthBits = (int)bits.Read( 3 );
			if ( lengthBits > 4 ) throw Corrupt( "bad Huffman table" );
			for ( int i = 0; i < listed; i++ )
			{
				symbols[i] = (byte)bits.Read( 8 );
				int length = (int)bits.Read( lengthBits ) + 1;
				if ( length > MaxCodeLength ) throw Corrupt( "bad Huffman code length" );
				codeLengths[i] = (byte)length;
			}

			return listed;
		}

		// Lengths are Rice coded with a fixed low bit count, as zigzag deltas from a running average (scaled by 4).
		int lowBits = (int)bits.Read( 2 );
		int maxZeros = 20 >> lowBits;
		int average = 32;
		int symbol = 0, count = 0;
		bool skipGap = bits.Read( 1 ) != 0;

		while ( true )
		{
			if ( !skipGap )
			{
				symbol += ReadGamma( ref bits );
				if ( symbol >= 256 ) break;
			}
			skipGap = false;

			int run = ReadGamma( ref bits );
			if ( symbol + run > 256 ) throw Corrupt( "bad Huffman table" );

			for ( ; run > 0; run-- )
			{
				int zeros = bits.LeadingZeros();
				if ( zeros > maxZeros ) throw Corrupt( "bad Huffman code length" );
				int value = (int)bits.Read( zeros + lowBits + 1 ) + ((zeros - 1) << lowBits);
				int length = Unzigzag( value ) + ((average + 2) >> 2);
				if ( length < 1 || length > MaxCodeLength ) throw Corrupt( "bad Huffman code length" );
				average = length + ((3 * average + 2) >> 2);

				symbols[count] = (byte)symbol++;
				codeLengths[count++] = (byte)length;
			}

			if ( symbol == 256 ) break;
		}

		if ( symbol != 256 || count < 2 ) throw Corrupt( "bad Huffman table" );
		return count;
	}

	static int ReadGamma( ref MsbBits bits )
	{
		int zeros = bits.LeadingZeros();
		if ( zeros > 7 ) throw Corrupt( "bad Huffman table" );
		return (int)bits.ReadAfterZeros( zeros, zeros + 2 ) - 1;
	}

	static int ReadRiceTable( ref MsbBits bits, scoped Span<byte> symbols, scoped Span<byte> codeLengths )
	{
		int lowBits = (int)bits.Read( 2 );
		int count = (int)bits.Read( 8 ) + 1;
		int rangeValues = ReadRangeValueCount( ref bits, count );

		// All unary parts come first (lengths, then range widths), then the low bits of the lengths.
		Span<int> rice = stackalloc int[count + rangeValues];
		for ( int i = 0; i < rice.Length; i++ )
			rice[i] = bits.ReadUnary();
		if ( lowBits > 0 )
		{
			for ( int i = 0; i < count; i++ )
				rice[i] = rice[i] << lowBits | (int)bits.Read( lowBits );
		}

		int sum = 0x1E;
		for ( int i = 0; i < count; i++ )
		{
			int delta = Unzigzag( rice[i] );
			int length = delta + (sum >> 2) + 1;
			if ( length < 1 || length > MaxCodeLength ) throw Corrupt( "bad Huffman code length" );
			codeLengths[i] = (byte)length;
			sum += delta;
		}

		Span<int> rangeStart = stackalloc int[128];
		Span<int> rangeCount = stackalloc int[128];
		int ranges = ReadSymbolRanges( ref bits, count, rice[count..], rangeStart, rangeCount );

		int next = 0;
		for ( int r = 0; r < ranges; r++ )
		{
			for ( int j = 0; j < rangeCount[r]; j++ )
				symbols[next++] = (byte)(rangeStart[r] + j);
		}

		return count;
	}
}
