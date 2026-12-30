using System;
using System.IO;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace UnrealEngine2.Formats;

internal enum TextureFormat : byte { P8 = 0, Dxt1 = 3, Rgba8 = 5, Dxt3 = 7, Dxt5 = 8, G16 = 10 }

internal sealed record UnrealTexture( TextureFormat Format, int Width, int Height, int Levels, byte[] Pixels )
{
	internal delegate void ImportedPalette( UnrealPackage package, int index, Span<byte> colors );

	readonly record struct Mip( long Offset, int Bytes )
	{
		internal void Read( Stream stream, Span<byte> dest, ReadOnlySpan<uint> palette )
		{
			stream.Position = Offset;
			stream.ReadExactly( dest[..Bytes] );
			if ( palette.IsEmpty ) return;
			// Expand backwards so each index is read before its color overwrites it.
			for ( int i = Bytes - 1; i >= 0; i-- )
				BinaryPrimitives.WriteUInt32LittleEndian( dest[(i * 4)..], palette[dest[i]] );
		}
	}

	Mip[] stored;
	uint[] colors;

	internal void ReadMips( Stream stream, Sandbox.TextureMipRequest request )
	{
		foreach ( var mip in request.Mips ) stored[mip.Level].Read( stream, mip.Data, colors );
	}

	internal static bool HasStoredImage( Stream stream, UnrealPackage package, UnrealPackage.Export export )
	{
		using var reader = new ExportReader( stream, package, export );
		while ( reader.ReadTag( out var tag ) )
		{
			if ( tag.Name == "AnimNext" && reader.ReadIndex() > 0 ) return true;
			stream.Position = tag.End;
		}
		if ( reader.ReadIndex() <= 0 ) return false;
		reader.Skip( sizeof(int) ); // Lazy array end offset.
		return reader.ReadIndex() > 0;
	}

	public static UnrealTexture Read( Stream stream, UnrealPackage package, UnrealPackage.Export export, bool topLevelOnly = false, ImportedPalette readImport = null, bool headerOnly = false, Func<UnrealPackage, UnrealPackage.Export, long, byte[]> readBulk = null )
	{
		if ( package.IsBioshock ) return ReadBioshock( stream, package, export, readBulk );
		using var reader = new BinaryReader( stream, System.Text.Encoding.UTF8, leaveOpen: true );
		HashSet<int> emptyFrames = null;
		while ( true )
		{
			var texture = ReadFrame( reader, package, export, out int next, topLevelOnly, readImport, headerOnly );
			if ( texture is not null ) return texture;
			// Some animation roots contain only a link to the first stored frame.
			if ( next <= 0 || next > package.Exports.Length || package.ClassName( next ) != "Texture" )
				throw new InvalidDataException( "Texture has no stored pixels or local successor." );
			emptyFrames ??= new();
			if ( !emptyFrames.Add( next ) ) throw new InvalidDataException( "Texture animation has no stored frames." );
			export = package.Exports[next - 1];
		}
	}

	static UnrealTexture ReadFrame( BinaryReader reader, UnrealPackage package, UnrealPackage.Export export, out int nextFrame, bool topLevelOnly = false, ImportedPalette readImport = null, bool headerOnly = false )
	{
		var stream = reader.BaseStream;
		nextFrame = 0;
		stream.Position = export.Offset;
		long end = (long)export.Offset + export.Size;
		TextureFormat format = TextureFormat.P8;
		int palette = 0;
		bool masked = false;
		while ( PropertyTag.Read( reader, package.Names, end, out var tag ) )
		{
			switch ( tag.Name )
			{
				case "AnimNext": nextFrame = reader.ReadIndex(); break;
				case "Format": format = (TextureFormat)reader.ReadByte(); break;
				case "Palette": palette = reader.ReadIndex(); break;
				case "bMasked": masked = tag.BoolValue; break;
			}
			stream.Position = tag.End;
		}

		int levels = reader.ReadIndex();
		if ( levels < 1 || levels > 31 ) throw new InvalidDataException( "Invalid texture mip count." );
		Span<Mip> mips = stackalloc Mip[levels];
		int width = 0, height = 0, length = 0, populated = 0;
		for ( int i = 0; i < levels; i++ )
		{
			int next = reader.ReadInt32(), bytes = reader.ReadIndex();
			if ( bytes < 0 || stream.Position + bytes != next || next + 10L > end )
				throw new InvalidDataException( "Invalid texture mip payload." );
			mips[i] = new( stream.Position, bytes );
			stream.Position = next;
			int w = reader.ReadInt32(), h = reader.ReadInt32();
			reader.ReadUInt16(); // Log2 dimensions.
			if ( i == 0 ) (width, height) = (w, h);
			if ( w <= 0 || h <= 0 || w != Math.Max( 1, width >> i ) || h != Math.Max( 1, height >> i ) )
				throw new InvalidDataException( "Invalid texture dimensions." );
			// Some packages retain the dimensions of trailing mips whose pixels were stripped.
			if ( bytes == 0 ) continue;
			if ( i != populated ) throw new InvalidDataException( "Missing intermediate texture mip." );
			populated++;
			long expected = MipBytes( format, w, h );
			if ( expected != bytes ) throw new InvalidDataException( $"Unexpected {format} mip size {bytes} for {w}x{h}." );
			length = checked(length + bytes * (format == TextureFormat.P8 ? 4 : 1));
			if ( topLevelOnly ) break;
		}

		if ( populated == 0 ) return null;
		Span<uint> paletteColors = format == TextureFormat.P8 ? stackalloc uint[256] : default;
		if ( !paletteColors.IsEmpty )
		{
			Span<byte> colors = stackalloc byte[1024];
			if ( palette > 0 && palette <= package.Exports.Length )
				ReadPalette( reader, package, package.Exports[palette - 1], colors );
			else if ( palette < 0 && readImport is not null )
				readImport( package, palette, colors );
			else throw new InvalidDataException( "Missing texture palette." );
			for ( int i = 0; i < paletteColors.Length; i++ ) paletteColors[i] = BinaryPrimitives.ReadUInt32LittleEndian( colors[(i * 4)..] );
			if ( masked ) paletteColors[0] = 0;
		}
		if ( headerOnly )
			return new UnrealTexture( format, width, height, populated, null ) { stored = mips[..populated].ToArray(), colors = paletteColors.ToArray() };

		var pixels = new byte[length];
		// UE2 stores the largest mip first. The texture builder expects it last.
		int offset = pixels.Length;
		foreach ( var mip in mips[..populated] )
		{
			int size = mip.Bytes * (paletteColors.IsEmpty ? 1 : 4);
			offset -= size;
			mip.Read( stream, pixels.AsSpan( offset, size ), paletteColors );
		}
		return new( format, width, height, populated, pixels );
	}

	static UnrealTexture ReadBioshock( Stream stream, UnrealPackage package, UnrealPackage.Export export, Func<UnrealPackage, UnrealPackage.Export, long, byte[]> readBulk )
	{
		using var reader = new ExportReader( stream, package, export );
		// BioShock omits Format for the class default paletted format.
		TextureFormat format = TextureFormat.P8;
		int width = 0, height = 0, palette = 0;
		bool masked = false;
		while ( reader.ReadTag( out var tag ) )
		{
			switch ( tag.Name )
			{
				case "Format": format = BioshockFormat( reader.ReadByte() ); break;
				case "Palette": palette = reader.ReadIndex(); break;
				case "USize": width = reader.ReadInt32(); break;
				case "VSize": height = reader.ReadInt32(); break;
				case "bMasked": masked = tag.BoolValue; break;
			}
			stream.Position = tag.End;
		}

		long end = reader.End;
		int check = reader.ReadInt32();
		int version = ReadTribesVersion( reader, check );
		long cachedBulk = version >= 1 ? reader.ReadInt64() : 0;
		int mipCount = reader.ReadIndex();
		if ( mipCount <= 0 || mipCount > 31 ) throw new InvalidDataException( "Invalid BioShock texture mip count." );
		long pixelOffset = 0;
		int pixelBytes = 0, mipWidth = 0, mipHeight = 0;
		for ( int i = 0; i < mipCount; i++ )
		{
			int mipCheck = reader.ReadInt32();
			int mipVersion = ReadTribesVersion( reader, mipCheck );
			if ( mipVersion == 1 ) SkipBioshockLazyArray( reader, end );
			long skip = reader.ReadInt32();
			reader.ReadInt32(); // Desktop build fields.
			reader.ReadInt32();
			int count = reader.ReadIndex();
			long dataStart = stream.Position;
			if ( count < 0 || dataStart + count > end || skip < dataStart + count || skip + 10 > end )
				throw new InvalidDataException( "Invalid BioShock texture mip." );
			if ( i == 0 )
			{
				pixelOffset = dataStart;
				pixelBytes = count;
				stream.Position = skip;
				mipWidth = reader.ReadInt32();
				mipHeight = reader.ReadInt32();
				reader.ReadByte(); // UBits
				reader.ReadByte(); // VBits
			}
			else stream.Position = skip + 10;
		}
		if ( width == 0 ) width = mipWidth;
		if ( height == 0 ) height = mipHeight;
		if ( width <= 0 || height <= 0 || width != mipWidth || height != mipHeight )
			throw new InvalidDataException( "Invalid BioShock texture dimensions." );
		byte[] pixels;
		if ( pixelBytes > 0 )
		{
			pixels = new byte[pixelBytes];
			stream.Position = pixelOffset;
			stream.ReadExactly( pixels );
		}
		else if ( cachedBulk > 0 && readBulk is not null ) pixels = readBulk( package, export, cachedBulk );
		else throw new InvalidDataException( "BioShock texture has no stored pixels." );
		if ( pixels is null || pixels.Length == 0 ) throw new InvalidDataException( "BioShock texture pixel data is missing." );

		long expected = MipBytes( format, width, height );
		if ( pixels.Length < expected || expected > int.MaxValue ) throw new InvalidDataException( "BioShock texture pixel data is incomplete." );
		if ( format == TextureFormat.P8 )
		{
			Span<byte> colors = stackalloc byte[1024];
			if ( palette > 0 && palette <= package.Exports.Length )
			{
				ReadPalette( reader, package, package.Exports[palette - 1], colors );
			}
			else
			{
				// Engine palettes live outside the map packages; use a grayscale ramp so the texture still renders.
				for ( int i = 0; i < 256; i++ )
				{
					colors[i * 4] = colors[i * 4 + 1] = colors[i * 4 + 2] = (byte)i;
					colors[i * 4 + 3] = 255;
				}
			}
			if ( masked ) colors[..4].Clear();
			var expanded = new byte[checked((int)expected * 4)];
			for ( int i = 0; i < expected; i++ )
			{
				int color = pixels[i] * 4;
				expanded[i * 4] = colors[color];
				expanded[i * 4 + 1] = colors[color + 1];
				expanded[i * 4 + 2] = colors[color + 2];
				expanded[i * 4 + 3] = colors[color + 3];
			}
			return new UnrealTexture( format, width, height, 1, expanded );
		}
		if ( pixels.Length > expected ) pixels = pixels[..(int)expected];
		if ( masked ) { /* Alpha test is configured on the material through bMasked. */ }
		return new UnrealTexture( format, width, height, 1, pixels );
	}

	static TextureFormat BioshockFormat( byte value ) => value switch
	{
		0 => TextureFormat.P8,
		3 => TextureFormat.Dxt1,
		5 => TextureFormat.Rgba8,
		7 => TextureFormat.Dxt3,
		8 => TextureFormat.Dxt5,
		12 or 13 or 14 => TextureFormat.Dxt5, // DXT5N / 3DC normal maps
		_ => throw new InvalidDataException( $"Unsupported BioShock texture format {value}." )
	};

	static int ReadTribesVersion( BinaryReader reader, int check )
	{
		if ( check == 3 ) { reader.ReadInt32(); return reader.ReadInt32(); }
		if ( check == 4 ) return reader.ReadInt32();
		throw new InvalidDataException( $"Unexpected BioShock object header {check}." );
	}

	static void SkipBioshockLazyArray( BinaryReader reader, long end )
	{
		long skip = reader.ReadInt32();
		reader.ReadInt32();
		reader.ReadInt32();
		int count = reader.ReadIndex();
		if ( count < 0 || skip < 0 || skip > end ) throw new InvalidDataException( "Invalid BioShock lazy array." );
		reader.BaseStream.Position = skip;
	}

	static long MipBytes( TextureFormat format, int w, int h ) => format switch
	{
		TextureFormat.Dxt1 or TextureFormat.Dxt3 or TextureFormat.Dxt5 =>
			((w + 3L) / 4) * ((h + 3L) / 4) * (format == TextureFormat.Dxt1 ? 8 : 16),
		TextureFormat.P8 => (long)w * h,
		TextureFormat.G16 => (long)w * h * 2,
		TextureFormat.Rgba8 => (long)w * h * 4,
		_ => throw new InvalidDataException( $"Unsupported Unreal texture format {format}." )
	};

	public static UnrealTexture ReadCube( Stream stream, UnrealPackage package, UnrealPackage.Export export, Func<int, UnrealTexture> readImport = null, ImportedPalette readPalette = null )
	{
		using var reader = new ExportReader( stream, package, export );
		Span<int> indices = stackalloc int[6];
		indices.Clear();
		while ( reader.ReadTag( out var tag ) )
		{
			if ( tag.Name == "Faces" && (uint)tag.ArrayIndex < 6 )
				indices[tag.ArrayIndex] = reader.ReadIndex();
			stream.Position = tag.End;
		}

		var faces = new UnrealTexture[6];
		for ( int i = 0; i < faces.Length; i++ )
		{
			int index = indices[i];
			if ( index == 0 || package.ClassName( index ) != "Texture" )
				throw new InvalidDataException( "Cubemap face must reference a texture." );
			int previous = indices[..i].IndexOf( index );
			var face = faces[i] = previous >= 0 ? faces[previous]
				: index > 0 ? Read( stream, package, package.Exports[index - 1], readImport: readPalette )
				: readImport?.Invoke( index ) ?? throw new InvalidDataException( "Missing imported cubemap face." );
			if ( face.Width != face.Height ) throw new InvalidDataException( "Non-square cubemap face." );
		}
		return PackLayers( faces );
	}

	public static UnrealTexture ReadAnimation( Stream stream, UnrealPackage package, UnrealPackage.Export root, out int count, out int loop, ImportedPalette readPalette = null )
	{
		using var reader = new BinaryReader( stream, System.Text.Encoding.UTF8, leaveOpen: true );
		var frames = new List<UnrealTexture>();
		var visited = new Dictionary<int, int>();
		var current = root;
		while ( !visited.TryGetValue( current.Offset, out loop ) )
		{
			visited.Add( current.Offset, frames.Count );
			var frame = ReadFrame( reader, package, current, out int next, readImport: readPalette );
			if ( frame is not null ) frames.Add( frame );
			if ( next == 0 ) current = root;
			else if ( next > 0 && next <= package.Exports.Length && package.ClassName( next ) == "Texture" )
				current = package.Exports[next - 1];
			else throw new InvalidDataException( "Missing local animation frame." );
		}
		count = frames.Count;
		if ( loop >= count ) throw new InvalidDataException( "Texture animation loops without stored frames." );
		return PackLayers( frames );
	}

	static UnrealTexture PackLayers( IReadOnlyList<UnrealTexture> layers )
	{
		var first = layers[0];
		foreach ( var layer in layers )
			if ( layer.Width != first.Width || layer.Height != first.Height || layer.Levels != first.Levels || layer.Format != first.Format )
				throw new InvalidDataException( "Texture layers have incompatible mip chains." );

		var pixels = new byte[checked(first.Pixels.Length * layers.Count)];
		int offset = 0;
		for ( int level = first.Levels - 1; level >= 0; level-- )
		{
			int w = Math.Max( 1, first.Width >> level ), h = Math.Max( 1, first.Height >> level );
			int size = checked((int)MipBytes( first.Format, w, h ) * (first.Format == TextureFormat.P8 ? 4 : 1));
			for ( int i = 0; i < layers.Count; i++ )
				layers[i].Pixels.AsSpan( offset, size ).CopyTo( pixels.AsSpan( offset * layers.Count + i * size ) );
			offset += size;
		}
		return first with { Pixels = pixels };
	}

	internal static void ReadPalette( BinaryReader reader, UnrealPackage package, UnrealPackage.Export palette, Span<byte> colors )
	{
		var stream = reader.BaseStream;
		stream.Position = palette.Offset + (package.IsBioshock ? 8 : 0);
		long end = (long)palette.Offset + palette.Size;
		while ( PropertyTag.Read( reader, package, end, out var tag ) ) stream.Position = tag.End;
		if ( package.ClassName( palette ) != "Palette" || reader.ReadIndex() != 256 || stream.Position + 1024 > end )
			throw new InvalidDataException( "Invalid texture palette." );
		stream.ReadExactly( colors );
	}
}
