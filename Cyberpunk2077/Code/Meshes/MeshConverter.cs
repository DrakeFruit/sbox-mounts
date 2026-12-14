using Cyberpunk2077.Red;

namespace Cyberpunk2077;

// Converts CMesh resources to static models, one engine mesh per render chunk and LOD. Describing a mesh is thread-safe;
// building the model and its materials must run on the main thread.
internal static class MeshConverter
{
	// Lods is a mask of the model LOD levels the chunk is drawn in, 0 for all. Chunk is the render chunk index.
	internal sealed record Part( Vertex[] Vertices, int[] Indices, BBox Bounds, int MaterialSlot, bool TwoSided, int Lods, RenderMeshDecoder.BoneWeights[] Weights = null, int Chunk = 0 );

	// No description when the material couldn't be read; the fallback is drawn then.
	internal sealed record MaterialSlot( string Name, MaterialDescription Description )
	{
		public bool Hidden => Description?.Hidden == true;
	}

	// Textures and Masks are everything the drawn chunks' materials sample; the TextureCache must hold them before the model is built.
	// Physics is only described for props; null leaves the model without collision.
	internal sealed record MeshDescription( string Name, BBox Bounds, IReadOnlyList<Part> Parts, IReadOnlyList<MaterialSlot> Materials,
		IReadOnlyList<RedResourceRef> Textures, IReadOnlyList<MultilayerMaskTexture> Masks, IReadOnlyList<float> LodSwitches, PropPhysics.Body Physics = null );

	// s&box picks a LOD by comparing its switch value with 100 * tan( fov / 2 ) * distance / viewport width.
	// At 1920 pixels and a 90 degree field of view that's 100 / 1920 per inch.
	const float SwitchPerInch = 100f / 1920f;

	// The game's LOD distances are meters at its own quality scale, which runs further than the raw values on PC:
	// doubling them matches the high preset.
	const float SwitchPerMeter = SwitchPerInch * RedSpace.MetersToInches * 2f;

	// Without stored distances, LOD n switches at this many bounding radii times n.
	const float RadiiPerLod = 12f;

	const int MaxLods = 8;
	const float NeverSwitch = 1e9f;

	// For meshes deformed by skin (per-bone game-space transforms) or kept skinned (weights). bounds, when given, are
	// engine-space and replace the mesh's own box.
	public static MeshDescription Prepare( GameMount mount, RedObject mesh, string name, RedMatrix[] skin, BBox? bounds, bool weights = false, string appearance = null ) =>
		Describe( mount, mesh, name, name, skin, bounds, weights, appearance );

	// The embedded resources stay registered for as long as the mount is mounted. Null if not in the archives.
	public static RedObject Open( GameMount mount, RedResourceRef resource )
	{
		var file = mount.OpenCr2w( resource );
		if ( file is null ) return null;

		mount.RegisterEmbedded( file );
		return file.Root;
	}

	public static MeshDescription Describe( GameMount mount, RedObject mesh, RedResourceRef resource )
	{
		var name = resource.Path is null ? $"cyberpunk2077/0x{resource.Hash:x16}" : ResourcePath.ToMountPath( resource.Path );
		return Describe( mount, mesh, name, resource.ToString(), null, null, false, props: true );
	}

	static MeshDescription Describe( GameMount mount, RedObject mesh, string name, string resource, RedMatrix[] skin, BBox? knownBounds, bool weights, string appearance = null, bool props = false )
	{
		if ( mesh?.Type != "CMesh" ) throw new InvalidDataException( $"{resource} is a {mesh?.Type ?? "empty file"}, not a CMesh." );

		var blob = mesh.Object( "renderResourceBlob" );
		if ( blob?.Type != "rendRenderMeshBlob" ) throw new NotSupportedException( $"{resource} has no render mesh blob ({blob?.Type ?? "none"})." );

		var header = blob.Object( "header" ) ?? throw new InvalidDataException( $"{resource} has no render mesh header." );
		var renderBuffer = blob.Buffer( "renderBuffer" ) ?? throw new InvalidDataException( $"{resource} has no render buffer." );
		var materials = new MeshMaterials( mount, mesh, name, appearance );
		var firstLod = MostDetailedLod( header.Objects( "renderChunkInfos" ) );

		// The render buffer can be megabytes: go through scratch memory
		List<Part> parts;
		var buffer = Scratch.Rent( renderBuffer.Size );
		try
		{
			renderBuffer.ReadInto( buffer );
			parts = DecodeParts( header, buffer.AsSpan( 0, renderBuffer.Size ), materials, firstLod, resource, skin, weights );
		}
		finally
		{
			Scratch.Return( buffer );
		}

		var textures = new Dictionary<ulong, RedResourceRef>();
		var masks = new List<MultilayerMaskTexture>();
		foreach ( var slot in parts.Select( p => p.MaterialSlot ).Distinct() )
		{
			if ( materials.Slots[slot]?.Description is not { } material ) continue;

			foreach ( var texture in material.Textures() )
				textures.TryAdd( texture.Hash, texture );

			if ( material.Multilayer?.Mask is { } mask && !masks.Contains( mask ) )
				masks.Add( mask );
		}

		// A deformed mesh's own box is its undeformed one; the placement's box replaces it.
		var bounds = knownBounds is not { } known ? Bounds( mesh, parts )
			: parts.Count > 0 ? BBox.FromBoxes( parts.Select( p => p.Bounds ) ).AddBBox( known ) : known;
		var lodDistances = header.Array( "renderLODs" ).Count > 0 ? header.Array( "renderLODs" ) : mesh.Array( "lodLevelInfo" );
		var physics = props ? PropPhysics.Describe( mesh, name, parts, materials.Slots ) : null;
		return new MeshDescription( name, bounds, parts, materials.Slots, textures.Values.ToArray(), masks, LodSwitches( parts, lodDistances, firstLod, bounds ), physics );
	}

	static List<Part> DecodeParts( RedObject header, ReadOnlySpan<byte> buffer, MeshMaterials materials, int firstLod, string resource, RedMatrix[] skin, bool weights )
	{
		var quantization = new RenderMeshDecoder.Quantization( header.Vector( "quantizationScale" ), header.Vector( "quantizationOffset" ) );
		var chunks = header.Objects( "renderChunkInfos" ).ToList();
		var parts = new List<Part>();

		for ( var i = 0; i < chunks.Count; i++ )
		{
			var chunk = chunks[i];
			if ( !RendersInScene( chunk ) || chunk.Integer( "numVertices" ) <= 0 ) continue;

			// Model LOD 0 is the mesh's most detailed one, whichever bit that is
			var lods = chunk.Has( "lodMask" ) ? (int)((chunk.Integer( "lodMask" ) >> firstLod) & 0xff) : 0;
			if ( chunk.Has( "lodMask" ) && lods == 0 ) continue;

			var slot = materials.SlotForChunk( i );
			if ( materials.Slots[slot]?.Hidden == true ) continue;

			RenderMeshDecoder.Geometry geometry;
			try
			{
				geometry = RenderMeshDecoder.Decode( header, chunk, buffer, quantization, skin, weights );
			}
			catch ( NotSupportedException e )
			{
				Log.Warning( $"Skipping render chunk {i} of {resource}: {e.Message}" );
				continue;
			}

			var twoSided = chunk.Get<string[]>( "renderMask" )?.Contains( "MCF_IsTwoSided" ) == true;
			parts.Add( new Part( geometry.Vertices, geometry.Indices, geometry.Bounds, slot, twoSided, lods, geometry.Weights, i ) );
		}

		return parts;
	}

	// Main thread. Each material taken from the cache is added to acquired, for the caller to release. Null if nothing is drawn.
	public static Model Build( MaterialCache materials, MeshDescription description, List<MaterialDescription> acquired )
	{
		var parts = description.Parts.Where( p => p.Vertices.Length > 0 && p.Indices.Length >= 3 ).ToList();
		if ( parts.Count == 0 ) return null;

		var built = new Dictionary<(int Slot, bool TwoSided), Material>();
		foreach ( var part in parts )
			if ( !built.ContainsKey( (part.MaterialSlot, part.TwoSided) ) )
				built[(part.MaterialSlot, part.TwoSided)] = AcquireMaterial( materials, description.Materials[part.MaterialSlot], part.TwoSided, acquired );

		if ( description.Physics is { } physics )
		{
			try
			{
				return Create( description, parts, built, physics );
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't build physics of {description.Name}" );
			}
		}

		return Create( description, parts, built, null );
	}

	static Model Create( MeshDescription description, List<Part> parts, Dictionary<(int Slot, bool TwoSided), Material> materials, PropPhysics.Body physics )
	{
		var builder = Sandbox.Model.Builder.WithName( description.Name ).WithViewBounds( description.Bounds );
		// Levels past the mesh's own are never picked; the builder's defaults would switch to them
		for ( var lod = 1; lod < MaxLods; lod++ )
			builder.WithLodDistance( lod, lod < description.LodSwitches.Count ? description.LodSwitches[lod] : NeverSwitch );

		foreach ( var part in parts )
		{
			var mesh = new Mesh( materials[(part.MaterialSlot, part.TwoSided)] );
			mesh.CreateVertexBuffer<Vertex>( part.Vertices.Length, part.Vertices );
			mesh.CreateIndexBuffer( part.Indices.Length, part.Indices );
			mesh.Bounds = part.Bounds;

			// The engine keeps eight LOD levels whatever the model uses, so the coarsest LOD stays up beyond it
			var lods = part.Lods == 0 ? 0xff : part.Lods;
			var coarsest = description.LodSwitches.Count - 1;
			if ( (lods & (1 << coarsest)) != 0 ) lods |= 0xff << coarsest & 0xff;

			if ( lods == 0xff )
				builder.AddMesh( mesh );
			else
				for ( var lod = 0; lod < MaxLods; lod++ )
					if ( (lods & (1 << lod)) != 0 ) builder.AddMesh( mesh, lod );
		}

		if ( physics is not null ) PropPhysics.Add( builder, parts, description.Materials, physics );

		return builder.Create();
	}

	// A two-sided chunk is drawn from both sides whatever the material says
	static Material AcquireMaterial( MaterialCache materials, MaterialSlot slot, bool twoSided, List<MaterialDescription> acquired )
	{
		if ( slot?.Description is not { } description ) return MaterialConverter.Fallback;

		if ( twoSided && !description.TwoSided ) description = description with { TwoSided = true };

		Material material;
		try
		{
			material = materials.Acquire( description );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't build material {slot.Name}" );
			return MaterialConverter.Fallback;
		}

		acquired.Add( description );
		return material;
	}

	static int MostDetailedLod( IEnumerable<RedObject> chunks )
	{
		var all = chunks.Where( c => c.Has( "lodMask" ) ).Aggregate( 0L, ( mask, c ) => mask | c.Integer( "lodMask" ) );
		return all == 0 ? 0 : (int)long.TrailingZeroCount( all );
	}

	// The game stores each LOD's start distance in meters (renderLODs, lodLevelInfo); LODs without a usable distance
	// are spaced by the mesh's size.
	static float[] LodSwitches( List<Part> parts, IReadOnlyList<object> distances, int firstLod, BBox bounds )
	{
		var used = parts.Aggregate( 0, ( mask, p ) => mask | p.Lods );
		var count = 1;
		while ( count < MaxLods && (used >> count) != 0 ) count++;

		var radius = Math.Max( bounds.Size.Length / 2 / RedSpace.MetersToInches, 0.1f );
		var switches = new float[count];
		for ( var lod = 1; lod < count; lod++ )
		{
			var meters = distances.ElementAtOrDefault( lod + firstLod ) switch
			{
				float f => f,
				double d => (float)d,
				_ => 0f,
			};

			if ( meters <= 0 ) meters = radius * RadiiPerLod * lod;
			switches[lod] = Math.Max( meters * SwitchPerMeter, switches[lod - 1] + 0.01f );
		}

		return switches;
	}

	// Excludes shadow proxies; a missing mask means drawn
	static bool RendersInScene( RedObject chunk ) => chunk.Get<string[]>( "renderMask" ) is not { } mask || mask.Contains( "MCF_RenderInScene" );

	static BBox Bounds( RedObject mesh, List<Part> parts )
	{
		BBox? bounds = parts.Count > 0 ? BBox.FromBoxes( parts.Select( p => p.Bounds ) ) : null;
		if ( mesh.Object( "boundingBox" ) is not { } box ) return bounds ?? default;

		var a = RedSpace.Position( box.Vector( "Min" ) );
		var b = RedSpace.Position( box.Vector( "Max" ) );
		var meshBounds = new BBox( Vector3.Min( a, b ), Vector3.Max( a, b ) );
		return bounds?.AddBBox( meshBounds ) ?? meshBounds;
	}

	// Resolves chunk material names through an appearance (the named one, or else the first) and the mesh's material entries
	sealed class MeshMaterials( GameMount mount, RedObject mesh, string meshName, string appearance )
	{
		readonly List<string> _chunkMaterials = (mesh.Objects( "appearances" ).FirstOrDefault( a => appearance is not null && a.String( "name" ) == appearance )
			?? mesh.Objects( "appearances" ).FirstOrDefault())?.Array( "chunkMaterials" ).OfType<string>().ToList() ?? [];
		readonly List<RedObject> _entries = mesh.Objects( "materialEntries" ).ToList();
		readonly Dictionary<string, int> _slotsByName = new( StringComparer.Ordinal );
		readonly List<MaterialSlot> _slots = [];

		public IReadOnlyList<MaterialSlot> Slots => _slots;

		public int SlotForChunk( int chunk )
		{
			var name = chunk < _chunkMaterials.Count ? _chunkMaterials[chunk] : _entries.ElementAtOrDefault( chunk )?.String( "name" );
			name ??= "";

			if ( _slotsByName.TryGetValue( name, out var slot ) ) return slot;

			_slots.Add( Resolve( name ) );
			return _slotsByName[name] = _slots.Count - 1;
		}

		MaterialSlot Resolve( string name )
		{
			var entry = _entries.FirstOrDefault( e => e.String( "name" ) == name );
			if ( entry is null ) return null;

			var index = (int)entry.Integer( "index" );
			if ( !entry.Bool( "isLocalInstance" ) )
			{
				var external = mesh.Array( "externalMaterials" );
				if ( external.Count == 0 ) external = mesh.Array( "preloadExternalMaterials" );
				if ( external.ElementAtOrDefault( index ) is not RedResourceRef { IsEmpty: false } reference ) return null;

				try
				{
					return new MaterialSlot( reference.ToString(), MaterialConverter.Describe( mount, reference ) );
				}
				catch ( Exception e )
				{
					Log.Warning( e, $"Couldn't read material {reference} of {meshName}" );
					return null;
				}
			}

			try
			{
				return LocalMaterial( index ) is { } material
					? new MaterialSlot( $"{meshName}/{name}", MaterialConverter.Describe( mount, material ) )
					: null;
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't read material {name} of {meshName}" );
				return null;
			}
		}

		// Local materials live in the material buffer (each a CR2W file or RED package), or as objects of the mesh file itself
		RedObject LocalMaterial( int index )
		{
			var buffer = mesh.Object( "localMaterialBuffer" );
			var headers = buffer?.Objects( "rawDataHeaders" ).ToList();
			if ( buffer?.Buffer( "rawData" ) is { } raw && headers is { Count: > 0 } )
			{
				if ( index >= headers.Count ) return null;

				var data = raw.Data;
				var offset = headers[index].Integer( "offset" );
				var size = headers[index].Integer( "size" );
				if ( offset < 0 || size <= 0 || offset + size > data.Length ) throw new InvalidDataException( $"Local material {index} lies outside the material buffer." );

				var bytes = data.AsSpan( (int)offset, (int)size ).ToArray();
				return IsCr2w( bytes ) ? Cr2wFile.Read( bytes ).Root : RedPackage.Read( bytes ).FirstOrDefault();
			}

			return mesh.Array( "preloadLocalMaterialInstances" ).ElementAtOrDefault( index ) as RedObject
				?? mesh.Array( "localMaterialInstances" ).ElementAtOrDefault( index ) as RedObject;
		}

		static bool IsCr2w( ReadOnlySpan<byte> data ) => data.Length >= 4 && data[0] == 'C' && data[1] == 'R' && data[2] == '2' && data[3] == 'W';
	}
}
