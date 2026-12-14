namespace Cyberpunk2077;

// REDengine 4 only uses Kraken; other Oodle codecs are rejected.
// A stream is a run of 256 KiB blocks, each starting with a 2-byte header (flags, codec). A block is either stored,
// or a quantum: a 3-byte big-endian header with the payload size (optionally followed by a 3-byte checksum we skip),
// then the codec's payload. Payload size 0x3FFFF marks a block filled with a single byte instead. LZ matches may reach
// back into earlier blocks, so blocks are decoded in order into the same buffer.
internal static class Oodle
{
	const int BlockSize = 0x40000;
	const int KrakenCodec = 6;

	[ThreadStatic] static KrakenDecoder kraken;

	public static int Decompress( ReadOnlySpan<byte> src, Span<byte> dst )
	{
		int read = 0, written = 0;

		while ( written < dst.Length )
		{
			if ( src.Length - read < 2 ) throw Truncated();
			int flags = src[read];
			int codec = src[read + 1];
			read += 2;

			// Low nibble 0xC identifies the current header format; bit 6 = stored, bit 7 = decoder reset point (ignored).
			if ( (flags & 0x3F) != 0x0C ) throw new InvalidDataException( "Not an Oodle block header." );
			if ( (codec & 0x7F) != KrakenCodec ) throw new NotSupportedException( $"Oodle {CodecName( codec & 0x7F )} streams are not supported, only Kraken." );
			bool checksums = (codec & 0x80) != 0;

			int size = Math.Min( BlockSize, dst.Length - written );
			var block = dst.Slice( written, size );

			if ( (flags & 0x40) != 0 )
			{
				if ( src.Length - read < size ) throw Truncated();
				src.Slice( read, size ).CopyTo( block );
				read += size;
				written += size;
				continue;
			}

			if ( src.Length - read < 4 ) throw Truncated();
			int header = src[read] << 16 | src[read + 1] << 8 | src[read + 2];
			int length = header & 0x3FFFF;

			if ( length == 0x3FFFF )
			{
				if ( header >> 18 != 1 ) throw new InvalidDataException( "Corrupt Oodle quantum header." );
				block.Fill( src[read + 3] );
				read += 4;
				written += size;
				continue;
			}

			read += checksums ? 6 : 3;
			length++;
			if ( length > size ) throw new InvalidDataException( "Corrupt Oodle quantum header." );
			if ( length > src.Length - read ) throw Truncated();

			var payload = src.Slice( read, length );
			if ( length == size )
				payload.CopyTo( block );
			else
				(kraken ??= new KrakenDecoder()).DecodeQuantum( payload, dst, written, size );

			read += length;
			written += size;
		}

		return written;
	}

	static InvalidDataException Truncated() => new( "Oodle stream is truncated." );

	static string CodecName( int codec ) => codec switch
	{
		5 => "LZNA",
		10 => "Mermaid/Selkie",
		11 => "BitKnit",
		12 => "Leviathan",
		_ => $"codec {codec}"
	};
}
