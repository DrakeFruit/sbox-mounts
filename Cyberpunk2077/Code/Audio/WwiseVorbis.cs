using System.Buffers.Binary;

namespace Cyberpunk2077;

// Wwise Vorbis (WEM format tag 0xFFFF): a 66-byte fmt chunk carrying the "vorb" header, packets prefixed by a
// 2-byte size and no granule, a setup packet that names codebooks in the external library and omits fields Vorbis I
// fixes, and audio packets without the packet type bit or window flags. Rebuilt here into standard Vorbis I packets.
internal static class WwiseVorbis
{
	const int VorbHeaderOffset = 0x18;
	const int VorbHeaderSize = 0x2A;

	public static short[] Decode( ReadOnlySpan<byte> fmt, ReadOnlySpan<byte> data, out int channels, out int sampleRate )
	{
		if ( fmt.Length != VorbHeaderOffset + VorbHeaderSize )
			throw new NotSupportedException( $"Wwise Vorbis with a {fmt.Length}-byte fmt chunk isn't supported." );

		channels = BinaryPrimitives.ReadUInt16LittleEndian( fmt[2..] );
		sampleRate = BinaryPrimitives.ReadInt32LittleEndian( fmt[4..] );
		var averageBytesPerSecond = BinaryPrimitives.ReadInt32LittleEndian( fmt[8..] );

		var vorb = fmt[VorbHeaderOffset..];
		var sampleCount = BinaryPrimitives.ReadUInt32LittleEndian( vorb );
		var setupOffset = BinaryPrimitives.ReadInt32LittleEndian( vorb[0x10..] );
		var audioOffset = BinaryPrimitives.ReadInt32LittleEndian( vorb[0x14..] );
		int blockSize0 = vorb[0x28], blockSize1 = vorb[0x29];

		if ( channels is < 1 or > 255 || sampleRate <= 0 || blockSize0 is < 6 or > 13 || blockSize1 is < 6 or > 13 || blockSize0 > blockSize1 )
			throw new InvalidDataException( "Invalid Wwise Vorbis header." );

		var identification = Identification( channels, sampleRate, averageBytesPerSecond, blockSize0, blockSize1 );
		var setup = Setup( SetupPacket( data, setupOffset ), channels, out var longModes );
		var decoder = new VorbisDecoder( identification, setup );

		var packets = new List<(int Offset, int Length)>();
		for ( var offset = audioOffset; offset >= 0 && offset + 2 <= data.Length; )
		{
			var size = BinaryPrimitives.ReadUInt16LittleEndian( data[offset..] );
			if ( offset + 2 + size > data.Length ) break;
			if ( size > 0 ) packets.Add( (offset + 2, size) );
			offset += 2 + size;
		}

		var modeBits = ILog( longModes.Length - 1 );
		var pcm = new List<short>( (int)Math.Min( sampleCount * (long)channels, 1 << 24 ) );
		var writer = new BitWriter();
		var previousLong = false;

		for ( var i = 0; i < packets.Count; i++ )
		{
			var packet = data.Slice( packets[i].Offset, packets[i].Length );
			var reader = new BitReader( packet );
			var mode = (int)reader.Read( modeBits );
			if ( mode >= longModes.Length ) throw new InvalidDataException( "Wwise Vorbis packet uses an undefined mode." );

			writer.Clear();
			writer.Write( 0, 1 );
			writer.Write( (uint)mode, modeBits );

			if ( longModes[mode] )
			{
				var nextLong = false;
				if ( i + 1 < packets.Count )
				{
					var nextMode = (int)new BitReader( data.Slice( packets[i + 1].Offset, packets[i + 1].Length ) ).Read( modeBits );
					nextLong = nextMode < longModes.Length && longModes[nextMode];
				}

				writer.Write( previousLong ? 1u : 0u, 1 );
				writer.Write( nextLong ? 1u : 0u, 1 );
			}

			previousLong = longModes[mode];
			reader.CopyRemaining( writer );
			decoder.Decode( writer.Bytes, pcm );
		}

		var samples = new short[(int)Math.Min( pcm.Count, sampleCount * (long)channels )];
		pcm.CopyTo( 0, samples, 0, samples.Length );
		return samples;
	}

	static ReadOnlySpan<byte> SetupPacket( ReadOnlySpan<byte> data, int offset )
	{
		if ( offset < 0 || offset + 2 > data.Length ) throw new InvalidDataException( "Wwise Vorbis setup packet is outside the data chunk." );

		var size = BinaryPrimitives.ReadUInt16LittleEndian( data[offset..] );
		if ( offset + 2 + size > data.Length ) throw new InvalidDataException( "Wwise Vorbis setup packet is truncated." );

		return data.Slice( offset + 2, size );
	}

	static byte[] Identification( int channels, int sampleRate, int averageBytesPerSecond, int blockSize0, int blockSize1 )
	{
		var packet = new byte[30];
		packet[0] = 1;
		"vorbis"u8.CopyTo( packet.AsSpan( 1 ) );
		packet[11] = (byte)channels;
		BinaryPrimitives.WriteInt32LittleEndian( packet.AsSpan( 12 ), sampleRate );
		BinaryPrimitives.WriteInt32LittleEndian( packet.AsSpan( 20 ), averageBytesPerSecond * 8 );
		packet[28] = (byte)(blockSize0 | blockSize1 << 4);
		packet[29] = 1;
		return packet;
	}

	static byte[] Setup( ReadOnlySpan<byte> packet, int channels, out bool[] longModes )
	{
		var r = new BitReader( packet );
		var w = new BitWriter();

		w.Write( 5, 8 );
		foreach ( var c in "vorbis"u8 ) w.Write( c, 8 );

		var codebooks = r.Read( 8 ) + 1;
		w.Write( codebooks - 1, 8 );
		for ( var i = 0; i < codebooks; i++ )
			Codebook( WwiseCodebooks.Get( (int)r.Read( 10 ) ), w );

		w.Write( 0, 6 );
		w.Write( 0, 16 );

		var floors = r.Copy( w, 6 ) + 1;
		for ( var i = 0; i < floors; i++ )
		{
			w.Write( 1, 16 );

			var partitions = (int)r.Copy( w, 5 );
			var partitionClasses = new int[partitions];
			var classCount = 0;
			for ( var p = 0; p < partitions; p++ )
			{
				partitionClasses[p] = (int)r.Copy( w, 4 );
				classCount = Math.Max( classCount, partitionClasses[p] + 1 );
			}

			var dimensions = new int[classCount];
			for ( var c = 0; c < classCount; c++ )
			{
				dimensions[c] = (int)r.Copy( w, 3 ) + 1;
				var subclasses = (int)r.Copy( w, 2 );
				if ( subclasses > 0 ) r.Copy( w, 8 );
				for ( var s = 0; s < 1 << subclasses; s++ ) r.Copy( w, 8 );
			}

			r.Copy( w, 2 );
			var rangeBits = (int)r.Copy( w, 4 );
			for ( var p = 0; p < partitions; p++ )
			{
				for ( var d = 0; d < dimensions[partitionClasses[p]]; d++ )
					r.Copy( w, rangeBits );
			}
		}

		var residues = r.Copy( w, 6 ) + 1;
		for ( var i = 0; i < residues; i++ )
		{
			w.Write( r.Read( 2 ), 16 );
			r.Copy( w, 24 );
			r.Copy( w, 24 );
			r.Copy( w, 24 );

			var classifications = (int)r.Copy( w, 6 ) + 1;
			r.Copy( w, 8 );

			var cascades = new int[classifications];
			for ( var c = 0; c < classifications; c++ )
			{
				var low = (int)r.Copy( w, 3 );
				var high = r.Copy( w, 1 ) != 0 ? (int)r.Copy( w, 5 ) : 0;
				cascades[c] = high << 3 | low;
			}

			foreach ( var cascade in cascades )
			{
				for ( var bit = 0; bit < 8; bit++ )
				{
					if ( (cascade & 1 << bit) != 0 ) r.Copy( w, 8 );
				}
			}
		}

		var mappings = r.Copy( w, 6 ) + 1;
		for ( var i = 0; i < mappings; i++ )
		{
			w.Write( 0, 16 );

			var submaps = r.Copy( w, 1 ) != 0 ? (int)r.Copy( w, 4 ) + 1 : 1;

			if ( r.Copy( w, 1 ) != 0 )
			{
				var steps = r.Copy( w, 8 ) + 1;
				var channelBits = ILog( channels - 1 );
				for ( var s = 0; s < steps; s++ )
				{
					r.Copy( w, channelBits );
					r.Copy( w, channelBits );
				}
			}

			if ( r.Copy( w, 2 ) != 0 ) throw new InvalidDataException( "Wwise Vorbis mapping has reserved bits set." );

			if ( submaps > 1 )
			{
				for ( var c = 0; c < channels; c++ ) r.Copy( w, 4 );
			}

			for ( var s = 0; s < submaps; s++ )
			{
				r.Copy( w, 8 );
				r.Copy( w, 8 );
				r.Copy( w, 8 );
			}
		}

		var modes = (int)r.Copy( w, 6 ) + 1;
		longModes = new bool[modes];
		for ( var i = 0; i < modes; i++ )
		{
			longModes[i] = r.Copy( w, 1 ) != 0;

			w.Write( 0, 16 );
			w.Write( 0, 16 );
			r.Copy( w, 8 );
		}

		w.Write( 1, 1 );

		var unread = packet.Length - (int)((r.Position + 7) / 8);
		if ( unread is < 0 or > 1 ) throw new InvalidDataException( "Wwise Vorbis setup packet doesn't match its size." );

		return w.Bytes.ToArray();
	}

	// The packed form drops the sync pattern, narrows the dimension and entry counts, stores codeword lengths in a
	// declared bit width and only allows lookup types 0 and 1.
	static void Codebook( ReadOnlySpan<byte> packed, BitWriter w )
	{
		var r = new BitReader( packed );

		var dimensions = (int)r.Read( 4 );
		var entries = (int)r.Read( 14 );

		w.Write( 0x564342, 24 );
		w.Write( (uint)dimensions, 16 );
		w.Write( (uint)entries, 24 );

		if ( r.Copy( w, 1 ) != 0 )
		{
			r.Copy( w, 5 );
			for ( var entry = 0; entry < entries; )
			{
				var count = (int)r.Copy( w, ILog( entries - entry ) );
				entry += count;
				if ( entry > entries ) throw new InvalidDataException( "Wwise Vorbis codebook has too many entries." );
			}
		}
		else
		{
			var lengthBits = (int)r.Read( 3 );
			if ( lengthBits is < 1 or > 5 ) throw new InvalidDataException( "Wwise Vorbis codebook has an invalid codeword length width." );

			var sparse = r.Copy( w, 1 ) != 0;
			for ( var entry = 0; entry < entries; entry++ )
			{
				if ( sparse && r.Copy( w, 1 ) == 0 ) continue;
				w.Write( r.Read( lengthBits ), 5 );
			}
		}

		var lookupType = r.Read( 1 );
		w.Write( lookupType, 4 );
		if ( lookupType == 0 ) return;

		r.Copy( w, 32 );
		r.Copy( w, 32 );
		var valueBits = (int)r.Copy( w, 4 ) + 1;
		r.Copy( w, 1 );

		var values = Lookup1Values( entries, dimensions );
		for ( var i = 0; i < values; i++ )
			r.Copy( w, valueBits );
	}

	static int Lookup1Values( int entries, int dimensions )
	{
		if ( dimensions <= 0 ) throw new InvalidDataException( "Wwise Vorbis codebook has no dimensions." );

		var root = (int)Math.Floor( Math.Pow( entries, 1.0 / dimensions ) );
		while ( Power( root + 1, dimensions ) <= entries ) root++;
		while ( root > 0 && Power( root, dimensions ) > entries ) root--;
		return root;

		static long Power( int value, int exponent )
		{
			long result = 1;
			for ( var i = 0; i < exponent && result <= int.MaxValue; i++ ) result *= value;
			return result;
		}
	}

	static int ILog( int value )
	{
		var bits = 0;
		for ( ; value > 0; value >>= 1 ) bits++;
		return bits;
	}

	ref struct BitReader( ReadOnlySpan<byte> data )
	{
		readonly ReadOnlySpan<byte> _data = data;

		public long Position { get; private set; }

		public uint Read( int count )
		{
			if ( Position + count > (long)_data.Length * 8 ) throw new InvalidDataException( "Wwise Vorbis data ends early." );

			uint value = 0;
			for ( var done = 0; done < count; )
			{
				var shift = (int)(Position & 7);
				var take = Math.Min( 8 - shift, count - done );
				value |= (uint)((_data[(int)(Position >> 3)] >> shift) & ((1 << take) - 1)) << done;
				done += take;
				Position += take;
			}

			return value;
		}

		public uint Copy( BitWriter writer, int count )
		{
			var value = Read( count );
			writer.Write( value, count );
			return value;
		}

		public void CopyRemaining( BitWriter writer )
		{
			var remaining = (long)_data.Length * 8 - Position;
			for ( ; remaining >= 32; remaining -= 32 ) Copy( writer, 32 );
			if ( remaining > 0 ) Copy( writer, (int)remaining );
		}
	}

	sealed class BitWriter
	{
		byte[] _data = new byte[1024];
		long _position;

		public ReadOnlySpan<byte> Bytes => _data.AsSpan( 0, (int)((_position + 7) >> 3) );

		public void Clear()
		{
			_data.AsSpan( 0, (int)((_position + 7) >> 3) ).Clear();
			_position = 0;
		}

		public void Write( uint value, int count )
		{
			for ( var done = 0; done < count; )
			{
				var index = (int)(_position >> 3);
				if ( index >= _data.Length ) Array.Resize( ref _data, _data.Length * 2 );

				var shift = (int)(_position & 7);
				var take = Math.Min( 8 - shift, count - done );
				_data[index] |= (byte)(((value >> done) & ((1u << take) - 1)) << shift);
				done += take;
				_position += take;
			}
		}
	}
}
