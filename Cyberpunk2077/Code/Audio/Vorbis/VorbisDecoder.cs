namespace Cyberpunk2077;

// The first audio packet only primes the overlap and returns no samples; each later packet returns
// previousBlockSize/4 + currentBlockSize/4 frames. Granule-based end trimming is left to the caller.
internal sealed class VorbisDecoder
{
	sealed class Mapping
	{
		public int[] Mux;
		public int[] SubmapFloor;
		public int[] SubmapResidue;
		public int[] Magnitude;
		public int[] Angle;
	}

	readonly record struct Mode( bool LongBlock, int Mapping );

	public int Channels { get; }
	public int BlockSize0 { get; }
	public int BlockSize1 { get; }

	readonly VorbisCodebook[] _codebooks;
	readonly VorbisFloor[] _floors;
	readonly VorbisResidue[] _residues;
	readonly Mapping[] _mappings;
	readonly Mode[] _modes;
	readonly int _modeBits;

	readonly VorbisMdct _shortMdct;
	readonly VorbisMdct _longMdct;
	readonly float[] _shortSlope;
	readonly float[] _longSlope;

	readonly float[][] _spectrum;
	readonly float[][] _overlap;
	readonly float[][] _finished;
	readonly float[] _block;
	readonly bool[] _floorUsed;
	readonly bool[] _noResidue;
	readonly bool[] _doNotDecode;
	readonly float[][] _bundle;

	int _previousBlockSize;

	public VorbisDecoder( ReadOnlySpan<byte> identificationPacket, ReadOnlySpan<byte> setupPacket )
	{
		var ident = new VorbisBitReader( identificationPacket );
		ReadCommonHeader( ref ident, 1 );

		if ( ident.Read( 32 ) != 0 )
			throw new InvalidDataException( "Unsupported Vorbis version" );

		Channels = (int)ident.Read( 8 );
		var sampleRate = ident.Read( 32 );
		ident.Read( 32 ); // bitrate_maximum
		ident.Read( 32 ); // bitrate_nominal
		ident.Read( 32 ); // bitrate_minimum
		var exponent0 = (int)ident.Read( 4 );
		var exponent1 = (int)ident.Read( 4 );

		if ( !ident.ReadBit() || ident.EndOfPacket )
			throw new InvalidDataException( "Vorbis identification header is truncated or missing its framing bit" );

		if ( Channels == 0 || sampleRate == 0 || sampleRate > int.MaxValue )
			throw new InvalidDataException( "Vorbis identification header has an invalid channel count or sample rate" );

		if ( exponent0 < 6 || exponent1 > 13 || exponent0 > exponent1 )
			throw new InvalidDataException( $"Vorbis block sizes 2^{exponent0} / 2^{exponent1} are not valid" );

		BlockSize0 = 1 << exponent0;
		BlockSize1 = 1 << exponent1;

		var setup = new VorbisBitReader( setupPacket );
		ReadCommonHeader( ref setup, 5 );

		_codebooks = new VorbisCodebook[setup.Read( 8 ) + 1];
		for ( var i = 0; i < _codebooks.Length; i++ )
			_codebooks[i] = new VorbisCodebook( ref setup );

		var timeCount = (int)setup.Read( 6 ) + 1;
		for ( var i = 0; i < timeCount; i++ )
		{
			if ( setup.Read( 16 ) != 0 )
				throw new InvalidDataException( "Vorbis setup header has a nonzero time domain transform" );
		}

		_floors = new VorbisFloor[setup.Read( 6 ) + 1];
		for ( var i = 0; i < _floors.Length; i++ )
			_floors[i] = VorbisFloor.Read( ref setup, _codebooks, Channels, BlockSize0, BlockSize1 );

		_residues = new VorbisResidue[setup.Read( 6 ) + 1];
		for ( var i = 0; i < _residues.Length; i++ )
			_residues[i] = new VorbisResidue( ref setup, _codebooks, Channels, BlockSize1 );

		_mappings = new Mapping[setup.Read( 6 ) + 1];
		for ( var i = 0; i < _mappings.Length; i++ )
			_mappings[i] = ReadMapping( ref setup );

		_modes = new Mode[setup.Read( 6 ) + 1];
		for ( var i = 0; i < _modes.Length; i++ )
		{
			var longBlock = setup.ReadBit();
			var windowType = setup.Read( 16 );
			var transformType = setup.Read( 16 );
			var mapping = (int)setup.Read( 8 );

			if ( windowType != 0 || transformType != 0 || mapping >= _mappings.Length )
				throw new InvalidDataException( $"Vorbis mode {i} is not valid" );

			_modes[i] = new Mode( longBlock, mapping );
		}

		if ( !setup.ReadBit() || setup.EndOfPacket )
			throw new InvalidDataException( "Vorbis setup header is truncated or missing its framing bit" );

		_modeBits = VorbisBitReader.ILog( _modes.Length - 1 );

		_shortMdct = new VorbisMdct( BlockSize0 );
		_longMdct = BlockSize1 == BlockSize0 ? _shortMdct : new VorbisMdct( BlockSize1 );
		_shortSlope = BuildSlope( BlockSize0 / 2 );
		_longSlope = BlockSize1 == BlockSize0 ? _shortSlope : BuildSlope( BlockSize1 / 2 );

		_spectrum = new float[Channels][];
		_overlap = new float[Channels][];
		_finished = new float[Channels][];
		for ( var i = 0; i < Channels; i++ )
		{
			_spectrum[i] = new float[BlockSize1 / 2];
			_overlap[i] = new float[BlockSize1 / 2];
			_finished[i] = new float[BlockSize1 / 2];
		}

		_block = new float[BlockSize1];
		_floorUsed = new bool[Channels];
		_noResidue = new bool[Channels];
		_doNotDecode = new bool[Channels];
		_bundle = new float[Channels][];
	}

	static void ReadCommonHeader( ref VorbisBitReader reader, int packetType )
	{
		var type = reader.Read( 8 );
		var valid = type == packetType;
		foreach ( var c in "vorbis" )
			valid &= reader.Read( 8 ) == c;

		if ( !valid || reader.EndOfPacket )
			throw new InvalidDataException( $"Expected a Vorbis header packet of type {packetType}" );
	}

	Mapping ReadMapping( ref VorbisBitReader reader )
	{
		if ( reader.Read( 16 ) != 0 )
			throw new InvalidDataException( "Vorbis mapping type is not 0" );

		var submaps = reader.ReadBit() ? (int)reader.Read( 4 ) + 1 : 1;
		var couplingSteps = reader.ReadBit() ? (int)reader.Read( 8 ) + 1 : 0;
		var channelBits = VorbisBitReader.ILog( Channels - 1 );

		var mapping = new Mapping
		{
			Mux = new int[Channels],
			SubmapFloor = new int[submaps],
			SubmapResidue = new int[submaps],
			Magnitude = new int[couplingSteps],
			Angle = new int[couplingSteps],
		};

		for ( var i = 0; i < couplingSteps; i++ )
		{
			var magnitude = (int)reader.Read( channelBits );
			var angle = (int)reader.Read( channelBits );
			if ( magnitude == angle || magnitude >= Channels || angle >= Channels )
				throw new InvalidDataException( "Vorbis mapping has an invalid coupling step" );

			mapping.Magnitude[i] = magnitude;
			mapping.Angle[i] = angle;
		}

		if ( reader.Read( 2 ) != 0 )
			throw new InvalidDataException( "Vorbis mapping reserved field is nonzero" );

		if ( submaps > 1 )
		{
			for ( var i = 0; i < Channels; i++ )
			{
				mapping.Mux[i] = (int)reader.Read( 4 );
				if ( mapping.Mux[i] >= submaps )
					throw new InvalidDataException( "Vorbis mapping assigns a channel to a missing submap" );
			}
		}

		for ( var i = 0; i < submaps; i++ )
		{
			reader.Read( 8 ); // unused time configuration
			mapping.SubmapFloor[i] = (int)reader.Read( 8 );
			mapping.SubmapResidue[i] = (int)reader.Read( 8 );

			if ( mapping.SubmapFloor[i] >= _floors.Length || mapping.SubmapResidue[i] >= _residues.Length )
				throw new InvalidDataException( "Vorbis mapping references a missing floor or residue" );
		}

		if ( reader.EndOfPacket )
			throw new InvalidDataException( "Vorbis setup header ended inside a mapping" );

		return mapping;
	}

	// sin( pi/2 * sin^2( (i + 0.5) / n * pi/2 ) )
	static float[] BuildSlope( int n )
	{
		var slope = new float[n];
		for ( var i = 0; i < n; i++ )
		{
			var inner = Math.Sin( (i + 0.5) / n * Math.PI / 2 );
			slope[i] = (float)Math.Sin( Math.PI / 2 * inner * inner );
		}

		return slope;
	}

	public int Decode( ReadOnlySpan<byte> audioPacket, List<short> output )
	{
		var frames = DecodePacket( audioPacket );

		for ( var i = 0; i < frames; i++ )
		{
			for ( var channel = 0; channel < Channels; channel++ )
			{
				var sample = Math.Clamp( _finished[channel][i] * 32767f, -32768f, 32767f );
				output.Add( (short)MathF.Round( sample ) );
			}
		}

		return frames;
	}

	int DecodePacket( ReadOnlySpan<byte> packet )
	{
		var reader = new VorbisBitReader( packet );

		var isAudio = !reader.ReadBit();
		var modeNumber = (int)reader.Read( _modeBits );
		if ( !isAudio || reader.EndOfPacket || modeNumber >= _modes.Length )
			return 0;

		var mode = _modes[modeNumber];
		var previousWindowFlag = false;
		var nextWindowFlag = false;
		if ( mode.LongBlock )
		{
			previousWindowFlag = reader.ReadBit();
			nextWindowFlag = reader.ReadBit();
			if ( reader.EndOfPacket )
				return 0;
		}

		var n = mode.LongBlock ? BlockSize1 : BlockSize0;
		DecodeSpectrum( ref reader, _mappings[mode.Mapping], n / 2 );

		var mdct = mode.LongBlock ? _longMdct : _shortMdct;
		var frames = _previousBlockSize == 0 ? 0 : _previousBlockSize / 4 + n / 4;
		var block = _block.AsSpan( 0, n );

		for ( var channel = 0; channel < Channels; channel++ )
		{
			if ( _floorUsed[channel] )
			{
				mdct.Inverse( _spectrum[channel], block );
				ApplyWindow( block, mode.LongBlock, previousWindowFlag, nextWindowFlag );
			}
			else
			{
				block.Clear();
			}

			OverlapAdd( channel, block, frames );
		}

		_previousBlockSize = n;
		return frames;
	}

	void DecodeSpectrum( ref VorbisBitReader reader, Mapping mapping, int halfBlock )
	{
		for ( var channel = 0; channel < Channels; channel++ )
		{
			var floor = _floors[mapping.SubmapFloor[mapping.Mux[channel]]];
			_floorUsed[channel] = floor.Decode( ref reader, channel );
		}

		if ( reader.EndOfPacket )
		{
			_floorUsed.AsSpan().Clear();
			return;
		}

		for ( var channel = 0; channel < Channels; channel++ )
			_noResidue[channel] = !_floorUsed[channel];

		for ( var i = 0; i < mapping.Magnitude.Length; i++ )
		{
			var magnitude = mapping.Magnitude[i];
			var angle = mapping.Angle[i];
			if ( !_noResidue[magnitude] || !_noResidue[angle] )
			{
				_noResidue[magnitude] = false;
				_noResidue[angle] = false;
			}
		}

		for ( var submap = 0; submap < mapping.SubmapResidue.Length; submap++ )
		{
			var count = 0;
			for ( var channel = 0; channel < Channels; channel++ )
			{
				if ( mapping.Mux[channel] != submap )
					continue;

				_bundle[count] = _spectrum[channel];
				_doNotDecode[count] = _noResidue[channel];
				count++;
			}

			if ( count > 0 )
				_residues[mapping.SubmapResidue[submap]].Decode( ref reader, _bundle, _doNotDecode.AsSpan( 0, count ), count, halfBlock );
		}

		for ( var i = mapping.Magnitude.Length - 1; i >= 0; i-- )
			InverseCouple( _spectrum[mapping.Magnitude[i]], _spectrum[mapping.Angle[i]], halfBlock );

		for ( var channel = 0; channel < Channels; channel++ )
		{
			if ( !_floorUsed[channel] )
				continue;

			var floor = _floors[mapping.SubmapFloor[mapping.Mux[channel]]];
			floor.Apply( channel, _spectrum[channel].AsSpan( 0, halfBlock ), halfBlock );
		}
	}

	static void InverseCouple( float[] magnitudes, float[] angles, int count )
	{
		for ( var i = 0; i < count; i++ )
		{
			var m = magnitudes[i];
			var a = angles[i];

			if ( m > 0 )
			{
				if ( a > 0 )
					angles[i] = m - a;
				else
				{
					angles[i] = m;
					magnitudes[i] = m + a;
				}
			}
			else
			{
				if ( a > 0 )
					angles[i] = m + a;
				else
				{
					angles[i] = m;
					magnitudes[i] = m - a;
				}
			}
		}
	}

	void ApplyWindow( Span<float> block, bool longBlock, bool previousWindowFlag, bool nextWindowFlag )
	{
		var n = block.Length;

		int leftStart, leftEnd;
		float[] leftSlope;
		if ( longBlock && !previousWindowFlag )
		{
			leftStart = n / 4 - BlockSize0 / 4;
			leftEnd = n / 4 + BlockSize0 / 4;
			leftSlope = _shortSlope;
		}
		else
		{
			leftStart = 0;
			leftEnd = n / 2;
			leftSlope = longBlock ? _longSlope : _shortSlope;
		}

		int rightStart, rightEnd;
		float[] rightSlope;
		if ( longBlock && !nextWindowFlag )
		{
			rightStart = n * 3 / 4 - BlockSize0 / 4;
			rightEnd = n * 3 / 4 + BlockSize0 / 4;
			rightSlope = _shortSlope;
		}
		else
		{
			rightStart = n / 2;
			rightEnd = n;
			rightSlope = longBlock ? _longSlope : _shortSlope;
		}

		block[..leftStart].Clear();

		for ( var i = leftStart; i < leftEnd; i++ )
			block[i] *= leftSlope[i - leftStart];

		for ( var i = rightStart; i < rightEnd; i++ )
			block[i] *= rightSlope[rightEnd - 1 - i];

		block[rightEnd..].Clear();
	}

	// Aligns the previous block's 3/4 point with this block's 1/4 point (spec 4.3.8), then keeps this block's right half.
	void OverlapAdd( int channel, ReadOnlySpan<float> block, int frames )
	{
		var n = block.Length;
		var overlap = _overlap[channel];
		var finished = _finished[channel];

		if ( frames > 0 )
		{
			var previousHalf = _previousBlockSize / 2;
			var currentOffset = n / 4 - _previousBlockSize / 4;

			for ( var i = 0; i < frames; i++ )
			{
				var value = i < previousHalf ? overlap[i] : 0f;
				var current = i + currentOffset;
				if ( current >= 0 )
					value += block[current];

				finished[i] = value;
			}
		}

		block.Slice( n / 2, n / 2 ).CopyTo( overlap );
	}
}
