namespace Cyberpunk2077;

internal sealed class VorbisCodebook
{
	const int SyncPattern = 0x564342;
	const int MaxTableBits = 10;
	const int FullDepth = byte.MaxValue;

	const long MaxVectorValues = 1 << 24;

	public int Dimensions { get; }
	public int Entries { get; }
	public bool HasVectors => _vectors is not null;

	readonly float[] _vectors;

	readonly int _tableBits;
	readonly int[] _tableValue;
	readonly byte[] _tableLength;

	// Child pairs: 0 = no codeword, positive = internal node index, negative = ~entry.
	readonly int[] _tree;

	const byte TableContinue = byte.MaxValue;

	public VorbisCodebook( ref VorbisBitReader reader )
	{
		if ( reader.Read( 24 ) != SyncPattern )
			throw new InvalidDataException( "Vorbis codebook has an invalid sync pattern" );

		Dimensions = (int)reader.Read( 16 );
		Entries = (int)reader.Read( 24 );

		var lengths = ReadLengths( ref reader, Entries );
		var lookupType = (int)reader.Read( 4 );

		if ( lookupType is 1 or 2 )
			_vectors = ReadVectors( ref reader, lookupType );
		else if ( lookupType != 0 )
			throw new InvalidDataException( $"Vorbis codebook has unsupported lookup type {lookupType}" );

		if ( reader.EndOfPacket )
			throw new InvalidDataException( "Vorbis setup header ended inside a codebook" );

		_tree = BuildTree( lengths, out var maxLength );
		if ( maxLength > 0 )
		{
			_tableBits = Math.Min( maxLength, MaxTableBits );
			_tableValue = new int[1 << _tableBits];
			_tableLength = new byte[1 << _tableBits];
			FillTable( 0, 0, 0 );
		}
	}

	static byte[] ReadLengths( ref VorbisBitReader reader, int entries )
	{
		var lengths = new byte[entries];

		if ( reader.ReadBit() )
		{
			var entry = 0;
			var length = (int)reader.Read( 5 ) + 1;
			while ( entry < entries )
			{
				if ( length > 32 || reader.EndOfPacket )
					throw new InvalidDataException( "Vorbis ordered codebook is malformed" );

				var count = (int)reader.Read( VorbisBitReader.ILog( entries - entry ) );
				if ( count > entries - entry )
					throw new InvalidDataException( "Vorbis ordered codebook declares too many entries" );

				lengths.AsSpan( entry, count ).Fill( (byte)length );
				entry += count;
				length++;
			}

			return lengths;
		}

		var sparse = reader.ReadBit();
		for ( var i = 0; i < entries; i++ )
		{
			if ( sparse && !reader.ReadBit() )
				continue;

			lengths[i] = (byte)(reader.Read( 5 ) + 1);

			if ( reader.EndOfPacket )
				throw new InvalidDataException( "Vorbis setup header ended inside codeword lengths" );
		}

		return lengths;
	}

	float[] ReadVectors( ref VorbisBitReader reader, int lookupType )
	{
		var minimum = UnpackFloat( reader.Read( 32 ) );
		var delta = UnpackFloat( reader.Read( 32 ) );
		var valueBits = (int)reader.Read( 4 ) + 1;
		var sequenceP = reader.ReadBit();

		if ( Dimensions == 0 || Entries == 0 )
			throw new InvalidDataException( "Vorbis VQ codebook has no entries or dimensions" );

		if ( (long)Entries * Dimensions > MaxVectorValues )
			throw new InvalidDataException( "Vorbis VQ codebook is too large" );

		var lookupValues = lookupType == 1 ? Lookup1Values( Entries, Dimensions ) : Entries * Dimensions;
		if ( lookupValues == 0 )
			throw new InvalidDataException( "Vorbis VQ codebook has no lookup values" );

		var multiplicands = new int[lookupValues];
		for ( var i = 0; i < lookupValues; i++ )
			multiplicands[i] = (int)reader.Read( valueBits );

		if ( reader.EndOfPacket )
			throw new InvalidDataException( "Vorbis setup header ended inside VQ multiplicands" );

		var vectors = new float[Entries * Dimensions];
		for ( var entry = 0; entry < Entries; entry++ )
		{
			var last = 0.0f;
			long indexDivisor = 1;
			var output = vectors.AsSpan( entry * Dimensions, Dimensions );

			for ( var i = 0; i < Dimensions; i++ )
			{
				var offset = lookupType == 1
					? (int)(entry / indexDivisor % lookupValues)
					: entry * Dimensions + i;

				var value = multiplicands[offset] * delta + minimum + last;
				output[i] = value;

				if ( sequenceP )
					last = value;

				if ( lookupType == 1 )
					indexDivisor *= lookupValues;
			}
		}

		return vectors;
	}

	static int Lookup1Values( int entries, int dimensions )
	{
		var r = (int)Math.Floor( Math.Pow( entries, 1.0 / dimensions ) );
		while ( PowerAtMost( r + 1, dimensions, entries ) )
			r++;
		while ( r > 0 && !PowerAtMost( r, dimensions, entries ) )
			r--;
		return r;
	}

	static bool PowerAtMost( long value, int exponent, long limit )
	{
		long result = 1;
		for ( var i = 0; i < exponent; i++ )
		{
			result *= value;
			if ( result > limit )
				return false;
		}

		return true;
	}

	static float UnpackFloat( uint packed )
	{
		double mantissa = packed & 0x1FFFFF;
		var exponent = (int)((packed & 0x7FE00000) >> 21);
		if ( (packed & 0x80000000) != 0 )
			mantissa = -mantissa;

		return (float)(mantissa * Math.Pow( 2, exponent - 788 ));
	}

	static int[] BuildTree( byte[] lengths, out int maxLength )
	{
		maxLength = 0;
		var used = 0;
		var firstUsed = -1;
		for ( var i = 0; i < lengths.Length; i++ )
		{
			if ( lengths[i] == 0 )
				continue;

			used++;
			maxLength = Math.Max( maxLength, lengths[i] );
			if ( firstUsed < 0 )
				firstUsed = i;
		}

		if ( used == 0 )
			return Array.Empty<int>();

		if ( used == 1 )
		{
			// Single-entry codebooks sink one bit and return the entry whatever its value (spec errata 20150226).
			if ( lengths[firstUsed] != 1 )
				throw new InvalidDataException( "Vorbis single-entry codebook must have a codeword length of 1" );

			return new[] { ~firstUsed, ~firstUsed };
		}

		var children = new List<int> { 0, 0 };
		var minFree = new List<byte> { 1 };
		Span<int> path = stackalloc int[33];

		for ( var entry = 0; entry < lengths.Length; entry++ )
		{
			int length = lengths[entry];
			if ( length == 0 )
				continue;

			if ( minFree[0] > length )
				throw new InvalidDataException( "Vorbis codebook is overspecified" );

			var node = 0;
			var depth = 0;
			while ( true )
			{
				path[depth] = node;

				var side = SlotFreeDepth( children, minFree, node, 0, depth ) <= length ? 0 : 1;
				var slot = node * 2 + side;

				if ( depth + 1 == length )
				{
					children[slot] = ~entry;
					break;
				}

				if ( children[slot] == 0 )
				{
					children[slot] = minFree.Count;
					children.Add( 0 );
					children.Add( 0 );
					minFree.Add( (byte)(depth + 2) );
				}

				node = children[slot];
				depth++;
			}

			for ( var d = depth; d >= 0; d-- )
			{
				var n = path[d];
				minFree[n] = (byte)Math.Min( SlotFreeDepth( children, minFree, n, 0, d ), SlotFreeDepth( children, minFree, n, 1, d ) );
			}
		}

		return children.ToArray();
	}

	static int SlotFreeDepth( List<int> children, List<byte> minFree, int node, int side, int depth )
	{
		var child = children[node * 2 + side];
		if ( child == 0 )
			return depth + 1;

		return child < 0 ? FullDepth : minFree[child];
	}

	void FillTable( int node, int depth, int path )
	{
		for ( var side = 0; side < 2; side++ )
		{
			var child = _tree[node * 2 + side];
			if ( child == 0 )
				continue;

			var childPath = path | (side << depth);
			var childDepth = depth + 1;

			if ( child < 0 )
			{
				for ( var high = 0; high < 1 << (_tableBits - childDepth); high++ )
				{
					var index = childPath | (high << childDepth);
					_tableValue[index] = ~child;
					_tableLength[index] = (byte)childDepth;
				}
			}
			else if ( childDepth == _tableBits )
			{
				_tableValue[childPath] = child;
				_tableLength[childPath] = TableContinue;
			}
			else
			{
				FillTable( child, childDepth, childPath );
			}
		}
	}

	public int DecodeScalar( ref VorbisBitReader reader )
	{
		if ( _tableBits == 0 )
		{
			reader.MarkEndOfPacket();
			return -1;
		}

		var index = (int)reader.Peek( _tableBits );
		int length = _tableLength[index];

		if ( length == 0 )
		{
			reader.MarkEndOfPacket();
			return -1;
		}

		if ( length != TableContinue )
			return reader.Skip( length ) ? _tableValue[index] : -1;

		if ( !reader.Skip( _tableBits ) )
			return -1;

		var node = _tableValue[index];
		while ( true )
		{
			var bit = (int)reader.Read( 1 );
			if ( reader.EndOfPacket )
				return -1;

			var child = _tree[node * 2 + bit];
			if ( child == 0 )
			{
				reader.MarkEndOfPacket();
				return -1;
			}

			if ( child < 0 )
				return ~child;

			node = child;
		}
	}

	public ReadOnlySpan<float> GetVector( int entry ) => _vectors.AsSpan( entry * Dimensions, Dimensions );
}
