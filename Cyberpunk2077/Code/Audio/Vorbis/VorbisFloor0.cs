namespace Cyberpunk2077;

internal sealed class VorbisFloor0 : VorbisFloor
{
	readonly VorbisCodebook[] _codebooks;
	readonly int _order;
	readonly int _barkMapSize;
	readonly int _amplitudeBits;
	readonly int _amplitudeOffset;
	readonly int[] _books;
	readonly int _bookBits;
	readonly int _shortHalf;
	readonly int[] _shortMap;
	readonly int[] _longMap;

	readonly int[] _amplitude;
	readonly float[][] _coefficients;
	readonly double[] _cosCoefficients;

	public VorbisFloor0( ref VorbisBitReader reader, VorbisCodebook[] codebooks, int channels, int blockSize0, int blockSize1 )
	{
		_codebooks = codebooks;
		_order = (int)reader.Read( 8 );
		var rate = (int)reader.Read( 16 );
		_barkMapSize = (int)reader.Read( 16 );
		_amplitudeBits = (int)reader.Read( 6 );
		_amplitudeOffset = (int)reader.Read( 8 );

		_books = new int[reader.Read( 4 ) + 1];
		var maxDimensions = 0;
		for ( var i = 0; i < _books.Length; i++ )
		{
			_books[i] = (int)reader.Read( 8 );
			maxDimensions = Math.Max( maxDimensions, GetCodebook( codebooks, _books[i], true ).Dimensions );
		}

		if ( reader.EndOfPacket )
			throw new InvalidDataException( "Vorbis setup header ended inside a floor 0 configuration" );

		if ( _order == 0 || rate == 0 || _barkMapSize == 0 || _amplitudeBits == 0 )
			throw new InvalidDataException( "Vorbis floor 0 configuration is degenerate" );

		_bookBits = VorbisBitReader.ILog( _books.Length );
		_shortHalf = blockSize0 / 2;
		_shortMap = BuildBarkMap( blockSize0 / 2, rate );
		_longMap = blockSize1 == blockSize0 ? _shortMap : BuildBarkMap( blockSize1 / 2, rate );

		_amplitude = new int[channels];
		_coefficients = new float[channels][];
		for ( var i = 0; i < channels; i++ )
			_coefficients[i] = new float[_order + maxDimensions];

		_cosCoefficients = new double[_order];
	}

	int[] BuildBarkMap( int n, int rate )
	{
		var map = new int[n];
		var scale = _barkMapSize / Bark( 0.5 * rate );
		for ( var i = 0; i < n; i++ )
			map[i] = Math.Min( _barkMapSize - 1, (int)Math.Floor( Bark( (double)rate * i / (2.0 * n) ) * scale ) );

		return map;
	}

	static double Bark( double x ) => 13.1 * Math.Atan( 0.00074 * x ) + 2.24 * Math.Atan( 0.0000000185 * x * x ) + 0.0001 * x;

	public override bool Decode( ref VorbisBitReader reader, int channel )
	{
		var amplitude = (int)reader.Read( _amplitudeBits );
		if ( amplitude == 0 || reader.EndOfPacket )
			return false;

		var bookNumber = (int)reader.Read( _bookBits );
		if ( reader.EndOfPacket || bookNumber >= _books.Length )
			return false;

		var book = _codebooks[_books[bookNumber]];
		var coefficients = _coefficients[channel];
		var count = 0;
		var last = 0.0f;

		while ( count < _order )
		{
			var entry = book.DecodeScalar( ref reader );
			if ( entry < 0 )
				return false;

			var vector = book.GetVector( entry );
			for ( var j = 0; j < vector.Length; j++ )
				coefficients[count + j] = vector[j] + last;

			count += vector.Length;
			last = coefficients[count - 1];
		}

		_amplitude[channel] = amplitude;
		return true;
	}

	public override void Apply( int channel, Span<float> spectrum, int halfBlock )
	{
		var map = halfBlock == _shortHalf ? _shortMap : _longMap;
		var coefficients = _coefficients[channel];
		var amplitude = _amplitude[channel];
		var oddOrder = (_order & 1) != 0;
		var amplitudeScale = (double)amplitude * _amplitudeOffset / ((1L << _amplitudeBits) - 1);

		for ( var j = 0; j < _order; j++ )
			_cosCoefficients[j] = Math.Cos( coefficients[j] );

		var i = 0;
		while ( i < halfBlock )
		{
			var cosOmega = Math.Cos( Math.PI * map[i] / _barkMapSize );

			double p, q;
			if ( oddOrder )
			{
				p = 1 - cosOmega * cosOmega;
				q = 0.25;
			}
			else
			{
				p = (1 - cosOmega) / 2;
				q = (1 + cosOmega) / 2;
			}

			// p takes the odd-indexed coefficients and q the even ones; for odd orders q has the extra term.
			for ( var j = 1; j < _order; j += 2 )
			{
				var d = _cosCoefficients[j] - cosOmega;
				p *= 4 * d * d;
			}

			for ( var j = 0; j < _order; j += 2 )
			{
				var d = _cosCoefficients[j] - cosOmega;
				q *= 4 * d * d;
			}

			var value = (float)Math.Exp( 0.11512925 * (amplitudeScale / Math.Sqrt( p + q ) - _amplitudeOffset) );

			var bark = map[i];
			do
			{
				spectrum[i] *= value;
				i++;
			}
			while ( i < halfBlock && map[i] == bark );
		}
	}
}
