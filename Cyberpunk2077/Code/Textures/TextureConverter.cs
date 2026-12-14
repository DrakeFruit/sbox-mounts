using Cyberpunk2077.Red;
using System.Collections.Concurrent;

namespace Cyberpunk2077;

// Data is in the engine's layout (smallest mip first, each mip holding all its slices). Type is the game's: TEXTYPE_2D, TEXTYPE_ARRAY or TEXTYPE_3D.
internal sealed class DecodedTexture : IDisposable
{
	byte[] _data;
	readonly bool _pooled;

	public string Type { get; }
	public ImageFormat Format { get; }
	public int Width { get; }
	public int Height { get; }
	public int Depth { get; }
	public int Slices { get; }
	public int MipCount { get; }
	public byte[] Data => _data ?? throw new ObjectDisposedException( nameof( DecodedTexture ) );
	public int DataLength { get; }

	public DecodedTexture( string type, ImageFormat format, int width, int height, int depth, int slices, int mipCount, byte[] data, int dataLength, bool pooled )
	{
		Type = type;
		Format = format;
		Width = width;
		Height = height;
		Depth = depth;
		Slices = slices;
		MipCount = mipCount;
		_data = data;
		DataLength = dataLength;
		_pooled = pooled;
	}

	public void Dispose()
	{
		var data = System.Threading.Interlocked.Exchange( ref _data, null );
		if ( data is not null && _pooled ) Scratch.Return( data );
	}

	public Texture Upload( string name ) => Type switch
	{
		"TEXTYPE_ARRAY" => Texture.CreateArray( Width, Height, Slices, Format )
			.WithName( name ).WithMips( MipCount ).WithStaticUsage().WithData( Data, DataLength ).Finish(),
		"TEXTYPE_3D" => Texture.CreateVolume( Width, Height, Depth, Format )
			.WithName( name ).WithMips( MipCount ).WithStaticUsage().WithData( Data, DataLength ).Finish(),
		_ => Texture.Create( Width, Height, Format )
			.WithName( name ).WithMips( MipCount ).WithStaticUsage().WithData( Data, DataLength ).Finish(),
	};
}

// RED4 omits fields equal to their default; defaults here are as observed across the game's textures.
// The blob's size, not the resource's width/height, is the real size: cooking drops the top mips per platformMipBiasPC.
// Data is slice by slice, each slice holding its mips back to back at placement.offset (relative to the slice). Mips
// are tightly packed; layout.rowPitch/slicePitch are unreliable (missing or garbage in some files) and ignored.
//
// sRGB: data is uploaded raw, never hardware-decoded. Block-compressed and float formats have no sRGB variant, so 8-bit
// colour is uploaded as RGBA8888_LINEAR too, keeping one rule: a shader sampling with SrgbRead( false ) must linearize
// exactly when NeedsShaderSrgbDecode (the texture's isGamma) is true.
//
// Normal maps (TCM_Normalmap) are uploaded as stored: BC5 holding X and Y only, linear. Reconstructing Z and the green
// convention are left to the material shader.
internal static class TextureConverter
{
	static readonly ConcurrentDictionary<ulong, bool> _srgb = new();

	// Whether a shader sampling this texture with SrgbRead( false ) must convert from sRGB to linear. Reads only the
	// resource's first segment (no pixels), cached per hash. Embedded textures (proxies' baked maps) are read from their
	// mesh, which must have been opened first. False for missing or unreadable textures.
	internal static bool NeedsShaderSrgbDecode( GameMount mount, RedResourceRef texture )
	{
		if ( texture is null || texture.IsEmpty || mount.Archives is not { } archives ) return false;

		if ( !archives.Contains( texture.Hash ) )
			return mount.OpenResource( texture )?.Object( "setup" )?.Bool( "isGamma" ) ?? false;

		return _srgb.GetOrAdd( texture.Hash, _ =>
		{
			try
			{
				return Cr2wFile.Read( archives.ReadSegment( texture.Hash, 0 ) ).Root?.Object( "setup" )?.Bool( "isGamma" ) ?? false;
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't read the setup of {texture}" );
				return false;
			}
		} );
	}

	// Blocks of BlockSize^2 texels of BlockBytes each. ExpandRg: two 8-bit channels widened to RGBA8 (no RG8 engine format)
	readonly record struct SourceFormat( ImageFormat Format, int BlockSize, int BlockBytes, bool ExpandRg = false )
	{
		public int UploadBytes( int width, int height, int depth ) => ExpandRg ? checked(width * height * depth * 4) : StoredBytes( width, height, depth );

		public int StoredBytes( int width, int height, int depth ) =>
			checked((width + BlockSize - 1) / BlockSize * ((height + BlockSize - 1) / BlockSize) * depth * BlockBytes);
	}

	public static DecodedTexture Decode( GameMount mount, RedResourceRef resource )
	{
		var root = mount.OpenResource( resource ) ?? throw new FileNotFoundException( $"Texture {resource} not found" );

		if ( root.Type is not ("CBitmapTexture" or "CTextureArray" or "CCubeTexture") )
			throw new InvalidDataException( $"{resource} is a {root.Type}, not a texture" );

		var setup = root.Object( "setup" );
		_srgb.TryAdd( resource.Hash, setup?.Bool( "isGamma" ) ?? false );

		var blob = root.Object( "renderTextureResource" )?.Object( "renderResourceBlobPC" ) ?? root.Object( "renderResourceBlob" );
		if ( blob?.Type != "rendRenderTextureBlobPC" )
			throw new InvalidDataException( $"{resource} has no PC render blob ({blob?.Type ?? "none"})" );

		var header = blob.Object( "header" ) ?? throw new InvalidDataException( $"{resource} render blob has no header" );
		if ( header.String( "formatOverride" ) is { } formatOverride )
			throw new NotSupportedException( $"{resource} overrides its format with {formatOverride}" );

		var format = GetFormat( setup );
		var sizeInfo = header.Object( "sizeInfo" );
		var textureInfo = header.Object( "textureInfo" );

		var width = Int( sizeInfo, "width" );
		var height = Int( sizeInfo, "height" );
		var depth = Math.Max( 1, Int( sizeInfo, "depth", 1 ) );
		var type = textureInfo?.String( "type" ) ?? "TEXTYPE_2D";
		var slices = Int( textureInfo, "sliceCount", 1 );
		var sliceSize = Int( textureInfo, "sliceSize" );

		var placements = header.Array( "mipMapInfo" ).Select( info => (info as RedObject)?.Object( "placement" ) ).ToArray();
		var mipCount = placements.Length;

		if ( width <= 0 || height <= 0 || mipCount == 0 || slices <= 0 )
			throw new InvalidDataException( $"{resource} has an empty render blob ({width}x{height}, {mipCount} mips, {slices} slices)" );
		if ( Int( textureInfo, "mipCount", mipCount ) != mipCount )
			throw new InvalidDataException( $"{resource} lists {mipCount} mips but declares {Int( textureInfo, "mipCount" )}" );

		switch ( type )
		{
			case "TEXTYPE_2D" when slices == 1:
			case "TEXTYPE_ARRAY":
				depth = 1;
				break;
			case "TEXTYPE_3D" when slices == 1:
				break;
			case "TEXTYPE_CUBE":
				// Faces are stored in the game's own cube convention; remapping them to s&box's axes isn't verified
				throw new NotSupportedException( $"{resource} is a cube texture" );
			default:
				throw new InvalidDataException( $"{resource} is {type} with {slices} slices" );
		}

		if ( slices > 1 && sliceSize <= 0 )
			throw new InvalidDataException( $"{resource} has {slices} slices of no size" );

		var textureData = blob.Buffer( "textureData" ) ?? throw new InvalidDataException( $"{resource} has no texture data" );

		// Mips smaller than a block are left out: the engine leaves a block-compressed texture's 2x2 and 1x1 mips empty
		// (they read back, and sample, as transparent black), so anything far enough away to reach them, tiled ground
		// most of all, went black. Without them, sampling stops at the 4x4 mip, which holds the right colour.
		var uploaded = mipCount;
		while ( uploaded > 1 && (MipSize( width, uploaded - 1 ) < format.BlockSize || MipSize( height, uploaded - 1 ) < format.BlockSize) )
			uploaded--;

		// The largest mips are left out at reduced texture detail: each one halves the texture's size and quarters its
		// memory. Volumes (colour grading tables) keep theirs, and so do characters': their hair is strands a texel or two
		// wide, and their strand IDs turn blocky in the smaller mips.
		var dropped = 0;
		var character = resource.Path?.Contains( @"\characters\", StringComparison.OrdinalIgnoreCase ) == true;
		while ( type != "TEXTYPE_3D" && !character && dropped < TextureDetail.DroppedMips && uploaded - dropped > 1
			&& Math.Min( MipSize( width, dropped + 1 ), MipSize( height, dropped + 1 ) ) >= TextureDetail.MinSize )
			dropped++;

		var source = Scratch.Rent( textureData.Size );
		try
		{
			textureData.ReadInto( source );
			int keptWidth = MipSize( width, dropped ), keptHeight = MipSize( height, dropped ), keptDepth = MipSize( depth, dropped );
			var (data, length) = Repack( resource, source.AsSpan( 0, textureData.Size ), format, placements[dropped..uploaded], keptWidth, keptHeight, keptDepth, slices, sliceSize );
			try
			{
				return new DecodedTexture( type, format.Format, keptWidth, keptHeight, keptDepth, slices, uploaded - dropped, data, length, pooled: true );
			}
			catch
			{
				Scratch.Return( data );
				throw;
			}
		}
		finally
		{
			Scratch.Return( source );
		}
	}

	// Game data is slice-major (each slice: largest mip first); the engine wants smallest mip first, each mip holding all its slices
	static (byte[] Data, int Length) Repack( RedResourceRef resource, ReadOnlySpan<byte> source, SourceFormat format, RedObject[] placements, int width, int height, int depth, int slices, int sliceSize )
	{
		var total = 0;
		for ( var mip = 0; mip < placements.Length; mip++ )
			total = checked(total + format.UploadBytes( MipSize( width, mip ), MipSize( height, mip ), MipSize( depth, mip ) ) * slices);

		var data = Scratch.Rent( total );
		try
		{
			var output = 0;

			for ( var mip = placements.Length - 1; mip >= 0; mip-- )
			{
				int mipWidth = MipSize( width, mip ), mipHeight = MipSize( height, mip ), mipDepth = MipSize( depth, mip );
				var stored = format.StoredBytes( mipWidth, mipHeight, mipDepth );
				var upload = format.UploadBytes( mipWidth, mipHeight, mipDepth );
				var offset = Int( placements[mip], "offset" );
				var size = Int( placements[mip], "size" );

				if ( size != stored )
					throw new InvalidDataException( $"{resource} mip {mip} is {size} bytes, expected {stored} for {mipWidth}x{mipHeight}x{mipDepth} {format.Format}" );

				for ( var slice = 0; slice < slices; slice++ )
				{
					var start = (long)slice * sliceSize + offset;
					if ( offset < 0 || start + size > source.Length )
						throw new InvalidDataException( $"{resource} mip {mip} slice {slice} lies outside its {source.Length} byte buffer" );

					var from = source.Slice( (int)start, size );
					var to = data.AsSpan( output, upload );

					if ( format.ExpandRg )
						ExpandRg( from, to );
					else
						from.CopyTo( to );

					output += upload;
				}
			}

			return (data, total);
		}
		catch
		{
			Scratch.Return( data );
			throw;
		}
	}

	static void ExpandRg( ReadOnlySpan<byte> rg, Span<byte> rgba )
	{
		for ( int i = 0, j = 0; i < rg.Length; i += 2, j += 4 )
		{
			rgba[j] = rg[i];
			rgba[j + 1] = rg[i + 1];
			rgba[j + 2] = 0;
			rgba[j + 3] = 255;
		}
	}

	// The format follows from compression; rawFormat only matters when uncompressed. Confirmed against the shipped
	// textures' mip sizes, except TRF_HDRFloatGrayscale and TRF_R32UI, which are never stored uncompressed (a wrong
	// guess fails the size check).
	static SourceFormat GetFormat( RedObject setup )
	{
		var compression = setup?.String( "compression" ) ?? "TCM_None";
		var rawFormat = setup?.String( "rawFormat" ) ?? "TRF_TrueColor";

		return compression switch
		{
			"TCM_None" => rawFormat switch
			{
				"TRF_TrueColor" => new( ImageFormat.RGBA8888_LINEAR, 1, 4 ),
				"TRF_DeepColor" => new( ImageFormat.RGBA16161616, 1, 8 ),
				"TRF_Grayscale" => new( ImageFormat.I8, 1, 1 ),
				"TRF_R8G8" => new( ImageFormat.RGBA8888_LINEAR, 1, 2, ExpandRg: true ),
				"TRF_HDRHalf" => new( ImageFormat.RGBA16161616F, 1, 8 ),
				"TRF_HDRFloat" => new( ImageFormat.RGBA32323232F, 1, 16 ),
				"TRF_HDRFloatGrayscale" => new( ImageFormat.R32F, 1, 4 ),
				"TRF_R32UI" => new( ImageFormat.R32_UINT, 1, 4 ),
				_ => throw new NotSupportedException( $"Uncompressed texture format {rawFormat}" ),
			},
			// "No alpha" is the game's name for BC1, which still carries one-bit punch-through alpha: distant tree and
			// bush billboards are cut out by it. The engine's DXT1 drops it (alpha reads 1), its one-bit variant keeps it.
			"TCM_DXTNoAlpha" => new( ImageFormat.DXT1_ONEBITALPHA, 4, 8 ),
			"TCM_Normals_DEPRECATED" => new( ImageFormat.DXT1, 4, 8 ),
			"TCM_DXTAlpha" or "TCM_DXTAlphaLinear" or "TCM_NormalsHigh_DEPRECATED" => new( ImageFormat.DXT5, 4, 16 ),
			"TCM_QualityR" => new( ImageFormat.ATI1N, 4, 8 ),
			"TCM_QualityRG" or "TCM_Normalmap" => new( ImageFormat.ATI2N, 4, 16 ),
			"TCM_QualityColor" => new( ImageFormat.BC7, 4, 16 ),
			"TCM_HalfHDR_Unsigned" => new( ImageFormat.BC6H, 4, 16 ),
			_ => throw new NotSupportedException( $"Texture compression {compression}" ),
		};
	}

	static int MipSize( int size, int mip ) => Math.Max( 1, size >> mip );

	static int Int( RedObject obj, string name, int fallback = 0 ) => obj is null ? fallback : checked((int)obj.Integer( name, fallback ));
}
