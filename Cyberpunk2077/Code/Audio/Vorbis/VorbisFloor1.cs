namespace Cyberpunk2077;

internal sealed class VorbisFloor1 : VorbisFloor
{
	const int MaxValues = 65;

	static readonly int[] Ranges = { 256, 128, 86, 64 };

	readonly VorbisCodebook[] _codebooks;
	readonly int[] _partitionClass;
	readonly int[] _classDimensions;
	readonly int[] _classSubclasses;
	readonly int[] _classMasterbook;
	readonly int[][] _subclassBooks;
	readonly int _multiplier;
	readonly int _range;
	readonly int _yBits;
	readonly int[] _x;
	readonly int[] _lowNeighbor;
	readonly int[] _highNeighbor;
	readonly int[] _sortedOrder;

	readonly int[][] _channelY;
	readonly int[] _finalY;
	readonly bool[] _step2;

	public VorbisFloor1( ref VorbisBitReader reader, VorbisCodebook[] codebooks, int channels )
	{
		_codebooks = codebooks;

		var partitions = (int)reader.Read( 5 );
		_partitionClass = new int[partitions];
		var maximumClass = -1;
		for ( var i = 0; i < partitions; i++ )
		{
			_partitionClass[i] = (int)reader.Read( 4 );
			maximumClass = Math.Max( maximumClass, _partitionClass[i] );
		}

		var classCount = maximumClass + 1;
		_classDimensions = new int[classCount];
		_classSubclasses = new int[classCount];
		_classMasterbook = new int[classCount];
		_subclassBooks = new int[classCount][];

		for ( var i = 0; i < classCount; i++ )
		{
			_classDimensions[i] = (int)reader.Read( 3 ) + 1;
			_classSubclasses[i] = (int)reader.Read( 2 );
			_classMasterbook[i] = -1;

			if ( _classSubclasses[i] != 0 )
			{
				_classMasterbook[i] = (int)reader.Read( 8 );
				GetCodebook( codebooks, _classMasterbook[i], false );
			}

			_subclassBooks[i] = new int[1 << _classSubclasses[i]];
			for ( var j = 0; j < _subclassBooks[i].Length; j++ )
			{
				var book = (int)reader.Read( 8 ) - 1;
				if ( book >= 0 )
					GetCodebook( codebooks, book, false );

				_subclassBooks[i][j] = book;
			}
		}

		_multiplier = (int)reader.Read( 2 ) + 1;
		_range = Ranges[_multiplier - 1];
		_yBits = VorbisBitReader.ILog( _range - 1 );

		var rangeBits = (int)reader.Read( 4 );
		var values = 2;
		foreach ( var partitionClass in _partitionClass )
			values += _classDimensions[partitionClass];

		if ( values > MaxValues )
			throw new InvalidDataException( $"Vorbis floor 1 has {values} points, the maximum is {MaxValues}" );

		_x = new int[values];
		_x[1] = 1 << rangeBits;
		for ( var i = 2; i < values; i++ )
			_x[i] = (int)reader.Read( rangeBits );

		if ( reader.EndOfPacket )
			throw new InvalidDataException( "Vorbis setup header ended inside a floor 1 configuration" );

		for ( var i = 0; i < values; i++ )
		{
			for ( var j = 0; j < i; j++ )
			{
				if ( _x[i] == _x[j] )
					throw new InvalidDataException( "Vorbis floor 1 has duplicate X positions" );
			}
		}

		_lowNeighbor = new int[values];
		_highNeighbor = new int[values];
		for ( var i = 2; i < values; i++ )
		{
			var low = 0;
			var high = 1;
			for ( var j = 0; j < i; j++ )
			{
				if ( _x[j] < _x[i] && _x[j] > _x[low] )
					low = j;
				if ( _x[j] > _x[i] && _x[j] < _x[high] )
					high = j;
			}

			_lowNeighbor[i] = low;
			_highNeighbor[i] = high;
		}

		_sortedOrder = Enumerable.Range( 0, values ).OrderBy( i => _x[i] ).ToArray();

		_channelY = new int[channels][];
		for ( var i = 0; i < channels; i++ )
			_channelY[i] = new int[values];

		_finalY = new int[values];
		_step2 = new bool[values];
	}

	public override bool Decode( ref VorbisBitReader reader, int channel )
	{
		if ( !reader.ReadBit() )
			return false;

		var y = _channelY[channel];
		y[0] = (int)reader.Read( _yBits );
		y[1] = (int)reader.Read( _yBits );

		var offset = 2;
		foreach ( var partitionClass in _partitionClass )
		{
			var dimensions = _classDimensions[partitionClass];
			var subclassBits = _classSubclasses[partitionClass];
			var subclassMask = (1 << subclassBits) - 1;
			var classValue = 0;

			if ( subclassBits > 0 )
			{
				classValue = _codebooks[_classMasterbook[partitionClass]].DecodeScalar( ref reader );
				if ( classValue < 0 )
					return false;
			}

			for ( var j = 0; j < dimensions; j++ )
			{
				var book = _subclassBooks[partitionClass][classValue & subclassMask];
				classValue >>= subclassBits;

				if ( book < 0 )
				{
					y[offset + j] = 0;
					continue;
				}

				var value = _codebooks[book].DecodeScalar( ref reader );
				if ( value < 0 )
					return false;

				y[offset + j] = value;
			}

			offset += dimensions;
		}

		return !reader.EndOfPacket;
	}

	public override void Apply( int channel, Span<float> spectrum, int halfBlock )
	{
		var y = _channelY[channel];
		var values = _x.Length;

		_step2[0] = true;
		_step2[1] = true;
		_finalY[0] = y[0];
		_finalY[1] = y[1];

		for ( var i = 2; i < values; i++ )
		{
			var low = _lowNeighbor[i];
			var high = _highNeighbor[i];
			var predicted = RenderPoint( _x[low], _finalY[low], _x[high], _finalY[high], _x[i] );

			var value = y[i];
			var highRoom = _range - predicted;
			var lowRoom = predicted;
			var room = highRoom < lowRoom ? highRoom * 2 : lowRoom * 2;

			if ( value == 0 )
			{
				_step2[i] = false;
				_finalY[i] = predicted;
				continue;
			}

			_step2[low] = true;
			_step2[high] = true;
			_step2[i] = true;

			if ( value >= room )
				_finalY[i] = highRoom > lowRoom ? value - lowRoom + predicted : predicted - value + highRoom - 1;
			else
				_finalY[i] = (value & 1) != 0 ? predicted - (value + 1) / 2 : predicted + value / 2;
		}

		for ( var i = 0; i < values; i++ )
			_finalY[i] = Math.Clamp( _finalY[i], 0, _range - 1 );

		var lx = 0;
		var ly = _finalY[_sortedOrder[0]] * _multiplier;
		var hx = 0;
		var hy = 0;

		for ( var i = 1; i < values; i++ )
		{
			var index = _sortedOrder[i];
			if ( !_step2[index] )
				continue;

			hx = _x[index];
			hy = _finalY[index] * _multiplier;
			RenderLine( lx, ly, hx, hy, spectrum, halfBlock );
			lx = hx;
			ly = hy;
		}

		if ( hx < halfBlock )
			RenderLine( hx, hy, halfBlock, hy, spectrum, halfBlock );
	}

	static int RenderPoint( int x0, int y0, int x1, int y1, int x )
	{
		var dy = y1 - y0;
		var adx = x1 - x0;
		var offset = Math.Abs( dy ) * (x - x0) / adx;
		return dy < 0 ? y0 - offset : y0 + offset;
	}

	static void RenderLine( int x0, int y0, int x1, int y1, Span<float> spectrum, int halfBlock )
	{
		if ( x0 >= halfBlock || x1 <= x0 )
			return;

		var dy = y1 - y0;
		var adx = x1 - x0;
		var baseStep = dy / adx;
		var stepY = dy < 0 ? baseStep - 1 : baseStep + 1;
		var ady = Math.Abs( dy ) - Math.Abs( baseStep ) * adx;
		var end = Math.Min( x1, halfBlock );

		var y = y0;
		var error = 0;
		spectrum[x0] *= InverseDbTable[Math.Clamp( y, 0, 255 )];

		for ( var x = x0 + 1; x < end; x++ )
		{
			error += ady;
			if ( error >= adx )
			{
				error -= adx;
				y += stepY;
			}
			else
			{
				y += baseStep;
			}

			spectrum[x] *= InverseDbTable[Math.Clamp( y, 0, 255 )];
		}
	}

	// floor1_inverse_dB_table (spec section 10.1)
	static readonly float[] InverseDbTable =
	{
		1.0649863e-07f, 1.1341951e-07f, 1.2079015e-07f, 1.2863978e-07f, 1.3699951e-07f, 1.4590251e-07f, 1.5538408e-07f, 1.6548181e-07f,
		1.7623575e-07f, 1.8768855e-07f, 1.9988561e-07f, 2.1287530e-07f, 2.2670913e-07f, 2.4144197e-07f, 2.5713223e-07f, 2.7384213e-07f,
		2.9163793e-07f, 3.1059021e-07f, 3.3077411e-07f, 3.5226968e-07f, 3.7516214e-07f, 3.9954229e-07f, 4.2550680e-07f, 4.5315863e-07f,
		4.8260743e-07f, 5.1396998e-07f, 5.4737065e-07f, 5.8294187e-07f, 6.2082472e-07f, 6.6116941e-07f, 7.0413592e-07f, 7.4989464e-07f,
		7.9862701e-07f, 8.5052630e-07f, 9.0579828e-07f, 9.6466216e-07f, 1.0273513e-06f, 1.0941144e-06f, 1.1652161e-06f, 1.2409384e-06f,
		1.3215816e-06f, 1.4074654e-06f, 1.4989305e-06f, 1.5963394e-06f, 1.7000785e-06f, 1.8105592e-06f, 1.9282195e-06f, 2.0535261e-06f,
		2.1869758e-06f, 2.3290978e-06f, 2.4804557e-06f, 2.6416497e-06f, 2.8133190e-06f, 2.9961443e-06f, 3.1908506e-06f, 3.3982101e-06f,
		3.6190449e-06f, 3.8542308e-06f, 4.1047004e-06f, 4.3714470e-06f, 4.6555282e-06f, 4.9580707e-06f, 5.2802740e-06f, 5.6234160e-06f,
		5.9888572e-06f, 6.3780469e-06f, 6.7925283e-06f, 7.2339451e-06f, 7.7040476e-06f, 8.2047000e-06f, 8.7378876e-06f, 9.3057248e-06f,
		9.9104632e-06f, 1.0554501e-05f, 1.1240392e-05f, 1.1970856e-05f, 1.2748789e-05f, 1.3577278e-05f, 1.4459606e-05f, 1.5399272e-05f,
		1.6400004e-05f, 1.7465768e-05f, 1.8600792e-05f, 1.9809576e-05f, 2.1096914e-05f, 2.2467911e-05f, 2.3928002e-05f, 2.5482978e-05f,
		2.7139006e-05f, 2.8902651e-05f, 3.0780908e-05f, 3.2781225e-05f, 3.4911534e-05f, 3.7180282e-05f, 3.9596466e-05f, 4.2169667e-05f,
		4.4910090e-05f, 4.7828601e-05f, 5.0936773e-05f, 5.4246931e-05f, 5.7772202e-05f, 6.1526565e-05f, 6.5524908e-05f, 6.9783085e-05f,
		7.4317983e-05f, 7.9147585e-05f, 8.4291040e-05f, 8.9768747e-05f, 9.5602426e-05f, 0.00010181521f, 0.00010843174f, 0.00011547824f,
		0.00012298267f, 0.00013097477f, 0.00013948625f, 0.00014855085f, 0.00015820453f, 0.00016848555f, 0.00017943469f, 0.00019109536f,
		0.00020351382f, 0.00021673929f, 0.00023082423f, 0.00024582449f, 0.00026179955f, 0.00027881276f, 0.00029693158f, 0.00031622787f,
		0.00033677814f, 0.00035866388f, 0.00038197188f, 0.00040679456f, 0.00043323036f, 0.00046138411f, 0.00049136745f, 0.00052329927f,
		0.00055730621f, 0.00059352311f, 0.00063209358f, 0.00067317058f, 0.00071691700f, 0.00076350630f, 0.00081312324f, 0.00086596457f,
		0.00092223983f, 0.00098217216f, 0.0010459992f, 0.0011139742f, 0.0011863665f, 0.0012634633f, 0.0013455702f, 0.0014330129f,
		0.0015261382f, 0.0016253153f, 0.0017309374f, 0.0018434235f, 0.0019632195f, 0.0020908006f, 0.0022266726f, 0.0023713743f,
		0.0025254795f, 0.0026895994f, 0.0028643847f, 0.0030505286f, 0.0032487691f, 0.0034598925f, 0.0036847358f, 0.0039241906f,
		0.0041792066f, 0.0044507950f, 0.0047400328f, 0.0050480668f, 0.0053761186f, 0.0057254891f, 0.0060975636f, 0.0064938176f,
		0.0069158225f, 0.0073652516f, 0.0078438871f, 0.0083536271f, 0.0088964928f, 0.009474637f, 0.010090352f, 0.010746080f,
		0.011444421f, 0.012188144f, 0.012980198f, 0.013823725f, 0.014722068f, 0.015678791f, 0.016697687f, 0.017782797f,
		0.018938423f, 0.020169149f, 0.021479854f, 0.022875735f, 0.024362330f, 0.025945531f, 0.027631618f, 0.029427276f,
		0.031339626f, 0.033376252f, 0.035545228f, 0.037855157f, 0.040315199f, 0.042935108f, 0.045725273f, 0.048696758f,
		0.051861348f, 0.055231591f, 0.058820850f, 0.062643361f, 0.066714279f, 0.071049749f, 0.075666962f, 0.080584227f,
		0.085821044f, 0.091398179f, 0.097337747f, 0.10366330f, 0.11039993f, 0.11757434f, 0.12521498f, 0.13335215f,
		0.14201813f, 0.15124727f, 0.16107617f, 0.17154380f, 0.18269168f, 0.19456402f, 0.20720788f, 0.22067342f,
		0.23501402f, 0.25028656f, 0.26655159f, 0.28387361f, 0.30232132f, 0.32196786f, 0.34289114f, 0.36517414f,
		0.38890521f, 0.41417847f, 0.44109412f, 0.46975890f, 0.50028648f, 0.53279791f, 0.56742212f, 0.60429640f,
		0.64356699f, 0.68538959f, 0.72993007f, 0.77736504f, 0.82788260f, 0.88168307f, 0.9389798f, 1.0f
	};
}
