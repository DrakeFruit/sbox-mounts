using Cyberpunk2077.Red;
using System.Buffers;
using System.Buffers.Binary;

namespace Cyberpunk2077;

// Decodes one render chunk of a rendRenderMeshBlob. The render buffer holds, per chunk, one vertex block per stream
// (at byteOffsets[stream], stride slotStrides[stream]), then all index data from indexBufferOffset with each chunk at
// its teOffset. Elements are packed in layout order within their stream; the list ends at PS_Invalid.
// Formats seen in game data: positions PT_Short4N scaled by the blob's quantization; normals and tangents PT_Dec4
// (unsigned 10:10:10:2, tangent W bit-pair = bitangent sign); UVs PT_Float16_2; colors PT_Color.
// Triangles are stored clockwise seen from the front; s&box wants counter-clockwise, so they're flipped.
internal static class RenderMeshDecoder
{
	static readonly ArrayPool<Vector3> TangentScratch = ArrayPool<Vector3>.Create( 1 << 20, 2 );

	static readonly Dictionary<string, int> ElementSizes = new()
	{
		["PT_Float1"] = 4, ["PT_Float2"] = 8, ["PT_Float3"] = 12, ["PT_Float4"] = 16,
		["PT_Float16_2"] = 4, ["PT_Float16_4"] = 8,
		["PT_UShort1"] = 2, ["PT_UShort2"] = 4, ["PT_UShort4"] = 8, ["PT_UShort4N"] = 8,
		["PT_Short1"] = 2, ["PT_Short2"] = 4, ["PT_Short4"] = 8, ["PT_Short4N"] = 8,
		["PT_UInt1"] = 4, ["PT_UInt2"] = 8, ["PT_UInt3"] = 12, ["PT_UInt4"] = 16,
		["PT_Int1"] = 4, ["PT_Int2"] = 8, ["PT_Int3"] = 12, ["PT_Int4"] = 16,
		["PT_Color"] = 4, ["PT_UByte1"] = 1, ["PT_UByte1F"] = 1, ["PT_UByte4"] = 4, ["PT_UByte4N"] = 4, ["PT_Byte4N"] = 4,
		["PT_Dec4"] = 4,
	};

	public readonly record struct Quantization( Vector3 Scale, Vector3 Offset );

	public readonly record struct Geometry( Vertex[] Vertices, int[] Indices, BBox Bounds, BoneWeights[] Weights = null );

	// Four strongest influences: bone indices, weights summing to 255
	public readonly record struct BoneWeights( Color32 Bones, Color32 Weights );

	readonly record struct Element( string Type, int Start, int Stride );

	// skin: vertices are skinned to these per-bone transforms before anything else (bended meshes).
	// weights: return bone influences, for meshes that stay skinned.
	public static Geometry Decode( RedObject header, RedObject chunk, ReadOnlySpan<byte> buffer, Quantization quantization, RedMatrix[] skin, bool weights )
	{
		var vertexCount = (int)chunk.Integer( "numVertices" );
		var indexCount = (int)chunk.Integer( "numIndices" );
		if ( vertexCount <= 0 || indexCount <= 0 || indexCount % 3 != 0 )
			throw new InvalidDataException( $"Render chunk has {vertexCount} vertices and {indexCount} indices." );

		var elements = ReadLayout( chunk, buffer.Length, vertexCount );
		if ( !elements.TryGetValue( ("PS_Position", 0), out var position ) ) throw new InvalidDataException( "Render chunk has no positions." );
		if ( position.Type != "PT_Short4N" ) throw new NotSupportedException( $"Positions in {position.Type} aren't supported." );

		// Directions and colors in formats that aren't known are left out: directions are generated, colors optional
		var normal = Find( elements, "PS_Normal", 0, "PT_Dec4" );
		var tangent = Find( elements, "PS_Tangent", 0, "PT_Dec4" );
		var texCoord0 = Find( elements, "PS_TexCoord", 0 );
		var texCoord1 = Find( elements, "PS_TexCoord", 1 );
		var color = Find( elements, "PS_Color", 0, "PT_Color", "PT_UByte4N" );
		var isHalf0 = texCoord0 is { } first && IsHalfFloat( first );
		var isHalf1 = texCoord1 is { } second && IsHalfFloat( second );
		var skinSets = skin is null ? null : SkinSets( elements );

		var vertices = new Vertex[vertexCount];
		var mins = new Vector3( float.MaxValue );
		var maxs = new Vector3( float.MinValue );

		for ( var i = 0; i < vertexCount; i++ )
		{
			var point = ReadPosition( buffer, position, i, quantization );

			// Terrain chunks carry positions only: texture them across the quantization box, which is the tile
			var uv = texCoord0 is { } uv0 ? ReadTexCoord( buffer, uv0, i, isHalf0 ) : PlanarTexCoord( point, quantization );
			var direction = normal is { } n ? ReadDirection( buffer, n, i ) : default;
			var along = tangent is { } t ? ReadDirection( buffer, t, i ) : default;

			if ( skinSets is not null ) Skin( buffer, skinSets, i, skin, ref point, ref direction, ref along );

			ref var vertex = ref vertices[i];
			vertex.Position = RedSpace.Position( point );
			if ( normal is not null ) vertex.Normal = RedSpace.Direction( direction.x, direction.y, direction.z ).Normal;
			if ( tangent is not null ) vertex.Tangent = new Vector4( RedSpace.Direction( along.x, along.y, along.z ).Normal, along.w );
			vertex.TexCoord0 = new Vector4( uv.x, uv.y, 0, 0 );
			if ( texCoord1 is { } uv1 )
			{
				var extra = ReadTexCoord( buffer, uv1, i, isHalf1 );
				vertex.TexCoord1 = new Vector4( extra.x, extra.y, 0, 0 );
			}

			vertex.Color = color is { } c ? ReadColor( buffer, c, i ) : Color32.White;

			mins = Vector3.Min( mins, vertex.Position );
			maxs = Vector3.Max( maxs, vertex.Position );
		}

		var boneWeights = weights ? ReadWeights( buffer, elements, vertexCount ) : null;
		var indices = ReadIndices( header, chunk, buffer, indexCount, vertexCount );

		if ( normal is null ) GenerateNormals( vertices, indices );
		if ( tangent is null ) GenerateTangents( vertices, indices );

		return new Geometry( vertices, indices, new BBox( mins, maxs ), boneWeights );
	}

	static Element? Find( Dictionary<(string Usage, long Index), Element> elements, string usage, int index, params string[] formats ) =>
		elements.TryGetValue( (usage, index), out var element ) && (formats.Length == 0 || formats.Contains( element.Type )) ? element : null;

	static bool IsHalfFloat( in Element texCoords ) => texCoords.Type switch
	{
		"PT_Float16_2" => true,
		"PT_Float2" => false,
		_ => throw new NotSupportedException( $"Texture coordinates in {texCoords.Type} aren't supported." ),
	};

	// Linear blend skinning in game space. Weights are renormalized: their 8-bit rounding leaves sums a little under one.
	static void Skin( ReadOnlySpan<byte> buffer, List<(Element Indices, Element Weights)> sets, int vertex, RedMatrix[] skin, ref Vector3 point, ref Vector4 normal, ref Vector4 tangent )
	{
		var position = Vector3.Zero;
		var direction = Vector3.Zero;
		var along = Vector3.Zero;
		var total = 0f;

		foreach ( var (indices, weights) in sets )
		{
			var bones = buffer.Slice( indices.Start + vertex * indices.Stride, 4 );
			var amounts = buffer.Slice( weights.Start + vertex * weights.Stride, 4 );
			for ( var k = 0; k < 4; k++ )
			{
				if ( amounts[k] == 0 ) continue;
				if ( bones[k] >= skin.Length ) throw new InvalidDataException( $"Vertex is skinned to bone {bones[k]} of {skin.Length}." );

				var weight = amounts[k] / 255f;
				var bone = skin[bones[k]];
				position += bone.TransformPoint( point ) * weight;
				direction += bone.TransformDirection( Xyz( normal ) ) * weight;
				along += bone.TransformDirection( Xyz( tangent ) ) * weight;
				total += weight;
			}
		}

		if ( total <= 0 ) return;

		point = position / total;
		normal = new Vector4( direction.Normal, normal.w );
		tangent = new Vector4( along.Normal, tangent.w );
	}

	// Up to two sets of four bone indices (PT_UByte4) and weights (PT_UByte4N). None for a rigid chunk of a skinned mesh
	// (weapon ironsights have some): it stays as modeled, bound to the mesh's first bone.
	static List<(Element Indices, Element Weights)> SkinSets( Dictionary<(string Usage, long Index), Element> elements )
	{
		var sets = new List<(Element Indices, Element Weights)>();
		for ( var set = 0; set < 2; set++ )
		{
			if ( !elements.TryGetValue( ("PS_SkinIndices", set), out var indices ) || !elements.TryGetValue( ("PS_SkinWeights", set), out var weights ) ) break;
			if ( indices.Type != "PT_UByte4" || weights.Type != "PT_UByte4N" ) throw new NotSupportedException( $"Skinning in {indices.Type}/{weights.Type} isn't supported." );
			sets.Add( (indices, weights) );
		}

		return sets;
	}

	// Engine vertices take four influences: keep the strongest of up to eight, renormalized
	static BoneWeights[] ReadWeights( ReadOnlySpan<byte> buffer, Dictionary<(string Usage, long Index), Element> elements, int count )
	{
		var sets = SkinSets( elements );
		var result = new BoneWeights[count];
		var bones = new byte[8];
		var amounts = new byte[8];

		for ( var i = 0; i < count; i++ )
		{
			// Insertion by weight, strongest first
			var n = 0;
			foreach ( var (indices, weights) in sets )
			{
				for ( var k = 0; k < 4; k++ )
				{
					var weight = buffer[weights.Start + i * weights.Stride + k];
					if ( weight == 0 ) continue;

					var at = n++;
					for ( ; at > 0 && amounts[at - 1] < weight; at-- )
						(bones[at], amounts[at]) = (bones[at - 1], amounts[at - 1]);

					(bones[at], amounts[at]) = (buffer[indices.Start + i * indices.Stride + k], weight);
				}
			}

			n = Math.Min( n, 4 );
			var total = 0;
			for ( var k = 0; k < n; k++ ) total += amounts[k];

			var assigned = 0;
			for ( var k = 0; k < 4; k++ )
			{
				if ( k >= n ) (bones[k], amounts[k]) = (0, 0);
				else amounts[k] = (byte)(k == n - 1 ? 255 - assigned : amounts[k] * 255 / total);
				assigned += amounts[k];
			}

			if ( n == 0 ) amounts[0] = 255;
			result[i] = new BoneWeights( new Color32( bones[0], bones[1], bones[2], bones[3] ), new Color32( amounts[0], amounts[1], amounts[2], amounts[3] ) );
		}

		return result;
	}

	static Vector3 Xyz( Vector4 v ) => new( v.x, v.y, v.z );

	static Dictionary<(string Usage, long Index), Element> ReadLayout( RedObject chunk, int bufferLength, int vertexCount )
	{
		var vertexChunk = chunk.Object( "chunkVertices" ) ?? throw new InvalidDataException( "Render chunk has no vertex data." );
		var layout = vertexChunk.Object( "vertexLayout" ) ?? throw new InvalidDataException( "Render chunk has no vertex layout." );
		var strides = layout.Bytes( "slotStrides" );
		var streamOffsets = vertexChunk.Array( "byteOffsets" ).Select( ToInt ).ToArray();
		var cursors = new int[strides.Length];
		var elements = new Dictionary<(string, long), Element>();

		foreach ( var element in layout.Objects( "elements" ) )
		{
			// Enum fields are omitted when they hold their first enumerator
			var usage = element.String( "usage" ) ?? "PS_SysPosition";
			var type = element.String( "type" ) ?? "PT_Float1";
			if ( usage == "PS_Invalid" || type == "PT_Invalid" ) break;
			if ( (element.String( "streamType" ) ?? "ST_PerVertex") != "ST_PerVertex" ) continue;

			var stream = (int)element.Integer( "streamIndex" );
			if ( stream >= strides.Length || stream >= streamOffsets.Length ) throw new InvalidDataException( $"Vertex element {usage} uses missing stream {stream}." );
			if ( !ElementSizes.TryGetValue( type, out var size ) ) throw new NotSupportedException( $"Vertex element {usage} has unknown format {type}." );

			var stride = strides[stream];
			var start = streamOffsets[stream] + cursors[stream];
			cursors[stream] += size;

			if ( cursors[stream] > stride || start < 0 || (long)start + (long)(vertexCount - 1) * stride + size > bufferLength )
				throw new InvalidDataException( $"Vertex element {usage} lies outside its stream or the render buffer." );

			elements.TryAdd( (usage, element.Integer( "usageIndex" )), new Element( type, start, stride ) );
		}

		return elements;
	}

	static Vector3 ReadPosition( ReadOnlySpan<byte> buffer, in Element element, int vertex, in Quantization quantization )
	{
		var data = buffer[(element.Start + vertex * element.Stride)..];
		var normalized = new Vector3( Snorm16( data ), Snorm16( data[2..] ), Snorm16( data[4..] ) );
		return normalized * quantization.Scale + quantization.Offset;
	}

	static Vector4 ReadDirection( ReadOnlySpan<byte> buffer, in Element element, int vertex )
	{
		var packed = BinaryPrimitives.ReadUInt32LittleEndian( buffer[(element.Start + vertex * element.Stride)..] );
		var direction = new Vector3( Unorm10( packed ), Unorm10( packed >> 10 ), Unorm10( packed >> 20 ) ) * 2 - Vector3.One;

		// Measured against UV gradients: W bits 0 -> cross( N, T ) runs along +V, 3 -> mirrored
		return new Vector4( direction, (packed >> 30) >= 2 ? -1 : 1 );
	}

	static Vector2 ReadTexCoord( ReadOnlySpan<byte> buffer, in Element element, int vertex, bool isHalfFloat )
	{
		var data = buffer[(element.Start + vertex * element.Stride)..];
		return isHalfFloat
			? new Vector2( (float)BinaryPrimitives.ReadHalfLittleEndian( data ), (float)BinaryPrimitives.ReadHalfLittleEndian( data[2..] ) )
			: new Vector2( BinaryPrimitives.ReadSingleLittleEndian( data ), BinaryPrimitives.ReadSingleLittleEndian( data[4..] ) );
	}

	static Color32 ReadColor( ReadOnlySpan<byte> buffer, in Element element, int vertex )
	{
		var data = buffer.Slice( element.Start + vertex * element.Stride, 4 );
		return new Color32( data[0], data[1], data[2], data[3] );
	}

	static int[] ReadIndices( RedObject header, RedObject chunk, ReadOnlySpan<byte> buffer, int count, int vertexCount )
	{
		var indexChunk = chunk.Object( "chunkIndices" );
		var wide = (indexChunk?.String( "pe" ) ?? "IBCT_IndexUInt") == "IBCT_IndexUInt";
		var size = wide ? 4 : 2;
		var start = header.Integer( "indexBufferOffset" ) + (indexChunk?.Integer( "teOffset" ) ?? 0);
		if ( start < 0 || start + (long)count * size > buffer.Length ) throw new InvalidDataException( "Render chunk indices lie outside the render buffer." );

		var data = buffer.Slice( (int)start, count * size );
		var indices = new int[count];
		for ( var i = 0; i < count; i += 3 )
		{
			indices[i] = Index( data, i, wide, vertexCount );
			indices[i + 1] = Index( data, i + 2, wide, vertexCount );
			indices[i + 2] = Index( data, i + 1, wide, vertexCount );
		}

		return indices;
	}

	static int Index( ReadOnlySpan<byte> data, int i, bool wide, int vertexCount )
	{
		var index = wide ? BinaryPrimitives.ReadUInt32LittleEndian( data[(i * 4)..] ) : BinaryPrimitives.ReadUInt16LittleEndian( data[(i * 2)..] );
		if ( index >= vertexCount ) throw new InvalidDataException( $"Render chunk index {index} is past its {vertexCount} vertices." );
		return (int)index;
	}

	static Vector2 PlanarTexCoord( Vector3 position, in Quantization quantization )
	{
		var scale = quantization.Scale;
		var local = position - quantization.Offset;
		return new Vector2(
			scale.x != 0 ? (local.x / scale.x + 1) * 0.5f : 0,
			scale.y != 0 ? (1 - local.y / scale.y) * 0.5f : 0 );
	}

	static void GenerateNormals( Vertex[] vertices, int[] indices )
	{
		// Area-weighted. Newly decoded vertices have zero normals, so they can hold the accumulators directly
		for ( var i = 0; i < indices.Length; i += 3 )
		{
			var (a, b, c) = (indices[i], indices[i + 1], indices[i + 2]);
			var face = Vector3.Cross( vertices[b].Position - vertices[a].Position, vertices[c].Position - vertices[a].Position );
			vertices[a].Normal += face;
			vertices[b].Normal += face;
			vertices[c].Normal += face;
		}

		for ( var i = 0; i < vertices.Length; i++ )
			vertices[i].Normal = vertices[i].Normal.IsNearZeroLength ? Vector3.Up : vertices[i].Normal.Normal;
	}

	// Tangents along +U, signed so cross( N, T ) * W runs along +V
	static void GenerateTangents( Vertex[] vertices, int[] indices )
	{
		var scratch = TangentScratch.Rent( vertices.Length );
		try
		{
			var alongV = scratch.AsSpan( 0, vertices.Length );
			alongV.Clear();
			AccumulateTangents( vertices, indices, alongV );
		}
		finally
		{
			TangentScratch.Return( scratch );
		}
	}

	// The tangent field is still empty and holds the U accumulator until normalization
	static void AccumulateTangents( Vertex[] vertices, int[] indices, Span<Vector3> alongV )
	{
		for ( var i = 0; i < indices.Length; i += 3 )
		{
			var (a, b, c) = (indices[i], indices[i + 1], indices[i + 2]);
			var edge1 = vertices[b].Position - vertices[a].Position;
			var edge2 = vertices[c].Position - vertices[a].Position;
			var duv1 = TexCoord( vertices[b] ) - TexCoord( vertices[a] );
			var duv2 = TexCoord( vertices[c] ) - TexCoord( vertices[a] );
			var determinant = duv1.x * duv2.y - duv2.x * duv1.y;
			if ( MathF.Abs( determinant ) < 1e-12f ) continue;

			var r = 1 / determinant;
			var u = (edge1 * duv2.y - edge2 * duv1.y) * r;
			var v = (edge2 * duv1.x - edge1 * duv2.x) * r;
			AddTangent( ref vertices[a], u );
			AddTangent( ref vertices[b], u );
			AddTangent( ref vertices[c], u );
			alongV[a] += v;
			alongV[b] += v;
			alongV[c] += v;
		}

		for ( var i = 0; i < vertices.Length; i++ )
		{
			var normal = vertices[i].Normal;
			var alongU = Xyz( vertices[i].Tangent );
			var tangent = alongU - normal * Vector3.Dot( normal, alongU );
			if ( tangent.IsNearZeroLength )
				tangent = Vector3.Cross( normal, MathF.Abs( normal.z ) < 0.9f ? Vector3.Up : Vector3.Forward );

			tangent = tangent.Normal;
			var sign = Vector3.Dot( Vector3.Cross( normal, tangent ), alongV[i] ) < 0 ? -1 : 1;
			vertices[i].Tangent = new Vector4( tangent, sign );
		}
	}

	static void AddTangent( ref Vertex vertex, Vector3 value )
	{
		var sum = Xyz( vertex.Tangent ) + value;
		vertex.Tangent = new Vector4( sum, 0 );
	}

	static Vector2 TexCoord( in Vertex vertex ) => new( vertex.TexCoord0.x, vertex.TexCoord0.y );

	static float Snorm16( ReadOnlySpan<byte> data ) => Math.Max( BinaryPrimitives.ReadInt16LittleEndian( data ) / 32767f, -1f );

	static float Unorm10( uint bits ) => (bits & 1023) / 1023f;

	static int ToInt( object value ) => value switch
	{
		byte v => v,
		sbyte v => v,
		ushort v => v,
		short v => v,
		uint v => (int)v,
		int v => v,
		long v => (int)v,
		ulong v => (int)v,
		_ => 0,
	};
}
