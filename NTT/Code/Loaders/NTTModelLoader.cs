using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace NTT;

[StructLayout( LayoutKind.Sequential, Pack = 1 )]
internal struct NTTVertex( Vector3 position, Vector3 normal, Vector2 texcoord, Color32 color )
{
	[VertexLayout.Position]
	public Vector3 Position = position;

	[VertexLayout.Normal]
	public Vector3 Normal = normal;

	[VertexLayout.TexCoord]
	public Vector2 TexCoord = texcoord;

	[VertexLayout.Color]
	public Color32 Color = color;
}

internal sealed class NTTModelLoader( NTTArchive archive, NTTArchive.Asset asset ) : ResourceLoader<SkywalkerMount>
{
	protected override object Load()
	{
		byte[] bytes = archive.Read( asset );
		var geometry = NTTModel.Read( bytes );
		var builder = Model.Builder.WithName( Path );
		var positions = new List<Vector3>();
		var indices = new List<int>();
		var material = Material.Load( "materials/default.vmat" );
		if ( geometry.MaterialPaths.Count == 1 )
		{
			string materialPath = NTTResourcePath.FromName( geometry.MaterialPaths[0] );
			if ( Material.Load( $"mount://{Host.Ident}/{materialPath}.vmat" ) is { IsError: false } loaded )
				material = loaded;
		}

		foreach ( var part in geometry.Parts )
		{
			var mesh = new Mesh( material )
			{
				Bounds = BBox.FromPoints( part.Vertices.Select( x => x.Position ) )
			};
			mesh.CreateVertexBuffer( part.Vertices.Count, part.Vertices );
			mesh.CreateIndexBuffer( part.Indices.Count, part.Indices );
			builder.AddMesh( mesh );
			if ( part.Positions.Count <= 10000 )
			{
				builder.AddCollisionMesh( part.Positions.ToArray(), part.Indices.ToArray() );
				builder.AddCollisionHull( part.Positions );
			}
			else
			{
				Vector3 min = part.Positions[0];
				Vector3 max = part.Positions[0];
				foreach ( var point in part.Positions )
				{
					min = new( Math.Min( min.x, point.x ), Math.Min( min.y, point.y ), Math.Min( min.z, point.z ) );
					max = new( Math.Max( max.x, point.x ), Math.Max( max.y, point.y ), Math.Max( max.z, point.z ) );
				}
				var center = new Vector3( (min.x + max.x) * 0.5f, (min.y + max.y) * 0.5f, (min.z + max.z) * 0.5f );
				var extents = new Vector3( (max.x - min.x) * 0.5f, (max.y - min.y) * 0.5f, (max.z - min.z) * 0.5f );
				builder.AddCollisionBox( extents, center );
			}

			int start = positions.Count;
			positions.AddRange( part.Positions );
			indices.AddRange( part.Indices.Select( x => x + start ) );
		}

		if ( positions.Count > 0 && indices.Count >= 3 )
			builder.AddTraceMesh( positions.ToArray(), indices.ToArray() );

		return builder.Create();
	}
}

internal static class NTTModel
{
	const float Scale = 39.37f;

	internal sealed record Part( List<NTTVertex> Vertices, List<Vector3> Positions, List<int> Indices );
	internal sealed record Geometry( List<Part> Parts, List<string> MaterialPaths );
	readonly record struct Attribute( byte Type, byte Format, byte Offset );

	static readonly int[] FormatSizes = [0, 0, 8, 12, 16, 4, 8, 4, 4, 4];

	public static Geometry Read( byte[] bytes )
	{
		var result = new List<Part>();
		ReadOnlySpan<byte> data = bytes;
		int chunk = 0;
		while ( chunk + 20 <= data.Length )
		{
			uint size = ReadU32BE( data, chunk );
			if ( size > data.Length - chunk - 4 )
				throw new InvalidDataException( "NTT model chunk exceeds file bounds." );

			if ( data.Slice( chunk + 4, 12 ).SequenceEqual( ".CC4HSER2CSG"u8 ) )
			{
				ReadOnlySpan<byte> csg = data.Slice( chunk + 20, checked((int)size - 16) );
				return new( ReadGeometry( csg ), ReadMaterialPaths( csg ) );
			}

			chunk = checked(chunk + (int)size + 4);
		}

		throw new InvalidDataException( "NTT model has no supported geometry chunk." );
	}

	static List<string> ReadMaterialPaths( ReadOnlySpan<byte> data )
	{
		if ( data.Length < 8 ) return [];
		uint count = ReadU32BE( data, 0 );
		if ( count > 4096 ) return [];

		var result = new List<string>( (int)count );
		int cursor = 8;
		for ( int i = 0; i < count; i++ )
		{
			if ( cursor >= data.Length ) return [];
			int pathLength = data[cursor++];
			if ( pathLength == 0 || pathLength > data.Length - cursor ) return [];

			ReadOnlySpan<byte> pathBytes = data.Slice( cursor, pathLength );
			if ( pathBytes[^1] != 0 ) return [];
			string path = System.Text.Encoding.Latin1.GetString( pathBytes[..^1] );
			cursor += pathLength;

			if ( cursor + 2 > data.Length ) return [];
			int nameLength = ReadU16BE( data, cursor );
			cursor += 2;
			if ( nameLength == 0 || cursor + nameLength + 4 > data.Length || data[cursor + nameLength - 1] != 0 )
				return [];
			cursor += nameLength + 4;

			if ( path.EndsWith( ".material", StringComparison.OrdinalIgnoreCase ) )
				result.Add( path );
		}

		return result;
	}

	static List<Part> ReadGeometry( ReadOnlySpan<byte> data )
	{
		int firstMesh = FindSignature( data, "SMNR"u8, 0 );
		if ( firstMesh < 12 ) throw new InvalidDataException( "NTT model has no mesh container." );
		uint meshCount = ReadU32BE( data, firstMesh - 8 );
		if ( meshCount > 10000 ) throw new InvalidDataException( "NTT model has an unreasonable mesh count." );

		var parts = new List<Part>( (int)meshCount );
		int cursor = firstMesh;
		for ( int meshIndex = 0; meshIndex < meshCount; meshIndex++ )
		{
			cursor = FindSignature( data, "SMNR"u8, cursor );
			if ( cursor < 0 ) break;
			if ( cursor + 24 > data.Length || !data.Slice( cursor, 4 ).SequenceEqual( "SMNR"u8 ) )
				break;

			uint bufferCount = ReadU32BE( data, cursor + 8 );
			uint vertexCount = ReadU32BE( data, cursor + 20 );
			if ( bufferCount is 0 or > 16 || vertexCount is 0 or > 2_000_000 )
				throw new InvalidDataException( "NTT mesh has invalid vertex buffer dimensions." );
			cursor += 24;

			var vertices = new NTTVertex[checked((int)vertexCount)];
			var positions = new Vector3[checked((int)vertexCount)];
			var hasPositions = new bool[checked((int)vertexCount)];
			Array.Fill( vertices, new NTTVertex( Vector3.Zero, Vector3.Up, Vector2.Zero, new Color32( 255, 255, 255, 255 ) ) );

			for ( int buffer = 0; buffer < bufferCount; buffer++ )
			{
				if ( cursor + 12 > data.Length || !data.Slice( cursor, 4 ).SequenceEqual( "DXTV"u8 ) )
					throw new NotSupportedException( "This NTT mesh uses an unrecognized vertex-buffer layout." );

				uint attributeCount = ReadU32BE( data, cursor + 8 );
				if ( attributeCount is 0 or > 32 ) throw new InvalidDataException( "NTT DXTV has an invalid attribute count." );
				cursor += 12;

				var attributes = new Attribute[attributeCount];
				int stride = 0;
				for ( int i = 0; i < attributeCount; i++ )
				{
					if ( cursor + 3 > data.Length ) throw new InvalidDataException( "Truncated NTT vertex attributes." );
					var attribute = new Attribute( data[cursor], data[cursor + 1], data[cursor + 2] );
					if ( attribute.Format >= FormatSizes.Length || FormatSizes[attribute.Format] == 0 )
						throw new NotSupportedException( $"NTT vertex format {attribute.Format} is unsupported." );
					attributes[i] = attribute;
					stride += FormatSizes[attribute.Format];
					cursor += 3;
				}
				if ( attributes.Any( x => x.Offset + FormatSizes[x.Format] > stride ) )
					throw new InvalidDataException( "NTT vertex attribute points outside its vertex stride." );

				cursor += 6; // DXTV header tail.
				long vertexBytes = (long)stride * vertexCount;
				if ( stride == 0 || vertexBytes > data.Length - cursor - 16 )
					throw new InvalidDataException( "NTT vertex data exceeds its geometry chunk." );
				ReadOnlySpan<byte> vertexData = data.Slice( cursor, (int)vertexBytes );

				for ( int vertex = 0; vertex < vertexCount; vertex++ )
				{
					foreach ( var attribute in attributes )
					{
						int offset = vertex * stride + attribute.Offset;
						switch ( attribute.Type )
						{
							case 0:
								positions[vertex] = ConvertPosition( ReadVector( vertexData, offset, attribute.Format ) );
								hasPositions[vertex] = true;
								break;
							case 1:
								vertices[vertex].Normal = ReadNormal( vertexData, offset, attribute.Format );
								break;
							case 2:
								vertices[vertex].Color = ReadColor( vertexData, offset, attribute.Format );
								break;
							case 5:
								vertices[vertex].TexCoord = ReadTexCoord( vertexData, offset, attribute.Format );
								break;
						}
					}
				}

				cursor += (int)vertexBytes + 16; // Buffer footer.
			}

			uint indexCount = ReadU32BE( data, cursor );
			uint indexFormat = ReadU32BE( data, cursor + 4 );
			cursor += 8;
			int indexSize = indexFormat switch
			{
				2 => 2,
				4 => 4,
				_ => throw new NotSupportedException( $"NTT index format {indexFormat} is unsupported." )
			};
			if ( indexCount > 12_000_000 || (long)indexCount * indexSize > data.Length - cursor )
				throw new InvalidDataException( "NTT index data exceeds its geometry chunk." );

			var indices = new List<int>( (int)indexCount );
			for ( int i = 0; i < indexCount; i++ )
			{
				int index = indexSize == 2 ? ReadU16LE( data, cursor ) : checked((int)ReadU32LE( data, cursor ));
				if ( index >= vertexCount ) throw new InvalidDataException( "NTT index refers outside its vertex buffer." );
				indices.Add( index );
				cursor += indexSize;
			}

			cursor += 70 + 4 * (int)bufferCount;
			if ( cursor > data.Length ) throw new InvalidDataException( "NTT submesh footer exceeds its geometry chunk." );
			if ( !hasPositions.All( x => x ) ) throw new NotSupportedException( "NTT mesh positions are split across a layout this mount does not yet support." );
			if ( indexCount < 3 || indexCount % 3 != 0 ) continue;

			for ( int i = 0; i < vertexCount; i++ )
			{
				vertices[i].Position = positions[i];
				if ( vertices[i].Normal.IsNearlyZero() ) vertices[i].Normal = Vector3.Up;
			}
			parts.Add( new( [.. vertices], [.. positions], indices ) );
		}

		return parts;
	}

	static Vector3 ConvertPosition( Vector4 value ) => new( value.x * Scale, value.z * Scale, -value.y * Scale );
	static Vector3 ReadNormal( ReadOnlySpan<byte> data, int offset, byte format )
	{
		var value = ReadVector( data, offset, format );
		return new( value.x, value.z, -value.y );
	}

	static Vector4 ReadVector( ReadOnlySpan<byte> data, int offset, byte format ) => format switch
	{
		2 => new( ReadF32( data, offset ), ReadF32( data, offset + 4 ), 0, 0 ),
		3 => new( ReadF32( data, offset ), ReadF32( data, offset + 4 ), ReadF32( data, offset + 8 ), 0 ),
		4 => new( ReadF32( data, offset ), ReadF32( data, offset + 4 ), ReadF32( data, offset + 8 ), ReadF32( data, offset + 12 ) ),
		5 => new( ReadHalf( data, offset ), ReadHalf( data, offset + 2 ), 0, 0 ),
		6 => new( ReadHalf( data, offset ), ReadHalf( data, offset + 2 ), ReadHalf( data, offset + 4 ), ReadHalf( data, offset + 6 ) ),
		7 => new( data[offset], data[offset + 1], data[offset + 2], data[offset + 3] ),
		8 => new( data[offset] / 255f, data[offset + 1] / 255f, data[offset + 2] / 255f, data[offset + 3] / 255f ),
		9 => new( data[offset], data[offset + 1], data[offset + 2], data[offset + 3] ),
		_ => Vector4.Zero
	};

	static Vector2 ReadTexCoord( ReadOnlySpan<byte> data, int offset, byte format )
	{
		var value = ReadVector( data, offset, format );
		return new( value.x, value.y );
	}

	static Color32 ReadColor( ReadOnlySpan<byte> data, int offset, byte format )
	{
		var value = ReadVector( data, offset, format );
		return new(
			(byte)Math.Clamp( (int)MathF.Round( value.x * (format == 8 ? 255f : 1f) ), 0, 255 ),
			(byte)Math.Clamp( (int)MathF.Round( value.y * (format == 8 ? 255f : 1f) ), 0, 255 ),
			(byte)Math.Clamp( (int)MathF.Round( value.z * (format == 8 ? 255f : 1f) ), 0, 255 ),
			(byte)Math.Clamp( (int)MathF.Round( value.w * (format == 8 ? 255f : 1f) ), 0, 255 ) );
	}

	static int FindSignature( ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature, int start )
	{
		int offset = data[start..].IndexOf( signature );
		return offset < 0 ? -1 : start + offset;
	}

	static uint ReadU32BE( ReadOnlySpan<byte> data, int offset ) => BinaryPrimitives.ReadUInt32BigEndian( data.Slice( offset, 4 ) );
	static ushort ReadU16BE( ReadOnlySpan<byte> data, int offset ) => BinaryPrimitives.ReadUInt16BigEndian( data.Slice( offset, 2 ) );
	static uint ReadU32LE( ReadOnlySpan<byte> data, int offset ) => BinaryPrimitives.ReadUInt32LittleEndian( data.Slice( offset, 4 ) );
	static ushort ReadU16LE( ReadOnlySpan<byte> data, int offset ) => BinaryPrimitives.ReadUInt16LittleEndian( data.Slice( offset, 2 ) );
	static float ReadF32( ReadOnlySpan<byte> data, int offset ) => BitConverter.Int32BitsToSingle( (int)ReadU32LE( data, offset ) );
	static float ReadHalf( ReadOnlySpan<byte> data, int offset ) => (float)BitConverter.UInt16BitsToHalf( ReadU16LE( data, offset ) );
}
