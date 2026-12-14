namespace Cyberpunk2077;

internal sealed class VorbisResidue
{
	const int Passes = 8;

	static readonly bool[] DecodeAll = [false];

	readonly VorbisCodebook[] _codebooks;
	readonly int _type;
	readonly int _begin;
	readonly int _end;
	readonly int _partitionSize;
	readonly int _classifications;
	readonly VorbisCodebook _classbook;

	// Codebook per [classification * 8 + pass]; -1 when that pass codes nothing.
	readonly int[] _books;

	readonly int[] _classes;
	readonly int _classStride;
	readonly float[] _interleaved;
	readonly float[][] _interleavedBundle;

	public VorbisResidue( ref VorbisBitReader reader, VorbisCodebook[] codebooks, int channels, int blockSize1 )
	{
		_codebooks = codebooks;
		_type = (int)reader.Read( 16 );
		if ( _type > 2 )
			throw new InvalidDataException( $"Vorbis residue type {_type} is not valid" );

		_begin = (int)reader.Read( 24 );
		_end = (int)reader.Read( 24 );
		_partitionSize = (int)reader.Read( 24 ) + 1;
		_classifications = (int)reader.Read( 6 ) + 1;
		var classbook = (int)reader.Read( 8 );

		Span<int> cascade = stackalloc int[_classifications];
		for ( var i = 0; i < _classifications; i++ )
		{
			var lowBits = (int)reader.Read( 3 );
			var highBits = reader.ReadBit() ? (int)reader.Read( 5 ) : 0;
			cascade[i] = highBits * 8 + lowBits;
		}

		_books = new int[_classifications * Passes];
		for ( var i = 0; i < _classifications; i++ )
		{
			for ( var pass = 0; pass < Passes; pass++ )
			{
				var book = -1;
				if ( (cascade[i] & (1 << pass)) != 0 )
				{
					book = (int)reader.Read( 8 );
					if ( book >= codebooks.Length || !codebooks[book].HasVectors || codebooks[book].Dimensions == 0 )
						throw new InvalidDataException( $"Vorbis residue references invalid VQ codebook {book}" );
				}

				_books[i * Passes + pass] = book;
			}
		}

		if ( reader.EndOfPacket )
			throw new InvalidDataException( "Vorbis setup header ended inside a residue configuration" );

		if ( classbook >= codebooks.Length )
			throw new InvalidDataException( $"Vorbis residue references missing classbook {classbook}" );

		_classbook = codebooks[classbook];
		if ( _classbook.Dimensions == 0 )
			throw new InvalidDataException( "Vorbis residue classbook has no dimensions" );

		long classwordCombinations = 1;
		for ( var i = 0; i < _classbook.Dimensions; i++ )
		{
			classwordCombinations *= _classifications;
			if ( classwordCombinations > _classbook.Entries )
				throw new InvalidDataException( "Vorbis residue classbook cannot code all classifications" );
		}

		var maxVectorSize = blockSize1 / 2 * (_type == 2 ? channels : 1);
		var maxPartitions = Math.Max( 0, Math.Min( _end, maxVectorSize ) - Math.Min( _begin, maxVectorSize ) ) / _partitionSize;
		_classStride = maxPartitions + _classbook.Dimensions;
		_classes = new int[_classStride * (_type == 2 ? 1 : channels)];

		if ( _type == 2 )
		{
			_interleaved = new float[maxVectorSize];
			_interleavedBundle = new[] { _interleaved };
		}
	}

	public void Decode( ref VorbisBitReader reader, float[][] vectors, ReadOnlySpan<bool> doNotDecode, int count, int halfBlock )
	{
		for ( var i = 0; i < count; i++ )
			vectors[i].AsSpan( 0, halfBlock ).Clear();

		if ( _type != 2 )
		{
			DecodeVectors( ref reader, vectors, doNotDecode, count, halfBlock, _type == 0 );
			return;
		}

		var anyDecoded = false;
		for ( var i = 0; i < count; i++ )
			anyDecoded |= !doNotDecode[i];

		if ( !anyDecoded )
			return;

		var size = halfBlock * count;
		_interleaved.AsSpan( 0, size ).Clear();

		DecodeVectors( ref reader, _interleavedBundle, DecodeAll, 1, size, false );

		for ( var channel = 0; channel < count; channel++ )
		{
			var vector = vectors[channel];
			for ( int i = 0, source = channel; i < halfBlock; i++, source += count )
				vector[i] = _interleaved[source];
		}
	}

	void DecodeVectors( ref VorbisBitReader reader, float[][] vectors, ReadOnlySpan<bool> doNotDecode, int count, int actualSize, bool interleavedPartitions )
	{
		var limitBegin = Math.Min( _begin, actualSize );
		var limitEnd = Math.Min( _end, actualSize );
		if ( limitEnd <= limitBegin )
			return;

		var partitionsToRead = (limitEnd - limitBegin) / _partitionSize;
		var classwordsPerCodeword = _classbook.Dimensions;

		for ( var pass = 0; pass < Passes; pass++ )
		{
			var partition = 0;
			while ( partition < partitionsToRead )
			{
				if ( pass == 0 )
				{
					for ( var j = 0; j < count; j++ )
					{
						if ( doNotDecode[j] )
							continue;

						var codeword = _classbook.DecodeScalar( ref reader );
						if ( codeword < 0 )
							return;

						var classes = _classes.AsSpan( j * _classStride, _classStride );
						for ( var i = classwordsPerCodeword - 1; i >= 0; i-- )
						{
							classes[partition + i] = codeword % _classifications;
							codeword /= _classifications;
						}
					}
				}

				for ( var i = 0; i < classwordsPerCodeword && partition < partitionsToRead; i++, partition++ )
				{
					var offset = limitBegin + partition * _partitionSize;

					for ( var j = 0; j < count; j++ )
					{
						if ( doNotDecode[j] )
							continue;

						var book = _books[_classes[j * _classStride + partition] * Passes + pass];
						if ( book < 0 )
							continue;

						var decoded = interleavedPartitions
							? DecodePartitionFormat0( ref reader, _codebooks[book], vectors[j], offset )
							: DecodePartitionFormat1( ref reader, _codebooks[book], vectors[j], offset, actualSize );

						if ( !decoded )
							return;
					}
				}
			}
		}
	}

	bool DecodePartitionFormat0( ref VorbisBitReader reader, VorbisCodebook book, float[] vector, int offset )
	{
		var dimensions = book.Dimensions;
		var step = _partitionSize / dimensions;

		for ( var i = 0; i < step; i++ )
		{
			var entry = book.DecodeScalar( ref reader );
			if ( entry < 0 )
				return false;

			var values = book.GetVector( entry );
			for ( var j = 0; j < dimensions; j++ )
				vector[offset + i + j * step] += values[j];
		}

		return true;
	}

	bool DecodePartitionFormat1( ref VorbisBitReader reader, VorbisCodebook book, float[] vector, int offset, int actualSize )
	{
		var i = offset;
		var end = offset + _partitionSize;

		while ( i < end )
		{
			var entry = book.DecodeScalar( ref reader );
			if ( entry < 0 )
				return false;

			var values = book.GetVector( entry );
			var n = Math.Min( values.Length, actualSize - i );
			for ( var j = 0; j < n; j++ )
				vector[i + j] += values[j];

			i += values.Length;
		}

		return true;
	}
}
