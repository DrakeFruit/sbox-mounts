namespace Cyberpunk2077;

// y[n] = sum_k X[k] cos( 2pi/N (n + 1/2 + N/4)(k + 1/2) ) for n in [0, N), unnormalized (the encoder carries the scale).
// A DCT-IV of size M = N/2 via an M/2-point FFT with rotations w[j] = e^(-i pi (j + 1/8) / M), followed by an unfold.
internal sealed class VorbisMdct
{
	readonly int _n;
	readonly int _half;
	readonly int _quarter;

	readonly float[] _rotateCos;
	readonly float[] _rotateSin;
	readonly float[] _fftCos;
	readonly float[] _fftSin;
	readonly int[] _bitReverse;

	readonly float[] _real;
	readonly float[] _imaginary;
	readonly float[] _dct;

	public VorbisMdct( int n )
	{
		_n = n;
		_half = n / 2;
		_quarter = n / 4;

		_rotateCos = new float[_quarter];
		_rotateSin = new float[_quarter];
		for ( var j = 0; j < _quarter; j++ )
		{
			var angle = -Math.PI * (j + 0.125) / _half;
			_rotateCos[j] = (float)Math.Cos( angle );
			_rotateSin[j] = (float)Math.Sin( angle );
		}

		_fftCos = new float[_quarter / 2];
		_fftSin = new float[_quarter / 2];
		for ( var k = 0; k < _fftCos.Length; k++ )
		{
			var angle = -2 * Math.PI * k / _quarter;
			_fftCos[k] = (float)Math.Cos( angle );
			_fftSin[k] = (float)Math.Sin( angle );
		}

		var bits = VorbisBitReader.ILog( _quarter ) - 1;
		_bitReverse = new int[_quarter];
		for ( var i = 0; i < _quarter; i++ )
		{
			var reversed = 0;
			for ( var b = 0; b < bits; b++ )
				reversed |= ((i >> b) & 1) << (bits - 1 - b);
			_bitReverse[i] = reversed;
		}

		_real = new float[_quarter];
		_imaginary = new float[_quarter];
		_dct = new float[_half];
	}

	public void Inverse( ReadOnlySpan<float> coefficients, Span<float> output )
	{
		var half = _half;
		var quarter = _quarter;
		coefficients = coefficients[..half];
		output = output[.._n];

		for ( var k = 0; k < quarter; k++ )
		{
			var a = coefficients[2 * k];
			var b = coefficients[half - 1 - 2 * k];
			var c = _rotateCos[k];
			var s = _rotateSin[k];
			var index = _bitReverse[k];
			_real[index] = a * c - b * s;
			_imaginary[index] = a * s + b * c;
		}

		Fft();

		var dct = _dct;
		for ( var k = 0; k < quarter; k++ )
		{
			var re = _real[k];
			var im = _imaginary[k];
			var c = _rotateCos[k];
			var s = _rotateSin[k];
			dct[2 * k] = re * c - im * s;
			dct[half - 1 - 2 * k] = -(re * s + im * c);
		}

		// Unfold: y[n] = u[n + M/2], extended with u[2M - 1 - m] = -u[m] and u[2M + m] = -u[m].
		var threeQuarters = half + quarter;
		for ( var i = 0; i < quarter; i++ )
			output[i] = dct[i + quarter];

		for ( var i = quarter; i < threeQuarters; i++ )
			output[i] = -dct[threeQuarters - 1 - i];

		for ( var i = threeQuarters; i < _n; i++ )
			output[i] = -dct[i - threeQuarters];
	}

	void Fft()
	{
		var length = _quarter;
		var real = _real;
		var imaginary = _imaginary;

		for ( var size = 2; size <= length; size <<= 1 )
		{
			var halfSize = size >> 1;
			var twiddleStep = length / size;

			for ( var start = 0; start < length; start += size )
			{
				for ( var j = 0; j < halfSize; j++ )
				{
					var wr = _fftCos[j * twiddleStep];
					var wi = _fftSin[j * twiddleStep];

					var even = start + j;
					var odd = even + halfSize;

					var tr = real[odd] * wr - imaginary[odd] * wi;
					var ti = real[odd] * wi + imaginary[odd] * wr;

					real[odd] = real[even] - tr;
					imaginary[odd] = imaginary[even] - ti;
					real[even] += tr;
					imaginary[even] += ti;
				}
			}
		}
	}
}
