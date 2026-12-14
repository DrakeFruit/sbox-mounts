using System.Buffers.Binary;

namespace Cyberpunk2077;

// Packed codebooks followed by a table of their offsets, whose own offset is the last 4 bytes.
internal static partial class WwiseCodebooks
{
	static readonly Lazy<(byte[] Data, int[] Offsets)> Library = new( Load );

	public static int Count => Library.Value.Offsets.Length - 1;

	public static ReadOnlySpan<byte> Get( int index )
	{
		var (data, offsets) = Library.Value;
		if ( index < 0 || index >= offsets.Length - 1 )
			throw new InvalidDataException( $"Wwise Vorbis codebook {index} isn't in the codebook library." );

		return data.AsSpan( offsets[index], offsets[index + 1] - offsets[index] );
	}

	static (byte[], int[]) Load()
	{
		var data = Convert.FromBase64String( PackedBase64 );
		var tableOffset = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( data.Length - 4 ) );
		var count = (data.Length - 4 - tableOffset) / 4;

		var offsets = new int[count + 1];
		for ( var i = 0; i < count; i++ )
			offsets[i] = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( tableOffset + i * 4 ) );
		offsets[count] = tableOffset;

		return (data, offsets);
	}
}
