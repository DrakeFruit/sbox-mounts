using System.Buffers.Binary;

namespace Cyberpunk2077;

// Collider geometry cooked by PhysX 4 ("NXS", a type tag and a version, then the data). Only the vertices and triangle
// indices are read; the acceleration structures cooked after them are ignored. Points are in the collider's local space,
// in meters on the game's axes. Throws InvalidDataException for anything else.
internal static class PhysXBlob
{
	const int MaxCount = 1 << 20;

	// The vertices of a convex mesh
	public static Vector3[] ConvexPoints( ReadOnlySpan<byte> data )
	{
		var reader = new Reader( data, "CVXM" );
		reader.Skip( 4 ); // serialization flags

		// The hull data follows a pair of "ICE" headers: vertex, edge, polygon and polygon vertex counts, then the vertices
		var hull = data.IndexOf( "ICE\u0001CVHL"u8 );
		if ( hull < 0 ) throw new InvalidDataException( "Convex mesh has no hull data." );

		reader.Seek( hull + 12 );
		var count = reader.Count();
		reader.Skip( 12 );
		return reader.Vertices( count );
	}

	public static (Vector3[] Vertices, uint[] Indices) TriangleMesh( ReadOnlySpan<byte> data )
	{
		const int Indices8 = 4;
		const int Indices16 = 8;

		var reader = new Reader( data, "MESH" );
		if ( reader.Version < 14 ) throw new InvalidDataException( $"Unsupported triangle mesh version {reader.Version}." );

		reader.Skip( 4 ); // midphase type
		var flags = reader.Count();
		var vertexCount = reader.Count();
		var triangleCount = reader.Count();

		var vertices = reader.Vertices( vertexCount );
		var indices = new uint[triangleCount * 3];
		for ( var i = 0; i < indices.Length; i++ )
		{
			var index = (flags & Indices8) != 0 ? reader.Byte() : (flags & Indices16) != 0 ? reader.UInt16() : reader.Count();
			if ( index >= vertexCount ) throw new InvalidDataException( "Triangle mesh index is out of range." );

			indices[i] = (uint)index;
		}

		return (vertices, indices);
	}

	ref struct Reader
	{
		readonly ReadOnlySpan<byte> _data;
		int _position;

		public int Version { get; }

		public Reader( ReadOnlySpan<byte> data, string type )
		{
			// The fourth byte flags a little endian stream
			if ( data.Length < 12 || !data.StartsWith( "NXS\u0001"u8 ) || !IsType( data[4..8], type ) )
				throw new InvalidDataException( $"Not a cooked PhysX {type}." );

			_data = data;
			Version = (int)BinaryPrimitives.ReadUInt32LittleEndian( data[8..] );
			_position = 12;
		}

		static bool IsType( ReadOnlySpan<byte> tag, string type )
		{
			for ( var i = 0; i < 4; i++ )
				if ( tag[i] != type[i] ) return false;

			return true;
		}

		public void Skip( int bytes ) => Seek( _position + bytes );

		public void Seek( int position )
		{
			if ( position < 0 || position > _data.Length ) throw new InvalidDataException( "PhysX data ends early." );

			_position = position;
		}

		public byte Byte()
		{
			Require( 1 );
			return _data[_position++];
		}

		public int UInt16()
		{
			Require( 2 );
			var value = BinaryPrimitives.ReadUInt16LittleEndian( _data[_position..] );
			_position += 2;
			return value;
		}

		public int Count()
		{
			Require( 4 );
			var value = BinaryPrimitives.ReadUInt32LittleEndian( _data[_position..] );
			_position += 4;
			return value > MaxCount ? throw new InvalidDataException( "PhysX data has an implausible count." ) : (int)value;
		}

		public Vector3[] Vertices( int count )
		{
			Require( count * 12 );
			var vertices = new Vector3[count];
			var data = _data.Slice( _position, count * 12 );
			for ( var i = 0; i < count; i++ )
			{
				var vertex = new Vector3( BinaryPrimitives.ReadSingleLittleEndian( data[(i * 12)..] ), BinaryPrimitives.ReadSingleLittleEndian( data[(i * 12 + 4)..] ), BinaryPrimitives.ReadSingleLittleEndian( data[(i * 12 + 8)..] ) );
				if ( !float.IsFinite( vertex.x ) || !float.IsFinite( vertex.y ) || !float.IsFinite( vertex.z ) ) throw new InvalidDataException( "PhysX vertex isn't finite." );

				vertices[i] = vertex;
			}

			_position += count * 12;
			return vertices;
		}

		void Require( int bytes )
		{
			if ( bytes < 0 || _data.Length - _position < bytes ) throw new InvalidDataException( "PhysX data ends early." );
		}
	}
}
