namespace Cyberpunk2077;

internal abstract class VorbisFloor
{
	public abstract bool Decode( ref VorbisBitReader reader, int channel );

	public abstract void Apply( int channel, Span<float> spectrum, int halfBlock );

	public static VorbisFloor Read( ref VorbisBitReader reader, VorbisCodebook[] codebooks, int channels, int blockSize0, int blockSize1 )
	{
		var type = (int)reader.Read( 16 );
		return type switch
		{
			0 => new VorbisFloor0( ref reader, codebooks, channels, blockSize0, blockSize1 ),
			1 => new VorbisFloor1( ref reader, codebooks, channels ),
			_ => throw new InvalidDataException( $"Vorbis floor type {type} is not valid" ),
		};
	}

	protected static VorbisCodebook GetCodebook( VorbisCodebook[] codebooks, int index, bool needsVectors )
	{
		if ( (uint)index >= (uint)codebooks.Length )
			throw new InvalidDataException( $"Vorbis floor references missing codebook {index}" );

		var book = codebooks[index];
		if ( needsVectors && (!book.HasVectors || book.Dimensions == 0) )
			throw new InvalidDataException( $"Vorbis floor codebook {index} has no VQ lookup" );

		return book;
	}
}
