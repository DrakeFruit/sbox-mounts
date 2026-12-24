using System.Buffers.Binary;
using System.Text;

namespace NTT;

internal sealed class NTTArchive
{
	readonly Func<Stream> openRead;
	readonly string path;

	internal readonly record struct Asset( string Name, long Offset, int CompressedSize, int Size );

	public IReadOnlyList<Asset> Models { get; }
	public IReadOnlyList<Asset> Materials { get; }
	public IReadOnlyList<Asset> Textures { get; }
	public IReadOnlyList<Asset> TextureSets { get; }
	public IReadOnlyList<Asset> ShaderBlobs { get; }

	NTTArchive( Func<Stream> openRead, string path, IReadOnlyList<Asset> models, IReadOnlyList<Asset> materials,
		IReadOnlyList<Asset> textures, IReadOnlyList<Asset> textureSets, IReadOnlyList<Asset> shaderBlobs )
	{
		this.openRead = openRead;
		this.path = path;
		Models = models;
		Materials = materials;
		Textures = textures;
		TextureSets = textureSets;
		ShaderBlobs = shaderBlobs;
	}

	public static NTTArchive Open( string path, Func<Stream> openRead )
	{
		using var stream = openRead();
		using var reader = new BinaryReader( stream, Encoding.UTF8, leaveOpen: true );

		uint encodedOffset = reader.ReadUInt32();
		_ = reader.ReadUInt32(); // Info block size, validated against the block header below.
		long infoOffset = ((long)(encodedOffset ^ uint.MaxValue) << 8) + 0x100;
		if ( infoOffset < 0 || infoOffset + 32 > stream.Length )
			throw new InvalidDataException( $"{path}: invalid NTT index offset." );

		stream.Position = infoOffset;
		uint headerSize = ReadUInt32BigEndian( reader );
		if ( ReadFixedString( reader, 4 ) != ".CC4" || ReadFixedString( reader, 4 ) != "0TAD" )
			throw new InvalidDataException( $"{path}: unknown NTT archive index." );

		int type = ReadInt32BigEndian( reader );
		int version = ReadInt32BigEndian( reader );
		int fileCount = ReadInt32BigEndian( reader );
		int nameCount = ReadInt32BigEndian( reader );
		int namesSize = ReadInt32BigEndian( reader );
		if ( type > -10 || version < 1 || fileCount < 0 || nameCount < 0 || namesSize < 0 ||
			 fileCount > 2_000_000 || nameCount > 2_000_000 )
			throw new InvalidDataException( $"{path}: unsupported NTT index version or size." );

		long namesOffset = stream.Position;
		if ( namesOffset + namesSize + 4L + nameCount * 12L + 8L > stream.Length )
			throw new InvalidDataException( $"{path}: truncated NTT name index." );

		byte[] namesBlob = reader.ReadBytes( namesSize );
		stream.Position += 4; // Name-table preamble.
		string[] folders = new string[nameCount];
		var fileNames = new List<string>( fileCount );

		for ( int i = 0; i < nameCount; i++ )
		{
			uint nameOffset = ReadUInt32BigEndian( reader );
			short folderId = ReadInt16BigEndian( reader );
			if ( version >= 2 ) _ = ReadInt16BigEndian( reader );
			_ = ReadInt16BigEndian( reader );
			short fileId = ReadInt16BigEndian( reader );

			if ( nameOffset == uint.MaxValue ) continue;
			if ( nameOffset >= namesBlob.Length ) throw new InvalidDataException( $"{path}: invalid name offset." );

			int end = Array.IndexOf( namesBlob, (byte)0, (int)nameOffset );
			if ( end < 0 ) throw new InvalidDataException( $"{path}: unterminated name." );
			string entryName = Encoding.Latin1.GetString( namesBlob, (int)nameOffset, end - (int)nameOffset );
			string parent = folderId >= 0 && folderId < folders.Length ? folders[folderId] : null;
			if ( !string.IsNullOrEmpty( parent ) )
				entryName = $"{parent}\\{entryName}";

			// The NTT v2 name table has a final-record file-ID quirk; the reference
			// extractor treats the last record as the next file-name slot.
			bool isFile = i == nameCount - 1 ? fileNames.Count > 0 : fileId != 0;
			if ( !isFile )
				folders[i] = entryName;
			else
				fileNames.Add( entryName );
		}

		int secondType = ReadInt32BigEndian( reader );
		int secondFileCount = ReadInt32BigEndian( reader );
		if ( secondType != type || secondFileCount != fileCount )
			throw new InvalidDataException( $"{path}: inconsistent NTT file table." );

		var index = new Entry[fileCount];
		for ( int i = 0; i < fileCount; i++ )
		{
			ulong rawOffset = ReadUInt64BigEndian( reader );
			uint compressedSize = ReadUInt32BigEndian( reader );
			uint packedSize = ReadUInt32BigEndian( reader );
			uint size = packedSize & 0x7fffffff;
			long offset = (long)(rawOffset & uint.MaxValue);
			if ( offset < 0 || offset > stream.Length || compressedSize > stream.Length - offset || size > int.MaxValue )
				throw new InvalidDataException( $"{path}: invalid NTT file entry." );
			index[i] = new( offset, checked((int)compressedSize), checked((int)size) );
		}

		if ( stream.Position + fileCount * 8L > stream.Length )
			throw new InvalidDataException( $"{path}: truncated NTT name hash table." );

		var byHash = new Dictionary<ulong, int>( fileCount );
		for ( int i = 0; i < fileCount; i++ )
			byHash[ReadUInt64BigEndian( reader )] = i;

		var models = new List<Asset>();
		var materials = new List<Asset>();
		var textures = new List<Asset>();
		var textureSets = new List<Asset>();
		var shaderBlobs = new List<Asset>();
		foreach ( string name in fileNames )
		{
			string extension = Path.GetExtension( name );
			if ( !extension.Equals( ".model", StringComparison.OrdinalIgnoreCase ) &&
				 !extension.Equals( ".material", StringComparison.OrdinalIgnoreCase ) &&
				 !extension.Equals( ".texture", StringComparison.OrdinalIgnoreCase ) &&
				 !extension.Equals( ".nxg_textures", StringComparison.OrdinalIgnoreCase ) &&
				 !extension.Equals( ".pc_shaders", StringComparison.OrdinalIgnoreCase ) )
				continue;
			if ( !byHash.TryGetValue( NameHash( name ), out int fileIndex ) ) continue;

			var entry = index[fileIndex];
			var asset = new Asset( name, entry.Offset, entry.CompressedSize, entry.Size );
			switch ( extension.ToLowerInvariant() )
			{
				case ".model": models.Add( asset ); break;
				case ".material": materials.Add( asset ); break;
				case ".texture": textures.Add( asset ); break;
				case ".nxg_textures": textureSets.Add( asset ); break;
				case ".pc_shaders": shaderBlobs.Add( asset ); break;
			}
		}

		return new( openRead, path, models, materials, textures, textureSets, shaderBlobs );
	}

	public byte[] Read( Asset asset )
	{
		using var stream = openRead();
		stream.Position = asset.Offset;
		byte[] packed = new byte[asset.CompressedSize];
		stream.ReadExactly( packed );

		if ( packed.Length >= 12 && packed.AsSpan( 0, 4 ).SequenceEqual( "OODL"u8 ) )
		{
			byte[] unpacked = new byte[asset.Size];
			var decoder = new Aliphaticus.KrakenDecoder.ManagedKrakenDecoder();
			int sourceOffset = 0;
			int destinationOffset = 0;
			while ( sourceOffset < packed.Length )
			{
				if ( packed.Length - sourceOffset < 12 ||
					 !packed.AsSpan( sourceOffset, 4 ).SequenceEqual( "OODL"u8 ) )
					throw new InvalidDataException( $"{asset.Name}: invalid Oodle block header at {sourceOffset}." );

				uint compressedSize = BinaryPrimitives.ReadUInt32LittleEndian( packed.AsSpan( sourceOffset + 4, 4 ) );
				uint unpackedSize = BinaryPrimitives.ReadUInt32LittleEndian( packed.AsSpan( sourceOffset + 8, 4 ) );
				if ( compressedSize > packed.Length - sourceOffset - 12 ||
					 unpackedSize > unpacked.Length - destinationOffset )
					throw new InvalidDataException( $"{asset.Name}: Oodle block exceeds its indexed size." );

				byte[] block = decoder.Decompress(
					packed.AsSpan( sourceOffset + 12, checked((int)compressedSize) ),
					unpackedSize );
				block.CopyTo( unpacked.AsSpan( destinationOffset ) );
				sourceOffset += 12 + checked((int)compressedSize);
				destinationOffset += block.Length;
			}

			if ( destinationOffset != unpacked.Length )
				throw new InvalidDataException( $"{asset.Name}: Oodle output was {destinationOffset}, expected {unpacked.Length}." );
			return unpacked;
		}

		if ( packed.Length == asset.Size )
			return packed;

		throw new NotSupportedException( $"{asset.Name}: unsupported resource compression." );
	}

	internal static ulong NameHash( string name )
	{
		ulong hash = 0xcbf29ce484222325;
		foreach ( byte value in Encoding.Latin1.GetBytes( name.ToUpperInvariant().Replace( '/', '\\' ) ) )
		{
			hash ^= value;
			hash *= 1099511628211;
		}
		return hash;
	}

	static string ReadFixedString( BinaryReader reader, int count ) => Encoding.ASCII.GetString( reader.ReadBytes( count ) );
	static ushort ReadUInt16BigEndian( BinaryReader reader ) => BinaryPrimitives.ReadUInt16BigEndian( reader.ReadBytes( 2 ) );
	static short ReadInt16BigEndian( BinaryReader reader ) => BinaryPrimitives.ReadInt16BigEndian( reader.ReadBytes( 2 ) );
	static uint ReadUInt32BigEndian( BinaryReader reader ) => BinaryPrimitives.ReadUInt32BigEndian( reader.ReadBytes( 4 ) );
	static int ReadInt32BigEndian( BinaryReader reader ) => BinaryPrimitives.ReadInt32BigEndian( reader.ReadBytes( 4 ) );
	static ulong ReadUInt64BigEndian( BinaryReader reader ) => BinaryPrimitives.ReadUInt64BigEndian( reader.ReadBytes( 8 ) );

	readonly record struct Entry( long Offset, int CompressedSize, int Size );
}
