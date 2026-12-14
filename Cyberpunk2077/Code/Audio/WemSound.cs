using System.Buffers.Binary;

namespace Cyberpunk2077;

internal sealed class WemSoundLoader( string depotPath ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var file = Host.Archives.ReadFile( depotPath ) ?? throw new FileNotFoundException( $"{depotPath} isn't in the archives." );
		var samples = WemSound.Decode( file, out var channels, out var sampleRate );

		var pcm = new byte[samples.Length * sizeof( short )];
		Buffer.BlockCopy( samples, 0, pcm, 0, pcm.Length );

		return SoundFile.FromPcm( Path, pcm, new SoundFile.PcmOptions { Channels = channels, Rate = (uint)sampleRate, Bits = 16 } );
	}
}

internal static class WemSound
{
	const ushort WavePcm = 0x0001;
	const ushort WaveExtensible = 0xFFFE;
	const ushort WwiseVorbisTag = 0xFFFF;

	public static short[] Decode( byte[] file, out int channels, out int sampleRate )
	{
		var riff = file.AsSpan();
		if ( riff.Length < 12 || !riff[..4].SequenceEqual( "RIFF"u8 ) || !riff[8..12].SequenceEqual( "WAVE"u8 ) )
			throw new InvalidDataException( "Not a RIFF WAVE file." );

		ReadOnlySpan<byte> fmt = default, data = default;
		bool hasFmt = false, hasData = false;

		for ( var offset = 12; offset + 8 <= riff.Length; )
		{
			var id = riff.Slice( offset, 4 );
			var size = (int)Math.Min( BinaryPrimitives.ReadUInt32LittleEndian( riff[(offset + 4)..] ), (uint)(riff.Length - offset - 8) );
			var body = riff.Slice( offset + 8, size );

			if ( id.SequenceEqual( "fmt "u8 ) ) { fmt = body; hasFmt = true; }
			else if ( id.SequenceEqual( "data"u8 ) ) { data = body; hasData = true; }

			offset += 8 + size + (size & 1);
		}

		if ( !hasFmt || !hasData || fmt.Length < 16 ) throw new InvalidDataException( "WEM is missing its fmt or data chunk." );

		var format = BinaryPrimitives.ReadUInt16LittleEndian( fmt );
		var channelConfig = fmt.Length >= 0x18 ? BinaryPrimitives.ReadUInt32LittleEndian( fmt[0x14..] ) : 0;

		short[] samples;
		switch ( format )
		{
			case WwiseVorbisTag:
				samples = WwiseVorbis.Decode( fmt, data, out channels, out sampleRate );
				break;

			case WavePcm or WaveExtensible:
				channels = BinaryPrimitives.ReadUInt16LittleEndian( fmt[2..] );
				sampleRate = BinaryPrimitives.ReadInt32LittleEndian( fmt[4..] );
				var bits = BinaryPrimitives.ReadUInt16LittleEndian( fmt[14..] );
				if ( bits != 16 ) throw new NotSupportedException( $"{bits}-bit Wwise PCM isn't supported." );
				if ( channels < 1 || sampleRate <= 0 ) throw new InvalidDataException( "Invalid Wwise PCM header." );

				samples = new short[data.Length / (2 * channels) * channels];
				for ( var i = 0; i < samples.Length; i++ )
					samples[i] = BinaryPrimitives.ReadInt16LittleEndian( data[(i * 2)..] );
				break;

			default:
				throw new NotSupportedException( $"Wwise codec 0x{format:X4} isn't supported." );
		}

		if ( samples.Length == 0 ) throw new InvalidDataException( "WEM has no audio." );

		return channels > 2 ? ChannelMix.Downmix( samples, ref channels, channelConfig ) : samples;
	}
}

// Wwise's channel config packs the channel count in bits 0-7, the config type in bits 8-11 and, for standard
// configs, a WAVE speaker mask above that. Channels are stored in mask bit order.
internal static class ChannelMix
{
	const int StandardConfig = 1;
	const int AmbisonicConfig = 2;
	const float Side = 0.7071f;

	public static short[] Downmix( short[] samples, ref int channels, uint channelConfig )
	{
		var type = (int)(channelConfig >> 8) & 0xF;
		var mask = channelConfig >> 12;
		var frames = samples.Length / channels;

		if ( type == AmbisonicConfig )
			return Mono( samples, ref channels, frames, 0 );

		var speakers = 0;
		for ( var m = mask; m != 0; m &= m - 1 ) speakers++;

		if ( type != StandardConfig || speakers != channels )
			return Mono( samples, ref channels, frames, -1 );

		var left = new float[channels];
		var right = new float[channels];
		var channel = 0;
		for ( var bit = 0; bit < 32 && channel < channels; bit++ )
		{
			if ( (mask & 1u << bit) == 0 ) continue;

			(left[channel], right[channel]) = (1u << bit) switch
			{
				0x1 or 0x40 => (1f, 0f), // front left, front left of centre
				0x2 or 0x80 => (0f, 1f), // front right, front right of centre
				0x4 => (Side, Side), // front centre
				0x8 => (0f, 0f), // low frequency
				0x10 or 0x200 => (Side, 0f), // back left, side left
				0x20 or 0x400 => (0f, Side), // back right, side right
				_ => (0.5f, 0.5f) // back centre and height channels
			};
			channel++;
		}

		var stereo = new short[frames * 2];
		for ( var frame = 0; frame < frames; frame++ )
		{
			float l = 0, r = 0;
			for ( var c = 0; c < channels; c++ )
			{
				var sample = samples[frame * channels + c];
				l += sample * left[c];
				r += sample * right[c];
			}

			stereo[frame * 2] = Clamp( l );
			stereo[frame * 2 + 1] = Clamp( r );
		}

		channels = 2;
		return stereo;
	}

	static short[] Mono( short[] samples, ref int channels, int frames, int source )
	{
		var mono = new short[frames];
		for ( var frame = 0; frame < frames; frame++ )
		{
			if ( source >= 0 )
			{
				mono[frame] = samples[frame * channels + source];
				continue;
			}

			var sum = 0;
			for ( var c = 0; c < channels; c++ ) sum += samples[frame * channels + c];
			mono[frame] = (short)(sum / channels);
		}

		channels = 1;
		return mono;
	}

	static short Clamp( float sample ) => (short)Math.Clamp( MathF.Round( sample ), short.MinValue, short.MaxValue );
}
