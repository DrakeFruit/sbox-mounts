namespace NTT;

internal sealed class NTTTextureLoader( NTTArchive archive, NTTArchive.Asset asset ) : ResourceLoader<SkywalkerMount>
{
	protected override object Load()
	{
		var image = NTTTexture.Read( archive.Read( asset ), asset.Name );
		return Texture.Create( image.Width, image.Height, image.Format )
			.WithName( Path )
			.WithMips( image.MipCount )
			.WithData( image.Pixels )
			.WithStaticUsage()
			.Finish();
	}
}

internal static class NTTTexture
{
	internal readonly record struct Image( int Width, int Height, int MipCount, ImageFormat Format, byte[] Pixels );

	public static Image Read( byte[] bytes, string name )
	{
		ReadOnlySpan<byte> data = bytes;
		int tag = data.IndexOf( ".CC4HSERRTXT"u8 );
		if ( tag < 0 || tag + 40 > data.Length )
			throw new InvalidDataException( $"{name}: missing or truncated RTXT texture chunk." );

		uint version = ReadU32BE( data, tag + 12 );
		int headerTailSize = version switch
		{
			0x0E => 21,
			0x0F => 37,
			0x10 => 38,
			0x11 => 42,
			0x12 or 0x13 => 46,
			0x14 => 48,
			_ => throw new NotSupportedException( $"{name}: unsupported RTXT version 0x{version:X}." )
		};

		uint width = ReadU32BE( data, tag + 16 );
		uint height = ReadU32BE( data, tag + 20 );
		uint mipCount = ReadU32BE( data, tag + 28 );
		uint depth = ReadU32BE( data, tag + 32 );
		uint formatCode = ReadU32BE( data, tag + 36 );
		if ( width is 0 or > 16384 || height is 0 or > 16384 || mipCount is 0 or > 32 || depth != 1 )
			throw new InvalidDataException( $"{name}: invalid 2D texture dimensions or mip count." );

		var (format, blockBytes) = formatCode switch
		{
			1 or 2 => (ImageFormat.DXT1, 8),
			6 => (ImageFormat.DXT5, 16),
			0x1E => (ImageFormat.BC6H, 16),
			0x1F => (ImageFormat.BC7, 16),
			0x25 => (ImageFormat.ATI1N, 8),
			_ => throw new NotSupportedException( $"{name}: unsupported RTXT texture format 0x{formatCode:X}." )
		};

		int pixelOffset = checked( tag + 40 + headerTailSize );
		if ( pixelOffset > data.Length )
			throw new InvalidDataException( $"{name}: truncated RTXT texture header." );

		long expectedBytes = 0;
		int mipWidth = (int)width;
		int mipHeight = (int)height;
		for ( int mip = 0; mip < mipCount; mip++ )
		{
			long blocksWide = Math.Max( 1, (mipWidth + 3) / 4 );
			long blocksHigh = Math.Max( 1, (mipHeight + 3) / 4 );
			expectedBytes += blocksWide * blocksHigh * blockBytes;
			mipWidth = Math.Max( 1, mipWidth / 2 );
			mipHeight = Math.Max( 1, mipHeight / 2 );
		}

		if ( expectedBytes != data.Length - pixelOffset )
			throw new InvalidDataException( $"{name}: RTXT mip data has {data.Length - pixelOffset} bytes; expected {expectedBytes}." );

		return new(
			(int)width,
			(int)height,
			(int)mipCount,
			format,
			data[pixelOffset..].ToArray() );
	}

	static uint ReadU32BE( ReadOnlySpan<byte> data, int offset ) =>
		System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian( data.Slice( offset, 4 ) );
}
