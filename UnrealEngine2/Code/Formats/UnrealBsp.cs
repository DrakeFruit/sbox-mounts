using System;
using System.Collections.Generic;
using System.IO;
using static System.Buffers.Binary.BinaryPrimitives;

namespace UnrealEngine2.Formats;

internal sealed partial class UnrealBsp
{
	internal readonly record struct Node( int FirstVertex, int Surface, int VertexCount, int Section, int FirstRenderVertex, byte BackZone, byte FrontZone, Vector3 Normal, float Distance, int Back, int Front );
	internal readonly record struct RenderVertex( Vector3 Position, Vector2 UV, Vector2 LightmapUV, Vector3 Normal );
	internal sealed record Section( RenderVertex[] Vertices, int Material, uint Flags, int LightmapTexture );
	internal readonly record struct Surface( int Material, uint Flags, int Origin, int Normal, int TextureU, int TextureV );

	public Vector3[] Vectors { get; }
	public Vector3[] Points { get; }
	public Node[] Nodes { get; }
	public Surface[] Surfaces { get; }
	public int[] Vertices { get; }
	public Section[] Sections { get; }
	public LightmapAtlas[] Lightmaps { get; }
	readonly int[] zoneActors;

	public UnrealBsp( Stream stream, UnrealPackage package, UnrealPackage.Export model )
	{
		using var reader = new ExportReader( stream, package, model );
		while ( reader.ReadTag( out var tag ) ) stream.Position = tag.End;
		if ( package.IsBioshock )
		{
			var data = ReadBioshock( stream, package, reader );
			Vectors = data.Vectors;
			Points = data.Points;
			Nodes = data.Nodes;
			Surfaces = data.Surfaces;
			Vertices = data.Vertices;
			Sections = data.Sections;
			Lightmaps = data.Lightmaps;
			zoneActors = data.ZoneActors;
			return;
		}
		reader.Skip( 41 ); // Primitive bounding box and sphere.
		Vectors = reader.ReadArray( 12, reader.ReadVector );
		Points = reader.ReadArray( 12, reader.ReadVector );
		Nodes = reader.ReadArray( 1, () => ReadNode( reader ) );
		Surfaces = reader.ReadArray( 1, () => ReadSurface( reader ) );
		Vertices = reader.ReadArray( 2, () =>
		{
			int point = reader.ReadIndex();
			reader.ReadIndex(); // Shared edge.
			return point;
		} );
		reader.ReadInt32(); // Number of shared sides.
		int zones = reader.ReadInt32();
		if ( zones < 0 || zones > 256 ) throw new InvalidDataException( "Invalid BSP zone count." );
		zoneActors = new int[zones];
		for ( int i = 0; i < zones; i++ )
		{
			zoneActors[i] = reader.ReadIndex();
			reader.Skip( reader.ReadInt32() ); // Connectivity.
			reader.Skip( reader.ReadInt32() ); // Visibility.
			reader.Skip( 4 );
		}
		reader.ReadIndex(); // Editor polygons.
		reader.SkipArray( 25 ); // Bounds.
		reader.SkipArray( 4 ); // Leaf hulls.
		int leaves = reader.ReadIndex();
		if ( leaves < 0 || leaves > (reader.End - stream.Position) / 11 ) throw new InvalidDataException( "Invalid BSP leaves." );
		for ( int i = 0; i < leaves; i++ )
		{
			reader.ReadIndex();
			reader.ReadIndex();
			reader.ReadIndex();
			reader.Skip( 8 );
		}
		int lights = reader.ReadIndex();
		if ( lights < 0 || lights > reader.End - stream.Position ) throw new InvalidDataException( "Invalid BSP lights." );
		for ( int i = 0; i < lights; i++ ) reader.ReadIndex();
		reader.Skip( 8 ); // Root outside and linked flags.
		Sections = reader.ReadArray( 18, () =>
		{
			var vertices = reader.ReadPackedArray( 40, b => new RenderVertex(
				new( ReadSingleLittleEndian( b ), ReadSingleLittleEndian( b[4..] ), ReadSingleLittleEndian( b[8..] ) ),
				new( ReadSingleLittleEndian( b[12..] ), ReadSingleLittleEndian( b[16..] ) ),
				new( ReadSingleLittleEndian( b[20..] ), ReadSingleLittleEndian( b[24..] ) ),
				new( ReadSingleLittleEndian( b[28..] ), ReadSingleLittleEndian( b[32..] ), ReadSingleLittleEndian( b[36..] ) ) ) );
			reader.Skip( 4 ); // Stream revision.
			int material = reader.ReadIndex();
			uint flags = reader.ReadUInt32();
			reader.Skip( 4 ); // Node count.
			return new Section( vertices, material, flags, reader.ReadInt32() );
		} );
		Lightmaps = ReadLightmaps( reader, package );
	}

	internal sealed record LightmapAtlas( int Width, int Height, Mip Full, Mip Half )
	{
		public byte[] Generated { get; init; }

		public byte[] ReadPixels( Stream stream )
		{
			if ( Generated is not null ) return Generated;
			var bytes = new byte[checked(Full.Length + Half.Length)];
			// The texture builder takes the smallest mip first.
			stream.Position = Half.Offset;
			stream.ReadExactly( bytes.AsSpan( 0, Half.Length ) );
			stream.Position = Full.Offset;
			stream.ReadExactly( bytes.AsSpan( Half.Length ) );
			return bytes;
		}
	}

	internal readonly record struct Mip( long Offset, int Length );

	LightmapAtlas[] ReadLightmaps( ExportReader reader, UnrealPackage package )
	{
		int patches = reader.ReadIndex();
		if ( patches < 0 || patches > (reader.End - reader.BaseStream.Position) / 113 ) throw new InvalidDataException( "Invalid BSP lightmap count." );
		var offsets = new long[patches];
		for ( int i = 0; i < patches; i++ )
		{
			offsets[i] = reader.BaseStream.Position;
			for ( int j = 0; j < 7; j++ ) reader.ReadIndex();
			reader.Skip( 100 ); // Mapping matrix, base point and axes.
			int lights = reader.ReadIndex();
			if ( lights < 0 || lights > (reader.End - reader.BaseStream.Position) / 30 ) throw new InvalidDataException( "Invalid BSP light masks." );
			for ( int j = 0; j < lights; j++ )
			{
				reader.ReadIndex();
				reader.SkipArray( 1 );
				reader.Skip( 28 );
			}
			reader.ReadIndex(); // Level.
			reader.Skip( 4 );
		}
		PatchLighting lighting = null;
		return reader.ReadArray( 26, () =>
		{
			reader.ReadIndex(); // Level.
			long patchList = reader.BaseStream.Position;
			reader.SkipArray( 4 ); // Patch indices.
			reader.Skip( 12 ); // Cache ID and revision.
			var first = ReadMip();
			var second = ReadMip();
			byte format = reader.ReadByte();
			int width = reader.ReadInt32(), height = reader.ReadInt32();
			reader.Skip( 4 );
			if ( first.Length == 0 && second.Length == 0 )
			{
				long end = reader.BaseStream.Position;
				reader.BaseStream.Position = patchList;
				var indices = reader.ReadArray( 4, reader.ReadInt32 );
				lighting ??= new PatchLighting( this, package, zoneActors );
				var atlas = lighting.Build( reader, offsets, indices );
				reader.BaseStream.Position = end;
				return atlas;
			}
			if ( format != 3 || width < 4 || height < 4 || first.Length != BlockBytes( width, height ) || second.Length != BlockBytes( width / 2, height / 2 ) )
				throw new InvalidDataException( "Invalid static BSP lightmap texture." );
			return new LightmapAtlas( width, height, first, second );
		} );

		Mip ReadMip()
		{
			int end = reader.ReadInt32();
			int length = reader.ReadIndex();
			var mip = new Mip( reader.BaseStream.Position, length );
			reader.Skip( length );
			if ( reader.BaseStream.Position != end ) throw new InvalidDataException( "Invalid BSP lightmap mip boundary." );
			return mip;
		}

		static long BlockBytes( int w, int h ) => ((w + 3L) / 4) * ((h + 3L) / 4) * 8;
	}

	public byte ZoneAt( Vector3 point )
	{
		int index = 0;
		for ( int depth = 0; (uint)index < Nodes.Length && depth < Nodes.Length; depth++ )
		{
			ref readonly var node = ref Nodes[index];
			bool front = Vector3.Dot( node.Normal, point ) >= node.Distance;
			index = front ? node.Front : node.Back;
			if ( index == -1 ) return front ? node.FrontZone : node.BackZone;
		}
		return 0;
	}

	readonly record struct RawBioshockNode( Vector3 Normal, float Distance, int FirstVertex, int Surface, int Back, int Front,
		byte BackZone, byte FrontZone, int VertexCount );
	readonly record struct BioshockBspData( Vector3[] Vectors, Vector3[] Points, Node[] Nodes, Surface[] Surfaces,
		int[] Vertices, Section[] Sections, LightmapAtlas[] Lightmaps, int[] ZoneActors );

	static int ReadBioshockVersion( ExportReader reader )
	{
		int check = reader.ReadInt32();
		if ( check == 3 ) { reader.ReadInt32(); return reader.ReadInt32(); }
		if ( check == 4 ) return reader.ReadInt32();
		throw new InvalidDataException( $"Unexpected BioShock model header {check}." );
	}

	static BioshockBspData ReadBioshock( Stream stream, UnrealPackage package, ExportReader reader )
	{
		reader.Skip( 41 ); // Primitive bounding box and sphere.
		ReadBioshockVersion( reader );
		var vectors = reader.ReadArray( 12, reader.ReadVector );
		var points = reader.ReadArray( 12, reader.ReadVector );

		int nodeCount = reader.ReadIndex();
		if ( nodeCount < 0 || (long)nodeCount * 100 > reader.End - stream.Position )
			throw new InvalidDataException( "Invalid BioShock BSP node count." );
		var rawNodes = new RawBioshockNode[nodeCount];
		for ( int i = 0; i < nodeCount; i++ )
		{
			var normal = reader.ReadVector();
			float distance = reader.ReadSingle();
			reader.Skip( 8 ); // Zone mask.
			reader.Skip( 8 ); // Unknown node fields.
			int firstVertex = reader.ReadInt32();
			int surface = reader.ReadInt32();
			int back = reader.ReadInt32();
			int front = reader.ReadInt32();
			reader.ReadInt32(); // Coplanar link.
			reader.Skip( 16 ); // Exclusive sphere bound.
			reader.ReadInt32(); // Collision bound.
			reader.ReadInt32(); // Render bound.
			byte backZone = reader.ReadByte();
			byte frontZone = reader.ReadByte();
			int vertexCount = reader.ReadByte();
			reader.Skip( 1 ); // Node flags.
			reader.Skip( 8 ); // Leaves.
			reader.Skip( 4 ); // Lightmap index.
			reader.Skip( 8 ); // Stored section/first vertex; rebuilt below.
			rawNodes[i] = new( normal, distance, firstVertex, surface, back, front, backZone, frontZone, vertexCount );
		}

		int surfaceCount = reader.ReadIndex();
		if ( surfaceCount < 0 || (long)surfaceCount * 40 > reader.End - stream.Position )
			throw new InvalidDataException( "Invalid BioShock BSP surface count." );
		var surfaces = new Surface[surfaceCount];
		for ( int i = 0; i < surfaceCount; i++ )
		{
			ReadBioshockVersion( reader );
			int material = reader.ReadIndex();
			uint flags = reader.ReadUInt32();
			int pBase = reader.ReadInt32(), vNormal = reader.ReadInt32(), texU = reader.ReadInt32(), texV = reader.ReadInt32();
			reader.ReadInt32(); // Brush poly / lightmap info.
			reader.ReadIndex(); // Source brush actor.
			reader.Skip( 20 ); // Plane and lightmap scale.
			if ( (uint)pBase >= (uint)points.Length || (uint)vNormal >= (uint)vectors.Length
				|| (uint)texU >= (uint)vectors.Length || (uint)texV >= (uint)vectors.Length )
				throw new InvalidDataException( "Invalid BioShock BSP surface reference." );
			surfaces[i] = new( material, flags, pBase, vNormal, texU, texV );
		}

		int vertCount = reader.ReadIndex();
		if ( vertCount < 0 || (long)vertCount * 8 > reader.End - stream.Position )
			throw new InvalidDataException( "Invalid BioShock BSP vertex count." );
		var verts = new int[vertCount];
		for ( int i = 0; i < vertCount; i++ )
		{
			verts[i] = reader.ReadInt32();
			reader.ReadInt32(); // Shared side.
		}

		// BioShock stores render sections and lightmaps after the vertex pool. Rebuild render sections from the BSP polygons here.
		var builders = new List<(int Material, List<RenderVertex> Vertices)>();
		var sectionsByMaterial = new Dictionary<int, int>();
		var uvScales = new Dictionary<int, (float U, float V)>();
		var nodes = new Node[nodeCount];
		for ( int i = 0; i < nodeCount; i++ )
		{
			var raw = rawNodes[i];
			int section = 0, firstRender = 0;
			if ( raw.VertexCount >= 3 )
			{
				if ( (uint)raw.Surface >= (uint)surfaces.Length || raw.FirstVertex < 0 || raw.FirstVertex + raw.VertexCount > verts.Length )
					throw new InvalidDataException( "Invalid BioShock BSP node." );
				var surface = surfaces[raw.Surface];
				if ( !sectionsByMaterial.TryGetValue( surface.Material, out section ) )
				{
					section = builders.Count;
					sectionsByMaterial.Add( surface.Material, section );
					builders.Add( (surface.Material, new List<RenderVertex>()) );
				}
				var list = builders[section].Vertices;
				firstRender = list.Count;
				if ( !uvScales.TryGetValue( surface.Material, out var scale ) )
				{
					scale = (1f / 256f, 1f / 256f);
					try
					{
						if ( TryGetTextureSize( stream, package, surface.Material, out int width, out int height ) )
							scale = (1f / width, 1f / height);
					}
					catch ( InvalidDataException ) { }
					uvScales.Add( surface.Material, scale );
				}
				var basePoint = points[surface.Origin];
				var uAxis = vectors[surface.TextureU];
				var vAxis = vectors[surface.TextureV];
				var normal = raw.Normal.Normal;
				if ( normal.IsNearZeroLength ) normal = vectors[surface.Normal].Normal;
				for ( int k = 0; k < raw.VertexCount; k++ )
				{
					int vertex = verts[raw.FirstVertex + k];
					if ( (uint)vertex >= (uint)points.Length ) throw new InvalidDataException( "Invalid BioShock BSP vertex reference." );
					var point = points[vertex];
					list.Add( new RenderVertex( point,
						new Vector2( Vector3.Dot( point - basePoint, uAxis ) * scale.U, Vector3.Dot( point - basePoint, vAxis ) * scale.V ),
						Vector2.Zero, normal ) );
				}
			}
			nodes[i] = new( raw.FirstVertex, raw.Surface, raw.VertexCount, section, firstRender,
				raw.BackZone, raw.FrontZone, raw.Normal, raw.Distance, raw.Back, raw.Front );
		}

		var sections = new Section[builders.Count];
		for ( int i = 0; i < builders.Count; i++ )
			sections[i] = new( builders[i].Vertices.ToArray(), builders[i].Material, 0, 0 );
		return new( vectors, points, nodes, surfaces, verts, sections, [], [] );
	}

	static bool TryGetTextureSize( Stream stream, UnrealPackage package, int reference, out int width, out int height, int depth = 0 )
	{
		width = height = 0;
		if ( depth > 4 || reference <= 0 || reference > package.Exports.Length ) return false;
		var export = package.Exports[reference - 1];
		string type = package.ClassName( export );
		long saved = stream.Position;
		try
		{
			if ( type is "Texture" or "MovieTexture" or "Cubemap" or "ConstantColor" )
			{
				using var reader = new ExportReader( stream, package, export );
				while ( reader.ReadTag( out var tag ) )
				{
					if ( tag.Name == "USize" ) width = reader.ReadInt32();
					else if ( tag.Name == "VSize" ) height = reader.ReadInt32();
					stream.Position = tag.End;
				}
				return width > 0 && height > 0;
			}
			if ( type is "Shader" or "WindowShader" or "PlantShader" or "FacingShader" )
			{
				var shader = UnrealShader.Read( stream, package, export );
				if ( shader.Diffuse != 0 && shader.Diffuse != reference
					&& TryGetTextureSize( stream, package, shader.Diffuse, out width, out height, depth + 1 ) )
					return true;
				return false;
			}
			int candidate = 0;
			using ( var reader = new ExportReader( stream, package, export ) )
			{
				while ( reader.ReadTag( out var tag ) )
				{
					if ( candidate == 0 && tag.Type == 5
						&& tag.Name is "Material" or "Diffuse" or "Material1" or "Texture" or "Parent" or "AliveDiffuse" or "EdgeDiffuse" or "FacingDiffuse" )
						candidate = reader.ReadIndex();
					stream.Position = tag.End;
				}
			}
			return candidate != 0 && candidate != reference
				&& TryGetTextureSize( stream, package, candidate, out width, out height, depth + 1 );
		}
		finally { stream.Position = saved; }
	}

	static Node ReadNode( ExportReader reader )
	{
		var normal = reader.ReadVector();
		float distance = reader.ReadSingle();
		reader.Skip( reader.ReadInt32() ); // Zone mask.
		reader.ReadByte(); // Node flags.
		int first = reader.ReadIndex();
		int surface = reader.ReadIndex();
		int backNode = reader.ReadIndex(), frontNode = reader.ReadIndex();
		for ( int i = 0; i < 3; i++ ) reader.ReadIndex(); // Coplanar node and bounds.
		reader.Skip( 32 ); // Two bounding spheres.
		byte back = reader.ReadByte(), front = reader.ReadByte();
		int count = reader.ReadByte();
		reader.Skip( 8 ); // Leaves.
		int section = reader.ReadInt32();
		int vertex = reader.ReadInt32();
		reader.Skip( 4 ); // Lightmap.
		return new( first, surface, count, section, vertex, back, front, normal, distance, backNode, frontNode );
	}

	static Surface ReadSurface( ExportReader reader )
	{
		var surface = new Surface( reader.ReadIndex(), reader.ReadUInt32(), reader.ReadIndex(),
			reader.ReadIndex(), reader.ReadIndex(), reader.ReadIndex() );
		reader.ReadIndex(); // Source brush polygon.
		reader.ReadIndex(); // Brush actor.
		reader.Skip( 20 ); // Plane and lightmap scale.
		return surface;
	}
}
