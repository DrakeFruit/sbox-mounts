using System.Numerics;

namespace Cyberpunk2077;

// tANS arrays: a symbol weight table (MSB-first bits), then 5 interleaved decoder states fed by two LSB-first bit
// streams, one read forwards from the start of the data and one backwards from its end. The final states are the last 5 bytes.
internal sealed partial class KrakenDecoder
{
	// Per state: next state base << 16 | bits to read << 8 | symbol.
	readonly uint[] tansTable = new uint[2048];

	void DecodeTans( ReadOnlySpan<byte> src, Span<byte> dst )
	{
		if ( src.Length < 8 || dst.Length < 5 ) throw Corrupt( "truncated tANS array" );

		var header = new MsbBits( src );
		if ( header.Read( 1 ) != 0 ) throw Corrupt( "bad tANS header" );
		int tableBits = (int)header.Read( 2 ) + 8;
		BuildTansTable( ref header, tableBits );

		int read = header.BytesUsed;
		if ( read >= src.Length ) throw Corrupt( "truncated tANS array" );

		var data = src[read..];
		var forward = new LsbBits( data );
		var backward = new LsbBits( data, true );

		Span<int> states = stackalloc int[5];
		states[0] = (int)forward.Read( tableBits );
		states[1] = (int)backward.Read( tableBits );
		states[2] = (int)forward.Read( tableBits );
		states[3] = (int)backward.Read( tableBits );
		states[4] = (int)forward.Read( tableBits );

		ReadOnlySpan<uint> table = tansTable;
		int count = dst.Length - 5, state = 0;
		bool fromForward = true;
		for ( int i = 0; i < count; i++ )
		{
			uint entry = table[states[state]];
			dst[i] = (byte)entry;
			int bits = (int)(entry >> 8) & 0xFF;
			states[state] = (int)(entry >> 16) + (int)(fromForward ? forward.Read( bits ) : backward.Read( bits ));

			if ( ++state == 5 )
			{
				state = 0;
				fromForward = !fromForward;
			}
		}

		if ( forward.BytesUsed + backward.BytesUsed != data.Length ) throw Corrupt( "tANS stream size mismatch" );

		for ( int i = 0; i < 5; i++ )
		{
			if ( states[i] > 255 ) throw Corrupt( "bad tANS final state" );
			dst[count + i] = (byte)states[i];
		}
	}

	void BuildTansTable( ref MsbBits bits, int tableBits )
	{
		int tableSize = 1 << tableBits;

		// Weight 1 symbols get the last slots in symbol order; the rest are spread by SpreadTansSymbol, in symbol order.
		Span<byte> singles = stackalloc byte[256];
		Span<int> weighted = stackalloc int[256]; // symbol << 16 | weight
		int singleCount = 0, weightedCount = 0;

		if ( bits.Read( 1 ) != 0 )
		{
			int lowBits = (int)bits.Read( 3 );
			int count = (int)bits.Read( 8 ) + 1;
			if ( count < 2 ) throw Corrupt( "bad tANS table" );
			int rangeValues = ReadRangeValueCount( ref bits, count );

			Span<int> rice = stackalloc int[count + rangeValues];
			for ( int i = 0; i < rice.Length; i++ )
				rice[i] = bits.ReadUnary();

			Span<int> rangeStart = stackalloc int[128];
			Span<int> rangeCount = stackalloc int[128];
			int ranges = ReadSymbolRanges( ref bits, count, rice[count..], rangeStart, rangeCount );

			int average = 6, total = 0, next = 0;
			for ( int r = 0; r < ranges; r++ )
			{
				for ( int j = 0; j < rangeCount[r]; j++ )
				{
					int extraBits = lowBits + rice[next++];
					if ( extraBits > 15 ) throw Corrupt( "bad tANS weight" );
					int value = (int)bits.Read( extraBits ) + (1 << extraBits) - (1 << lowBits);

					int quarter = average >> 2;
					int limit = 2 * quarter;
					if ( value <= limit ) value = quarter + Unzigzag( value );
					if ( limit > value ) limit = value;
					int weight = value + 1;
					average += limit - quarter;

					int symbol = rangeStart[r] + j;
					if ( weight == 1 ) singles[singleCount++] = (byte)symbol;
					else weighted[weightedCount++] = symbol << 16 | weight;

					total += weight;
					if ( total > tableSize ) throw Corrupt( "bad tANS weights" );
				}
			}

			if ( total != tableSize ) throw Corrupt( "bad tANS weights" );
		}
		else
		{
			Span<bool> seen = stackalloc bool[256];
			int count = (int)bits.Read( 3 ) + 1;
			int deltaBits = (int)bits.Read( 4 );
			if ( deltaBits == 0 || deltaBits > tableBits ) throw Corrupt( "bad tANS table" );

			int weight = 0, total = 0;
			for ( int i = 0; i < count; i++ )
			{
				int symbol = (int)bits.Read( 8 );
				if ( seen[symbol] ) throw Corrupt( "bad tANS table" );
				seen[symbol] = true;

				weight += (int)bits.Read( deltaBits );
				if ( weight == 0 ) throw Corrupt( "bad tANS weight" );

				if ( weight == 1 ) singles[singleCount++] = (byte)symbol;
				else weighted[weightedCount++] = symbol << 16 | weight;
				total += weight;
			}

			int last = (int)bits.Read( 8 );
			if ( seen[last] ) throw Corrupt( "bad tANS table" );
			int rest = tableSize - total;
			if ( rest < weight || rest <= 1 ) throw Corrupt( "bad tANS weights" );
			weighted[weightedCount++] = last << 16 | rest;

			SortAscending( singles[..singleCount] );
			SortAscending( weighted[..weightedCount] );
		}

		var table = tansTable.AsSpan( 0, tableSize );
		int spread = tableSize - singleCount;
		for ( int i = 0; i < singleCount; i++ )
			table[spread + i] = (uint)(tableBits << 8 | singles[i]);

		// The spread slots form 4 consecutive buckets. A symbol's k-th slot goes to bucket (slots before it + k) & 3;
		// its sub-states (weight .. 2 * weight - 1) are handed out in bucket order.
		Span<int> bucketNext = stackalloc int[4];
		int quarterSize = spread >> 2, remainder = spread & 3;
		for ( int j = 1; j < 4; j++ )
			bucketNext[j] = bucketNext[j - 1] + quarterSize + (remainder > j - 1 ? 1 : 0);

		int before = 0;
		for ( int i = 0; i < weightedCount; i++ )
		{
			int symbol = weighted[i] >> 16;
			int weight = weighted[i] & 0xFFFF;
			int subState = weight;

			for ( int j = 0; j < 4; j++ )
			{
				for ( int n = (weight - ((j - before) & 3) + 3) >> 2; n > 0; n-- )
				{
					int readBits = tableBits - BitOperations.Log2( (uint)subState );
					int nextBase = (subState << readBits) - tableSize;
					table[bucketNext[j]++] = (uint)(nextBase << 16 | readBits << 8 | symbol);
					subState++;
				}
			}

			before += weight;
		}
	}

	static void SortAscending<T>( Span<T> items ) where T : IComparable<T>
	{
		for ( int i = 1; i < items.Length; i++ )
		{
			var item = items[i];
			int j = i - 1;
			for ( ; j >= 0 && items[j].CompareTo( item ) > 0; j-- )
				items[j + 1] = items[j];
			items[j + 1] = item;
		}
	}
}
