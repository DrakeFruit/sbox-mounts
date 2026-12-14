using System.Buffers.Binary;

namespace Cyberpunk2077;

/// <summary>
/// REDengine's compressed blocks: "KARK", the uncompressed size, then an Oodle stream.
/// Blocks whose stored size equals their size are not compressed.
/// </summary>
internal static class Kark
{
	const uint Magic = 0x4B52414B; // "KARK"
	const int HeaderSize = 8;

	// Oodle decodes in blocks of this size; a prefix ending on a block boundary can be decoded alone.
	public const int BlockSize = 256 * 1024;

	public static bool IsCompressed( ReadOnlySpan<byte> data ) => data.Length >= HeaderSize && BinaryPrimitives.ReadUInt32LittleEndian( data ) == Magic;

	public static byte[] Decompress( ReadOnlySpan<byte> data, int size )
	{
		var result = new byte[size];
		Decompress( data, result );
		return result;
	}

	public static void Decompress( ReadOnlySpan<byte> data, Span<byte> destination )
	{
		if ( data.Length == destination.Length )
		{
			data.CopyTo( destination );
			return;
		}

		if ( IsCompressed( data ) )
		{
			var size = BinaryPrimitives.ReadUInt32LittleEndian( data[4..] );
			if ( size != destination.Length ) throw new InvalidDataException( $"KARK block holds {size} bytes, expected {destination.Length}." );
			data = data[HeaderSize..];
		}

		var written = Oodle.Decompress( data, destination );
		if ( written != destination.Length ) throw new InvalidDataException( $"Oodle produced {written} bytes, expected {destination.Length}." );
	}

	// destination.Length must be a multiple of BlockSize and less than size.
	public static void DecompressPrefix( ReadOnlySpan<byte> data, int size, Span<byte> destination )
	{
		if ( destination.Length >= size || destination.Length % BlockSize != 0 ) throw new ArgumentException( "Prefix must be a whole number of blocks shorter than the block.", nameof( destination ) );

		if ( data.Length == size )
		{
			data[..destination.Length].CopyTo( destination );
			return;
		}

		if ( IsCompressed( data ) ) data = data[HeaderSize..];

		var written = Oodle.Decompress( data, destination );
		if ( written != destination.Length ) throw new InvalidDataException( $"Oodle produced {written} bytes, expected {destination.Length}." );
	}
}
